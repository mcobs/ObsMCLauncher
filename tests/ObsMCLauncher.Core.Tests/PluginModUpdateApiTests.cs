using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services.Modpack;
using ObsMCLauncher.Core.Services.ModUpdate;
using ObsMCLauncher.Core.Services.Modrinth;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 插件 API 的 Mod 更新能力测试：CheckModUpdatesAsync / UpdateModAsync / ModUpdatesChecked / ModUpdated。
/// 用临时目录 + 假查询替身，不联网。
/// </summary>
public class PluginModUpdateApiTests : IDisposable
{
    private const string PluginId = "modupdate-api-test";

    private static readonly Func<LauncherConfig> OriginalConfigProvider;
    private static readonly Func<ModUpdateService> OriginalModUpdateFactory;

    static PluginModUpdateApiTests()
    {
        OriginalConfigProvider = PluginContext.ConfigProvider;
        OriginalModUpdateFactory = PluginContext.ModUpdateServiceFactory;
    }

    private readonly string _root;
    private readonly string _gameDir;
    private readonly string _modsDir;
    private readonly string _backupRoot;

    public PluginModUpdateApiTests()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);

        _root = Path.Combine(Path.GetTempPath(), "omcl_plugin_modupdate_" + Guid.NewGuid().ToString("N"));
        _gameDir = Path.Combine(_root, "game");
        _modsDir = Path.Combine(_gameDir, "mods");
        _backupRoot = Path.Combine(_root, "backup");
        Directory.CreateDirectory(_modsDir);
        Directory.CreateDirectory(_backupRoot);
    }

    public void Dispose()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);
        PluginContext.ConfigProvider = OriginalConfigProvider;
        PluginContext.ModUpdateServiceFactory = OriginalModUpdateFactory;

        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果
        }
    }

    private void SetupSelectedVersion(string versionId, string mcVersion)
    {
        var versionDir = Path.Combine(_gameDir, "versions", versionId);
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(
            Path.Combine(versionDir, versionId + ".json"),
            "{\"id\":\"" + mcVersion + "\",\"mainClass\":\"net.minecraft.client.main.Main\",\"type\":\"release\"}");

        var config = new LauncherConfig
        {
            GameDirectoryLocation = DirectoryLocation.Custom,
            CustomGameDirectory = _gameDir,
            GameDirectoryType = GameDirectoryType.RootFolder,
            SelectedVersion = versionId
        };
        PluginContext.ConfigProvider = () => config;
    }

    private string CreateFabricJar(string fileName, string modId, string version, string name = "")
    {
        var json = $$"""
{
  "schemaVersion": 1,
  "id": "{{modId}}",
  "version": "{{version}}",
  "name": "{{(string.IsNullOrEmpty(name) ? modId : name)}}"
}
""";
        var path = Path.Combine(_modsDir, fileName);
        using var fs = File.Create(path);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("fabric.mod.json");
        using var writer = new StreamWriter(entry.Open());
        writer.Write(json);
        return path;
    }

    private (string JarPath, byte[] NewBytes) SetupFakeUpdateService()
    {
        var jarPath = CreateFabricJar("x-1.0.0.jar", "xmod", "1.0.0", "X Mod");
        var sha1 = ModpackFileHasher.ComputeForLookup(jarPath).Sha1;
        var newBytes = Encoding.UTF8.GetBytes("NEW-XMOD-JAR");
        var newSha1 = Convert.ToHexString(SHA1.HashData(newBytes)).ToLowerInvariant();

        var queries = new ModUpdateRemoteQueries
        {
            LookupModrinthBySha1 = (hashes, _) =>
            {
                var dict = new Dictionary<string, ModrinthVersion>(StringComparer.OrdinalIgnoreCase);
                if (hashes.Contains(sha1, StringComparer.OrdinalIgnoreCase))
                {
                    dict[sha1] = new ModrinthVersion
                    {
                        Id = "ver-1",
                        ProjectId = "proj-xmod",
                        VersionNumber = "1.0.0",
                        VersionType = "release",
                        DatePublished = new DateTime(2026, 1, 1),
                        GameVersions = new List<string> { "1.21.1" },
                        Loaders = new List<string> { "fabric" }
                    };
                }
                return Task.FromResult<Dictionary<string, ModrinthVersion>?>(dict);
            },
            LookupCurseForgeByFingerprint = _ => Task.FromResult<Dictionary<uint, CurseForgeFingerprintMatch>?>(
                new Dictionary<uint, CurseForgeFingerprintMatch>()),
            GetModrinthVersions = (projectId, gameVersion, loader, _) =>
                Task.FromResult<List<ModrinthVersion>?>(new List<ModrinthVersion>
                {
                    new()
                    {
                        Id = "ver-1", ProjectId = projectId, VersionNumber = "1.0.0", VersionType = "release",
                        DatePublished = new DateTime(2026, 1, 1),
                        GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" }
                    },
                    new()
                    {
                        Id = "ver-2", ProjectId = projectId, VersionNumber = "1.1.0", VersionType = "release",
                        DatePublished = new DateTime(2026, 6, 1), Changelog = "- Fixed stuff",
                        GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" },
                        Files = new List<ModrinthVersionFile>
                        {
                            new()
                            {
                                Url = "https://cdn.modrinth.com/data/proj-xmod/versions/ver-2/x-1.1.0.jar",
                                Filename = "x-1.1.0.jar",
                                Size = newBytes.Length,
                                Primary = true,
                                Hashes = new Dictionary<string, string> { ["sha1"] = newSha1 }
                            }
                        }
                    }
                }),
            GetCurseForgeFiles = (_, _, _) => Task.FromResult<List<CurseForgeFile>?>(new List<CurseForgeFile>()),
            GetCurseForgeFileInfo = (_, _) => Task.FromResult<CurseForgeFile?>(null),
            GetCurseForgeProjects = _ => Task.FromResult<Dictionary<int, CurseForgeMod>?>(null),
            DownloadToFileAsync = (url, savePath, taskId, ct) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
                File.WriteAllBytes(savePath, newBytes);
                return Task.CompletedTask;
            }
        };

        PluginContext.ModUpdateServiceFactory = () => new ModUpdateService(_backupRoot, queries);
        return (jarPath, newBytes);
    }

    [Fact]
    public async Task CheckModUpdatesAsync_ReturnsUpdates_AndBroadcastsEvent()
    {
        SetupSelectedVersion("test-1.21.1", "1.21.1");
        SetupFakeUpdateService();

        var ctx = new PluginContext(PluginId);
        var checkedEvents = new List<PluginModUpdatesCheckedEventArgs>();
        ctx.SubscribeEvent(IPluginContext.EventNames.ModUpdatesChecked,
            data => { if (data is PluginModUpdatesCheckedEventArgs e) checkedEvents.Add(e); });

        var updates = await ctx.CheckModUpdatesAsync();

        var update = Assert.Single(updates);
        Assert.Equal("x-1.0.0.jar", update.FileName);
        Assert.Equal("X Mod", update.Name);
        Assert.Equal("1.0.0", update.CurrentVersion);
        Assert.Equal("1.1.0", update.LatestVersion);
        Assert.Equal("Modrinth", update.Source);
        Assert.Equal("https://modrinth.com/mod/proj-xmod", update.PageUrl);
        Assert.True(update.IsEnabled);
        Assert.Contains("Fixed stuff", update.Changelog);

        var evt = Assert.Single(checkedEvents);
        Assert.Equal("test-1.21.1", evt.VersionId);
        Assert.Equal(1, evt.TotalMods);
        Assert.Equal(1, evt.UpdateCount);
        Assert.Equal(0, evt.FailedCount);
        Assert.False(evt.IncludePrerelease);
        Assert.Single(evt.Updates);
    }

    [Fact]
    public async Task UpdateModAsync_ReplacesFile_AndBroadcastsModUpdated()
    {
        SetupSelectedVersion("test-1.21.1", "1.21.1");
        var (oldPath, newBytes) = SetupFakeUpdateService();

        var ctx = new PluginContext(PluginId);
        var updatedEvents = new List<PluginModUpdatedEventArgs>();
        ctx.SubscribeEvent(IPluginContext.EventNames.ModUpdated,
            data => { if (data is PluginModUpdatedEventArgs e) updatedEvents.Add(e); });

        var result = await ctx.UpdateModAsync("x-1.0.0.jar");

        Assert.NotNull(result);
        Assert.True(result!.Success, result.ErrorMessage);
        Assert.Equal("x-1.0.0.jar", result.FileName);
        Assert.Equal("x-1.1.0.jar", result.NewFileName);
        Assert.Equal("1.0.0", result.OldVersion);
        Assert.Equal("1.1.0", result.NewVersion);
        Assert.Equal("Modrinth", result.Source);

        Assert.False(File.Exists(oldPath));
        var newPath = Path.Combine(_modsDir, "x-1.1.0.jar");
        Assert.True(File.Exists(newPath));
        Assert.Equal(newBytes, File.ReadAllBytes(newPath));

        Assert.True(Directory.Exists(Path.Combine(_backupRoot, "test-1.21.1")));

        var evt = Assert.Single(updatedEvents);
        Assert.True(evt.Success);
        Assert.Equal("test-1.21.1", evt.VersionId);
        Assert.Equal("x-1.0.0.jar", evt.FileName);
        Assert.Equal("xmod", evt.ModId);
        Assert.Equal("X Mod", evt.ModName);
        Assert.Equal("1.0.0", evt.OldVersion);
        Assert.Equal("1.1.0", evt.NewVersion);
        Assert.Equal("Modrinth", evt.Source);
        Assert.Null(evt.ErrorMessage);
    }

    [Fact]
    public async Task UpdateModAsync_UnknownFile_ReturnsNullWithoutUpdateEvent()
    {
        SetupSelectedVersion("test-1.21.1", "1.21.1");
        SetupFakeUpdateService();

        var ctx = new PluginContext(PluginId);
        var updatedEvents = new List<PluginModUpdatedEventArgs>();
        ctx.SubscribeEvent(IPluginContext.EventNames.ModUpdated,
            data => { if (data is PluginModUpdatedEventArgs e) updatedEvents.Add(e); });

        var result = await ctx.UpdateModAsync("not-installed.jar");

        Assert.Null(result);
        Assert.Empty(updatedEvents);
    }

    [Fact]
    public async Task CheckModUpdatesAsync_WithoutSelectedVersion_ReturnsEmptyAndNoEvent()
    {
        var config = new LauncherConfig
        {
            GameDirectoryLocation = DirectoryLocation.Custom,
            CustomGameDirectory = _gameDir,
            GameDirectoryType = GameDirectoryType.RootFolder,
            SelectedVersion = null
        };
        PluginContext.ConfigProvider = () => config;
        SetupFakeUpdateService();

        var ctx = new PluginContext(PluginId);
        var fired = false;
        ctx.SubscribeEvent(IPluginContext.EventNames.ModUpdatesChecked, _ => fired = true);

        var updates = await ctx.CheckModUpdatesAsync();

        Assert.Empty(updates);
        Assert.False(fired);
    }
}
