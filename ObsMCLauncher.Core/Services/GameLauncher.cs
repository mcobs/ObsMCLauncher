using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services.Accounts;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services;

public class GameLauncher
{
    private static readonly JsonSerializerOptions CachedJsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<GameIntegrityResult> CheckGameIntegrityAsync(
        string versionId,
        LauncherConfig config,
        Action<string>? onProgressUpdate = null,
        CancellationToken cancellationToken = default)
    {
        var errorMessage = string.Empty;

        try
        {
            onProgressUpdate?.Invoke("正在读取版本信息...");
            cancellationToken.ThrowIfCancellationRequested();

            var versionJsonPath = Path.Combine(config.GameDirectory, "versions", versionId, $"{versionId}.json");
            if (!File.Exists(versionJsonPath))
            {
                errorMessage = $"版本配置文件不存在: {versionJsonPath}";
                throw new FileNotFoundException(errorMessage);
            }

            var versionJson = await File.ReadAllTextAsync(versionJsonPath, cancellationToken).ConfigureAwait(false);
            var versionInfo = JsonSerializer.Deserialize<VersionInfo>(versionJson, CachedJsonOptions);

            if (versionInfo == null)
            {
                errorMessage = "无法解析版本配置文件";
                throw new Exception(errorMessage);
            }

            string actualMcVersion = versionId;
            if (!string.IsNullOrEmpty(versionInfo.InheritsFrom))
            {
                actualMcVersion = versionInfo.InheritsFrom;
                versionInfo = MergeInheritedVersion(config.GameDirectory, versionId, versionInfo);
            }

            onProgressUpdate?.Invoke("正在验证Java环境...");
            cancellationToken.ThrowIfCancellationRequested();

            var actualJavaPath = ResolveJavaPath(config, versionId, actualMcVersion);
            if (!File.Exists(actualJavaPath))
            {
                errorMessage = $"Java路径不存在: {actualJavaPath}";
                return new GameIntegrityResult { HasIssue = true, ErrorMessage = errorMessage };
            }

            onProgressUpdate?.Invoke("正在检查游戏主文件...");
            cancellationToken.ThrowIfCancellationRequested();

            bool isModLoader = versionInfo.MainClass?.Contains("forge", StringComparison.OrdinalIgnoreCase) == true ||
                               versionInfo.MainClass?.Contains("fabric", StringComparison.OrdinalIgnoreCase) == true ||
                               versionInfo.MainClass?.Contains("quilt", StringComparison.OrdinalIgnoreCase) == true;

            var clientJarPath = Path.Combine(config.GameDirectory, "versions", versionId, $"{versionId}.jar");
            if (!isModLoader && !File.Exists(clientJarPath))
            {
                errorMessage = $"游戏主文件不存在: {clientJarPath}\n请先下载游戏版本";
                throw new FileNotFoundException(errorMessage);
            }

            onProgressUpdate?.Invoke("正在检查游戏依赖库...");
            cancellationToken.ThrowIfCancellationRequested();

            var (missingRequired, missingOptional) = GetMissingLibraries(config.GameDirectory, versionInfo);

            if (missingRequired.Count > 0)
            {
                errorMessage = $"检测到 {missingRequired.Count} 个缺失或不完整的必需库文件";
                return new GameIntegrityResult
                {
                    HasIssue = true,
                    MissingLibraries = missingRequired,
                    MissingOptionalLibraries = missingOptional,
                    ErrorMessage = errorMessage
                };
            }

            onProgressUpdate?.Invoke("游戏完整性检查完成");
            return new GameIntegrityResult
            {
                HasIssue = false,
                MissingLibraries = missingRequired,
                MissingOptionalLibraries = missingOptional
            };
        }
        catch (OperationCanceledException)
        {
            errorMessage = "检查已取消";
            return new GameIntegrityResult { HasIssue = true, ErrorMessage = errorMessage };
        }
        catch (Exception ex)
        {
            if (string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = ex.Message;
            }
            return new GameIntegrityResult { HasIssue = true, ErrorMessage = errorMessage };
        }
    }

    public static async Task<GameLaunchResult> LaunchGameAsync(
        string versionId,
        GameAccount account,
        LauncherConfig config,
        Action<string>? onProgressUpdate = null,
        Action<string>? onGameOutput = null,
        Action<int>? onGameExit = null,
        Action<LaunchStepProgress>? onLaunchStepProgress = null,
        CancellationToken cancellationToken = default)
    {
        return await LaunchGameInternalAsync(versionId, account, config, null, 0, onProgressUpdate, onGameOutput, onGameExit, onLaunchStepProgress, cancellationToken);
    }

    public static async Task<GameLaunchResult> LaunchAndConnectServerAsync(
        string versionId,
        GameAccount account,
        LauncherConfig config,
        string serverAddress,
        int serverPort = 25565,
        Action<string>? onProgressUpdate = null,
        Action<string>? onGameOutput = null,
        Action<int>? onGameExit = null,
        Action<LaunchStepProgress>? onLaunchStepProgress = null,
        CancellationToken cancellationToken = default)
    {
        return await LaunchGameInternalAsync(versionId, account, config, serverAddress, serverPort, onProgressUpdate, onGameOutput, onGameExit, onLaunchStepProgress, cancellationToken);
    }

