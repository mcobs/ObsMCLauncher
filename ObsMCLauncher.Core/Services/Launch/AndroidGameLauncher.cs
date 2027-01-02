using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services.Accounts;
using ObsMCLauncher.Core.Services.PlayStats;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.Launch;

/// <summary>
/// Android 游戏进程宿主桥：由 ObsMCLauncher.Android 工程实现并在 MainActivity.OnCreate 里
/// 通过 <see cref="AndroidGameHost.SetLauncher"/> 注册；桌面工程不注册、不走 Android 启动路径。
/// </summary>
public interface IAndroidGameActivityLauncher
{
    /// <summary>APK 的 native 库目录（ApplicationInfo.nativeLibraryDir），作为 -Djava.library.path 目标。</summary>
    string NativeLibraryDir { get; }

    /// <summary>拉起 GameActivity（spec JSON 已由 Core 写盘）。立即返回，不等待游戏结束；退出经状态文件回传。</summary>
    void StartGameActivity(string specPath);

    /// <summary>按 pid 终止游戏进程（同 UID 的 kill，用于启动阶段取消）；失败返回 false。</summary>
    bool KillGameProcess(int pid);
}

/// <summary>Android 游戏宿主注册点（Core 不引用 Android API，宿主实现注入进来）。</summary>
public static class AndroidGameHost
{
    private static IAndroidGameActivityLauncher? _launcher;

    public static void SetLauncher(IAndroidGameActivityLauncher launcher)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    }

    public static IAndroidGameActivityLauncher RequireLauncher()
    {
        return _launcher
            ?? throw new InvalidOperationException("Android 游戏宿主未注册（IAndroidGameActivityLauncher）");
    }
}

/// <summary>GameActivity 状态文件（&lt;statusFile&gt;）的状态枚举，与 GameActivity.writeStatus 的 state 字段对齐。</summary>
public enum AndroidGameState
{
    /// <summary>没有状态文件或内容不可解析。</summary>
    Unknown,
    Running,
    /// <summary>JLI_Launch 正常返回（含 JVM 启动失败，error/exitCode 参见状态文件）。</summary>
    Exited,
    Failed,
    Cancelled,
    Destroyed
}

/// <summary>游戏进程状态快照：状态文件 + 进程是否仍存活（System.exit 会杀进程、状态停在 running）。</summary>
public sealed class AndroidGameStatus
{
    public AndroidGameState State { get; set; } = AndroidGameState.Unknown;
    public int ExitCode { get; set; } = -1;
    public string? Error { get; set; }

    /// <summary>:game 进程的 pid（来自 statusFile.pid 文件；0 = 未知）。</summary>
    public int Pid { get; set; }

    /// <summary>进程仍存活（Linux/Android 下以 kill(pid, 0) 探测，兼容 hidepid=invisible）。</summary>
    public bool PidAlive { get; set; }

    /// <summary>
    /// 进程存活探测（默认在 Android/Linux 用 POSIX kill(pid, 0)，不用 /proc/&lt;pid&gt; 目录存在性）。
    /// 关键原因：部分 Android ROM / 模拟器（如 MuMu）把 /proc 挂成 hidepid=invisible，
    /// 实测同 UID 的两个进程互相 stat /proc/&lt;pid&gt; 也会得到 ENOENT，而 kill(pid, 0) 走信号权限检查不受 hidepid 影响。
    /// internal 以便单元测试替换。
    /// </summary>
    internal static Func<int, bool> ProcessAliveProbe { get; set; } = DefaultProcessAliveProbe;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    /// <summary>解释 kill(pid, 0) 返回值与 errno：0=存活；ESRCH(3)=不存在；EPERM(1) 及其它错误保守视为存活。</summary>
    internal static bool EvaluatePosixProbeResult(int killReturn, int errno)
    {
        if (killReturn == 0)
        {
            return true;
        }
        // Linux ESRCH = 3；EPERM(1) 表示进程存在但无权发信号，同样算存活
        return errno != 3;
    }

