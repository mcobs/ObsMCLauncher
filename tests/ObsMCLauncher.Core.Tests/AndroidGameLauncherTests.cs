using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Launch;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 阶段 2.3 启动器接入相关测试：版本 JSON javaVersion 解析、Android 启动状态轮询/
/// 退出判定、spec/log/status 文件路径与 Android 启动计划的 MobileGlues 注入。
/// </summary>
public class AndroidGameLauncherTests
{
    // ===== javaVersion 解析（GameLauncher.VersionInfo 新增字段）=====

    [Fact]
    public void VersionInfo_JavaVersion_DeserializesAndResolves()
    {
        const string json = """
            {
              "mainClass": "net.minecraft.client.main.Main",
              "javaVersion": { "component": "java-runtime-gamma", "majorVersion": 17 }
            }
            """;
        var versionInfo = JsonSerializer.Deserialize<GameLauncher.VersionInfo>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(versionInfo);
        Assert.NotNull(versionInfo!.JavaVersion);
        Assert.Equal("java-runtime-gamma", versionInfo.JavaVersion!.Component);
        Assert.Equal(17, versionInfo.JavaVersion.MajorVersion);

        // Android 运行库选择走 ResolveRequiredJavaMajor
        Assert.Equal(17, AndroidJavaRuntimeService.ResolveRequiredJavaMajor(
            versionInfo.JavaVersion.Component, versionInfo.JavaVersion.MajorVersion));
    }

    [Fact]
    public void VersionInfo_WithoutJavaVersion_DefaultsToJava21()
    {
        const string json = """{ "mainClass": "net.minecraft.client.main.Main" }""";
        var versionInfo = JsonSerializer.Deserialize<GameLauncher.VersionInfo>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(versionInfo);
        Assert.Null(versionInfo!.JavaVersion);
        // 缺字段时按 21 兜底（与 Amethyst 的现代版本策略一致）
        Assert.Equal(21, AndroidJavaRuntimeService.ResolveRequiredJavaMajor(null, null));
    }

    // ===== 状态文件轮询与退出判定 =====