    /// <summary>
    /// 确保账号令牌可用：外置登录检查 authlib-injector 并刷新令牌，微软账号到期自动刷新（30 秒超时）。
    /// 失败抛异常（消息与桌面启动流程一致），桌面与 Android 启动流程共用。
    /// </summary>
    internal static async Task EnsureAccountTokenReadyAsync(
        GameAccount account,
        Action<string>? onProgressUpdate,
        CancellationToken cancellationToken)
    {
        if (account.Type == AccountType.Yggdrasil)
        {
            onProgressUpdate?.Invoke("正在检查外置登录文件...");
            if (!AuthlibInjectorService.IsAuthlibInjectorExists())
            {
                throw new Exception("外置登录需要 authlib-injector.jar 文件\n请在账号管理中重新登录以自动下载");
            }

            onProgressUpdate?.Invoke("正在刷新外置登录令牌...");
            _ = await AccountService.Instance.RefreshYggdrasilAccountAsync(account.Id, onProgressUpdate, cancellationToken).ConfigureAwait(false);
        }
        else if (account.Type == AccountType.Microsoft && account.IsTokenExpired())
        {
            onProgressUpdate?.Invoke("正在刷新微软账号令牌...");

            using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var refreshTask = Task.Run(async () =>
                await AccountService.Instance.RefreshMicrosoftAccountAsync(account.Id, onProgressUpdate, refreshCts.Token));

            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            var completedTask = await Task.WhenAny(refreshTask, timeoutTask).ConfigureAwait(false);

            if (completedTask == timeoutTask)
            {
                // 超时后取消仍在后台运行的刷新任务，避免游离任务与未观察异常
                refreshCts.Cancel();
                _ = refreshTask.ContinueWith(t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
                throw new Exception("微软账号令牌刷新超时（30秒）\n请检查网络连接或重新登录");
            }

            var refreshSuccess = await refreshTask.ConfigureAwait(false);
            if (!refreshSuccess)
            {
                throw new Exception("微软账号令牌已过期且刷新失败\n请重新登录微软账号");
            }
        }
    }

    private static async Task<GameLaunchResult> LaunchGameInternalAsync(
        string versionId,
        GameAccount account,
        LauncherConfig config,
        string? serverAddress,
        int serverPort,
        Action<string>? onProgressUpdate,
        Action<string>? onGameOutput,
        Action<int>? onGameExit,
        Action<LaunchStepProgress>? onLaunchStepProgress,
        CancellationToken cancellationToken)
    {
        var errorMessage = string.Empty;
        Process? process = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 账号令牌刷新（桌面 / Android 启动流程共用）
            await EnsureAccountTokenReadyAsync(account, onProgressUpdate, cancellationToken).ConfigureAwait(false);

            EnsureOldVersionIconsExist(config.GameDirectory);

            onProgressUpdate?.Invoke("正在读取游戏版本信息...");
            cancellationToken.ThrowIfCancellationRequested();

            var versionJsonPath = Path.Combine(config.GameDirectory, "versions", versionId, $"{versionId}.json");
            if (!File.Exists(versionJsonPath))
            {
                errorMessage = $"版本JSON文件不存在\n路径: {versionJsonPath}";
                throw new FileNotFoundException(errorMessage);
            }

            var versionJson = File.ReadAllText(versionJsonPath);
            var versionInfo = JsonSerializer.Deserialize<VersionInfo>(versionJson, CachedJsonOptions);

            if (versionInfo == null)
            {
                errorMessage = "无法解析版本JSON文件，文件格式可能不正确";
                throw new Exception(errorMessage);
            }

            string actualMcVersion = versionId;
            if (!string.IsNullOrEmpty(versionInfo.InheritsFrom))
            {
                actualMcVersion = versionInfo.InheritsFrom;
                versionInfo = MergeInheritedVersion(config.GameDirectory, versionId, versionInfo);
            }

            onProgressUpdate?.Invoke("正在验证Java环境...");
            cancellationToken.ThrowIfCancellationRequested();

            var actualJavaPath = ResolveJavaPath(config, versionId, actualMcVersion);
            if (!File.Exists(actualJavaPath))
            {
                errorMessage = $"Java可执行文件不存在\n路径: {actualJavaPath}";
                throw new FileNotFoundException(errorMessage);
            }

            if (string.IsNullOrEmpty(versionInfo.MainClass))
            {
                errorMessage = "版本JSON中缺少MainClass字段";
                throw new Exception(errorMessage);
            }

            bool isModLoader = versionInfo.MainClass?.Contains("forge", StringComparison.OrdinalIgnoreCase) == true ||
                               versionInfo.MainClass?.Contains("fabric", StringComparison.OrdinalIgnoreCase) == true ||
                               versionInfo.MainClass?.Contains("quilt", StringComparison.OrdinalIgnoreCase) == true;

            var versionDir = Path.Combine(config.GameDirectory, "versions", versionId);
            var nativesDir = Path.Combine(versionDir, "natives");
            Directory.CreateDirectory(nativesDir);

            onProgressUpdate?.Invoke("正在解压本地库文件...");
            cancellationToken.ThrowIfCancellationRequested();
            ExtractNatives(config.GameDirectory, versionInfo, nativesDir);

            onProgressUpdate?.Invoke("正在验证游戏客户端文件...");
            cancellationToken.ThrowIfCancellationRequested();

            var clientJar = Path.Combine(versionDir, $"{versionId}.jar");
            if (!isModLoader && !File.Exists(clientJar))
            {
                errorMessage = $"客户端JAR文件不存在\n路径: {clientJar}";
                throw new FileNotFoundException(errorMessage);
            }

            onProgressUpdate?.Invoke("正在检查游戏依赖库...");
            cancellationToken.ThrowIfCancellationRequested();

            var (missingRequired, missingOptional) = GetMissingLibraries(config.GameDirectory, versionInfo);

            if (missingRequired.Count > 0)
            {
                onProgressUpdate?.Invoke($"正在下载 {missingRequired.Count} 个缺失的库文件...");

                var (successCount, failedCount) = await LibraryDownloader.DownloadMissingLibrariesAsync(
                    config.GameDirectory,
                    versionId,
                    missingRequired,
                    (progress, current, total) => { onProgressUpdate?.Invoke(progress); },
                    cancellationToken).ConfigureAwait(false);

                if (failedCount > 0)
                {
                    errorMessage = "❌ 必需依赖库下载失败！";
                    return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
                }
            }

            // Maven 坐标式库（Fabric/Forge 常见：只有 name + url，没有 downloads.artifact）
            // 之前一律算"可选"，于是**从来没人下载** —— ASM 就是这样缺的，
            // 表现是 Fabric 起来就报 "ASM not detected on the classpath"。
            // 这里也尽量补，但保持"可选"的语义：下载失败只告警，不阻断启动。
            var optionalToTry = missingOptional.Distinct().ToList();
            if (optionalToTry.Count > 0)
            {
                onProgressUpdate?.Invoke($"正在补全 {optionalToTry.Count} 个可选库文件...");

                var (optionalSuccess, optionalFailed) = await LibraryDownloader.DownloadMissingLibrariesAsync(
                    config.GameDirectory,
                    versionId,
                    optionalToTry,
                    (progress, current, total) => { onProgressUpdate?.Invoke(progress); },
                    cancellationToken).ConfigureAwait(false);

                if (optionalFailed > 0)
                {
                    DebugLogger.Warn("GameLaunch",
                        $"{optionalFailed} 个可选库未能下载（按原有行为继续启动），成功 {optionalSuccess} 个");
                }
            }

            onProgressUpdate?.Invoke("正在验证游戏资源...");
            cancellationToken.ThrowIfCancellationRequested();
            var assetsResult = await AssetsDownloadService.DownloadAndCheckAssetsAsync(
                config.GameDirectory,
                versionId,
                (p, total, msg, speed) => 
                {
                    // 移除速率显示
                    onProgressUpdate?.Invoke($"{msg} ({p}%)|{p}");
                },
                cancellationToken).ConfigureAwait(false);

            if (!assetsResult.Success)
            {
                errorMessage = "❌ 游戏资源检查或下载失败！";
                return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
            }

            // 插件启动步骤：文件都备齐了，但还没拼启动参数。
            // 放在这个位置是故意的——步骤里做的事（更新模组、生成配置）可以被随后的参数构建看到，
            // 而失败/取消也不需要回滚已经下载好的游戏文件。
            var stepContext = new PluginLaunchStepContext
            {
                VersionId = versionId,
                McVersion = actualMcVersion,
                GameDirectory = config.GameDirectory,
                JavaPath = actualJavaPath
            };
            var stepResult = await PluginContext.RunLaunchStepsAsync(stepContext, progress =>
            {
                if (progress.Phase == LaunchStepPhase.Running)
                {
                    var text = progress.Message ?? $"正在执行插件步骤：{progress.DisplayName}";
                    onProgressUpdate?.Invoke(text);
                }
                onLaunchStepProgress?.Invoke(progress);
            });

            if (stepResult.Cancelled)
            {
                errorMessage = "启动已被插件步骤取消";
                return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
            }

            onProgressUpdate?.Invoke("正在准备启动参数...");
            cancellationToken.ThrowIfCancellationRequested();

            var arguments = BuildLaunchArguments(versionId, account, config, versionInfo, serverAddress, serverPort);

            // 触发启动前钩子：插件可追加 JVM/游戏参数或拦截启动
            var launchHook = new GameLaunchHookContext
            {
                VersionId = versionId,
                McVersion = actualMcVersion,
                GameDirectory = config.GameDirectory,
                JavaPath = actualJavaPath
            };
            await PluginContext.TriggerGameLaunchHooksAsync(GameLaunchPhase.BeforeLaunch, launchHook);
            if (launchHook.CancelLaunch)
            {
                errorMessage = "启动已被插件取消";
                return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
            }
            foreach (var arg in launchHook.ExtraJvmArguments)
            {
                if (!string.IsNullOrWhiteSpace(arg)) arguments += " " + QuoteArgument(arg);
            }
            foreach (var arg in launchHook.ExtraGameArguments)
            {
                if (!string.IsNullOrWhiteSpace(arg)) arguments += " " + QuoteArgument(arg);
            }

            onProgressUpdate?.Invoke("正在启动游戏进程...");
            cancellationToken.ThrowIfCancellationRequested();

            var workingDirectory = config.GetRunDirectory(versionId);

            var processInfo = new ProcessStartInfo
            {
                FileName = actualJavaPath,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            try
            {
                process = new Process { StartInfo = processInfo };

                process.OutputDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        onGameOutput?.Invoke(e.Data);
                    }
                };

                process.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        onGameOutput?.Invoke(e.Data);
                    }
                };

                // 记录启动时刻：崩溃钩子要靠它排除上一局留下的崩溃报告
                var launchStartedAt = DateTime.Now;

                if (!process.Start())
                {
                    errorMessage = "无法启动Java进程，请检查Java路径是否正确";
                    throw new Exception(errorMessage);
                }

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                // 退出只处理一次。
                // 进程"启动后立即退出"时 Exited 事件与下面的 HasExited 分支都会触发，
                // 不去重就会把退出钩子、GameClosed 事件和 onGameExit 回调各跑两遍
                // （表现为重复通知、重复弹崩溃窗口）。用 Interlocked 让两者只成功一个。
                var exitHandled = 0;
                async Task HandleExitOnceAsync(int code)
                {
                    if (Interlocked.Exchange(ref exitHandled, 1) != 0) return;
                    MarkGameStopped();

                    // 记一条游玩记录（只有 BeginSession 成功过才会写入；立即退出没走到那里则忽略）
                    try
                    {
                        PlayStats.PlayStatsService.Instance.EndSession(versionId, launchStartedAt, code);
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Warn("PlayStats", $"记录游玩时长失败: {ex.Message}");
                    }

                    await FireGameExitHooksAsync(versionId, actualMcVersion, config.GameDirectory, actualJavaPath, code, launchStartedAt);
                    onGameExit?.Invoke(code);
                    // 退出后自动备份（设置开启时）；放到后台，不拖慢退出钩子与崩溃提示
                    _ = TryAutoBackupWorldsAfterExitAsync(versionId, launchStartedAt);
                }

                if (onGameExit != null)
                {
                    process.EnableRaisingEvents = true;
                    process.Exited += (_, _) => _ = HandleExitOnceAsync(process.ExitCode);
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);

                if (process.HasExited)
                {
                    errorMessage = $"游戏进程启动后立即退出\n退出代码: {process.ExitCode}\n请检查Debug输出窗口查看详细错误日志";
                    var exitCode = process.ExitCode;
                    await HandleExitOnceAsync(exitCode);
                    process.Dispose();
                    return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
                }