    internal static bool DefaultProcessAliveProbe(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsLinux())
        {
            int rc = kill(pid, 0);
            int err = rc == 0 ? 0 : Marshal.GetLastWin32Error();
            return EvaluatePosixProbeResult(rc, err);
        }
        return Directory.Exists($"/proc/{pid}");
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>读取状态文件；文件不存在或损坏时返回 State=Unknown。</summary>
    public static AndroidGameStatus TryRead(string statusFile)
    {
        var status = new AndroidGameStatus();
        try
        {
            if (File.Exists(statusFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(statusFile));
                var root = doc.RootElement;
                if (root.TryGetProperty("state", out var stateEl) && stateEl.ValueKind == JsonValueKind.String)
                {
                    status.State = ParseState(stateEl.GetString());
                }
                if (root.TryGetProperty("exitCode", out var exitEl) && exitEl.ValueKind == JsonValueKind.Number)
                {
                    status.ExitCode = exitEl.GetInt32();
                }
                if (root.TryGetProperty("error", out var errorEl) && errorEl.ValueKind == JsonValueKind.String)
                {
                    status.Error = errorEl.GetString();
                }
            }
        }
        catch
        {
            // 状态文件可能正被写入（非原子覆盖），下一轮轮询重试即可
        }

        // 进程存活不能只看 pid 文件：System.exit 直接杀死 :game 进程时没人清理 pid 文件，状态会停在 running。
        // 也不能只看 /proc/<pid>（hidepid=invisible 下同 UID 也 stat 不到），统一走 ProcessAliveProbe（kill(pid,0)）。
        status.Pid = ReadPidFromPidFile(statusFile);
        status.PidAlive = status.Pid > 0 && ProcessAliveProbe(status.Pid);
        return status;
    }

    private static int ReadPidFromPidFile(string statusFile)
    {
        try
        {
            var pidFile = statusFile + ".pid";
            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid))
            {
                return pid;
            }
        }
        catch
        {
        }
        return 0;
    }

    private static AndroidGameState ParseState(string? state) => state switch
    {
        "running" => AndroidGameState.Running,
        "exited" => AndroidGameState.Exited,
        "failed" => AndroidGameState.Failed,
        "cancelled" => AndroidGameState.Cancelled,
        "destroyed" => AndroidGameState.Destroyed,
        _ => AndroidGameState.Unknown
    };
}

/// <summary>
/// Android 端游戏启动编排：复用桌面启动链路的下载/参数构建（GameLauncher.BuildLaunchArguments），
/// 在「启动进程」一步切换为：结构化计划 → Android 转换 → JRE 运行库 → AndroidGameSpec → 拉起 GameActivity，
/// 之后轮询状态文件回传退出码。桌面流程完全不走这里。
/// </summary>
public static class AndroidGameLauncher
{
    private const string LogTag = "AndroidLaunch";

    /// <summary>spec.mode 的取值，对应 GameActivity 的「SurfaceView + pojavexec + Minecraft」分支。</summary>
    public const string GameSpecMode = "game";

    /// <summary>MobileGlues 渲染库文件名（EGL 入口与底层 GLES 上下文由它提供）。</summary>
    public const string MobileGluesLibraryName = "libmobileglues.so";

    /// <summary>
    /// LWJGL OpenGL 入口加载的桥接库（GameRuntime/jni/gl_tex_sanitize.c）：
    /// 经 DT_NEEDED 转发所有符号给 MobileGlues，仅包装 glTexImage2D/3D，规避空纹理分配时
    /// 残留非零 GL_UNPACK_* 导致模拟器编码器 memmove(NULL+skip) 崩溃。
    /// </summary>
    public const string OpenGlBridgeLibraryName = "libobs_gl_bridge.so";

    /// <summary>等待 GameActivity 进入 running 的超时（含冷启动）。</summary>
    private static readonly TimeSpan GameStartTimeout = TimeSpan.FromSeconds(60);