    private static string WriteStatusFile(string dir, string state, int exitCode, string? error = null, bool writePid = true)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "test.status.json");
        var errorPart = error == null ? "" : $", \"error\": \"{error}\"";
        File.WriteAllText(path, $"{{ \"state\": \"{state}\", \"exitCode\": {exitCode}, \"updatedAt\": 0{errorPart} }}");
        var pidPath = path + ".pid";
        if (writePid)
        {
            File.WriteAllText(pidPath, "4242");
        }
        else if (File.Exists(pidPath))
        {
            File.Delete(pidPath);
        }
        return path;
    }

    [Fact]
    public void Status_TryRead_ParsesStateExitCodeAndPid()
    {
        var path = WriteStatusFile(Path.Combine(Path.GetTempPath(), "omcl-tests-status-1"), "exited", 7, "boom");

        // Windows 测试机没有 /proc，替换存活探测
        AndroidGameStatus.ProcessAliveProbe = _ => true;
        try
        {
            var status = AndroidGameStatus.TryRead(path);

            Assert.Equal(AndroidGameState.Exited, status.State);
            Assert.Equal(7, status.ExitCode);
            Assert.Equal("boom", status.Error);
            Assert.Equal(4242, status.Pid);
            Assert.True(status.PidAlive);
        }
        finally
        {
            AndroidGameStatus.ProcessAliveProbe = AndroidGameStatus.DefaultProcessAliveProbe;
        }
    }

    [Fact]
    public void Status_TryRead_DeadProcess_PidAliveFalse()
    {
        var path = WriteStatusFile(Path.Combine(Path.GetTempPath(), "omcl-tests-status-dead"), "running", -1, writePid: true);

        // 模拟 System.exit 杀进程后：pid 文件还在，但 /proc/<pid> 已消失
        AndroidGameStatus.ProcessAliveProbe = _ => false;
        try
        {
            var status = AndroidGameStatus.TryRead(path);
            Assert.Equal(AndroidGameState.Running, status.State);
            Assert.Equal(4242, status.Pid);
            Assert.False(status.PidAlive);
            // running + 进程已死 → 异常退出（码未知）
            Assert.Equal(-1, AndroidGameLauncher.EvaluateExit(status));
        }
        finally
        {
            AndroidGameStatus.ProcessAliveProbe = AndroidGameStatus.DefaultProcessAliveProbe;
        }
    }

    [Fact]
    public void Status_TryRead_MissingFile_ReturnsUnknown()
    {
        var status = AndroidGameStatus.TryRead(Path.Combine(Path.GetTempPath(), "omcl-tests-status-missing", "nope.json"));
        Assert.Equal(AndroidGameState.Unknown, status.State);
        Assert.False(status.PidAlive);
    }

    [Fact]
    public void EvaluateExit_Exited_ReturnsExitCode()
    {
        var code = AndroidGameLauncher.EvaluateExit(new AndroidGameStatus { State = AndroidGameState.Exited, ExitCode = 0 });
        Assert.Equal(0, code);
    }

    [Fact]
    public void EvaluateExit_Failed_ReturnsFailureCode()
    {
        var code = AndroidGameLauncher.EvaluateExit(new AndroidGameStatus { State = AndroidGameState.Failed, ExitCode = -1 });
        Assert.Equal(-1, code);
    }

    [Theory]
    [InlineData(AndroidGameState.Cancelled)]
    [InlineData(AndroidGameState.Destroyed)]
    public void EvaluateExit_CancelledOrDestroyed_ReturnsExitCode(AndroidGameState state)
    {
        var code = AndroidGameLauncher.EvaluateExit(new AndroidGameStatus { State = state, ExitCode = -1 });
        Assert.Equal(-1, code);
    }

    [Fact]
    public void EvaluateExit_RunningWithPid_StillRunning()
    {
        var code = AndroidGameLauncher.EvaluateExit(new AndroidGameStatus { State = AndroidGameState.Running, PidAlive = true });
        Assert.Null(code);
    }

    [Fact]
    public void EvaluateExit_RunningWithoutPid_SystemExitKilledProcess()
    {
        // System.exit 直接杀死 :game 进程：状态停在 running、pid 文件消失 → 异常退出（码未知）
        var code = AndroidGameLauncher.EvaluateExit(new AndroidGameStatus { State = AndroidGameState.Running, PidAlive = false });
        Assert.Equal(-1, code);
    }

    [Fact]
    public async Task WaitForGameStartAsync_ReturnsRunningOnceStatusWritten()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omcl-tests-start-" + Guid.NewGuid().ToString("N"));
        var path = WriteStatusFile(dir, "running", -1);

        var status = await AndroidGameLauncher.WaitForGameStartAsync(path, TimeSpan.FromSeconds(5), CancellationToken.None, TimeSpan.FromMilliseconds(10));
        Assert.Equal(AndroidGameState.Running, status.State);
    }

    [Fact]
    public async Task WaitForGameStartAsync_ReturnsFailedImmediately()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omcl-tests-start-" + Guid.NewGuid().ToString("N"));
        var path = WriteStatusFile(dir, "failed", -1, "invalid spec");

        var status = await AndroidGameLauncher.WaitForGameStartAsync(path, TimeSpan.FromSeconds(5), CancellationToken.None, TimeSpan.FromMilliseconds(10));
        Assert.Equal(AndroidGameState.Failed, status.State);
        Assert.Equal("invalid spec", status.Error);
    }


    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(-1, 1, true)]   // EPERM：进程存在但无权限发信号，仍算存活
    [InlineData(-1, 3, false)]  // ESRCH：进程不存在
    [InlineData(-1, 13, true)]  // EACCES 等异常保守按存活处理
    public void PosixProbeResult_InterpretsReturnAndErrno(int killReturn, int errno, bool expected)
    {
        Assert.Equal(expected, AndroidGameStatus.EvaluatePosixProbeResult(killReturn, errno));
    }

    [Fact]
    public async Task ConfirmGameRunning_RecoversFromTransientDeadProbe()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omcl-tests-confirm-" + Guid.NewGuid().ToString("N"));
        var path = WriteStatusFile(dir, "running", -1, writePid: true);

        var calls = 0;
        AndroidGameStatus.ProcessAliveProbe = _ =>
        {
            calls++;
            // 第 2 次模拟瞬态误报（如 pid 文件间隙/调度延迟），随后恢复存活
            return calls != 2;
        };
        try
        {
            var status = await AndroidGameLauncher.ConfirmGameRunningAsync(
                path, TimeSpan.FromSeconds(5), CancellationToken.None, TimeSpan.FromMilliseconds(5));
            Assert.Equal(AndroidGameState.Running, status.State);
            Assert.True(status.PidAlive);
            Assert.True(calls >= 4, $"expected at least 4 polls to absorb transient false negative, got {calls}");
        }
        finally
        {
            AndroidGameStatus.ProcessAliveProbe = AndroidGameStatus.DefaultProcessAliveProbe;
        }
    }

    [Fact]
    public async Task ConfirmGameRunning_ReturnsDeadStatusAfterTimeoutWhenProcessGone()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omcl-tests-confirm-dead-" + Guid.NewGuid().ToString("N"));
        var path = WriteStatusFile(dir, "running", -1, writePid: true);

        AndroidGameStatus.ProcessAliveProbe = _ => false;
        try
        {
            var status = await AndroidGameLauncher.ConfirmGameRunningAsync(
                path, TimeSpan.FromMilliseconds(80), CancellationToken.None, TimeSpan.FromMilliseconds(10));
            Assert.False(status.PidAlive);
            Assert.Equal(-1, AndroidGameLauncher.EvaluateExit(status));
        }
        finally
        {
            AndroidGameStatus.ProcessAliveProbe = AndroidGameStatus.DefaultProcessAliveProbe;
        }
    }

    // ===== 文件路径与状态描述 =====

    [Fact]
    public void MakeSafeFileName_ReplacesInvalidCharacters()
    {
        Assert.Equal("1.20.4", AndroidGameLauncher.MakeSafeFileName("1.20.4"));
        Assert.Equal("1.20.1-fabric_0.15", AndroidGameLauncher.MakeSafeFileName("1.20.1-fabric|0.15"));
        Assert.Equal("version", AndroidGameLauncher.MakeSafeFileName(""));
        // '/' 属于非法文件名字符，会被替换成下划线
        Assert.Equal("___", AndroidGameLauncher.MakeSafeFileName("///"));
    }

    // ===== Android 启动计划：MobileGlues 注入 =====

    [Fact]
    public void AndroidPlan_RoutesOpenGlToMobileGlues()
    {
        // 模拟桌面 BuildLaunchArguments 的关键片段：桌面 natives/LWJGL 参数 + -cp + 主类 + 游戏参数
        var cp = string.Join(Path.PathSeparator, new[]
        {
            "/game/libraries/org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3.jar",
            "/game/libraries/net/minecraft/client/1.20.4/client-1.20.4.jar"
        });
        var line = "-Xms512M -Xmx1024M -Djava.library.path=\"/game/versions/1.20.4/natives\" " +
                   $"-cp \"{cp}\" net.minecraft.client.main.Main --username Dev --version 1.20.4";

        var plan = GameLaunchPlan.ParseCommandLine(line, "/run", "/game");
        plan = AndroidLaunchTransform.Transform(plan, new AndroidLaunchTransformOptions
        {
            NativesDirectory = "/data/app/native",
            ExtraJvmArgs = { "-Dorg.lwjgl.opengl.libname=libmobileglues.so" }
        });

        // Android natives 目录注入（桌面目录被剔除）
        Assert.DoesNotContain(plan.JvmArgs, a => a.StartsWith("-Djava.library.path=/game/", StringComparison.Ordinal));
        Assert.Contains("-Djava.library.path=/data/app/native", plan.JvmArgs);
        Assert.Contains("-Dorg.lwjgl.opengl.libname=libmobileglues.so", plan.JvmArgs);

        // 桌面 LWJGL jar 移出 classpath，保留客户端 jar
        Assert.DoesNotContain(plan.Classpath, p => p.Contains("lwjgl-3.3.3.jar"));
        Assert.Contains("/game/libraries/net/minecraft/client/1.20.4/client-1.20.4.jar", plan.Classpath);

        // JLI argv：argv[0]=java，-cp 用 ':' 连接（Android 的 Path.PathSeparator）
        var argv = plan.ToArgv();
        Assert.Equal("java", argv[0]);
        var cpIndex = argv.IndexOf("-cp");
        Assert.True(cpIndex >= 0);
        var joined = argv[cpIndex + 1];
        Assert.Contains("client-1.20.4.jar", joined);
        Assert.DoesNotContain(joined, "lwjgl-3.3.3.jar");
        Assert.Equal("net.minecraft.client.main.Main", argv[cpIndex + 2]);
    }

    [Fact]
    public void Spec_FromGamePlan_UsesGameModeAndStatusFiles()
    {
        var plan = GameLaunchPlan.ParseCommandLine("-Xmx1G -cp \"/libs/a.jar\" Main --username Dev");
        var spec = AndroidGameSpec.FromPlan(plan, "/jre21", "/logs/m.log", "/logs/m.status.json", "1.20.4", mode: AndroidGameLauncher.GameSpecMode);

        Assert.Equal(AndroidGameLauncher.GameSpecMode, spec.Mode);
        Assert.Equal("/jre21", spec.JreHome);
        Assert.Equal("/logs/m.status.json", spec.StatusFile);
        var json = spec.ToJson();
        Assert.Contains("\"mode\": \"game\"", json);
        Assert.Contains("\"statusFile\": \"/logs/m.status.json\"", json);
    }
}