                // 游戏进程存活：登记运行状态，触发启动后钩子与游戏启动事件
                MarkGameRunning(versionId, actualMcVersion, process, launchStartedAt);

                // 记下「进行中」会话：正常退出时由 HandleExitOnceAsync 结算；
                // 若启动器在游戏结束前关闭，则下次启动时补结算
                try
                {
                    PlayStats.PlayStatsService.Instance.BeginSession(versionId, launchStartedAt, process.Id, config.GetRunDirectory(versionId));
                }
                catch (Exception ex)
                {
                    DebugLogger.Warn("PlayStats", $"记录游玩开始失败: {ex.Message}");
                }

                await PluginContext.TriggerGameLaunchHooksAsync(GameLaunchPhase.AfterLaunch, new GameLaunchHookContext
                {
                    VersionId = versionId,
                    McVersion = actualMcVersion,
                    GameDirectory = config.GameDirectory,
                    JavaPath = actualJavaPath
                });
                PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.GameLaunched, versionId);

                onProgressUpdate?.Invoke("启动完成");
                return new GameLaunchResult { Success = true };
            }
            catch (OperationCanceledException)
            {
                // 启动流程被取消时，终止已启动的游戏进程
                MarkGameStopped();
                TryKillGameProcess(process);
                process?.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            errorMessage = "启动已取消";
            return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
        }
        catch (Exception ex)
        {
            MarkGameStopped();
            TryKillGameProcess(process);
            process?.Dispose();
            if (string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = ex.Message;
            }
            return new GameLaunchResult { Success = false, ErrorMessage = errorMessage };
        }
    }

    /// <summary>
    /// 触发游戏退出/崩溃钩子与游戏关闭事件。退出码为 0 视为正常退出，否则视为崩溃。
    /// 桌面与 Android 启动流程共用（Android 无 javaPath，传空字符串）。
    /// </summary>
    internal static async Task FireGameExitHooksAsync(string versionId, string mcVersion, string gameDir, string javaPath, int exitCode, DateTime launchStartedAt)
    {
        var phase = exitCode == 0 ? GameLaunchPhase.OnExited : GameLaunchPhase.OnCrash;
        await PluginContext.TriggerGameLaunchHooksAsync(phase, new GameLaunchHookContext
        {
            VersionId = versionId,
            McVersion = mcVersion,
            GameDirectory = gameDir,
            JavaPath = javaPath,
            ExitCode = exitCode,
            // 崩溃报告可能还没落盘，这里只做一次非阻塞的尽力查找；
            // 需要"报告已就绪"的插件请订阅 CrashDetected 事件（启动器等过报告落盘才发）。
            CrashReport = exitCode == 0
                ? null
                : Crash.GameCrashDetector.FindNewestReport(versionId, launchStartedAt)?.FullPath
        });
        PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.GameClosed, exitCode);
    }

    /// <summary>
    /// 游戏退出后，如果设置里开启了「退出游戏后自动备份存档」，只备份本次有改动的存档，
    /// 并广播 <see cref="IPluginContext.EventNames.WorldBackupCreated"/>。失败只记日志。
    /// </summary>
    private static async Task TryAutoBackupWorldsAfterExitAsync(string versionId, DateTime launchStartedAt)
    {
        try
        {
            var config = LauncherConfig.Load();
            if (!config.AutoBackupWorldsOnExit) return;

            var savesDir = Path.Combine(config.GetRunDirectory(versionId), "saves");
            if (!Directory.Exists(savesDir)) return;

            var service = new WorldBackup.WorldBackupService();
            var results = await service
                .BackupChangedWorldsAsync(versionId, savesDir, launchStartedAt.ToUniversalTime())
                .ConfigureAwait(false);

            foreach (var result in results)
            {
                var worldName = result.WorldName ?? "";
                PluginContext.TriggerGlobalEvent(
                    IPluginContext.EventNames.WorldBackupCreated,
                    PluginWorldBackupMapper.ToCreatedEvent(versionId, worldName, result));
            }

            if (results.Count > 0)
                DebugLogger.Info("WorldBackup", $"退出游戏后自动备份存档：尝试 {results.Count} 个，成功 {results.Count(r => r.Success)} 个");
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"退出游戏后自动备份存档失败: {ex.Message}");
        }
    }

    private static void TryKillGameProcess(Process? process)
    {
        if (process == null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch
        {
        }
    }

    // ===== 运行中的游戏进程（插件查询 / 状态展示用）=====

    private static readonly object RunningGameLock = new();
    private static GameRunInfo? _runningGame;
    private static Process? _runningProcess;

    /// <summary>
    /// 取当前正在运行的游戏进程快照；没有在跑的游戏时返回 null。
    /// 查询时顺带用 HasExited 兜底确认一次：启动器可能没订阅退出事件（如启动后关闭启动器），
    /// 只靠回调清理会留下过期状态。
    /// </summary>
    public static GameRunInfo? GetRunningGame()
    {
        lock (RunningGameLock)
        {
            if (_runningGame == null || _runningProcess == null) return null;

            try
            {
                if (!_runningProcess.HasExited) return _runningGame;
            }
            catch
            {
                // 读不到进程状态（权限等）时按已退出处理，避免一直报"正在运行"
            }

            _runningGame = null;
            _runningProcess = null;
            return null;
        }
    }

    private static void MarkGameRunning(string versionId, string mcVersion, Process process, DateTime startedAt)
    {
        lock (RunningGameLock)
        {
            _runningProcess = process;
            _runningGame = new GameRunInfo
            {
                VersionId = versionId,
                McVersion = mcVersion,
                ProcessId = process.Id,
                StartedAt = startedAt
            };
        }
    }

    private static void MarkGameStopped()
    {
        lock (RunningGameLock)
        {
            _runningGame = null;
            _runningProcess = null;
        }
    }

    /// <summary>
    /// 解析实际使用的 Java 路径：实例级配置优先，未设置时走全局选择逻辑
    /// </summary>
    private static string ResolveJavaPath(LauncherConfig config, string versionId, string actualMcVersion)
    {
        var versionDir = Path.Combine(config.GameDirectory, "versions", versionId);
        var instanceJava = VersionInitService.GetCustomJavaPath(versionDir);
        if (!string.IsNullOrWhiteSpace(instanceJava))
        {
            return instanceJava;
        }
        return config.GetActualJavaPath(actualMcVersion);
    }

    public static string BuildLaunchArguments(string versionId, GameAccount account, LauncherConfig config, VersionInfo versionInfo, string? serverAddress = null, int serverPort = 25565)
    {
        var args = new StringBuilder();

        // 优先使用版本自定义内存，否则用全局配置
        var versionDir = Path.Combine(config.GameDirectory, "versions", versionId);
        var (customMax, customMin) = VersionInitService.GetMemory(versionDir);
        var maxMem = customMax ?? config.MaxMemory;
        var minMem = customMin ?? config.MinMemory;

        args.Append($"-Xms{minMem}M ");
        args.Append($"-Xmx{maxMem}M ");

        if (IsVeryOldForgeVersion(versionId))
        {
            args.Append("-Dfml.ignoreInvalidMinecraftCertificates=true ");
            args.Append("-Dfml.ignorePatchDiscrepancies=true ");
        }

        if (account.Type == AccountType.Yggdrasil)
        {
            var server = YggdrasilServerService.Instance.GetServerById(account.YggdrasilServerId ?? "");
            if (server != null)
            {
                var authlibPath = AuthlibInjectorService.GetAuthlibInjectorPath();
                var apiUrl = server.GetFullApiUrl();
                args.Append($"-javaagent:\"{authlibPath}\"={apiUrl} ");
            }
        }

        // 实例级 JVM 参数优先，其次全局配置
        var instanceJvm = VersionInitService.GetJvmArguments(versionDir);
        var effectiveJvm = string.IsNullOrWhiteSpace(instanceJvm) ? config.JvmArguments : instanceJvm;

        if (!string.IsNullOrWhiteSpace(effectiveJvm))
        {
            // 对用户自定义JVM参数同样进行过滤，避免不兼容参数导致启动失败
            var userJvmArgs = effectiveJvm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var userArg in userJvmArgs)
            {
                if (!ShouldSkipJvmArg(userArg))
                {
                    args.Append($"{QuoteArgument(userArg)} ");
                }
            }
        }

        bool isModularNeoForge = versionInfo.MainClass?.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) == true;

        var gameDir = config.GetRunDirectory(versionId);
        var baseGameDir = config.GameDirectory;
        var nativesDir = Path.Combine(versionDir, "natives");
        var librariesDir = Path.Combine(baseGameDir, "libraries");
        var assetsDir = Path.Combine(baseGameDir, "assets");

        var modulePathJars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var classpathItems = new List<string>();

        if (versionInfo.Libraries != null)
        {
            foreach (var lib in versionInfo.Libraries)
            {
                if (IsLibraryAllowed(lib))
                {
                    var libPath = GetLibraryPath(librariesDir, lib);
                    if (!string.IsNullOrEmpty(libPath) && File.Exists(libPath))
                    {
                        classpathItems.Add(libPath);
                    }
                }
            }
        }

        var versionJarPath = ResolveClientJarPath(config.GameDirectory, versionId, versionInfo);
        if (!string.IsNullOrEmpty(versionJarPath))
        {
            classpathItems.Add(versionJarPath);
        }

        var classpathString = string.Join(Path.PathSeparator, classpathItems);

        bool hasModulePathInJson = false;
        bool hasPluginLayerLibrariesInJson = false;
        bool hasGameLayerLibrariesInJson = false;

        if (versionInfo.Arguments?.Jvm != null)
        {
            for (int i = 0; i < versionInfo.Arguments.Jvm.Count; i++)
            {
                var arg = versionInfo.Arguments.Jvm[i];
                string? argStr = null;

                if (arg is string str)
                    argStr = str;
                else if (arg is JsonElement jsonElement && jsonElement.ValueKind == JsonValueKind.String)
                    argStr = jsonElement.GetString();

                if (string.IsNullOrEmpty(argStr))
                    continue;

                var replacedArg = ReplaceArgVariables(argStr, versionId, gameDir, librariesDir, nativesDir, assetsDir, classpathString);

                if (replacedArg.Contains("-Dfml.pluginLayerLibraries"))
                {
                    hasPluginLayerLibrariesInJson = true;
                }
                if (replacedArg.Contains("-Dfml.gameLayerLibraries"))
                {
                    hasGameLayerLibrariesInJson = true;
                }

                if (replacedArg == "-cp" || replacedArg == "--class-path")
                {
                    if (i + 1 < versionInfo.Arguments.Jvm.Count)
                        i++;
                    continue;
                }

                if (replacedArg == "-p" || replacedArg == "--module-path")
                {
                    hasModulePathInJson = true;
                    if (i + 1 < versionInfo.Arguments.Jvm.Count)
                    {
                        var nextArg = versionInfo.Arguments.Jvm[i + 1];
                        string? nextArgStr = null;

                        if (nextArg is string nextStr)
                            nextArgStr = nextStr;
                        else if (nextArg is JsonElement nextJsonElement && nextJsonElement.ValueKind == JsonValueKind.String)
                            nextArgStr = nextJsonElement.GetString();

                        if (!string.IsNullOrEmpty(nextArgStr))
                        {
                            var replacedModulePath = ReplaceArgVariables(nextArgStr, versionId, gameDir, librariesDir, nativesDir, assetsDir, classpathString);

                            var modulePathList = new List<string>();

                            var moduleJars = replacedModulePath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
                            foreach (var jar in moduleJars)
                            {
                                var jarPath = jar.Trim().Trim('"');
                                if (!string.IsNullOrEmpty(jarPath) && File.Exists(jarPath))
                                {
                                    var fileName = Path.GetFileName(jarPath);

                                    if (fileName.Contains("earlydisplay", StringComparison.OrdinalIgnoreCase) ||
                                        fileName.Contains("loader", StringComparison.OrdinalIgnoreCase))
                                    {
                                        continue;
                                    }

                                    var normalizedPath = Path.GetFullPath(jarPath);

                                    if (modulePathJars.Add(normalizedPath))
                                    {
                                        modulePathList.Add(normalizedPath);
                                    }
                                }
                            }

                            if (versionInfo.Libraries != null)
                            {
                                var criticalModulePatterns = new[]
                                {
                                    "cpw.mods:bootstraplauncher:",
                                    "cpw.mods:securejarhandler:",
                                    "org.ow2.asm:asm:",
                                    "org.ow2.asm:asm-tree:",
                                    "org.ow2.asm:asm-commons:",
                                    "org.ow2.asm:asm-util:",
                                    "org.ow2.asm:asm-analysis:",
                                    "net.neoforged:JarJarFileSystems:"
                                };

                                foreach (var lib in versionInfo.Libraries)
                                {
                                    if (lib.Name != null && IsLibraryAllowed(lib))
                                    {
                                        foreach (var pattern in criticalModulePatterns)
                                        {
                                            if (lib.Name.StartsWith(pattern, StringComparison.OrdinalIgnoreCase))
                                            {
                                                var libPath = GetLibraryPath(librariesDir, lib);
                                                if (!string.IsNullOrEmpty(libPath) && File.Exists(libPath))
                                                {
                                                    var normalizedPath = Path.GetFullPath(libPath);

                                                    if (!modulePathJars.Contains(normalizedPath))
                                                    {
                                                        modulePathList.Add(normalizedPath);
                                                        modulePathJars.Add(normalizedPath);
                                                    }
                                                }
                                                break;
                                            }
                                        }
                                    }
                                }
                            }

                            var shortPathList = new List<string>();
                            foreach (var longPath in modulePathList)
                            {
                                try
                                {
                                    var shortPath = GetShortPath(longPath);
                                    shortPathList.Add(shortPath);
                                }
                                catch
                                {
                                    shortPathList.Add(longPath);
                                }
                            }

                            var finalModulePath = string.Join(Path.PathSeparator, shortPathList);
                            args.Append($"--module-path \"{finalModulePath}\" ");

                            i++;
                            continue;
                        }
                    }
                }

                if (ShouldSkipJvmArg(replacedArg))
                    continue;

                var fixedArg = FixModuleArgument(replacedArg, isModularNeoForge);
                // 如 Fabric 的 "-DFabricMcEmu= net.minecraft.client.main.Main " 值内带空格，
                // 不加引号会在 JLI/命令行解析时被拆成多个 token（甚至抢占主类）。
                if (fixedArg.Any(char.IsWhiteSpace) && !fixedArg.StartsWith("\"", StringComparison.Ordinal))
                {
                    args.Append($"{QuoteArgument(fixedArg)} ");
                }
                else
                {
                    args.Append($"{fixedArg} ");
                }
            }
        }

        if (versionInfo.MainClass?.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) == true)
        {
            args.Append("--add-exports cpw.mods.bootstraplauncher/cpw.mods.bootstraplauncher=ALL-UNNAMED ");
        }

        args.Append($"-Djava.library.path=\"{nativesDir}\" ");

        bool isNeoForge = versionInfo.MainClass?.Contains("neoforge", StringComparison.OrdinalIgnoreCase) == true ||
                          versionInfo.MainClass?.Contains("forge", StringComparison.OrdinalIgnoreCase) == true ||
                          versionInfo.MainClass?.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) == true;

        if (isNeoForge)
        {
            args.Append($"-DlibraryDirectory=\"{librariesDir}\" ");

            if (versionInfo.MainClass?.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) == true)
            {
                var clientJarPath = Path.Combine(versionDir, $"{versionId}.jar");
                if (File.Exists(clientJarPath))
                {
                    args.Append($"-Dminecraft.client.jar=\"{clientJarPath}\" ");
                }

                args.Append("-DmergeModules=jna-5.15.0.jar,jna-platform-5.15.0.jar ");

                if (!hasPluginLayerLibrariesInJson)
                {
                    args.Append("-Dfml.pluginLayerLibraries= ");
                }

                if (!hasGameLayerLibrariesInJson)
                {
                    args.Append("-Dfml.gameLayerLibraries= ");
                }
            }
        }

        if (versionInfo.MainClass?.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) == true && !hasModulePathInJson)
        {
            var modulePaths = new List<string>();

            var modularLibraryPatterns = new[]
            {
                "cpw.mods:bootstraplauncher",
                "cpw.mods:securejarhandler",
                "net.neoforged:JarJarFileSystems",
                "org.ow2.asm:asm",
                "org.ow2.asm:asm-tree",
                "org.ow2.asm:asm-commons",
                "org.ow2.asm:asm-util",
                "org.ow2.asm:asm-analysis"
            };

            if (versionInfo.Libraries != null)
            {
                foreach (var lib in versionInfo.Libraries)
                {
                    if (lib.Name != null && IsLibraryAllowed(lib))
                    {
                        foreach (var pattern in modularLibraryPatterns)
                        {
                            if (lib.Name.StartsWith(pattern, StringComparison.OrdinalIgnoreCase))
                            {
                                var libPath = GetLibraryPath(librariesDir, lib);
                                if (!string.IsNullOrEmpty(libPath) && File.Exists(libPath) && !modulePathJars.Contains(libPath))
                                {
                                    modulePaths.Add(libPath);
                                    modulePathJars.Add(libPath);
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            if (modulePaths.Count > 0)
            {
                args.Append("--module-path \"");
                args.Append(string.Join(Path.PathSeparator, modulePaths));
                args.Append("\" ");
            }
        }

        args.Append("-cp ");
        args.Append($"\"{classpathString}\" ");

        var mainClass = versionInfo.MainClass ?? "";
        args.Append($"{QuoteArgument(mainClass)} ");

        if (!string.IsNullOrEmpty(serverAddress))
        {
            args.Append($"--server {QuoteArgument(serverAddress)} ");
            if (serverPort != 25565)
            {
                args.Append($"--port {serverPort} ");
            }
        }

        var gameArgs = BuildGameArguments(versionId, account, versionInfo, gameDir, assetsDir);
        args.Append(gameArgs);

        // 实例级「启动参数可视化」预设（直连服务器 / 直接进存档 / 窗口模式 / 附加游戏参数）。
        // 外部已指定服务器（服务器收藏的「启动并连接」）时，忽略实例的进入去向预设，避免两个目的地冲突。
        var presetArgs = Minecraft.LaunchOptionsService.BuildArgumentsForLaunch(
            versionId, config, hasExplicitServer: !string.IsNullOrEmpty(serverAddress));
        if (!string.IsNullOrEmpty(presetArgs))
            args.Append(presetArgs);

        return args.ToString().Trim();
    }

    private static string BuildGameArguments(string versionId, GameAccount account, VersionInfo versionInfo, string gameDir, string assetsDir)
    {
        var args = new StringBuilder();

        var assetIndex = versionInfo.AssetIndex?.Id ?? versionInfo.Assets ?? "legacy";

        if (!string.IsNullOrEmpty(versionInfo.MinecraftArguments))
        {
            var sessionToken = account.Type == AccountType.Microsoft ? (account.MinecraftAccessToken ?? "0") : "0";
            bool isVeryOldVersion = assetIndex == "legacy" || assetIndex == "pre-1.6";

            if (isVeryOldVersion)
            {
                sessionToken = "legacy";
            }

            var gameAssetsPath = isVeryOldVersion ? gameDir : assetsDir;

            var minecraftArgs = versionInfo.MinecraftArguments
                .Replace("${auth_player_name}", QuoteArgument(account.Username))
                .Replace("${version_name}", QuoteArgument(versionId))
                .Replace("${game_directory}", QuoteArgument(gameDir))
                .Replace("${assets_root}", QuoteArgument(assetsDir))
                .Replace("${assets_index_name}", QuoteArgument(assetIndex))
                .Replace("${auth_uuid}", isVeryOldVersion ? "00000000-0000-0000-0000-000000000000" : (account.Type == AccountType.Microsoft ? (account.MinecraftUUID ?? account.UUID) : account.UUID))
                .Replace("${auth_access_token}", sessionToken)
                .Replace("${auth_session}", sessionToken)
                .Replace("${user_properties}", "{}")
                .Replace("${user_type}", isVeryOldVersion ? "legacy" : (account.Type == AccountType.Microsoft ? "msa" : "legacy"))
                .Replace("${version_type}", "ObsMCLauncher")
                .Replace("${game_assets}", QuoteArgument(gameAssetsPath));

            args.Append(minecraftArgs);
            return args.ToString();
        }

        if (versionInfo.Arguments?.Game != null)
        {
            foreach (var arg in versionInfo.Arguments.Game)
            {
                string? argStr = null;

                if (arg is string str)
                    argStr = str;
                else if (arg is JsonElement jsonElement && jsonElement.ValueKind == JsonValueKind.String)
                    argStr = jsonElement.GetString();

                if (string.IsNullOrEmpty(argStr))
                    continue;

                if (ShouldSkipGameArg(argStr))
                    continue;

                args.Append($"{argStr} ");
            }
        }

        args.Append($"--username {QuoteArgument(account.Username)} ");
        args.Append($"--version {QuoteArgument(versionId)} ");
        args.Append($"--gameDir {QuoteArgument(gameDir)} ");
        args.Append($"--assetsDir {QuoteArgument(assetsDir)} ");
        args.Append($"--assetIndex {QuoteArgument(assetIndex)} ");

        if (account.Type == AccountType.Microsoft)
        {
            var uuid = account.MinecraftUUID ?? account.UUID;
            var accessToken = account.MinecraftAccessToken ?? "0";
            args.Append($"--uuid {QuoteArgument(uuid)} ");
            args.Append($"--accessToken {QuoteArgument(accessToken)} ");
            args.Append("--userType msa ");
        }
        else if (account.Type == AccountType.Yggdrasil)
        {
            var uuid = account.UUID;
            var accessToken = account.YggdrasilAccessToken ?? "0";
            args.Append($"--uuid {QuoteArgument(uuid)} ");
            args.Append($"--accessToken {QuoteArgument(accessToken)} ");
            args.Append("--userType mojang ");
        }
        else
        {
            args.Append($"--uuid {QuoteArgument(account.UUID)} ");
            args.Append("--accessToken 0 ");
            args.Append("--userType legacy ");
        }

        args.Append("--versionType \"ObsMCLauncher\" ");

        return args.ToString();
    }

    private static bool IsVeryOldForgeVersion(string versionId)
    {
        if (versionId.Contains("neoforge", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!versionId.Contains("forge", StringComparison.OrdinalIgnoreCase))
            return false;

        if (versionId.Contains("1.6.") || versionId.Contains("1.7.") ||
            versionId.Contains("1.8.") || versionId.Contains("1.9.") ||
            versionId.Contains("1.10.") || versionId.Contains("1.11.") ||
            versionId.Contains("1.12."))
            return true;

        return false;
    }

    /// <summary>
    /// 按 Windows CommandLineToArgvW 规则为命令行参数加引号并转义，
    /// 防止用户名/服务器地址等用户输入破坏命令行结构或注入额外参数。
    /// </summary>
    internal static string QuoteArgument(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";

        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');

        int backslashes = 0;
        foreach (var c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
                continue;
            }
            sb.Append('\\', backslashes);
            backslashes = 0;
            sb.Append(c);
        }

        if (backslashes > 0)
        {
            sb.Append('\\', backslashes * 2);
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string ReplaceArgVariables(string arg, string versionId, string gameDir, string librariesDir, string nativesDir, string assetsDir, string classpath)
    {
        if (string.IsNullOrEmpty(arg))
            return arg;

        var versionDir = Path.Combine(gameDir, "versions", versionId);
        var clientJar = Path.Combine(versionDir, $"{versionId}.jar");

        var safeVersionId = NeedsQuoting(versionId) ? $"\"{versionId}\"" : versionId;
        var safeGameDir = NeedsQuoting(gameDir) ? $"\"{gameDir}\"" : gameDir;
        var safeAssetsDir = NeedsQuoting(assetsDir) ? $"\"{assetsDir}\"" : assetsDir;
        var safeNativesDir = NeedsQuoting(nativesDir) ? $"\"{nativesDir}\"" : nativesDir;
        var safeLibrariesDir = NeedsQuoting(librariesDir) ? $"\"{librariesDir}\"" : librariesDir;
        var safeClientJar = NeedsQuoting(clientJar) ? $"\"{clientJar}\"" : clientJar;

        return arg
            .Replace("${version_name}", safeVersionId)
            .Replace("${game_directory}", safeGameDir)
            .Replace("${assets_root}", safeAssetsDir)
            .Replace("${assets_index_name}", "26")
            .Replace("${auth_player_name}", "Player")
            .Replace("${version_type}", "release")
            .Replace("${auth_uuid}", Guid.Empty.ToString())
            .Replace("${auth_access_token}", "")
            .Replace("${user_type}", "msa")
            .Replace("${user_properties}", "{}")
            .Replace("${library_directory}", safeLibrariesDir)
            .Replace("${classpath_separator}", Path.PathSeparator.ToString())
            .Replace("${natives_directory}", safeNativesDir)
            .Replace("${launcher_name}", "ObsMCLauncher")
            .Replace("${launcher_version}", "1.0")
            .Replace("${clientid}", Guid.Empty.ToString())
            .Replace("${auth_xuid}", "")
            .Replace("${clientJar}", safeClientJar)
            .Replace("${primary_jar}", safeClientJar)
            .Replace("${classpath}", classpath);
    }

    private static bool NeedsQuoting(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        return value.Contains(' ') || value.Contains('[') || value.Contains(']') ||
               value.Contains('(') || value.Contains(')') || value.Contains('&') ||
               value.Contains('|') || value.Contains(';');
    }

    private static bool ShouldSkipJvmArg(string arg)
    {
        if (string.IsNullOrEmpty(arg))
            return true;

        if (arg.StartsWith("-Djava.library.path"))
            return true;
        if (arg.StartsWith("-Dminecraft.launcher.brand"))
            return true;
        if (arg.StartsWith("-Dminecraft.launcher.version"))
            return true;
        if (arg.Equals("-cp") || arg.Equals("--class-path"))
            return true;

        if (arg.Equals("-p") || arg.Equals("--module-path"))
            return true;

        // 过滤掉高版本 JDK 实验性参数，避免在低版本 Java 上启动失败
        // UseCompactObjectHeaders 是 JDK 24+ 引入的实验性特性
        if (arg.Contains("UseCompactObjectHeaders", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static string FixModuleArgument(string arg, bool isModularNeoForge)
    {
        if (string.IsNullOrEmpty(arg))
            return arg;

        if ((arg.StartsWith("--add-opens") || arg.StartsWith("--add-exports")) && arg.Contains('='))
        {
            var parts = arg.Split('=');
            if (parts.Length == 2)
            {
                var targetModule = parts[1];
                if (!targetModule.Equals("ALL-UNNAMED", StringComparison.OrdinalIgnoreCase) &&
                    !targetModule.StartsWith("java.", StringComparison.OrdinalIgnoreCase) &&
                    !targetModule.StartsWith("jdk.", StringComparison.OrdinalIgnoreCase))
                {
                    if (!isModularNeoForge)
                    {
                        return $"{parts[0]}=ALL-UNNAMED";
                    }
                }
            }
        }

        if (arg.Contains('=') && arg.Contains('/'))
        {
            var parts = arg.Split('=');
            if (parts.Length == 2 && parts[0].Contains('/'))
            {
                var targetModule = parts[1];
                if (!targetModule.Equals("ALL-UNNAMED", StringComparison.OrdinalIgnoreCase) &&
                    !targetModule.StartsWith("java.", StringComparison.OrdinalIgnoreCase) &&
                    !targetModule.StartsWith("jdk.", StringComparison.OrdinalIgnoreCase))
                {
                    if (!isModularNeoForge)
                    {
                        return $"{parts[0]}=ALL-UNNAMED";
                    }
                }
            }
        }

        return arg;
    }

    private static bool ShouldSkipGameArg(string arg)
    {
        if (string.IsNullOrEmpty(arg))
            return true;

        if (arg.Contains("${"))
            return true;

        var standardArgs = new[]
        {
            "--username", "--version", "--gameDir", "--assetsDir",
            "--assetIndex", "--uuid", "--accessToken", "--userType",
            "--versionType", "--width", "--height"
        };

        if (standardArgs.Contains(arg))
            return true;

        return false;
    }

    public static bool IsLibraryAllowedPublic(Library lib) => IsLibraryAllowed(lib);
    public static string GetLibraryPathPublic(string librariesDir, Library lib) => GetLibraryPath(librariesDir, lib);

    /// <summary>
    /// 为导出脚本生成启动命令（供外部调用）
    /// </summary>
    public static string BuildLaunchScriptContent(string versionId, LauncherConfig config, GameAccount account)
    {
        var versionDir = Path.Combine(config.GameDirectory, "versions", versionId);
        var versionJsonPath = Path.Combine(versionDir, $"{versionId}.json");

        if (!File.Exists(versionJsonPath))
            throw new FileNotFoundException($"未找到版本信息文件: {versionJsonPath}");

        var versionJson = File.ReadAllText(versionJsonPath);
        var versionInfo = JsonSerializer.Deserialize<VersionInfo>(versionJson, CachedJsonOptions)
            ?? throw new InvalidOperationException("版本信息解析失败");

        versionInfo = MergeInheritedVersion(config.GameDirectory, versionId, versionInfo);
        return BuildLaunchArguments(versionId, account, config, versionInfo);
    }

    /// <summary>
    /// 检查版本文件完整性，返回缺失的库文件数量和资源文件数量
    /// </summary>
    public static (int missingLibraries, int missingAssets) CheckVersionIntegrity(string gameDir, string versionId)
    {
        var versionDir = Path.Combine(gameDir, "versions", versionId);
        var versionJsonPath = Path.Combine(versionDir, $"{versionId}.json");

        if (!File.Exists(versionJsonPath))
            return (-1, -1);

        var versionJson = File.ReadAllText(versionJsonPath);
        var versionInfo = JsonSerializer.Deserialize<VersionInfo>(versionJson, CachedJsonOptions);
        if (versionInfo == null)
            return (-1, -1);

        versionInfo = MergeInheritedVersion(gameDir, versionId, versionInfo);

        int missingLibs = 0;
        var librariesDir = Path.Combine(gameDir, "libraries");

        if (versionInfo.Libraries != null)
        {
            foreach (var lib in versionInfo.Libraries)
            {
                if (IsLibraryAllowed(lib))
                {
                    var libPath = GetLibraryPath(librariesDir, lib);
                    if (!string.IsNullOrEmpty(libPath) && !File.Exists(libPath))
                        missingLibs++;
                }
            }
        }

        int missingAssets = 0;
        if (versionInfo.AssetIndex != null)
        {
            var assetsDir = Path.Combine(gameDir, "assets");
            var indexPath = Path.Combine(assetsDir, "indexes", $"{versionInfo.AssetIndex.Id}.json");
            if (File.Exists(indexPath))
            {
                try
                {
                    var indexJson = File.ReadAllText(indexPath);
                    using var doc = JsonDocument.Parse(indexJson);
                    if (doc.RootElement.TryGetProperty("objects", out var objects))
                    {
                        foreach (var obj in objects.EnumerateObject())
                        {
                            var hash = obj.Value.GetProperty("hash").GetString();
                            if (!string.IsNullOrEmpty(hash))
                            {
                                var assetPath = Path.Combine(assetsDir, "objects", hash[..2], hash);
                                if (!File.Exists(assetPath))
                                    missingAssets++;
                            }
                        }
                    }
                }
                catch { }
            }
            else
            {
                missingAssets = -1;
            }
        }

        return (missingLibs, missingAssets);
    }

    /// <summary>
    /// 自动补全版本缺失的库文件和资源文件
    /// </summary>
    public static async Task<(int libsDownloaded, int libsFailed, bool assetsOk)> CompleteVersionFilesAsync(
        string gameDir, string versionId,
        Action<string>? progressCallback = null,
        CancellationToken cancellationToken = default)
    {
        var versionDir = Path.Combine(gameDir, "versions", versionId);
        var versionJsonPath = Path.Combine(versionDir, $"{versionId}.json");

        if (!File.Exists(versionJsonPath))
            throw new FileNotFoundException($"未找到版本信息文件: {versionJsonPath}");

        var versionJson = await File.ReadAllTextAsync(versionJsonPath, cancellationToken);
        var versionInfo = JsonSerializer.Deserialize<VersionInfo>(versionJson, CachedJsonOptions)
            ?? throw new InvalidOperationException("版本信息解析失败");

        versionInfo = MergeInheritedVersion(gameDir, versionId, versionInfo);

        int libsDownloaded = 0;
        int libsFailed = 0;

        // 下载缺失的库文件
        var (missingRequired, missingOptional) = GetMissingLibraries(gameDir, versionInfo);
        if (missingRequired.Count > 0)
        {
            progressCallback?.Invoke($"正在下载 {missingRequired.Count} 个缺失的库文件...");
            (libsDownloaded, libsFailed) = await LibraryDownloader.DownloadMissingLibrariesAsync(
                gameDir, versionId, missingRequired, null, cancellationToken);
        }

        if (missingOptional.Count > 0)
        {
            progressCallback?.Invoke($"正在下载 {missingOptional.Count} 个可选库文件...");
            var (optOk, optFail) = await LibraryDownloader.DownloadMissingLibrariesAsync(
                gameDir, versionId, missingOptional, null, cancellationToken);
            libsDownloaded += optOk;
            libsFailed += optFail;
        }

        // 下载缺失的资源文件
        bool assetsOk = true;
        progressCallback?.Invoke("正在检查资源文件...");
        var assetsResult = await AssetsDownloadService.DownloadAndCheckAssetsAsync(
            gameDir, versionId, (p, total, msg, speed) =>
            {
                progressCallback?.Invoke($"{msg} ({p}%)");
            }, cancellationToken);

        assetsOk = assetsResult.Success;

        return (libsDownloaded, libsFailed, assetsOk);
    }

    private static bool IsLibraryAllowed(Library lib)
    {
        if (lib.Rules == null || lib.Rules.Length == 0)
            return true;

        bool allowed = false;
        foreach (var rule in lib.Rules)
        {
            bool matches = true;

            if (rule.Os != null)
            {
                var osName = GetOSName();
                matches = rule.Os.Name == null || rule.Os.Name.Equals(osName, StringComparison.OrdinalIgnoreCase);
            }

            if (matches)
            {
                allowed = rule.Action == "allow";
            }
        }

        return allowed;
    }

    internal static (List<string> missingRequired, List<string> missingOptional) GetMissingLibraries(string gameDir, VersionInfo versionInfo)
    {
        var missingRequired = new List<string>();
        var missingOptional = new List<string>();
        var librariesDir = Path.Combine(gameDir, "libraries");

        if (versionInfo.Libraries == null) return (missingRequired, missingOptional);

        var osName = GetOSName();

        foreach (var lib in versionInfo.Libraries)
        {
            if (IsLibraryAllowed(lib))
            {
                bool isForgeSpecialLib = lib.Name != null && lib.Name.StartsWith("net.minecraftforge") &&
                                         (lib.Name.Contains(":client") || lib.Name.Contains(":server"));

                if (isForgeSpecialLib)
                {
                    continue;
                }

                bool isOptional = lib.Downloads?.Artifact == null && string.IsNullOrWhiteSpace(lib.Url);
                var libPath = GetLibraryPath(librariesDir, lib);

                if (!string.IsNullOrEmpty(libPath))
                {
                    bool isMissing = false;

                    if (!File.Exists(libPath))
                    {
                        isMissing = true;
                    }
                    else if (!isOptional && lib.Downloads?.Artifact?.Size > 0)
                    {
                        var fileInfo = new FileInfo(libPath);
                        if (fileInfo.Length != lib.Downloads.Artifact.Size)
                        {
                            isMissing = true;
                        }
                    }

                    if (isMissing)
                    {
                        if (isOptional)
                            missingOptional.Add(lib.Name ?? "Unknown");
                        else
                            missingRequired.Add(lib.Name ?? "Unknown");
                    }
                }

                if (lib.Natives != null && lib.Downloads?.Classifiers != null)
                {
                    if (lib.Natives.TryGetValue(osName, out var nativesKey) && !string.IsNullOrEmpty(nativesKey))
                    {
                        if (lib.Downloads.Classifiers.TryGetValue(nativesKey, out var nativeArtifact) &&
                            !string.IsNullOrEmpty(nativeArtifact.Path))
                        {
                            var nativesPath = Path.Combine(librariesDir, nativeArtifact.Path.Replace('/', Path.DirectorySeparatorChar));

                            if (!File.Exists(nativesPath))
                            {
                                // natives 归到"可选"：启动时照样会尝试补下（缺了会 UnsatisfiedLinkError，
                                // 而且不留崩溃报告），但下载失败只告警、不阻断启动。
                                // 低版本里有些库本来就不加载，下载源又常挂，卡在"必需"上会直接开不了游戏。
                                if (!missingOptional.Contains(lib.Name ?? "Unknown"))
                                {
                                    missingOptional.Add(lib.Name ?? "Unknown");
                                }
                            }
                        }
                    }
                }
            }
        }

        return (missingRequired, missingOptional);
    }

    /// <summary>
    /// 解析客户端主 jar：优先版本自身目录下的 jar；Fabric 等 inheritsFrom 版本目录常不含 jar，
    /// 此时沿 inheritsFrom 链向上找原版/父版本目录的 jar。
    /// </summary>
    private static string ResolveClientJarPath(string gameDirectory, string versionId, VersionInfo versionInfo)
    {
        var currentId = versionId;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int depth = 0; depth < 16 && !string.IsNullOrEmpty(currentId) && visited.Add(currentId); depth++)
        {
            var jar = Path.Combine(gameDirectory, "versions", currentId, $"{currentId}.jar");
            if (File.Exists(jar))
                return jar;

            var parentJson = Path.Combine(gameDirectory, "versions", currentId, $"{currentId}.json");
            if (!File.Exists(parentJson))
                break;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(parentJson));
                currentId = doc.RootElement.TryGetProperty("inheritsFrom", out var inh) && inh.ValueKind == JsonValueKind.String
                    ? inh.GetString()
                    : null;
            }
            catch
            {
                break;
            }
        }
        return "";
    }

    private static string GetLibraryPath(string librariesDir, Library lib)
    {
        if (lib.Downloads?.Artifact?.Path != null)
        {
            return Path.Combine(librariesDir, lib.Downloads.Artifact.Path.Replace('/', Path.DirectorySeparatorChar));
        }

        if (lib.Natives != null && lib.Natives.TryGetValue(GetOSName(), out var nativeKey))
        {
            if (lib.Downloads?.Classifiers != null && lib.Downloads.Classifiers.TryGetValue(nativeKey, out var classifierArtifact))
            {
                if (!string.IsNullOrEmpty(classifierArtifact.Path))
                {
                    return Path.Combine(librariesDir, classifierArtifact.Path.Replace('/', Path.DirectorySeparatorChar));
                }
            }
        }

        if (!string.IsNullOrEmpty(lib.Name))
        {
            try
            {
                var parts = lib.Name.Split(':');
                if (parts.Length >= 3)
                {
                    string group = parts[0].Replace('.', Path.DirectorySeparatorChar);
                    string artifact = parts[1];
                    string version = parts[2];
                    string? classifier = parts.Length > 3 ? parts[3] : null;

                    string fileName = !string.IsNullOrEmpty(classifier)
                        ? $"{artifact}-{version}-{classifier}.jar"
                        : $"{artifact}-{version}.jar";

                    string path = Path.Combine(librariesDir, group, artifact, version, fileName);
                    return path;
                }
            }
            catch
            {
            }
        }

        return string.Empty;
    }

    private static string GetOSName()
    {
        // Android 也是 Linux 内核：版本 JSON 的库规则按 linux 解析，
        // 否则（返回 unknown）带 linux 规则的库会被整个排除。
        // 桌面 natives 在 Android 上由 APK 自带的运行时库替代，不做解压。
        if (OperatingSystem.IsAndroid())
            return "linux";
        if (OperatingSystem.IsWindows())
            return "windows";
        if (OperatingSystem.IsLinux())
            return "linux";
        if (OperatingSystem.IsMacOS())
            return "osx";
        return "unknown";
    }

    public class VersionInfo
    {
        public string? MainClass { get; set; }
        public string? Assets { get; set; }
        public AssetIndexInfo? AssetIndex { get; set; }
        public Library[]? Libraries { get; set; }
        public GameArguments? Arguments { get; set; }
        public string? MinecraftArguments { get; set; }
        public string? InheritsFrom { get; set; }
        public string? VersionName { get; set; }

        /// <summary>版本要求的 Java 版本（javaVersion.majorVersion），Android 选运行库用。</summary>
        public JavaVersionInfo? JavaVersion { get; set; }
    }

    public class JavaVersionInfo
    {
        public string? Component { get; set; }
        public int MajorVersion { get; set; }
    }

    public class GameArguments
    {
        public List<object>? Game { get; set; }
        public List<object>? Jvm { get; set; }
    }

    public class AssetIndexInfo
    {
        public string? Id { get; set; }
    }

    public class Library
    {
        public string? Name { get; set; }
        /// <summary>Maven 仓库根 URL（Fabric 等无 downloads.artifact 的库使用）。</summary>
        public string? Url { get; set; }
        public LibraryDownloads? Downloads { get; set; }
        public Rule[]? Rules { get; set; }
        public Dictionary<string, string>? Natives { get; set; }
    }

    public class LibraryDownloads
    {
        public Artifact? Artifact { get; set; }
        public Dictionary<string, Artifact>? Classifiers { get; set; }
    }

    public class Artifact
    {
        public string? Path { get; set; }
        public string? Url { get; set; }
        public long Size { get; set; }
    }

    public class Rule
    {
        public string? Action { get; set; }
        public OsInfo? Os { get; set; }
    }

    public class OsInfo
    {
        public string? Name { get; set; }
    }

    private static void ExtractNatives(string gameDir, VersionInfo versionInfo, string nativesDir)
    {
        try
        {
            if (Directory.Exists(nativesDir))
            {
                Directory.Delete(nativesDir, true);
            }
            Directory.CreateDirectory(nativesDir);

            if (versionInfo.Libraries == null)
            {
                return;
            }

            var librariesDir = Path.Combine(gameDir, "libraries");
            var osName = GetOSName();

            foreach (var lib in versionInfo.Libraries)
            {
                if (!IsLibraryAllowed(lib))
                    continue;

                string? nativesJarPath = null;

                if (lib.Natives != null && lib.Downloads?.Classifiers != null)
                {
                    if (lib.Natives.TryGetValue(osName, out var nativesKey) && !string.IsNullOrEmpty(nativesKey))
                    {
                        if (lib.Downloads.Classifiers.TryGetValue(nativesKey, out var nativeArtifact) &&
                            !string.IsNullOrEmpty(nativeArtifact.Path))
                        {
                            nativesJarPath = Path.Combine(librariesDir, nativeArtifact.Path.Replace('/', Path.DirectorySeparatorChar));
                        }
                    }
                }
                else if (lib.Name != null && lib.Name.Contains($"natives-{GetOSName()}"))
                {
                    var libPath = GetLibraryPath(librariesDir, lib);
                    if (!string.IsNullOrEmpty(libPath))
                    {
                        nativesJarPath = libPath;
                    }
                }

                if (string.IsNullOrEmpty(nativesJarPath))
                    continue;

                if (!File.Exists(nativesJarPath))
                {
                    continue;
                }

                try
                {
                    using var archive = ZipFile.OpenRead(nativesJarPath);

                    foreach (var entry in archive.Entries)
                    {
                        var ext = Path.GetExtension(entry.Name).ToLower();
                            if (ext == ".dll" || ext == ".so" || ext == ".dylib")
                            {
                                SafeZipExtractor.ExtractEntryWithNameOnly(entry, nativesDir);
                            }
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// 库去重键：<b>完整坐标</b>（含 version）＋ 是否本平台 natives 变体。
    ///
    /// ⚠️ **绝不能只按 group:artifact 去重**：1.18.2 的 JSON 里 LWJGL 同时声明了
    /// <c>org.lwjgl:lwjgl:3.2.1</c>（rules 仅 osx）和 <c>org.lwjgl:lwjgl:3.2.2</c>（rules 非 osx）两份。
    /// 按 group:artifact 去重会把 3.2.2 当成重复项丢掉，等拼 classpath 时 3.2.1 又因平台规则被过滤，
    /// 结果 Windows 上一个 lwjgl 都进不了 classpath —— 表现是 Fabric 一起就
    /// <c>ClassNotFoundException: org/lwjgl/system/Platform</c>（2026-09-26 实测）。
    /// </summary>
    private static string GetLibraryKey(Library library)
    {
        var name = library.Name ?? string.Empty;

        // 同名库还可能有"带 natives"的一份（走 classifier，落盘路径不同），必须区分开
        if (library.Natives != null &&
            library.Natives.TryGetValue(GetOSName(), out var nativesKey) &&
            !string.IsNullOrEmpty(nativesKey))
        {
            return name + ":natives:" + nativesKey;
        }

        return name;
    }

    /// <summary>合并 inheritsFrom 父版本（库去重规则见 GetLibraryKey）；桌面与 Android 启动流程共用。</summary>
    internal static VersionInfo MergeInheritedVersion(string gameDirectory, string childVersionId, VersionInfo childVersion)
    {
        try
        {
            var parentVersionId = childVersion.InheritsFrom;
            if (string.IsNullOrEmpty(parentVersionId))
                return childVersion;

            var parentJsonPath = Path.Combine(gameDirectory, "versions", parentVersionId, $"{parentVersionId}.json");

            if (!File.Exists(parentJsonPath))
            {
                var childVersionDir = Path.Combine(gameDirectory, "versions", childVersionId);
                var parentJsonInChildDir = Path.Combine(childVersionDir, $"{parentVersionId}.json");

                if (File.Exists(parentJsonInChildDir))
                {
                    parentJsonPath = parentJsonInChildDir;
                }
                else
                {
                    return childVersion;
                }
            }

            var parentJson = File.ReadAllText(parentJsonPath);
            var parentVersion = JsonSerializer.Deserialize<VersionInfo>(parentJson, CachedJsonOptions);

            if (parentVersion == null)
            {
                return childVersion;
            }

            if (!string.IsNullOrEmpty(parentVersion.InheritsFrom))
            {
                parentVersion = MergeInheritedVersion(gameDirectory, parentVersionId, parentVersion);
            }

            var mergedLibraries = new List<Library>();
            var libraryKeys = new HashSet<string>();

            if (childVersion.Libraries != null)
            {
                foreach (var library in childVersion.Libraries)
                {
                    mergedLibraries.Add(library);
                    var libKey = GetLibraryKey(library);
                    libraryKeys.Add(libKey);
                }
            }

            if (parentVersion.Libraries != null)
            {
                foreach (var library in parentVersion.Libraries)
                {
                    var libKey = GetLibraryKey(library);
                    if (!libraryKeys.Contains(libKey))
                    {
                        mergedLibraries.Add(library);
                        libraryKeys.Add(libKey);
                    }
                }
            }

            childVersion.Libraries = mergedLibraries.ToArray();

            if (childVersion.AssetIndex == null && parentVersion.AssetIndex != null)
                childVersion.AssetIndex = parentVersion.AssetIndex;
            if (string.IsNullOrEmpty(childVersion.Assets) && !string.IsNullOrEmpty(parentVersion.Assets))
                childVersion.Assets = parentVersion.Assets;

            // ⚠️ arguments 必须「相加」合并，不能写成「子版本为 null 才继承父版本」。
            // Fabric / Forge 安装器生成的子版本 JSON 自带
            //   arguments.jvm = ["-DFabricMcEmu=…"]、arguments.game = []
            // ——它一旦非 null，父版本的
            //   --username / --accessToken / --uuid / --gameDir / --assetsDir / --assetIndex
            // 以及 -Djava.library.path=… 等 JVM 参数就**全被丢掉**，
            // JVM 拿不到必要参数会立刻退出（退出码 1，而且不会留下崩溃报告，非常难查）。
            // 实测事故：整合包导出再导入后启动即退出，就是这里。
            if (parentVersion.Arguments != null || childVersion.Arguments != null)
            {
                childVersion.Arguments = new GameArguments
                {
                    Game = ConcatArgumentList(parentVersion.Arguments?.Game, childVersion.Arguments?.Game),
                    Jvm = ConcatJvmArguments(parentVersion.Arguments?.Jvm, childVersion.Arguments?.Jvm)
                };
            }

            if (string.IsNullOrEmpty(childVersion.MinecraftArguments) && !string.IsNullOrEmpty(parentVersion.MinecraftArguments))
                childVersion.MinecraftArguments = parentVersion.MinecraftArguments;

            if (childVersion.JavaVersion == null && parentVersion.JavaVersion != null)
                childVersion.JavaVersion = parentVersion.JavaVersion;

            return childVersion;
        }
        catch
        {
            return childVersion;
        }
    }

    /// <summary>父在前、子在后地合并参数列表；空的一方直接返回另一方。</summary>
    private static List<object>? ConcatArgumentList(List<object>? parent, List<object>? child)
    {
        if (parent == null || parent.Count == 0)
            return child;
        if (child == null || child.Count == 0)
            return parent;

        var merged = new List<object>(parent.Count + child.Count);
        merged.AddRange(parent);
        merged.AddRange(child);
        return merged;
    }

    /// <summary>
    /// JVM 参数合并：父在前、子在后，并按字面量去重（父子的 JSON 常带同一个开关，
    /// 重复传会被 JVM 当成覆盖，虽然多数无害但会让命令行很难看）。
    /// </summary>
    private static List<object>? ConcatJvmArguments(List<object>? parent, List<object>? child)
    {
        if (parent == null || parent.Count == 0)
            return child;
        if (child == null || child.Count == 0)
            return parent;

        var merged = new List<object>(parent.Count + child.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var arg in parent)
        {
            if (seen.Add(arg?.ToString() ?? string.Empty))
                merged.Add(arg!);
        }

        foreach (var arg in child)
        {
            if (seen.Add(arg?.ToString() ?? string.Empty))
                merged.Add(arg!);
        }

        return merged;
    }

    private static void EnsureOldVersionIconsExist(string gameDirectory)
    {
        try
        {
            var iconsDir = Path.Combine(gameDirectory, "icons");

            var icon16Path = Path.Combine(iconsDir, "icon_16x16.png");
            var icon32Path = Path.Combine(iconsDir, "icon_32x32.png");

            if (File.Exists(icon16Path) && File.Exists(icon32Path))
            {
                return;
            }

            Directory.CreateDirectory(iconsDir);

            if (!File.Exists(icon16Path))
            {
                CreateMinimalTransparentPng(icon16Path);
            }

            if (!File.Exists(icon32Path))
            {
                CreateMinimalTransparentPng(icon32Path);
            }
        }
        catch
        {
        }
    }

    // D2: 写最小 PNG 字节（透明）
    private static void CreateMinimalTransparentPng(string filePath)
    {
        // 1x1 透明 PNG
        // iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+X7iQAAAAASUVORK5CYII=
        var pngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+X7iQAAAAASUVORK5CYII=");

        File.WriteAllBytes(filePath, pngBytes);
    }

    private static string GetShortPath(string longPath)
    {
        if (string.IsNullOrEmpty(longPath))
            return longPath;

        if (!OperatingSystem.IsWindows() || !File.Exists(longPath))
            return longPath;

        try
        {
            var shortPath = new StringBuilder(1024);
            uint result = GetShortPathName(longPath, shortPath, shortPath.Capacity);

            if (result == 0 || result > shortPath.Capacity)
            {
                return longPath;
            }

            return shortPath.ToString();
        }
        catch
        {
            return longPath;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static extern uint GetShortPathName(
        string lpszLongPath,
        StringBuilder lpszShortPath,
        int cchBuffer);
}

/// <summary>
/// 游戏完整性检查结果（调用级上下文，避免静态可变状态并发竞争）
/// </summary>
public sealed class GameIntegrityResult
{
    public bool HasIssue { get; init; }

    public List<string> MissingLibraries { get; init; } = [];

    public List<string> MissingOptionalLibraries { get; init; } = [];

    public string ErrorMessage { get; init; } = "";
}

/// <summary>
/// 游戏启动结果（调用级上下文）
/// </summary>
public sealed class GameLaunchResult
{
    public bool Success { get; init; }

    public string ErrorMessage { get; init; } = "";
}

/// <summary>
/// 正在运行的游戏进程快照
/// </summary>
public sealed class GameRunInfo
{
    public string VersionId { get; init; } = "";

    public string McVersion { get; init; } = "";

    public int ProcessId { get; init; }

    public DateTime StartedAt { get; init; }
}