    /// <summary>确认「running 且进程持续存活」的窗口时长（期内需连续两次探测存活才判启动成功）。</summary>
    private static readonly TimeSpan GameAliveConfirmTimeout = TimeSpan.FromSeconds(6);

    /// <summary>JRE 下载镜像前缀（gh-proxy），官方 GitHub URL 失败后自动重试。</summary>
    public const string JreMirrorPrefix = "https://gh-proxy.com";

    private static readonly int[] FallbackJavaMajors = { 8, 17, 21, 25 };

    private static readonly JsonSerializerOptions CachedJsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<GameLaunchResult> LaunchGameAsync(
        string versionId,
        GameAccount account,
        LauncherConfig config,
        Action<string>? onProgressUpdate = null,
        Action<string>? onGameOutput = null,
        Action<int>? onGameExit = null,
        Action<LaunchStepProgress>? onLaunchStepProgress = null,
        CancellationToken cancellationToken = default,
        string? serverAddress = null,
        int serverPort = 25565)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 1. 账号令牌（与桌面流程一致）
            await GameLauncher.EnsureAccountTokenReadyAsync(account, onProgressUpdate, cancellationToken).ConfigureAwait(false);

            // 2. 版本 JSON（含 inheritsFrom 合并，与桌面一致）
            onProgressUpdate?.Invoke("正在读取游戏版本信息...");
            cancellationToken.ThrowIfCancellationRequested();

            var versionJsonPath = Path.Combine(config.GameDirectory, "versions", versionId, $"{versionId}.json");
            if (!File.Exists(versionJsonPath))
            {
                throw new FileNotFoundException($"版本JSON文件不存在\n路径: {versionJsonPath}");
            }

            var versionJson = File.ReadAllText(versionJsonPath);
            var versionInfo = JsonSerializer.Deserialize<GameLauncher.VersionInfo>(versionJson, CachedJsonOptions)
                ?? throw new Exception("无法解析版本JSON文件，文件格式可能不正确");

            var actualMcVersion = versionId;
            if (!string.IsNullOrEmpty(versionInfo.InheritsFrom))
            {
                actualMcVersion = versionInfo.InheritsFrom;
                versionInfo = GameLauncher.MergeInheritedVersion(config.GameDirectory, versionId, versionInfo);
            }

            if (string.IsNullOrEmpty(versionInfo.MainClass))
            {
                throw new Exception("版本JSON中缺少MainClass字段");
            }

            // 3. 依赖库：Android 上库规则按 linux 解析；桌面 LWJGL natives 不会算进必需缺失
            //   （natives 在 Android 由 APK 运行时库替代）。必需库缺失照桌面逻辑下载补全。
            onProgressUpdate?.Invoke("正在检查游戏依赖库...");
            cancellationToken.ThrowIfCancellationRequested();

            var (missingRequired, missingOptional) = GameLauncher.GetMissingLibraries(config.GameDirectory, versionInfo);

            if (missingRequired.Count > 0)
            {
                onProgressUpdate?.Invoke($"正在下载 {missingRequired.Count} 个缺失的库文件...");
                var (_, failedCount) = await LibraryDownloader.DownloadMissingLibrariesAsync(
                    config.GameDirectory,
                    versionId,
                    missingRequired,
                    (progress, current, total) => onProgressUpdate?.Invoke(progress),
                    cancellationToken).ConfigureAwait(false);

                if (failedCount > 0)
                {
                    return new GameLaunchResult { Success = false, ErrorMessage = "❌ 必需依赖库下载失败！" };
                }
            }

            var optionalToTry = missingOptional.Distinct().ToList();
            if (optionalToTry.Count > 0)
            {
                onProgressUpdate?.Invoke($"正在补全 {optionalToTry.Count} 个可选库文件...");
                var (optionalSuccess, optionalFailed) = await LibraryDownloader.DownloadMissingLibrariesAsync(
                    config.GameDirectory,
                    versionId,
                    optionalToTry,
                    (progress, current, total) => onProgressUpdate?.Invoke(progress),
                    cancellationToken).ConfigureAwait(false);

                if (optionalFailed > 0)
                {
                    DebugLogger.Warn(LogTag, $"{optionalFailed} 个可选库未能下载（按原有行为继续启动），成功 {optionalSuccess} 个");
                }
            }

