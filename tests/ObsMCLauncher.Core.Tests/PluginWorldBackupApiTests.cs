using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services.WorldBackup;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 插件 API 的存档备份能力测试：GetWorldBackups / BackupWorldAsync / RestoreWorldBackupAsync
/// 以及 WorldBackupCreated / WorldBackupRestored 事件。全部使用临时目录。
/// </summary>
public class PluginWorldBackupApiTests : IDisposable
{
    private const string PluginId = "worldbackup-api-test";

    private static readonly Func<LauncherConfig> OriginalConfigProvider;
    private static readonly Func<WorldBackupService> OriginalBackupFactory;

    static PluginWorldBackupApiTests()
    {
        OriginalConfigProvider = PluginContext.ConfigProvider;
        OriginalBackupFactory = PluginContext.WorldBackupServiceFactory;
    }

    private readonly string _root;
    private readonly string _gameDir;
    private readonly string _savesDir;
    private readonly string _backupRoot;

    public PluginWorldBackupApiTests()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);

        _root = Path.Combine(Path.GetTempPath(), "omcl_plugin_worldbackup_" + Guid.NewGuid().ToString("N"));
        _gameDir = Path.Combine(_root, "game");
        _savesDir = Path.Combine(_gameDir, "saves");
        _backupRoot = Path.Combine(_root, "backup");
        Directory.CreateDirectory(_savesDir);
        Directory.CreateDirectory(_backupRoot);

        PluginContext.WorldBackupServiceFactory = () => new WorldBackupService(_backupRoot);
    }

    public void Dispose()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);
        PluginContext.ConfigProvider = OriginalConfigProvider;
        PluginContext.WorldBackupServiceFactory = OriginalBackupFactory;

        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果
        }
    }

    private void SetupSelectedVersion()
    {
        var versionId = "test-1.21.1";
        var versionDir = Path.Combine(_gameDir, "versions", versionId);
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(
            Path.Combine(versionDir, versionId + ".json"),
            "{\"id\":\"1.21.1\",\"mainClass\":\"net.minecraft.client.main.Main\",\"type\":\"release\"}");

        var config = new LauncherConfig
        {
            GameDirectoryLocation = DirectoryLocation.Custom,
            CustomGameDirectory = _gameDir,
            GameDirectoryType = GameDirectoryType.RootFolder,
            SelectedVersion = versionId
        };
        PluginContext.ConfigProvider = () => config;
    }

    private string CreateWorld(string name, string levelContent)
    {
        var dir = Path.Combine(_savesDir, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "level.dat"), levelContent);
        var region = Path.Combine(dir, "region");
        Directory.CreateDirectory(region);
        File.WriteAllBytes(Path.Combine(region, "r.0.0.mca"), new byte[] { 9, 8, 7 });
        return dir;
    }

    [Fact]
    public async Task BackupWorldAsync_CreatesBackup_ReturnsResult_AndBroadcastsEvent()
    {
        SetupSelectedVersion();
        CreateWorld("world1", "WORLD-V1");

        var ctx = new PluginContext(PluginId);
        var createdEvents = new List<PluginWorldBackupCreatedEventArgs>();
        ctx.SubscribeEvent(IPluginContext.EventNames.WorldBackupCreated,
            data => { if (data is PluginWorldBackupCreatedEventArgs e) createdEvents.Add(e); });

        Assert.Empty(ctx.GetWorldBackups("world1"));

        var result = await ctx.BackupWorldAsync("world1");

        Assert.NotNull(result);
        Assert.True(result!.Success, result.ErrorMessage);
        Assert.Equal("world1", result.WorldName);
        Assert.NotNull(result.Backup);
        Assert.Equal("world1", result.Backup!.WorldName);
        Assert.Equal("test-1.21.1", result.Backup.VersionId);
        Assert.True(result.Backup.SizeBytes > 0);
        Assert.True(File.Exists(result.Backup.FilePath));

        var evt = Assert.Single(createdEvents);
        Assert.True(evt.Success);
        Assert.Equal("test-1.21.1", evt.VersionId);
        Assert.Equal("world1", evt.WorldName);
        Assert.Equal(result.Backup.FileName, evt.BackupFileName);
        Assert.Equal(result.Backup.FilePath, evt.BackupPath);
        Assert.True(evt.SizeBytes > 0);

        var backups = ctx.GetWorldBackups("world1");
        var listed = Assert.Single(backups);
        Assert.Equal(result.Backup.FileName, listed.FileName);
        Assert.Equal(result.Backup.FilePath, listed.FilePath);
        Assert.Equal("world1", listed.WorldName);
        Assert.Equal("test-1.21.1", listed.VersionId);
    }

    [Fact]
    public async Task RestoreWorldBackupAsync_RestoresContent_AndBroadcastsEvent()
    {
        SetupSelectedVersion();
        var worldDir = CreateWorld("world1", "WORLD-V1");

        var ctx = new PluginContext(PluginId);
        var restoredEvents = new List<PluginWorldBackupRestoredEventArgs>();
        ctx.SubscribeEvent(IPluginContext.EventNames.WorldBackupRestored,
            data => { if (data is PluginWorldBackupRestoredEventArgs e) restoredEvents.Add(e); });

        var created = await ctx.BackupWorldAsync("world1");
        Assert.NotNull(created);
        var backup = created!.Backup!;

        File.WriteAllText(Path.Combine(worldDir, "level.dat"), "WORLD-V2");

        var result = await ctx.RestoreWorldBackupAsync("world1", backup.FileName);

        Assert.NotNull(result);
        Assert.True(result!.Success, result.ErrorMessage);
        Assert.Equal("world1", result.WorldName);
        Assert.Equal("WORLD-V1", File.ReadAllText(Path.Combine(worldDir, "level.dat")));

        // 还原前自动备份了当前存档
        Assert.Equal(2, ctx.GetWorldBackups("world1").Count);

        var evt = Assert.Single(restoredEvents);
        Assert.True(evt.Success);
        Assert.Equal("test-1.21.1", evt.VersionId);
        Assert.Equal("world1", evt.WorldName);
        Assert.Equal(backup.FileName, evt.BackupFileName);
        Assert.Null(evt.ErrorMessage);
    }

    [Fact]
    public async Task InvalidInputs_ReturnNull_AndDoNotBroadcast()
    {
        SetupSelectedVersion();
        CreateWorld("world1", "WORLD-V1");

        var ctx = new PluginContext(PluginId);
        var eventCount = 0;
        ctx.SubscribeEvent(IPluginContext.EventNames.WorldBackupCreated, _ => eventCount++);
        ctx.SubscribeEvent(IPluginContext.EventNames.WorldBackupRestored, _ => eventCount++);

        Assert.Null(await ctx.BackupWorldAsync("missing-world"));
        Assert.Null(await ctx.BackupWorldAsync(""));

        // 不允许带路径的备份文件名
        Assert.Null(await ctx.RestoreWorldBackupAsync("world1", "../evil.zip"));
        Assert.Null(await ctx.RestoreWorldBackupAsync("world1", "not-exist.zip"));
        Assert.Null(await ctx.RestoreWorldBackupAsync("world1", ""));

        Assert.Equal(0, eventCount);
        Assert.Empty(ctx.GetWorldBackups("world1"));
    }

    [Fact]
    public async Task WithoutSelectedVersion_ReturnsEmptyOrNull()
    {
        var config = new LauncherConfig
        {
            GameDirectoryLocation = DirectoryLocation.Custom,
            CustomGameDirectory = _gameDir,
            GameDirectoryType = GameDirectoryType.RootFolder,
            SelectedVersion = null
        };
        PluginContext.ConfigProvider = () => config;

        var ctx = new PluginContext(PluginId);

        Assert.Empty(ctx.GetWorldBackups("world1"));
        Assert.Null(await ctx.BackupWorldAsync("world1"));
        Assert.Null(await ctx.RestoreWorldBackupAsync("world1", "x.zip"));
    }
}
