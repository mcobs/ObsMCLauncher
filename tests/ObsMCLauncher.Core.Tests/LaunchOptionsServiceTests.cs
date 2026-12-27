using System;
using System.Collections.Generic;
using System.IO;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Minecraft;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 启动参数可视化测试：参数生成（直连服务器 / 直接进存档 / 窗口 / 附加参数）、
/// 校验与跳过规则、与服务器收藏的优先级、init.json 读写与插件只读查询。全部使用临时目录。
/// </summary>
public class LaunchOptionsServiceTests : IDisposable
{
    private static readonly Func<LauncherConfig> OriginalConfigProvider = PluginContext.ConfigProvider;

    private readonly string _root;
    private readonly string _gameDir;
    private readonly string _versionsDir;

    public LaunchOptionsServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "omcl_launchopts_tests_" + Guid.NewGuid().ToString("N"));
        _gameDir = Path.Combine(_root, "game");
        _versionsDir = Path.Combine(_gameDir, "versions");
        Directory.CreateDirectory(_versionsDir);
    }

    public void Dispose()
    {
        PluginContext.ConfigProvider = OriginalConfigProvider;
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 清理失败不影响测试结果
        }
    }

    private LauncherConfig Config() => new()
    {
        GameDirectoryLocation = DirectoryLocation.Custom,
        CustomGameDirectory = _gameDir,
        GameDirectoryType = GameDirectoryType.RootFolder
    };

    private string CreateVersion(string id, string mcVersion = "1.21.1")
    {
        var dir = Path.Combine(_versionsDir, id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{id}.json"),
            $"{{\"id\":\"{id}\",\"inheritsFrom\":\"{mcVersion}\",\"mainClass\":\"net.minecraft.client.main.Main\",\"type\":\"release\"}}");
        return dir;
    }

    private static VersionInitData Data() => new();

    // ==================== 校验与版本支持 ====================

    [Theory]
    [InlineData("1.21.1", true)]
    [InlineData("1.20", true)]
    [InlineData("1.20.1", true)]
    [InlineData("1.19.4", false)]
    [InlineData("1.12.2", false)]
    [InlineData("2.0", true)]
    [InlineData("", false)]
    [InlineData("snapshot", false)]
    public void SupportsQuickPlay_ChecksMinecraftVersion(string mcVersion, bool expected)
    {
        Assert.Equal(expected, LaunchOptionsService.SupportsQuickPlay(mcVersion));
    }

    [Theory]
    [InlineData("play.example.com", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("mc.example.com:25565", false)] // 冒号允许？服务地址不允许端口写进来更稳妥
    [InlineData("http://play.example.com", false)]
    [InlineData("bad host", false)]
    [InlineData("", false)]
    public void ValidateServerAddress_ChecksFormat(string address, bool expected)
    {
        var error = LaunchOptionsService.ValidateServerAddress(address);
        Assert.Equal(expected, error == null);
    }

    [Theory]
    [InlineData(1280, 720, true)]
    [InlineData(320, 320, true)]
    [InlineData(7680, 7680, true)]
    [InlineData(319, 720, false)]
    [InlineData(1280, 7681, false)]
    [InlineData(0, 0, false)]
    public void ValidateWindowSize_ChecksBounds(int width, int height, bool expected)
    {
        Assert.Equal(expected, LaunchOptionsService.ValidateWindowSize(width, height) == null);
    }

    // ==================== 参数生成 ====================

    [Fact]
    public void BuildArguments_EmptyOptions_ReturnsEmpty()
    {
        var warnings = new List<string>();
        var args = LaunchOptionsService.BuildArguments(Data(), "1.21.1", onWarning: warnings.Add);

        Assert.Equal("", args);
        Assert.Empty(warnings);
    }

    [Fact]
    public void BuildArguments_ServerQuickPlay_AddsServerAndOptionalPort()
    {
        var data = Data();
        data.QuickPlayMode = LaunchOptionsService.QuickPlayServer;
        data.LaunchServerAddress = " play.example.com ";
        data.LaunchServerPort = 25565;

        var args = LaunchOptionsService.BuildArguments(data, "1.21.1");
        Assert.Contains("--server \"play.example.com\"", args);
        Assert.DoesNotContain("--port", args);

        data.LaunchServerPort = 25566;
        var args2 = LaunchOptionsService.BuildArguments(data, "1.21.1");
        Assert.Contains("--server \"play.example.com\"", args2);
        Assert.Contains("--port 25566", args2);
    }

    [Fact]
    public void BuildArguments_InvalidServerOrPort_SkipsWithWarning()
    {
        var data = Data();
        data.QuickPlayMode = LaunchOptionsService.QuickPlayServer;
        data.LaunchServerAddress = "http://bad host";
        data.LaunchServerPort = 25565;
        var warnings = new List<string>();

        var args = LaunchOptionsService.BuildArguments(data, "1.21.1", onWarning: warnings.Add);
        Assert.Equal("", args);
        Assert.Contains(warnings, w => w.Contains("服务器地址"));
        Assert.Contains(warnings, w => w.Contains("已跳过"));

        data.LaunchServerAddress = "127.0.0.1";
        data.LaunchServerPort = 70000; // 无效端口：仍连接，改用默认 25565
        warnings.Clear();
        var args2 = LaunchOptionsService.BuildArguments(data, "1.21.1", onWarning: warnings.Add);
        Assert.Contains("--server \"127.0.0.1\"", args2);
        Assert.DoesNotContain("--port", args2);
        Assert.Contains(warnings, w => w.Contains("端口"));
    }

    [Fact]
    public void BuildArguments_WorldQuickPlay_RequiresVersionAndExistingWorld()
    {
        var savesDir = Path.Combine(_root, "saves");
        Directory.CreateDirectory(Path.Combine(savesDir, "My World"));

        var data = Data();
        data.QuickPlayMode = LaunchOptionsService.QuickPlayWorld;
        data.LaunchWorldName = "My World";

        // 1.21.1 + 存档存在 → 追加参数（带引号）
        var warnings = new List<string>();
        var ok = LaunchOptionsService.BuildArguments(data, "1.21.1", savesDirectory: savesDir, onWarning: warnings.Add);
        Assert.Contains("--quickPlaySingleplayer \"My World\"", ok);
        Assert.Empty(warnings);

        // 1.19.4 → 跳过并提示需要 1.20+
        warnings.Clear();
        var old = LaunchOptionsService.BuildArguments(data, "1.19.4", savesDirectory: savesDir, onWarning: warnings.Add);
        Assert.Equal("", old);
        Assert.Contains(warnings, w => w.Contains("1.20"));

        // 存档不存在 → 跳过并提示找不到存档
        warnings.Clear();
        data.LaunchWorldName = "Missing";
        var missing = LaunchOptionsService.BuildArguments(data, "1.21.1", savesDirectory: savesDir, onWarning: warnings.Add);
        Assert.Equal("", missing);
        Assert.Contains(warnings, w => w.Contains("找不到存档"));

        // 未选存档 → 跳过
        warnings.Clear();
        data.LaunchWorldName = "";
        var none = LaunchOptionsService.BuildArguments(data, "1.21.1", savesDirectory: savesDir, onWarning: warnings.Add);
        Assert.Equal("", none);
        Assert.Contains(warnings, w => w.Contains("未选择存档"));
    }

    [Fact]
    public void BuildArguments_ExplicitServer_OverridesQuickPlayTarget_ButKeepsWindowAndExtra()
    {
        var data = Data();
        data.QuickPlayMode = LaunchOptionsService.QuickPlayServer;
        data.LaunchServerAddress = "instance-server.example.com";
        data.WindowMode = LaunchOptionsService.WindowFullscreen;
        data.ExtraGameArguments = "--demo";

        var args = LaunchOptionsService.BuildArguments(data, "1.21.1", hasExplicitServer: true);

        Assert.DoesNotContain("--server", args);
        Assert.Contains("--fullscreen", args);
        Assert.Contains("--demo", args);

        // 实例设为直接进存档时，外部服务器同样优先生效（不追加 quickPlay）
        data.QuickPlayMode = LaunchOptionsService.QuickPlayWorld;
        data.LaunchWorldName = "My World";
        var args2 = LaunchOptionsService.BuildArguments(data, "1.21.1", hasExplicitServer: true);
        Assert.DoesNotContain("--quickPlaySingleplayer", args2);
        Assert.Contains("--fullscreen", args2);
    }

    [Fact]
    public void BuildArguments_WindowModes_AndExtraOrdering()
    {
        var data = Data();
        data.WindowMode = LaunchOptionsService.WindowFullscreen;
        Assert.Contains("--fullscreen", LaunchOptionsService.BuildArguments(data, "1.21.1"));

        data.WindowMode = LaunchOptionsService.WindowCustom;
        data.WindowWidth = 1600;
        data.WindowHeight = 900;
        var custom = LaunchOptionsService.BuildArguments(data, "1.21.1");
        Assert.Contains("--width 1600", custom);
        Assert.Contains("--height 900", custom);

        var warnings = new List<string>();
        data.WindowWidth = 100;
        data.WindowHeight = 900;
        var invalid = LaunchOptionsService.BuildArguments(data, "1.21.1", onWarning: warnings.Add);
        Assert.DoesNotContain("--width", invalid);
        Assert.Contains(warnings, w => w.Contains("窗口宽度"));

        // 附加参数先于可视化选项
        data.WindowMode = LaunchOptionsService.WindowFullscreen;
        data.ExtraGameArguments = "--demo --foo";
        var ordered = LaunchOptionsService.BuildArguments(data, "1.21.1");
        Assert.Contains("--demo --foo", ordered);
        Assert.True(ordered.IndexOf("--demo", StringComparison.Ordinal) < ordered.IndexOf("--fullscreen", StringComparison.Ordinal));
    }

    // ==================== init.json 读写与启动集成 ====================

    [Fact]
    public void VersionInitData_RoundTripsLaunchOptions()
    {
        var dir = CreateVersion("v");
        var data = VersionInitService.Load(dir);
        // 旧 init.json / 默认值：均为不追加任何参数的状态
        Assert.Equal("none", data.QuickPlayMode);
        Assert.Equal("default", data.WindowMode);
        Assert.Equal(25565, data.LaunchServerPort);

        data.QuickPlayMode = LaunchOptionsService.QuickPlayServer;
        data.LaunchServerAddress = "mc.example.com";
        data.LaunchServerPort = 25570;
        data.LaunchWorldName = "My World";
        data.WindowMode = LaunchOptionsService.WindowCustom;
        data.WindowWidth = 1920;
        data.WindowHeight = 1080;
        data.ExtraGameArguments = "--demo";
        VersionInitService.Save(dir, data);

        var reloaded = VersionInitService.Load(dir);
        Assert.Equal("server", reloaded.QuickPlayMode);
        Assert.Equal("mc.example.com", reloaded.LaunchServerAddress);
        Assert.Equal(25570, reloaded.LaunchServerPort);
        Assert.Equal("My World", reloaded.LaunchWorldName);
        Assert.Equal("custom", reloaded.WindowMode);
        Assert.Equal(1920, reloaded.WindowWidth);
        Assert.Equal(1080, reloaded.WindowHeight);
        Assert.Equal("--demo", reloaded.ExtraGameArguments);
    }

    [Fact]
    public void BuildArgumentsForLaunch_ReadsVersionInit_AndExplicitServerOverrides()
    {
        var dir = CreateVersion("my-instance");
        var data = VersionInitService.Load(dir);
        data.QuickPlayMode = LaunchOptionsService.QuickPlayServer;
        data.LaunchServerAddress = "play.example.com";
        data.LaunchServerPort = 25566;
        data.WindowMode = LaunchOptionsService.WindowFullscreen;
        VersionInitService.Save(dir, data);

        var config = Config();

        var normal = LaunchOptionsService.BuildArgumentsForLaunch("my-instance", config, hasExplicitServer: false);
        Assert.Contains("--server \"play.example.com\"", normal);
        Assert.Contains("--port 25566", normal);
        Assert.Contains("--fullscreen", normal);

        var serverFavorite = LaunchOptionsService.BuildArgumentsForLaunch("my-instance", config, hasExplicitServer: true);
        Assert.DoesNotContain("--server", serverFavorite);
        Assert.Contains("--fullscreen", serverFavorite);

        // 不存在的版本 / 无预设的版本 → 空串
        Assert.Equal("", LaunchOptionsService.BuildArgumentsForLaunch("missing", config, false));
        var plainDir = CreateVersion("plain");
        Assert.Equal("", LaunchOptionsService.BuildArgumentsForLaunch("plain", Config(), false));
    }

    [Fact]
    public void GameLauncher_BuildLaunchScript_IncludesPresetArguments()
    {
        var dir = CreateVersion("preset-ver");
        var data = VersionInitService.Load(dir);
        data.WindowMode = LaunchOptionsService.WindowCustom;
        data.WindowWidth = 1600;
        data.WindowHeight = 900;
        data.ExtraGameArguments = "--demo";
        VersionInitService.Save(dir, data);

        var account = new GameAccount { Type = AccountType.Offline, Username = "Steve", UUID = Guid.NewGuid().ToString() };
        var script = GameLauncher.BuildLaunchScriptContent("preset-ver", Config(), account);

        Assert.Contains("--width 1600", script);
        Assert.Contains("--height 900", script);
        Assert.Contains("--demo", script);
    }

    // ==================== 插件 API ====================

    [Fact]
    public void PluginApi_GetLaunchOptions_ReturnsSnapshot_OrNullWhenMissing()
    {
        var dir = CreateVersion("plugin-version");
        var data = VersionInitService.Load(dir);
        data.QuickPlayMode = LaunchOptionsService.QuickPlayWorld;
        data.LaunchWorldName = "My World";
        data.WindowMode = LaunchOptionsService.WindowCustom;
        data.WindowWidth = 1920;
        data.WindowHeight = 1080;
        data.ExtraGameArguments = "--demo";
        VersionInitService.Save(dir, data);

        PluginContext.ConfigProvider = Config;
        var ctx = new PluginContext("launchopts-test");

        var opts = ctx.GetLaunchOptions("plugin-version");
        Assert.NotNull(opts);
        Assert.Equal("world", opts!.QuickPlayMode);
        Assert.Equal("My World", opts.WorldName);
        Assert.Equal("custom", opts.WindowMode);
        Assert.Equal(1920, opts.Width);
        Assert.Equal(1080, opts.Height);
        Assert.Equal("--demo", opts.ExtraGameArguments);
        Assert.Equal(25565, opts.ServerPort);

        Assert.Null(ctx.GetLaunchOptions("missing"));
        Assert.Null(ctx.GetLaunchOptions(""));
    }
}