            // 4. 资源文件（索引 + 对象，与桌面同一服务）
            onProgressUpdate?.Invoke("正在验证游戏资源...");
            cancellationToken.ThrowIfCancellationRequested();

            var assetsResult = await AssetsDownloadService.DownloadAndCheckAssetsAsync(
                config.GameDirectory,
                versionId,
                (p, total, msg, speed) => onProgressUpdate?.Invoke($"{msg} ({p}%)|{p}"),
                cancellationToken).ConfigureAwait(false);

            if (!assetsResult.Success)
            {
                return new GameLaunchResult { Success = false, ErrorMessage = "❌ 游戏资源检查或下载失败！" };
            }

            // 5. 插件启动步骤（与桌面一致：文件备齐后、构建参数前）
            var stepContext = new PluginLaunchStepContext
            {
                VersionId = versionId,
                McVersion = actualMcVersion,
                GameDirectory = config.GameDirectory,
                JavaPath = ""
            };
            var stepResult = await PluginContext.RunLaunchStepsAsync(stepContext, progress =>
            {
                if (progress.Phase == LaunchStepPhase.Running)
                {
                    var text = progress.Message ?? $"正在执行插件步骤：{progress.DisplayName}";
                    onProgressUpdate?.Invoke(text);
                }
                onLaunchStepProgress?.Invoke(progress);
            }).ConfigureAwait(false);

            if (stepResult.Cancelled)
            {
                return new GameLaunchResult { Success = false, ErrorMessage = "启动已被插件步骤取消" };
            }

            // 6. 桌面命令行 → 结构化计划 → Android 转换（桌面流程不改）
            onProgressUpdate?.Invoke("正在准备启动参数...");
            cancellationToken.ThrowIfCancellationRequested();

            var arguments = GameLauncher.BuildLaunchArguments(versionId, account, config, versionInfo, serverAddress, serverPort);

            var launchHook = new GameLaunchHookContext
            {
                VersionId = versionId,
                McVersion = actualMcVersion,
                GameDirectory = config.GameDirectory,
                JavaPath = ""
            };
            await PluginContext.TriggerGameLaunchHooksAsync(GameLaunchPhase.BeforeLaunch, launchHook).ConfigureAwait(false);
            if (launchHook.CancelLaunch)
            {
                return new GameLaunchResult { Success = false, ErrorMessage = "启动已被插件取消" };
            }
            foreach (var arg in launchHook.ExtraJvmArguments)
            {
                if (!string.IsNullOrWhiteSpace(arg)) arguments += " " + GameLauncher.QuoteArgument(arg);
            }
            foreach (var arg in launchHook.ExtraGameArguments)
            {
                if (!string.IsNullOrWhiteSpace(arg)) arguments += " " + GameLauncher.QuoteArgument(arg);
            }

            var host = AndroidGameHost.RequireLauncher();
            var runDir = config.GetRunDirectory(versionId);
            var plan = GameLaunchPlan.ParseCommandLine(arguments, runDir, config.GameDirectory);
            plan = AndroidLaunchTransform.Transform(plan, new AndroidLaunchTransformOptions
            {
                NativesDirectory = host.NativeLibraryDir,
                // 桌面的 -Dorg.lwjgl.opengl.libname 已被转换剔除；Android 指向我们的薄桥接库
                // libobs_gl_bridge.so（内部 DT_NEEDED 转发到 MobileGlues 并保护空纹理上传）。
                // 其余运行时参数（librarypath/tmpdir/glfwstub.*）与环境变量由 GameActivity 按缺省注入。
                ExtraJvmArgs = { $"-Dorg.lwjgl.opengl.libname={OpenGlBridgeLibraryName}" }
            });

