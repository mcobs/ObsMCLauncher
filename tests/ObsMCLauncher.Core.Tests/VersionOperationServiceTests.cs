using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Plugins.Events;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Minecraft;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 实例克隆 / 重命名测试：文件改名与 JSON id 同步、配置映射、运行数据复制规则、
/// 继承关系与运行中保护、失败回滚，以及插件 API 与事件。
/// 全部使用临时目录，不触碰真实配置与磁盘路径。
/// </summary>
public class VersionOperationServiceTests : IDisposable
{
    private const string PluginId = "veropt-test";

    private static readonly Func<string?> OriginalRunningProvider = VersionOperationService.RunningVersionProvider;
    private static readonly Func<VersionOperationService> OriginalPluginFactory = PluginContext.VersionOperationServiceFactory;

    private readonly string _root;
    private readonly string _gameDir;
    private readonly string _versionsDir;

    public VersionOperationServiceTests()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);
        VersionOperationService.RunningVersionProvider = () => null;

        _root = Path.Combine(Path.GetTempPath(), "omcl_veropt_tests_" + Guid.NewGuid().ToString("N"));
        _gameDir = Path.Combine(_root, "game");
        _versionsDir = Path.Combine(_gameDir, "versions");
        Directory.CreateDirectory(_versionsDir);
    }

    public void Dispose()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);
        VersionOperationService.RunningVersionProvider = OriginalRunningProvider;
        PluginContext.VersionOperationServiceFactory = OriginalPluginFactory;

        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 清理失败不影响测试结果
        }
    }

    // ==================== 测试数据构造 ====================

    private LauncherConfig NewConfig(string? selected = null, GameDirectoryType type = GameDirectoryType.RootFolder) => new()
    {
        GameDirectoryLocation = DirectoryLocation.Custom,
        CustomGameDirectory = _gameDir,
        GameDirectoryType = type,
        SelectedVersion = selected
    };

    private (VersionOperationService Service, List<LauncherConfig> Saved) CreateService(LauncherConfig? config = null)
    {
        config ??= NewConfig();
        var saved = new List<LauncherConfig>();
        var service = new VersionOperationService(
            _gameDir,
            loadConfig: () => config,
            saveConfig: c => saved.Add(c));
        return (service, saved);
    }

    private string CreateVersion(
        string id,
        string? inheritsFrom = null,
        bool withJar = true,
        string? group = null,
        string? isolationMode = null,
        string extraFields = "")
    {
        var dir = Path.Combine(_versionsDir, id);
        Directory.CreateDirectory(dir);

        var inherits = inheritsFrom == null ? "" : $",\"inheritsFrom\":\"{inheritsFrom}\"";
        var json = $"{{\"id\":\"{id}\"{inherits}{extraFields},\"type\":\"release\"}}";
        File.WriteAllText(Path.Combine(dir, $"{id}.json"), json);

        if (withJar)
            File.WriteAllBytes(Path.Combine(dir, $"{id}.jar"), new byte[] { 1, 2, 3, 4 });

        if (group != null || isolationMode != null)
        {
            var omcl = Path.Combine(dir, "OMCL");
            Directory.CreateDirectory(omcl);
            var data = new VersionInitData
            {
                Group = group ?? VersionGroup.AutoGroupId,
                IsolationMode = isolationMode ?? "global"
            };
            File.WriteAllText(Path.Combine(omcl, "init.json"), JsonSerializer.Serialize(data));
        }

        return dir;
    }

    private PluginContext SubscribeEvents(List<PluginVersionChangedEventArgs> changes, List<VersionSelectedEventArgs> selected)
    {
        var ctx = new PluginContext(PluginId);
        ctx.SubscribeEvent(IPluginContext.EventNames.VersionCloned,
            data => { if (data is PluginVersionChangedEventArgs e) changes.Add(e); });
        ctx.SubscribeEvent(IPluginContext.EventNames.VersionRenamed,
            data => { if (data is PluginVersionChangedEventArgs e) changes.Add(e); });
        ctx.SubscribeEvent(IPluginContext.EventNames.VersionSelected,
            data => { if (data is VersionSelectedEventArgs e) selected.Add(e); });
        return ctx;
    }

    // ==================== 克隆 ====================

    [Fact]
    public async Task Clone_Default_CopiesVersionBodyOnly_RenamesFilesAndPreservesSettings()
    {
        var sourceDir = CreateVersion("1.21.1-Fabric", inheritsFrom: "1.21.1", group: "custom_abc", isolationMode: "enabled");
        Directory.CreateDirectory(Path.Combine(sourceDir, "mods"));
        File.WriteAllText(Path.Combine(sourceDir, "mods", "sodium.jar"), "mod");
        Directory.CreateDirectory(Path.Combine(sourceDir, "saves", "主生存档"));
        File.WriteAllText(Path.Combine(sourceDir, "saves", "主生存档", "level.dat"), "world");

        var (service, _) = CreateService();
        var changes = new List<PluginVersionChangedEventArgs>();
        var selected = new List<VersionSelectedEventArgs>();
        SubscribeEvents(changes, selected);
        var progressReports = new List<double>();

        var result = await service.CloneAsync(
            "1.21.1-Fabric", "我的整合包", includeRunData: false,
            progress: new Progress<double>(p => progressReports.Add(p)));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("1.21.1-Fabric", result.SourceVersionId);
        Assert.Equal("我的整合包", result.NewVersionId);

        var targetDir = Path.Combine(_versionsDir, "我的整合包");
        Assert.True(Directory.Exists(targetDir));
        Assert.True(Directory.Exists(sourceDir));

        // JSON 改名 + 顶层 id 同步，其它字段保留
        Assert.False(File.Exists(Path.Combine(targetDir, "1.21.1-Fabric.json")));
        var newJsonPath = Path.Combine(targetDir, "我的整合包.json");
        Assert.True(File.Exists(newJsonPath));
        using (var doc = JsonDocument.Parse(File.ReadAllText(newJsonPath)))
        {
            Assert.Equal("我的整合包", doc.RootElement.GetProperty("id").GetString());
            Assert.Equal("1.21.1", doc.RootElement.GetProperty("inheritsFrom").GetString());
            Assert.Equal("release", doc.RootElement.GetProperty("type").GetString());
        }

        // JAR 同步改名
        Assert.False(File.Exists(Path.Combine(targetDir, "1.21.1-Fabric.jar")));
        Assert.True(File.Exists(Path.Combine(targetDir, "我的整合包.jar")));

        // 默认不带运行数据，但版本设置（分组 / 隔离）随文件夹保留
        Assert.False(Directory.Exists(Path.Combine(targetDir, "mods")));
        Assert.False(Directory.Exists(Path.Combine(targetDir, "saves")));
        Assert.True(File.Exists(Path.Combine(targetDir, "OMCL", "init.json")));
        var copiedInit = VersionInitService.Load(targetDir);
        Assert.Equal("custom_abc", copiedInit.Group);
        Assert.Equal("enabled", copiedInit.IsolationMode);

        // 事件：VersionCloned 成功；选中版本不变所以不广播 VersionSelected
        var evt = Assert.Single(changes);
        Assert.Equal("Clone", evt.Operation);
        Assert.True(evt.Success);
        Assert.Equal("1.21.1-Fabric", evt.SourceVersionId);
        Assert.Equal("我的整合包", evt.NewVersionId);
        Assert.Empty(selected);
    }

    [Fact]
    public async Task Clone_IsolatedWithRunData_CopiesRunData_ButSkipsSessionLock()
    {
        var sourceDir = CreateVersion("src", isolationMode: "enabled");
        Directory.CreateDirectory(Path.Combine(sourceDir, "mods"));
        File.WriteAllText(Path.Combine(sourceDir, "mods", "a.jar"), "mod");
        Directory.CreateDirectory(Path.Combine(sourceDir, "saves", "w1"));
        File.WriteAllText(Path.Combine(sourceDir, "saves", "w1", "level.dat"), "level");
        File.WriteAllText(Path.Combine(sourceDir, "saves", "w1", "session.lock"), "lock");
        Directory.CreateDirectory(Path.Combine(sourceDir, "config"));
        File.WriteAllText(Path.Combine(sourceDir, "config", "a.toml"), "x");
        File.WriteAllText(Path.Combine(sourceDir, "options.txt"), "lang:zh_cn");

        var (service, _) = CreateService();
        var result = await service.CloneAsync("src", "copy-with-data", includeRunData: true);

        Assert.True(result.Success, result.ErrorMessage);
        var target = Path.Combine(_versionsDir, "copy-with-data");
        Assert.Equal("mod", File.ReadAllText(Path.Combine(target, "mods", "a.jar")));
        Assert.Equal("level", File.ReadAllText(Path.Combine(target, "saves", "w1", "level.dat")));
        Assert.False(File.Exists(Path.Combine(target, "saves", "w1", "session.lock")));
        Assert.Equal("x", File.ReadAllText(Path.Combine(target, "config", "a.toml")));
        Assert.Equal("lang:zh_cn", File.ReadAllText(Path.Combine(target, "options.txt")));
    }

    [Fact]
    public async Task Clone_NonIsolated_WithIncludeRunData_StillCopiesVersionBodyOnly()
    {
        var sourceDir = CreateVersion("plain");
        Directory.CreateDirectory(Path.Combine(sourceDir, "mods"));
        File.WriteAllText(Path.Combine(sourceDir, "mods", "x.jar"), "mod");

        var (service, _) = CreateService(NewConfig(type: GameDirectoryType.RootFolder));
        var result = await service.CloneAsync("plain", "plain-copy", includeRunData: true);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(_versionsDir, "plain-copy", "mods")));
    }

    [Fact]
    public async Task Clone_InvalidInputs_FailWithClearMessages()
    {
        CreateVersion("src");
        CreateVersion("existing");
        var (service, _) = CreateService();
        var changes = new List<PluginVersionChangedEventArgs>();
        var selected = new List<VersionSelectedEventArgs>();
        SubscribeEvents(changes, selected);

        var missing = await service.CloneAsync("not-there", "new-one");
        Assert.False(missing.Success);
        Assert.Contains("找不到版本", missing.ErrorMessage);

        var same = await service.CloneAsync("src", "src");
        Assert.False(same.Success);
        Assert.Contains("不能与原名称相同", same.ErrorMessage);

        var exists = await service.CloneAsync("src", "existing");
        Assert.False(exists.Success);
        Assert.Contains("已存在", exists.ErrorMessage);

        foreach (var bad in new[] { "", "   ", "a/b", "a\\b", "CON", ".", "..", new string('x', 81) })
        {
            var r = await service.CloneAsync("src", bad);
            Assert.False(r.Success, $"名称「{bad}」应被拒绝");
        }

        // 运行中的版本禁止克隆
        VersionOperationService.RunningVersionProvider = () => "src";
        var running = await service.CloneAsync("src", "src-copy");
        VersionOperationService.RunningVersionProvider = () => null;
        Assert.False(running.Success);
        Assert.Contains("正在运行", running.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(_versionsDir, "src-copy")));

        Assert.False(Directory.Exists(Path.Combine(_versionsDir, "new-one")));
        // 每次调用都广播失败事件
        Assert.All(changes, e => Assert.False(e.Success));
        Assert.Contains(changes, e => e.Operation == "Clone" && e.NewVersionId == "existing");
        Assert.Empty(selected);
    }

    [Fact]
    public async Task Clone_Cancelled_LeavesNoPartialDirectory()
    {
        var sourceDir = CreateVersion("src");
        Directory.CreateDirectory(Path.Combine(sourceDir, "libs"));
        for (var i = 0; i < 20; i++)
            File.WriteAllBytes(Path.Combine(sourceDir, "libs", $"f{i}.bin"), new byte[4096]);

        var cts = new CancellationTokenSource();
        cts.Cancel();
        var (service, _) = CreateService();
        var result = await service.CloneAsync("src", "src-cancelled", cancellationToken: cts.Token);

        Assert.False(result.Success);
        Assert.Contains("取消", result.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(_versionsDir, "src-cancelled")));
    }

    // ==================== 重命名 ====================

    [Fact]
    public async Task Rename_UpdatesFilesJsonAndConfig_AndBroadcastsEvents()
    {
        var sourceDir = CreateVersion("旧版本", inheritsFrom: "1.21.1", group: "custom_g", extraFields: ",\"customField\":\"keep-me\"", isolationMode: "enabled");
        var config = NewConfig(selected: "旧版本");
        config.VersionGroupMappings["旧版本"] = "custom_g";
        config.VersionIsolationSettings.Add(new VersionIsolationSetting { VersionId = "旧版本", IsolationMode = "enabled" });

        var (service, saved) = CreateService(config);
        var changes = new List<PluginVersionChangedEventArgs>();
        var selected = new List<VersionSelectedEventArgs>();
        SubscribeEvents(changes, selected);

        var result = await service.RenameAsync("旧版本", "新版本");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.SelectedVersionChanged);
        Assert.Equal("旧版本", result.SourceVersionId);
        Assert.Equal("新版本", result.NewVersionId);

        var targetDir = Path.Combine(_versionsDir, "新版本");
        Assert.False(Directory.Exists(sourceDir));
        Assert.True(Directory.Exists(targetDir));
        Assert.False(File.Exists(Path.Combine(targetDir, "旧版本.json")));
        Assert.False(File.Exists(Path.Combine(targetDir, "旧版本.jar")));

        var newJsonPath = Path.Combine(targetDir, "新版本.json");
        Assert.True(File.Exists(newJsonPath));
        using (var doc = JsonDocument.Parse(File.ReadAllText(newJsonPath)))
        {
            Assert.Equal("新版本", doc.RootElement.GetProperty("id").GetString());
            Assert.Equal("1.21.1", doc.RootElement.GetProperty("inheritsFrom").GetString());
            Assert.Equal("keep-me", doc.RootElement.GetProperty("customField").GetString());
        }
        Assert.True(File.Exists(Path.Combine(targetDir, "新版本.jar")));
        Assert.Equal("custom_g", VersionInitService.Load(targetDir).Group);

        // 配置同步并保存
        Assert.Single(saved);
        Assert.Equal("新版本", config.SelectedVersion);
        Assert.False(config.VersionGroupMappings.ContainsKey("旧版本"));
        Assert.Equal("custom_g", config.VersionGroupMappings["新版本"]);
        Assert.Equal("新版本", Assert.Single(config.VersionIsolationSettings).VersionId);

        // VersionRenamed 触发一次；选中版本变了还会广播 VersionSelected
        var renameEvent = Assert.Single(changes);
        Assert.Equal("Rename", renameEvent.Operation);
        Assert.True(renameEvent.Success);

        var sel = Assert.Single(selected);
        Assert.Equal("新版本", sel.VersionId);
        Assert.Equal("旧版本", sel.PreviousVersionId);
    }

    [Fact]
    public async Task Rename_NonSelected_DoesNotTouchSelectedOrBroadcastVersionSelected()
    {
        CreateVersion("other");
        CreateVersion("selected-ver");
        var config = NewConfig(selected: "selected-ver");
        var (service, saved) = CreateService(config);
        var changes = new List<PluginVersionChangedEventArgs>();
        var selected = new List<VersionSelectedEventArgs>();
        SubscribeEvents(changes, selected);

        var result = await service.RenameAsync("other", "other-renamed");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.SelectedVersionChanged);
        Assert.Equal("selected-ver", config.SelectedVersion);
        Assert.Empty(selected);
        var evt = Assert.Single(changes);
        Assert.Equal("Rename", evt.Operation);
        Assert.True(evt.Success);
    }

    [Fact]
    public async Task Rename_Validation_BlocksDependentsRunningAndBadNames()
    {
        CreateVersion("1.21.1");
        CreateVersion("fabric-1.21.1", inheritsFrom: "1.21.1");
        CreateVersion("existing");

        var (service, _) = CreateService();

        // 被其他版本 inheritsFrom 时禁止重命名
        var blocked = await service.RenameAsync("1.21.1", "1.21.1-new");
        Assert.False(blocked.Success);
        Assert.Contains("继承", blocked.ErrorMessage);
        Assert.True(Directory.Exists(Path.Combine(_versionsDir, "1.21.1")));

        // 没有被依赖的加载器版本可以重命名
        var allowed = await service.RenameAsync("fabric-1.21.1", "fabric-new");
        Assert.True(allowed.Success, allowed.ErrorMessage);
        Assert.True(Directory.Exists(Path.Combine(_versionsDir, "fabric-new")));

        // 原有依赖方改名后，父版本仍被 fabric-new 继承 → 依旧保护
        var stillBlocked = await service.RenameAsync("1.21.1", "1.21.1-renamed");
        Assert.False(stillBlocked.Success);
        Assert.Contains("继承", stillBlocked.ErrorMessage);

        var existing = await service.RenameAsync("1.21.1", "existing");
        Assert.False(existing.Success);
        Assert.Contains("已存在", existing.ErrorMessage);

        var same = await service.RenameAsync("1.21.1", "1.21.1");
        Assert.False(same.Success);
        Assert.Contains("相同", same.ErrorMessage);

        var bad = await service.RenameAsync("1.21.1", "bad/name");
        Assert.False(bad.Success);

        var missing = await service.RenameAsync("nope", "x");
        Assert.False(missing.Success);
        Assert.Contains("找不到版本", missing.ErrorMessage);

        VersionOperationService.RunningVersionProvider = () => "fabric-new";
        var running = await service.RenameAsync("fabric-new", "fabric-running");
        VersionOperationService.RunningVersionProvider = () => null;
        Assert.False(running.Success);
        Assert.Contains("正在运行", running.ErrorMessage);
    }

    [Fact]
    public async Task Rename_WhenSavingConfigFails_RollsBackFiles()
    {
        var sourceDir = CreateVersion("orig", inheritsFrom: "1.21.1", extraFields: ",\"customField\":\"abc\"");
        var config = NewConfig(selected: "orig");

        var service = new VersionOperationService(
            _gameDir,
            loadConfig: () => config,
            saveConfig: _ => throw new IOException("disk full"));

        var result = await service.RenameAsync("orig", "renamed");

        Assert.False(result.Success);
        Assert.Contains("重命名失败", result.ErrorMessage);

        // 回滚：原目录 / 原 JSON 与 JAR / 原内容都在，新目录不存在
        Assert.True(Directory.Exists(sourceDir));
        Assert.False(Directory.Exists(Path.Combine(_versionsDir, "renamed")));
        var jsonPath = Path.Combine(sourceDir, "orig.json");
        Assert.True(File.Exists(jsonPath));
        Assert.False(File.Exists(Path.Combine(sourceDir, "renamed.json")));
        Assert.True(File.Exists(Path.Combine(sourceDir, "orig.jar")));
        Assert.False(File.Exists(Path.Combine(sourceDir, "renamed.jar")));
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal("orig", doc.RootElement.GetProperty("id").GetString());
        Assert.Equal("abc", doc.RootElement.GetProperty("customField").GetString());
    }

    // ==================== 插件 API ====================

    [Fact]
    public async Task PluginApi_CloneAndRename_WorkAndBroadcastEvents()
    {
        CreateVersion("base", isolationMode: "enabled");

        var config = NewConfig(selected: "base");
        PluginContext.VersionOperationServiceFactory = () =>
            new VersionOperationService(_gameDir, loadConfig: () => config, saveConfig: _ => { });

        var events = new List<PluginVersionChangedEventArgs>();
        var selected = new List<VersionSelectedEventArgs>();
        var ctx = SubscribeEvents(events, selected);

        var cloned = await ctx.CloneVersionAsync("base", "base-clone");
        Assert.True(cloned.Success, cloned.ErrorMessage);
        Assert.True(Directory.Exists(Path.Combine(_versionsDir, "base-clone")));

        var renamed = await ctx.RenameVersionAsync("base", "base-renamed");
        Assert.True(renamed.Success, renamed.ErrorMessage);
        Assert.True(renamed.SelectedVersionChanged);
        Assert.Equal("base-renamed", config.SelectedVersion);
        Assert.True(Directory.Exists(Path.Combine(_versionsDir, "base-renamed")));

        var invalid = await ctx.RenameVersionAsync("base-renamed", "base-clone");
        Assert.False(invalid.Success);
        Assert.Contains("已存在", invalid.ErrorMessage);

        Assert.Contains(events, e => e.Operation == "Clone" && e.Success && e.NewVersionId == "base-clone");
        Assert.Contains(events, e => e.Operation == "Rename" && e.Success && e.SourceVersionId == "base" && e.NewVersionId == "base-renamed");
        Assert.Contains(events, e => e.Operation == "Rename" && !e.Success && e.NewVersionId == "base-clone");
        Assert.Single(selected);
    }
}