            // 7. Java 运行库：版本 JSON javaVersion → 主版本（8/17/21/25）→ 已装优先、缺失下载
            var javaMajor = AndroidJavaRuntimeService.ResolveRequiredJavaMajor(
                versionInfo.JavaVersion?.Component,
                versionInfo.JavaVersion?.MajorVersion);
            var arch = AndroidJavaRuntimeService.GetCurrentArch();
            var jreHome = await EnsureRuntimeAsync(javaMajor, arch, onProgressUpdate, cancellationToken).ConfigureAwait(false);

            // 8. 写启动规格并拉起 GameActivity（spec/log/status 放 OMCL/logs，与手工验证路径一致）
            var logsDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "logs");
            var baseName = MakeSafeFileName(versionId);
            var specPath = Path.Combine(logsDir, $"mc-{baseName}-spec.json");
            var logFile = Path.Combine(logsDir, $"mc-{baseName}.log");
            var statusFile = Path.Combine(logsDir, $"mc-{baseName}.status.json");
            Directory.CreateDirectory(logsDir);
            // 清掉上一局的残留，避免轮询读到旧状态
            TryDelete(statusFile);
            TryDelete(statusFile + ".pid");
            TryDelete(logFile);

            var spec = AndroidGameSpec.FromPlan(plan, jreHome, logFile, statusFile, versionId, mode: GameSpecMode);
            spec.WriteToFile(specPath);
            DebugLogger.Info(LogTag,
                $"spec ready: {specPath} | jre={jreHome} | jvm={plan.JvmArgs.Count} cp={plan.Classpath.Count} game={plan.GameArgs.Count}");

            onProgressUpdate?.Invoke("正在启动游戏...");
            cancellationToken.ThrowIfCancellationRequested();
            host.StartGameActivity(specPath);

            // 9. 等待进入 running（GameActivity onCreate 即写 running；spec/JVM 失败写 failed/exited）
            var startStatus = await WaitForGameStartAsync(statusFile, GameStartTimeout, cancellationToken).ConfigureAwait(false);
            if (startStatus.State != AndroidGameState.Running)
            {
                var detail = string.IsNullOrEmpty(startStatus.Error) ? TryReadLogTail(logFile) : startStatus.Error;
                return new GameLaunchResult
                {
                    Success = false,
                    ErrorMessage = $"游戏启动失败（{DescribeState(startStatus.State)}）" +
                                   (string.IsNullOrEmpty(detail) ? "" : $"\n{detail}")
                };
            }

            // 存活确认改为多次轮询且要求连续两次「running 且进程存活」，吸收启动早期 pid 文件写入间隙/瞬态读取误差
            var confirm = await ConfirmGameRunningAsync(
                statusFile, GameAliveConfirmTimeout, cancellationToken).ConfigureAwait(false);
            if (confirm.State != AndroidGameState.Running || !confirm.PidAlive)
            {
                var detail = string.IsNullOrEmpty(confirm.Error) ? TryReadLogTail(logFile) : confirm.Error;
                return new GameLaunchResult
                {
                    Success = false,
                    ErrorMessage = $"游戏启动后立即退出（{DescribeState(confirm.State)}）" +
                                   (string.IsNullOrEmpty(detail) ? "" : $"\n{detail}")
                };
            }
            var pid = confirm.Pid;
            DebugLogger.Info(LogTag, $"game running: version={versionId} pid={pid}");

            // 10. 游戏存活：登记会话、广播事件，后台监视退出（监视不占用 VM 的 CancellationToken）
            var launchStartedAt = DateTime.Now;
            try
            {
                PlayStatsService.Instance.BeginSession(versionId, launchStartedAt, pid, runDir);
            }
            catch (Exception ex)
            {
                DebugLogger.Warn(LogTag, $"记录游玩开始失败: {ex.Message}");
            }

            PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.GameLaunched, versionId);

            _ = Task.Run(() => MonitorGameAsync(
                versionId, actualMcVersion, config.GameDirectory, statusFile, logFile,
                launchStartedAt, onGameOutput, onGameExit));

            onProgressUpdate?.Invoke("启动完成");
            return new GameLaunchResult { Success = true };
        }
        catch (OperationCanceledException)
        {
            // 启动阶段被取消：尽量终止刚拉起的游戏进程（GameActivity 返回键也会自行终止）
            TryKillStartedGame(versionId);
            return new GameLaunchResult { Success = false, ErrorMessage = "启动已取消" };
        }
        catch (Exception ex)
        {
            DebugLogger.Error(LogTag, $"Android 启动失败: {ex}");
            return new GameLaunchResult { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <summary>确保 JRE 运行库可用：精确主版本已装优先；缺失时允许向上兜底（如要求 17 但已装 21）；否则下载。</summary>
    public static async Task<string> EnsureRuntimeAsync(
        int javaMajor,
        string arch,
        Action<string>? onProgressUpdate = null,
        CancellationToken cancellationToken = default)
    {
        var runtimeRoot = Path.Combine(VersionInfo.GetInternalDirectory(), "OMCL", "java");
        // GitHub 直连在国内经常被 reset：官方 URL 失败自动走 gh-proxy 镜像（下载后有 SHA-256 校验兜底）
        var service = new AndroidJavaRuntimeService(runtimeRoot, mirrorPrefix: JreMirrorPrefix);

        var home = TryGetInstalledRuntime(service, javaMajor, arch);
        if (home != null)
        {
            onProgressUpdate?.Invoke($"Java {javaMajor} 运行库已就绪");
            return home;
        }

        // 向上兜底：Java 向后兼容（如要求 17 但设备已装 21）。JRE 8 不参与兜底（老版本必须 8）。
        if (javaMajor > 8)
        {
            foreach (var higher in FallbackJavaMajors.Where(m => m > javaMajor))
            {
                home = TryGetInstalledRuntime(service, higher, arch);
                if (home != null)
                {
                    DebugLogger.Info(LogTag, $"缺少 Java {javaMajor} 运行库，使用已安装的 Java {higher}（向上兼容）");
                    return home;
                }
            }
        }

        var info = AndroidJavaRuntimeService.GetRuntimeInfo(javaMajor, arch);
        onProgressUpdate?.Invoke($"正在下载 Java {javaMajor} 运行库（约 {info.Size / 1024 / 1024} MB）...");
        var progress = new Progress<JavaRuntimeProgress>(p =>
        {
            if (p.Stage == JavaRuntimeStage.Downloading && p.BytesTotal > 0)
            {
                onProgressUpdate?.Invoke($"正在下载 Java {javaMajor} 运行库 ({p.Percent:0}%)|{p.Percent:0}");
            }
        });
        return await service.EnsureRuntimeAsync(javaMajor, arch, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>轮询等待游戏进入 running；终态（exited/failed/...）立即返回，供启动失败时给出具体原因。</summary>
    internal static async Task<AndroidGameStatus> WaitForGameStartAsync(
        string statusFile,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        TimeSpan? pollInterval = null)
    {
        var delay = pollInterval ?? TimeSpan.FromMilliseconds(500);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = AndroidGameStatus.TryRead(statusFile);
            if (status.State == AndroidGameState.Running ||
                status.State is AndroidGameState.Exited or AndroidGameState.Failed
                    or AndroidGameState.Cancelled or AndroidGameState.Destroyed)
            {
                return status;
            }
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        return new AndroidGameStatus { State = AndroidGameState.Unknown };
    }

    /// <summary>
    /// 存活确认（可注入 pollInterval 供单测）：在超时窗口内要求连续两次读到 Running 且 PidAlive 才返回该快照；
    /// 遇到终态（exited/failed/cancelled/destroyed）立即返回；窗口耗尽仍不满足连续存活则返回最后一次读到的状态。
    /// </summary>
    internal static async Task<AndroidGameStatus> ConfirmGameRunningAsync(
        string statusFile,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        TimeSpan? pollInterval = null)
    {
        var delay = pollInterval ?? TimeSpan.FromMilliseconds(500);
        var deadline = DateTime.UtcNow + timeout;
        var consecutiveAlive = 0;
        var last = AndroidGameStatus.TryRead(statusFile);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            last = AndroidGameStatus.TryRead(statusFile);
            if (last.State is AndroidGameState.Exited or AndroidGameState.Failed
                or AndroidGameState.Cancelled or AndroidGameState.Destroyed)
            {
                return last;
            }
            if (last.State == AndroidGameState.Running && last.PidAlive)
            {
                consecutiveAlive++;
                if (consecutiveAlive >= 2)
                {
                    return last;
                }
            }
            else
            {
                consecutiveAlive = 0;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return last;
            }
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 纯函数的退出判定：给定状态快照，返回退出码（null = 仍在运行，继续轮询）。
    /// System.exit 直接杀死 :game 进程时状态停在 running、pid 文件消失 —— 按「立即退出码未知」处理（-1）。
    /// </summary>
    internal static int? EvaluateExit(AndroidGameStatus status)
    {
        switch (status.State)
        {
            case AndroidGameState.Exited:
                return status.ExitCode;
            case AndroidGameState.Failed:
                // JVM 启动失败：GameActivity 的 fail() 写 exitCode=-1 + error
                return status.ExitCode;
            case AndroidGameState.Cancelled:
            case AndroidGameState.Destroyed:
                return status.ExitCode;
            case AndroidGameState.Running:
                return status.PidAlive ? null : -1;
            default:
                return null;
        }
    }

    /// <summary>后台监视游戏退出：tail 日志 + 轮询状态文件，退出时结算游玩统计、触发钩子与回调。</summary>
    private static async Task MonitorGameAsync(
        string versionId,
        string mcVersion,
        string gameDirectory,
        string statusFile,
        string logFile,
        DateTime launchStartedAt,
        Action<string>? onGameOutput,
        Action<int>? onGameExit)
    {
        try
        {
            using var tailer = new AndroidGameLogTailer(logFile);
            tailer.Start(onGameOutput);

            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                var status = AndroidGameStatus.TryRead(statusFile);
                var exitCode = EvaluateExit(status);
                if (exitCode == null)
                {
                    continue;
                }

                DebugLogger.Info(LogTag, $"game exit: state={status.State} exitCode={exitCode} error={status.Error}");

                try
                {
                    PlayStatsService.Instance.EndSession(versionId, launchStartedAt, exitCode.Value);
                }
                catch (Exception ex)
                {
                    DebugLogger.Warn(LogTag, $"记录游玩时长失败: {ex.Message}");
                }

                // 与桌面 FireGameExitHooksAsync 相同的插件钩子/事件（0=正常退出，否则崩溃）
                await GameLauncher.FireGameExitHooksAsync(
                    versionId, mcVersion, gameDirectory, "", exitCode.Value, launchStartedAt).ConfigureAwait(false);

                onGameExit?.Invoke(exitCode.Value);
                return;
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn(LogTag, $"监视游戏退出失败: {ex.Message}");
        }
    }

    private static string? TryGetInstalledRuntime(AndroidJavaRuntimeService service, int major, string arch)
    {
        try
        {
            return service.GetInstalled(major, arch)?.Home;
        }
        catch
        {
            return null;
        }
    }

    private static void TryKillStartedGame(string versionId)
    {
        try
        {
            var status = AndroidGameStatus.TryRead(GetStatusFilePath(versionId));
            if (status.PidAlive && status.Pid > 0)
            {
                AndroidGameHost.RequireLauncher().KillGameProcess(status.Pid);
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn(LogTag, $"取消启动时终止游戏进程失败: {ex.Message}");
        }
    }

    private static string GetStatusFilePath(string versionId)
    {
        var logsDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "logs");
        return Path.Combine(logsDir, $"mc-{MakeSafeFileName(versionId)}.status.json");
    }

    /// <summary>读取日志尾部（启动失败时把 JVM 的报错带进 UI）。</summary>
    internal static string TryReadLogTail(string logFile, int maxChars = 2000)
    {
        try
        {
            if (!File.Exists(logFile))
            {
                return "";
            }
            using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var read = (int)Math.Min(length, maxChars * 4);
            stream.Seek(-read, SeekOrigin.End);
            var buffer = new byte[read];
            stream.ReadExactly(buffer);
            var text = Encoding.UTF8.GetString(buffer).TrimEnd('\r', '\n');
            var lines = text.Split('\n');
            if (lines.Length > 15)
            {
                text = string.Join('\n', lines[^15..]);
            }
            return text;
        }
        catch
        {
            return "";
        }
    }

    private static string DescribeState(AndroidGameState state) => state switch
    {
        AndroidGameState.Failed => "GameActivity 启动失败",
        AndroidGameState.Exited => "JVM 提前退出",
        AndroidGameState.Cancelled => "游戏被终止",
        AndroidGameState.Destroyed => "游戏进程被销毁",
        AndroidGameState.Unknown => "等待游戏进程超时",
        _ => state.ToString()
    };

    /// <summary>把 versionId 变成可安全用于文件名的片段。</summary>
    internal static string MakeSafeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "version";
        }
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        var result = sb.ToString().Trim();
        return result.Length == 0 ? "version" : result;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}

/// <summary>
/// 轮询 tail 游戏日志文件，把新增完整行发给回调（桌面的 onGameOutput 来自 Process 输出流，
/// Android 没有子进程管道，JVM 的 stdout/stderr 由 jre_launcher 重定向到日志文件）。
/// </summary>
internal sealed class AndroidGameLogTailer : IDisposable
{
    /// <summary>单轮最多回读的字节数，防日志一次性膨胀拖垮 UI。</summary>
    private const long MaxReadBytes = 256 * 1024;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private readonly string _path;
    private readonly object _lock = new();
    private long _offset;
    private Timer? _timer;
    private bool _disposed;

    public AndroidGameLogTailer(string path)
    {
        _path = path;
    }

    public void Start(Action<string>? onLine)
    {
        _timer = new Timer(_ => Poll(onLine), null, PollInterval, PollInterval);
    }

    private void Poll(Action<string>? onLine)
    {
        List<string>? lines = null;
        lock (_lock)
        {
            if (_disposed || !File.Exists(_path))
            {
                return;
            }

            try
            {
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length < _offset)
                {
                    _offset = 0; // 日志被重建
                }
                var toRead = Math.Min(stream.Length - _offset, MaxReadBytes);
                if (toRead <= 0)
                {
                    return;
                }

                stream.Seek(_offset, SeekOrigin.Begin);
                var buffer = new byte[toRead];
                int totalRead = 0;
                while (totalRead < toRead)
                {
                    var n = stream.Read(buffer, totalRead, (int)toRead - totalRead);
                    if (n <= 0)
                    {
                        break;
                    }
                    totalRead += n;
                }
                if (totalRead == 0)
                {
                    return;
                }

                // 只消费完整行：把 _offset 推进到最后一个换行符之后，避免半行被吞或重复
                var lastNewline = Array.LastIndexOf(buffer, (byte)'\n');
                if (lastNewline < 0)
                {
                    return;
                }
                _offset += lastNewline + 1;

                var text = Encoding.UTF8.GetString(buffer, 0, lastNewline + 1);
                lines = text
                    .Replace("\r\n", "\n")
                    .Split('\n')
                    .Where(l => !string.IsNullOrEmpty(l))
                    .ToList();
            }
            catch
            {
                // 文件可能正被游戏进程重写，下一轮重试
            }
        }

        if (lines != null && onLine != null)
        {
            foreach (var line in lines)
            {
                onLine(line);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
