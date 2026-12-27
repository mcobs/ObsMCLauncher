using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins.Events;
using ObsMCLauncher.Core.Services.Crash;
using ObsMCLauncher.Core.Services.ModUpdate;
using ObsMCLauncher.Core.Services.PlayStats;
using ObsMCLauncher.Core.Services.WorldBackup;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Plugins;

public class PluginContext : IPluginContext
{
    private readonly string _pluginId;
    private readonly string _pluginDataDir;

    private static readonly Dictionary<string, List<(string pluginId, Action<object?> handler)>> _eventHandlers = new();
    private static readonly object _eventHandlersLock = new();

    private static readonly Dictionary<string, Action<object?>> _pluginCommands = new();
    private static readonly object _pluginCommandsLock = new();

    /// <summary>启动钩子表：key = $"{pluginId}.{hookId}"，value = (phase, handler)</summary>
    private static readonly Dictionary<string, (GameLaunchPhase phase, Action<GameLaunchHookContext> handler)> _launchHooks = new();
    private static readonly object _launchHooksLock = new();

    /// <summary>异步启动钩子表：key = $"{pluginId}.{hookId}"，value = (phase, handler)</summary>
    private static readonly Dictionary<string, (GameLaunchPhase phase, Func<GameLaunchHookContext, Task> handler)> _asyncLaunchHooks = new();
    private static readonly object _asyncLaunchHooksLock = new();

    /// <summary>启动步骤表：key = $"{pluginId}.{stepId}"，value = 步骤定义</summary>
    private static readonly Dictionary<string, PluginLaunchStep> _launchSteps = new();
    private static readonly object _launchStepsLock = new();

    public static Action<string, string, string, string?, object?>? OnTabRegistered { get; set; }

    public static Action<string, string, string, object?, object?>? OnTabRegisteredWithContent { get; set; }

    public static Action<string, string>? OnTabUnregistered { get; set; }

    public static Action<string, string, string, string?, string?, object?, HomeCardSize>? OnHomeCardRegistered { get; set; }

    public static Action<string>? OnHomeCardUnregistered { get; set; }

    public static Func<string, string, string, int?, string>? OnShowNotification { get; set; }

    public static Action<string, string, double?>? OnUpdateNotification { get; set; }

    public static Action<string>? OnCloseNotification { get; set; }

    /// <summary>日志写入回调（由 Desktop 层注入 DebugLogger）；参数：pluginId, level, message</summary>
    public static Action<string, PluginLogLevel, string>? OnLogMessage { get; set; }

    /// <summary>获取已安装版本列表回调；参数：pluginId，返回版本信息列表</summary>
    public static Func<string, IReadOnlyList<PluginVersionInfo>>? OnGetInstalledVersions { get; set; }

    /// <summary>获取当前账户回调；返回 null 表示未选中账户</summary>
    public static Func<PluginAccountInfo?>? OnGetCurrentAccount { get; set; }

    /// <summary>获取全部账户回调（只读快照，不含令牌）</summary>
    public static Func<IReadOnlyList<PluginAccountInfo>>? OnGetAccounts { get; set; }

    /// <summary>获取全部下载任务回调（只读快照）</summary>
    public static Func<IReadOnlyList<PluginDownloadTaskStatus>>? OnGetDownloadTasks { get; set; }

    /// <summary>提交下载请求回调；返回任务ID，空字符串表示被拒绝</summary>
    public static Func<string, PluginDownloadRequest, string>? OnRequestDownload { get; set; }

    /// <summary>打开外部链接回调；返回是否成功</summary>
    public static Func<string, bool>? OnOpenUrl { get; set; }

    /// <summary>跳转到内部页面回调；参数为目标页面标识</summary>
    public static Action<string>? OnNavigateTo { get; set; }

    /// <summary>查询下载任务状态回调；任务不存在返回 null</summary>
    public static Func<string, PluginDownloadTaskStatus?>? OnGetDownloadTaskStatus { get; set; }

    // ===== 崩溃 / 桌面层扩展回调（由 Desktop 层注入；未注入时相关 API 退化为安全默认值）=====

    /// <summary>
    /// 取"用户当前正在看的崩溃上下文"回调（崩溃弹窗 / 崩溃分析页）。
    /// 返回 null 表示当前没有崩溃上下文。
    /// </summary>
    public static Func<PluginSlotContext?>? OnGetActiveCrashContext { get; set; }

    /// <summary>
    /// 取槽位宿主容器回调；参数为 slotId，返回桌面层的 Avalonia Panel。
    /// 槽位当前未挂载时返回 null（页面没打开）。
    /// </summary>
    public static Func<string, object?>? OnGetSlotHost { get; set; }

    /// <summary>
    /// 把回调调度到 UI 线程执行（Desktop 注入）。
    /// 未注入时 <see cref="RunOnUiThread"/> 直接同步执行。
    /// </summary>
    public static Action<Action>? OnRunOnUiThread { get; set; }

    /// <summary>
    /// 取 UI 根（主窗口）回调。
    /// 插件拿到后可以自己遍历视觉树、往任意容器增删控件——这是"不受槽位限制"的那条路。
    /// </summary>
    public static Func<object?>? OnGetUiRoot { get; set; }

    /// <summary>按控件名查找控件回调；找不到返回 null</summary>
    public static Func<string, object?>? OnFindControlByName { get; set; }

    // ===== 主界面就绪状态 =====

    /// <summary>主界面是否已就绪（由桌面层通过 <see cref="NotifyUiReady"/> 置位，只置一次）</summary>
    private static bool _hasUiReady;
    private static readonly object _uiReadyLock = new();

    /// <summary>
    /// 主界面是否已经就绪（主窗口已打开、首页已进入视觉树）。
    /// 进程级状态：就绪后不会退回 false。<see cref="IPluginContext.IsUiReady"/> 读的就是它。
    /// </summary>
    public static bool HasUiReady
    {
        get { lock (_uiReadyLock) { return _hasUiReady; } }
    }

    /// <summary>
    /// 由桌面层在**主窗口已打开、首页已导航**之后调用一次：置位就绪状态 + 广播
    /// <see cref="IPluginContext.EventNames.UiReady"/>。
    ///
    /// 幂等：重复调用（窗口重开、页面重新导航）只有第一次会广播，但每次都会把状态置位，
    /// 所以调用方不需要自己做"只调一次"的守卫。
    /// 必须在 UI 线程调用——事件处理器会直接拿到窗口并遍历视觉树。
    /// </summary>
    /// <param name="root">UI 根（Avalonia Window），作为事件数据下发；可为 null（无 UI 宿主）</param>
    public static void NotifyUiReady(object? root)
    {
        lock (_uiReadyLock)
        {
            if (_hasUiReady) return;
            _hasUiReady = true;
        }

        DebugLogger.Info("Plugin", $"主界面就绪，广播 {IPluginContext.EventNames.UiReady}，root={root?.GetType().Name ?? "null"}");
        TriggerGlobalEvent(IPluginContext.EventNames.UiReady, new PluginUiReadyEventArgs { Root = root });
    }

    public PluginContext(string pluginId)
    {
        _pluginId = pluginId;
        _pluginDataDir = GetPluginDataDirectory(pluginId);
    }

    /// <summary>
    /// 插件数据目录根：<c>&lt;启动器基础目录&gt;/OMCL/config/plugins</c>。
    /// 1.1.2 之前数据目录与插件安装目录（OMCL/plugins/{id}）重合，导致"更新插件"必然
    /// 连带删掉用户配置；现分离到 config 下，插件目录只保留插件本体。
    /// </summary>
    public static string GetPluginDataRoot() =>
        Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "config", "plugins");

    /// <summary>某个插件的数据目录（插件配置与自建数据的存放处）</summary>
    public static string GetPluginDataDirectory(string pluginId) =>
        Path.Combine(GetPluginDataRoot(), pluginId);

    public string LauncherVersion => VersionInfo.Version;

    public string PluginDataDirectory => _pluginDataDir;

    public string LauncherBaseDirectory => VersionInfo.GetAppBaseDirectory();

    public string LauncherDataDirectory => Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL");

    public string GameDirectory => LauncherConfig.Load().GameDirectory;

    public void RegisterTab(string title, string tabId, string? icon = null, object? payload = null)
    {
        OnTabRegistered?.Invoke(_pluginId, title, tabId, icon, payload);
    }

    public void RegisterTab(string title, string tabId, object? customContent, string? icon = null, object? payload = null)
    {
        OnTabRegisteredWithContent?.Invoke(_pluginId, title, tabId, customContent, payload);
    }

    public void UnregisterTab(string tabId)
    {
        OnTabUnregistered?.Invoke(_pluginId, tabId);
    }

    public void SubscribeEvent(string eventName, Action<object?> handler)
    {
        if (string.IsNullOrEmpty(eventName) || handler == null) return;
        lock (_eventHandlersLock)
        {
            if (!_eventHandlers.TryGetValue(eventName, out var list))
            {
                list = new List<(string, Action<object?>)>();
                _eventHandlers[eventName] = list;
            }
            list.Add((_pluginId, handler));
        }
    }

    public void UnsubscribeEvent(string eventName, Action<object?> handler)
    {
        if (string.IsNullOrEmpty(eventName) || handler == null) return;
        lock (_eventHandlersLock)
        {
            if (_eventHandlers.TryGetValue(eventName, out var list))
            {
                list.RemoveAll(e => e.pluginId == _pluginId && e.handler == handler);
                if (list.Count == 0)
                {
                    _eventHandlers.Remove(eventName);
                }
            }
        }
    }

    public void PublishEvent(string eventName, object? eventData)
    {
        List<Action<object?>>? handlers = null;
        lock (_eventHandlersLock)
        {
            if (_eventHandlers.TryGetValue(eventName, out var list))
            {
                handlers = list.Select(e => e.handler).ToList();
            }
        }

        if (handlers == null) return;
        foreach (var handler in handlers)
        {
            try
            {
                handler(eventData);
            }
            catch (Exception ex)
            {
                DebugLogger.Error("PluginContext", $"事件处理器异常: {ex.Message}");
            }
        }
    }

    public void RegisterHomeCard(
        string cardId,
        string title,
        string description,
        string? icon = null,
        string? commandId = null,
        object? payload = null)
    {
        RegisterHomeCard(cardId, title, description, icon, commandId, payload, HomeCardSize.Medium);
    }

    public void RegisterHomeCard(
        string cardId,
        string title,
        string description,
        string? icon,
        string? commandId,
        object? payload,
        HomeCardSize defaultSize)
    {
        var fullCardId = $"{_pluginId}.{cardId}";
        OnHomeCardRegistered?.Invoke(fullCardId, title, description, icon, commandId, payload, defaultSize);
    }

    public void UnregisterHomeCard(string cardId)
    {
        var fullCardId = $"{_pluginId}.{cardId}";
        OnHomeCardUnregistered?.Invoke(fullCardId);
    }

    public string ShowNotification(string title, string message, string type = "info", int? durationSeconds = null)
    {
        return OnShowNotification?.Invoke(title, message, type, durationSeconds) ?? string.Empty;
    }

    public void UpdateNotification(string notificationId, string message, double? progress = null)
    {
        OnUpdateNotification?.Invoke(notificationId, message, progress);
    }

    public void CloseNotification(string notificationId)
    {
        OnCloseNotification?.Invoke(notificationId);
    }

    public void RegisterCommand(string commandId, Action<object?> handler)
    {
        var fullCommandId = $"{_pluginId}.{commandId}";
        lock (_pluginCommandsLock)
        {
            _pluginCommands[fullCommandId] = handler;
        }
    }

    public void UnregisterCommand(string commandId)
    {
        var fullCommandId = $"{_pluginId}.{commandId}";
        lock (_pluginCommandsLock)
        {
            _pluginCommands.Remove(fullCommandId);
        }
    }

    public void LogMessage(PluginLogLevel level, string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        try
        {
            OnLogMessage?.Invoke(_pluginId, level, message);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件日志回调异常: {ex.Message}");
        }
    }

    public IReadOnlyList<PluginVersionInfo> GetInstalledVersions()
    {
        try
        {
            return OnGetInstalledVersions?.Invoke(_pluginId) ?? Array.Empty<PluginVersionInfo>();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取已安装版本列表异常: {ex.Message}");
            return Array.Empty<PluginVersionInfo>();
        }
    }

    public PluginAccountInfo? GetCurrentAccount()
    {
        try
        {
            return OnGetCurrentAccount?.Invoke();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取当前账户异常: {ex.Message}");
            return null;
        }
    }

    public IReadOnlyList<PluginAccountInfo> GetAccounts()
    {
        try
        {
            return OnGetAccounts?.Invoke() ?? Array.Empty<PluginAccountInfo>();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取账户列表异常: {ex.Message}");
            return Array.Empty<PluginAccountInfo>();
        }
    }

    public PluginVersionInfo? GetSelectedVersion()
    {
        try
        {
            var config = ConfigProvider();
            var versionId = config.SelectedVersion;
            if (string.IsNullOrWhiteSpace(versionId)) return null;

            var versionDir = Path.Combine(config.GameDirectory, "versions", versionId);
            var jsonPath = Path.Combine(versionDir, versionId + ".json");
            if (!File.Exists(jsonPath)) return null;

            var jsonContent = File.ReadAllText(jsonPath);
            var lastPlayed = Directory.GetLastAccessTime(versionDir);

            return new PluginVersionInfo
            {
                VersionId = versionId,
                McVersion = ReadVersionJsonId(jsonContent) ?? versionId,
                LoaderType = NormalizeLoaderType(Services.Minecraft.LocalVersionService.DetectLoaderType(jsonContent)),
                VersionDirectory = versionDir,
                LastPlayed = lastPlayed > DateTime.MinValue ? lastPlayed : null
            };
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取选中版本异常: {ex.Message}");
            return null;
        }
    }

    public PluginGameStatus GetGameStatus()
    {
        try
        {
            var running = Services.GameLauncher.GetRunningGame();
            if (running == null) return new PluginGameStatus();

            return new PluginGameStatus
            {
                IsRunning = true,
                VersionId = running.VersionId,
                McVersion = running.McVersion,
                ProcessId = running.ProcessId,
                StartedAt = running.StartedAt
            };
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取游戏状态异常: {ex.Message}");
            return new PluginGameStatus();
        }
    }

    public PluginLaunchSettings GetLaunchSettings()
    {
        try
        {
            var config = ConfigProvider();
            return new PluginLaunchSettings
            {
                MaxMemoryMb = config.MaxMemory,
                MinMemoryMb = config.MinMemory,
                JvmArguments = config.JvmArguments,
                JavaPath = config.GetActualJavaPath(),
                GameDirectory = config.GameDirectory,
                CloseAfterLaunch = config.CloseAfterLaunch
            };
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取启动设置异常: {ex.Message}");
            return new PluginLaunchSettings();
        }
    }

    public string GetVersionRunDirectory(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return string.Empty;

        try
        {
            return ConfigProvider().GetRunDirectory(versionId);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取版本运行目录异常: {ex.Message}");
            return string.Empty;
        }
    }

    public PluginProxySettings GetProxySettings()
    {
        try
        {
            var config = ConfigProvider();
            return new PluginProxySettings
            {
                Mode = config.ProxyMode switch
                {
                    ProxyMode.Direct => "Direct",
                    ProxyMode.Custom => "Custom",
                    _ => "System"
                },
                Type = config.ProxyType == ProxyType.Socks5 ? "Socks5" : "Http",
                Host = (config.ProxyHost ?? string.Empty).Trim(),
                Port = config.ProxyPort
            };
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取代理设置异常: {ex.Message}");
            return new PluginProxySettings();
        }
    }

    // ==================== 版本内容 API（选中版本） ====================
    // 与崩溃 API 一样全在 Core 内完成：只读配置 + 扫描目录，不依赖桌面层接线，可无 UI 单测。
    // 都是同步 IO（模组首次扫描会解压 jar），插件应自行放到后台线程调用，避免卡住 UI。

    /// <summary>取选中版本及其运行目录；未选中版本或版本已被删除时 version 为 null</summary>
    private (PluginVersionInfo? version, string runDir) ResolveSelectedVersionContext()
    {
        var version = GetSelectedVersion();
        if (version == null) return (null, string.Empty);

        return (version, ConfigProvider().GetRunDirectory(version.VersionId));
    }

    public IReadOnlyList<PluginModInfo> GetMods()
    {
        try
        {
            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return Array.Empty<PluginModInfo>();

            var iconCacheDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "mod_icons");
            var scanned = Services.LocalModScanner.Scan(Path.Combine(runDir, "mods"), iconCacheDir);

            return scanned.Select(item =>
            {
                var meta = item.Metadata;
                var fallbackName = item.IsEnabled
                    ? Path.GetFileNameWithoutExtension(item.FileName)
                    : item.FileName;

                return new PluginModInfo
                {
                    ModId = meta?.ModId ?? string.Empty,
                    Name = string.IsNullOrWhiteSpace(meta?.Name) ? fallbackName : meta!.Name,
                    Version = meta?.Version ?? string.Empty,
                    Loader = string.IsNullOrWhiteSpace(meta?.Loader) ? version.LoaderType : meta!.Loader,
                    FileName = item.FileName,
                    FilePath = item.FilePath,
                    SizeBytes = item.Size,
                    IsEnabled = item.IsEnabled,
                    IconPath = item.IconCachePath
                };
            }).ToList();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取模组列表失败: {ex.Message}");
            return Array.Empty<PluginModInfo>();
        }
    }

    public IReadOnlyList<PluginWorldInfo> GetWorlds()
    {
        try
        {
            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return Array.Empty<PluginWorldInfo>();

            var savesDir = Path.Combine(runDir, "saves");
            if (!Directory.Exists(savesDir)) return Array.Empty<PluginWorldInfo>();

            var worlds = new List<PluginWorldInfo>();
            foreach (var dir in Directory.GetDirectories(savesDir))
            {
                try
                {
                    var levelDat = Path.Combine(dir, "level.dat");
                    if (!File.Exists(levelDat)) continue;

                    var iconFile = Path.Combine(dir, "icon.png");
                    worlds.Add(new PluginWorldInfo
                    {
                        Name = Path.GetFileName(dir),
                        Path = dir,
                        GameVersion = Services.NbtReader.ReadWorldVersionFromLevelDat(levelDat),
                        SizeBytes = CalculateDirectorySize(dir),
                        CreationTime = Directory.GetCreationTime(dir),
                        LastModified = Directory.GetLastWriteTime(dir),
                        IconPath = File.Exists(iconFile) ? iconFile : null
                    });
                }
                catch
                {
                    // 单个存档读不出来不影响整批
                }
            }

            return worlds;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取存档列表失败: {ex.Message}");
            return Array.Empty<PluginWorldInfo>();
        }
    }

    public IReadOnlyList<PluginResourcePackInfo> GetResourcePacks()
    {
        try
        {
            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return Array.Empty<PluginResourcePackInfo>();

            var iconCacheDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "resourcepack_icons");
            var list = new List<PluginResourcePackInfo>();

            foreach (var file in EnumeratePackFiles(Path.Combine(runDir, "resourcepacks")))
            {
                try
                {
                    var fileName = Path.GetFileName(file);
                    var enabled = !fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                    list.Add(new PluginResourcePackInfo
                    {
                        Name = enabled ? Path.GetFileNameWithoutExtension(fileName) : fileName,
                        FileName = fileName,
                        FilePath = file,
                        SizeBytes = new FileInfo(file).Length,
                        IsEnabled = enabled,
                        IconPath = ExtractPackIcon(file, iconCacheDir, ResourcePackIconDirs)
                    });
                }
                catch
                {
                    // 单个包失败不影响整批
                }
            }

            return list;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取材质包列表失败: {ex.Message}");
            return Array.Empty<PluginResourcePackInfo>();
        }
    }

    public IReadOnlyList<PluginShaderPackInfo> GetShaderPacks()
    {
        try
        {
            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return Array.Empty<PluginShaderPackInfo>();

            var iconCacheDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "shader_icons");
            var list = new List<PluginShaderPackInfo>();

            foreach (var file in EnumeratePackFiles(Path.Combine(runDir, "shaderpacks")))
            {
                try
                {
                    var fileName = Path.GetFileName(file);
                    var enabled = !fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                    list.Add(new PluginShaderPackInfo
                    {
                        Name = enabled ? Path.GetFileNameWithoutExtension(fileName) : fileName,
                        FileName = fileName,
                        FilePath = file,
                        SizeBytes = new FileInfo(file).Length,
                        IsEnabled = enabled,
                        IconPath = ExtractPackIcon(file, iconCacheDir, ShaderPackIconDirs)
                    });
                }
                catch
                {
                    // 单个包失败不影响整批
                }
            }

            return list;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取光影包列表失败: {ex.Message}");
            return Array.Empty<PluginShaderPackInfo>();
        }
    }

    /// <summary>列出包目录下的 .zip 与 .zip.disabled；目录不存在时返回空</summary>
    private static IEnumerable<string> EnumeratePackFiles(string dir)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.GetFiles(dir, "*.zip")
            .Concat(Directory.GetFiles(dir, "*.zip.disabled"));
    }

    /// <summary>包内图标条目名，按优先级尝试</summary>
    private static readonly string[] PackIconNames = { "pack.png", "logo.png", "icon.png" };

    private static readonly string[] ResourcePackIconDirs = { "" };

    private static readonly string[] ShaderPackIconDirs = { "", "shaders/", "textures/", "gui/" };

    /// <summary>
    /// 从材质包/光影包 zip 中提取图标到缓存目录，返回缓存路径；没有图标或读取失败返回 null。
    /// 缓存文件比源文件新就直接复用，并且与桌面层的材质包/光影页用的是同一套缓存目录与命名，
    /// 因此这里不会让同一个包被重复解压。
    /// </summary>
    private static string? ExtractPackIcon(string zipPath, string iconCacheDir, string[] searchDirs)
    {
        try
        {
            var iconPath = Path.Combine(iconCacheDir, $"{StableHash(zipPath)}.png");
            if (File.Exists(iconPath) &&
                File.GetLastWriteTimeUtc(iconPath) >= File.GetLastWriteTimeUtc(zipPath))
            {
                return iconPath;
            }

            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var dir in searchDirs)
            {
                foreach (var name in PackIconNames)
                {
                    var entry = archive.GetEntry(dir + name);
                    if (entry == null) continue;

                    Directory.CreateDirectory(iconCacheDir);
                    entry.ExtractToFile(iconPath, true);
                    return iconPath;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    /// <summary>图标缓存文件名用的稳定哈希（与桌面层一致：SHA256 前 4 字节，避免 GetHashCode 跨进程随机化）</summary>
    private static string StableHash(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
    }

    /// <summary>递归统计目录占用空间，失败的部分跳过</summary>
    private static long CalculateDirectorySize(string dirPath)
    {
        long size = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                try { size += new FileInfo(file).Length; }
                catch { }
            }
        }
        catch { }
        return size;
    }

    public IReadOnlyList<PluginDownloadTaskStatus> GetDownloadTasks()
    {
        try
        {
            return OnGetDownloadTasks?.Invoke() ?? Array.Empty<PluginDownloadTaskStatus>();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取下载任务列表异常: {ex.Message}");
            return Array.Empty<PluginDownloadTaskStatus>();
        }
    }

    /// <summary>读版本 JSON 里的实际版本号（id 字段）；解析不出来时返回 null，由调用方退回文件夹名</summary>
    private static string? ReadVersionJsonId(string jsonContent)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            if (doc.RootElement.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
            {
                var value = idProp.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
        catch
        {
            // 版本 JSON 损坏时不算致命，退回文件夹名
        }

        return null;
    }

    /// <summary>加载器名称统一成小写标识，未知一律按原版处理（与 GetInstalledVersions 的取值保持一致）</summary>
    private static string NormalizeLoaderType(string? loader)
    {
        if (string.IsNullOrWhiteSpace(loader)) return "vanilla";
        var normalized = loader.Trim().ToLowerInvariant();
        return normalized switch
        {
            "forge" or "fabric" or "quilt" or "neoforge" or "optifine" => normalized,
            _ => "vanilla"
        };
    }

    public void RegisterGameLaunchHook(string hookId, GameLaunchPhase phase, Action<GameLaunchHookContext> handler)
    {
        if (string.IsNullOrEmpty(hookId) || handler == null) return;
        var fullId = $"{_pluginId}.{hookId}";
        lock (_launchHooksLock)
        {
            _launchHooks[fullId] = (phase, handler);
        }
    }

    public void UnregisterGameLaunchHook(string hookId)
    {
        if (string.IsNullOrEmpty(hookId)) return;
        var fullId = $"{_pluginId}.{hookId}";
        lock (_launchHooksLock)
        {
            _launchHooks.Remove(fullId);
        }
    }

    public void RegisterLaunchStep(PluginLaunchStep step)
    {
        if (step == null || string.IsNullOrEmpty(step.StepId)) return;
        var fullId = $"{_pluginId}.{step.StepId}";
        lock (_launchStepsLock)
        {
            _launchSteps[fullId] = step;
        }
    }

    public void UnregisterLaunchStep(string stepId)
    {
        if (string.IsNullOrEmpty(stepId)) return;
        var fullId = $"{_pluginId}.{stepId}";
        lock (_launchStepsLock)
        {
            _launchSteps.Remove(fullId);
        }
    }

    public PluginLaunchOptions? GetLaunchOptions(string versionId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(versionId)) return null;

            var versionDir = Path.Combine(ConfigProvider().GameDirectory, "versions", versionId);
            if (!File.Exists(Path.Combine(versionDir, $"{versionId}.json"))) return null;

            var data = Services.VersionInitService.Load(versionDir);
            return new PluginLaunchOptions
            {
                QuickPlayMode = string.IsNullOrWhiteSpace(data.QuickPlayMode) ? "none" : data.QuickPlayMode,
                ServerAddress = data.LaunchServerAddress ?? string.Empty,
                ServerPort = data.LaunchServerPort <= 0 ? 25565 : data.LaunchServerPort,
                WorldName = data.LaunchWorldName ?? string.Empty,
                WindowMode = string.IsNullOrWhiteSpace(data.WindowMode) ? "default" : data.WindowMode,
                Width = data.WindowWidth,
                Height = data.WindowHeight,
                ExtraGameArguments = data.ExtraGameArguments ?? string.Empty
            };
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"获取版本启动参数异常: {ex.Message}");
            return null;
        }
    }

    // ==================== Mod 更新 API ====================
    // 与版本内容 API 一样全在 Core 内完成（哈希 / 查询 / 下载 / 替换），不依赖桌面层接线。

    public async Task<IReadOnlyList<PluginModUpdateInfo>> CheckModUpdatesAsync(
        bool includePrerelease = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await CheckModUpdatesCoreAsync(includePrerelease, cancellationToken).ConfigureAwait(false);
            return result == null ? Array.Empty<PluginModUpdateInfo>() : PluginModUpdateMapper.ToPluginUpdates(result.Items);
        }
        catch (OperationCanceledException)
        {
            return Array.Empty<PluginModUpdateInfo>();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 检查 Mod 更新失败: {ex.Message}");
            return Array.Empty<PluginModUpdateInfo>();
        }
    }

    public async Task<PluginModUpdateResult?> UpdateModAsync(
        string fileName,
        bool includePrerelease = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;

            var result = await CheckModUpdatesCoreAsync(includePrerelease, cancellationToken).ConfigureAwait(false);
            if (result == null) return null;

            var item = result.Items.FirstOrDefault(i =>
                i.Status == ModUpdateStatus.UpdateAvailable
                && string.Equals(i.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            if (item == null) return null;

            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return null;

            var applyResult = await ModUpdateServiceFactory()
                .ApplyUpdateAsync(version.VersionId, Path.Combine(runDir, "mods"), item, cancellationToken)
                .ConfigureAwait(false);

            TriggerGlobalEvent(IPluginContext.EventNames.ModUpdated,
                PluginModUpdateMapper.ToUpdatedEvent(version.VersionId, item, applyResult));

            return PluginModUpdateMapper.ToPluginResult(item, applyResult);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 更新 Mod 失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>检查选中版本的 Mod 更新并广播 <c>ModUpdatesChecked</c>；未选中版本时返回 null。</summary>
    private async Task<ModUpdateCheckResult?> CheckModUpdatesCoreAsync(bool includePrerelease, CancellationToken cancellationToken)
    {
        var (version, runDir) = ResolveSelectedVersionContext();
        if (version == null) return null;

        var (mcVersion, loaderType) = ResolveMinecraftAndLoader(version);
        var request = new ModUpdateCheckRequest
        {
            VersionId = version.VersionId,
            ModsDirectory = Path.Combine(runDir, "mods"),
            MinecraftVersion = mcVersion,
            LoaderType = loaderType,
            IncludePrerelease = includePrerelease
        };

        var result = await ModUpdateServiceFactory().CheckUpdatesAsync(request, cancellationToken).ConfigureAwait(false);
        TriggerGlobalEvent(IPluginContext.EventNames.ModUpdatesChecked, PluginModUpdateMapper.ToCheckedEvent(result));
        return result;
    }

    // ==================== 存档备份 API ====================

    public IReadOnlyList<PluginWorldBackupInfo> GetWorldBackups(string worldName)
    {
        try
        {
            var (version, _) = ResolveSelectedVersionContext();
            if (version == null || string.IsNullOrWhiteSpace(worldName)) return Array.Empty<PluginWorldBackupInfo>();

            return WorldBackupServiceFactory()
                .GetBackups(version.VersionId, worldName)
                .Select(PluginWorldBackupMapper.ToPlugin)
                .ToList();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取存档备份列表失败: {ex.Message}");
            return Array.Empty<PluginWorldBackupInfo>();
        }
    }

    public async Task<PluginWorldBackupResult?> BackupWorldAsync(
        string worldName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(worldName)) return null;

            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return null;

            var worldPath = Path.Combine(runDir, "saves", worldName);
            if (!Directory.Exists(worldPath) || !File.Exists(Path.Combine(worldPath, "level.dat")))
                return null;

            var result = await WorldBackupServiceFactory()
                .CreateBackupAsync(version.VersionId, worldName, worldPath, cancellationToken)
                .ConfigureAwait(false);

            TriggerGlobalEvent(IPluginContext.EventNames.WorldBackupCreated,
                PluginWorldBackupMapper.ToCreatedEvent(version.VersionId, worldName, result));

            return PluginWorldBackupMapper.ToResult(result);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 备份存档失败: {ex.Message}");
            return null;
        }
    }

    public async Task<PluginWorldBackupResult?> RestoreWorldBackupAsync(
        string worldName,
        string backupFileName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(worldName) || string.IsNullOrWhiteSpace(backupFileName)) return null;
            // 只接受纯文件名，不允许带路径
            if (backupFileName.IndexOfAny(new[] { '/', '\\' }) >= 0) return null;

            var (version, runDir) = ResolveSelectedVersionContext();
            if (version == null) return null;

            var service = WorldBackupServiceFactory();
            var backup = service.GetBackups(version.VersionId, worldName)
                .FirstOrDefault(b => string.Equals(b.FileName, backupFileName, StringComparison.OrdinalIgnoreCase));
            if (backup == null) return null;

            var savesDir = Path.Combine(runDir, "saves");
            var result = await service
                .RestoreAsync(version.VersionId, worldName, savesDir, backup.FilePath, backupCurrent: true, cancellationToken)
                .ConfigureAwait(false);

            TriggerGlobalEvent(IPluginContext.EventNames.WorldBackupRestored,
                PluginWorldBackupMapper.ToRestoredEvent(version.VersionId, worldName, backup.FileName, result));

            return PluginWorldBackupMapper.ToResult(result);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 还原存档备份失败: {ex.Message}");
            return null;
        }
    }

    // ==================== 实例克隆 / 重命名 API ====================

    public async Task<PluginVersionOperationResult> CloneVersionAsync(
        string versionId,
        string newVersionName,
        bool includeRunData = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await VersionOperationServiceFactory()
                .CloneAsync(versionId ?? "", newVersionName ?? "", includeRunData, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return ToPluginVersionResult(result);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 克隆版本失败: {ex.Message}");
            return new PluginVersionOperationResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                SourceVersionId = versionId ?? "",
                NewVersionId = newVersionName ?? ""
            };
        }
    }

    public async Task<PluginVersionOperationResult> RenameVersionAsync(
        string versionId,
        string newVersionName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await VersionOperationServiceFactory()
                .RenameAsync(versionId ?? "", newVersionName ?? "", cancellationToken)
                .ConfigureAwait(false);
            return ToPluginVersionResult(result);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 重命名版本失败: {ex.Message}");
            return new PluginVersionOperationResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                SourceVersionId = versionId ?? "",
                NewVersionId = newVersionName ?? ""
            };
        }
    }

    // ==================== 游玩统计 API ====================

    public PluginPlayStatsSummary GetPlayStats()
    {
        try
        {
            return PluginPlayStatsMapper.ToPlugin(PlayStatsServiceFactory().GetSummary());
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取游玩统计失败: {ex.Message}");
            return new PluginPlayStatsSummary();
        }
    }

    public IReadOnlyList<PluginPlaySessionInfo> GetPlaySessions(string? versionId = null, int limit = 0)
    {
        try
        {
            return PlayStatsServiceFactory()
                .GetSessions(versionId, limit)
                .Select(PluginPlayStatsMapper.ToPlugin)
                .ToList();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取游玩记录失败: {ex.Message}");
            return Array.Empty<PluginPlaySessionInfo>();
        }
    }

    private static PluginVersionOperationResult ToPluginVersionResult(VersionOperationResult result) => new()
    {
        Success = result.Success,
        ErrorMessage = result.ErrorMessage,
        SourceVersionId = result.SourceVersionId,
        NewVersionId = result.NewVersionId,
        SelectedVersionChanged = result.SelectedVersionChanged
    };

    /// <summary>
    /// 取该实例真正的 Minecraft 版本与加载器：版本 JSON 的 id 对 Fabric / Forge 衍生版本
    /// 可能是加载器自己的名字，用整合包导出同款解析器兜底。
    /// </summary>
    private static (string McVersion, string? LoaderType) ResolveMinecraftAndLoader(PluginVersionInfo version)
    {
        try
        {
            var info = Services.Modpack.ModpackLoaderResolver.Resolve(version.VersionDirectory, version.VersionId);
            var mcVersion = string.IsNullOrWhiteSpace(info.MinecraftVersion) ? version.McVersion : info.MinecraftVersion;
            var loaderType = string.IsNullOrWhiteSpace(info.LoaderType) ? version.LoaderType : info.LoaderType;
            return (mcVersion, loaderType);
        }
        catch
        {
            return (version.McVersion, version.LoaderType);
        }
    }

    public string RequestDownload(PluginDownloadRequest request)
    {
        if (request == null) return string.Empty;
        if (string.IsNullOrWhiteSpace(request.Url)) return string.Empty;
        if (string.IsNullOrWhiteSpace(request.FileName)) return string.Empty;
        if (string.IsNullOrWhiteSpace(request.TargetDirectory)) return string.Empty;

        // 仅允许 http/https 协议，避免 file:/// 等敏感协议
        if (!request.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !request.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        // 拒绝文件名包含路径分隔符（防止路径遍历）
        if (request.FileName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
        {
            return string.Empty;
        }

        try
        {
            return OnRequestDownload?.Invoke(_pluginId, request) ?? string.Empty;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"提交下载请求异常: {ex.Message}");
            return string.Empty;
        }
    }

    public PluginDownloadTaskStatus? GetDownloadTaskStatus(string taskId)
    {
        try
        {
            return OnGetDownloadTaskStatus?.Invoke(taskId);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"查询下载任务状态异常: {ex.Message}");
            return null;
        }
    }

    public T? GetConfig<T>()
    {
        try
        {
            var path = GetConfigPath();
            if (!File.Exists(path)) return default;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"读取插件配置异常: {ex.Message}");
            return default;
        }
    }

    public void SaveConfig<T>(T config)
    {
        try
        {
            Directory.CreateDirectory(_pluginDataDir);
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(GetConfigPath(), json);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"保存插件配置异常: {ex.Message}");
        }
    }

    public bool OpenUrl(string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            // 仅允许 http/https，避免打开本地或危险协议
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return OnOpenUrl?.Invoke(url) ?? false;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"打开链接异常: {ex.Message}");
            return false;
        }
    }

    public void NavigateTo(string page)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(page)) return;
            OnNavigateTo?.Invoke(page);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"导航异常: {ex.Message}");
        }
    }

    private string GetConfigPath() => Path.Combine(_pluginDataDir, "config.json");

    public void RegisterGameLaunchHookAsync(string hookId, GameLaunchPhase phase, Func<GameLaunchHookContext, Task> handler)
    {
        if (string.IsNullOrEmpty(hookId) || handler == null) return;
        var fullId = $"{_pluginId}.{hookId}";
        lock (_asyncLaunchHooksLock)
        {
            _asyncLaunchHooks[fullId] = (phase, handler);
        }
    }

    public void UnregisterGameLaunchHookAsync(string hookId)
    {
        if (string.IsNullOrEmpty(hookId)) return;
        var fullId = $"{_pluginId}.{hookId}";
        lock (_asyncLaunchHooksLock)
        {
            _asyncLaunchHooks.Remove(fullId);
        }
        // 同名的同步钩子一并移除，避免残留
        UnregisterGameLaunchHook(hookId);
    }

    // ==================== API 版本 ====================

    // 跟启动器版本走，去掉预发布/构建后缀（1.1.0-beta.1 → "1.1.0"）：主版本递进才可能有破坏性变更
    public string ApiVersion => PluginApi.Version;

    // ==================== 崩溃数据 API ====================
    // 以下四个方法自身就能完成（扫描 / 分析 / 读取 / 脱敏都在 Core 内），
    // 不依赖桌面层接线，因此在无 UI 环境下也可用、可直接单测。

    /// <summary>游戏目录提供者（测试可注入临时目录；生产默认读配置）</summary>
    internal static Func<string> GameDirectoryProvider { get; set; } = () => LauncherConfig.Load().GameDirectory;

    /// <summary>配置提供者（测试可注入构造出的配置对象；生产默认读磁盘）</summary>
    internal static Func<LauncherConfig> ConfigProvider { get; set; } = LauncherConfig.Load;

    /// <summary>Mod 更新服务工厂（测试可注入使用假查询实现的 <see cref="ModUpdateService"/>）</summary>
    internal static Func<ModUpdateService> ModUpdateServiceFactory { get; set; } = () => new ModUpdateService();

    /// <summary>存档备份服务工厂（测试可注入指向临时备份目录的 <see cref="WorldBackupService"/>）</summary>
    internal static Func<WorldBackupService> WorldBackupServiceFactory { get; set; } = () => new WorldBackupService();

    /// <summary>实例克隆 / 重命名服务工厂（测试可注入临时游戏目录与配置保存器）</summary>
    internal static Func<Services.Minecraft.VersionOperationService> VersionOperationServiceFactory { get; set; } =
        () => new Services.Minecraft.VersionOperationService();

    /// <summary>游玩统计服务工厂（测试可注入指向临时文件的 <see cref="PlayStatsService"/>）</summary>
    internal static Func<PlayStatsService> PlayStatsServiceFactory { get; set; } = () => PlayStatsService.Instance;

    public IReadOnlyList<PluginCrashReportInfo> GetCrashReports(string? versionId = null)
    {
        try
        {
            var gameDirectory = GameDirectoryProvider();
            var reports = CrashReportScanner.Instance.GetCrashReports(gameDirectory, versionId);
            return reports.Select(r => PluginCrashMapper.ToPlugin(r)).ToList();
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 获取崩溃报告列表失败: {ex.Message}");
            return Array.Empty<PluginCrashReportInfo>();
        }
    }

    public PluginCrashAnalysis? AnalyzeCrashReport(string reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath) || !File.Exists(reportPath)) return null;

        try
        {
            var result = CrashReportAnalyzer.Instance.AnalyzeFile(reportPath);
            var dto = PluginCrashMapper.ToPlugin(result);
            dto.ReportPath = reportPath;
            return dto;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 分析崩溃报告失败（{reportPath}）: {ex.Message}");
            return null;
        }
    }

    public string? ReadCrashReportText(string reportPath, int maxChars = 200_000, bool sanitize = true)
    {
        if (string.IsNullOrWhiteSpace(reportPath) || !File.Exists(reportPath)) return null;

        try
        {
            const int hardLimitBytes = 2 * 1024 * 1024;
            maxChars = Math.Clamp(maxChars, 1_000, 2_000_000);

            using var stream = new FileStream(reportPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = (int)Math.Min(stream.Length, hardLimitBytes);
            var buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = stream.Read(buffer, read, length - read);
                if (n <= 0) break;
                read += n;
            }

            var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);

            // 先脱敏再截断：占位符（<token>）可能比原文长，先截后脱敏会让返回长度超过 maxChars
            if (sanitize)
            {
                text = CrashReportSanitizer.Sanitize(text);
            }
            if (text.Length > maxChars)
            {
                text = text[..maxChars];
            }

            return text;
        }
        catch (Exception ex)
        {
            DebugLogger.Error("PluginContext", $"插件 {_pluginId} 读取崩溃报告失败（{reportPath}）: {ex.Message}");
            return null;
        }
    }

    public string SanitizeCrashReportText(string text) => CrashReportSanitizer.Sanitize(text);

    public PluginSlotContext? GetActiveCrashContext() => OnGetActiveCrashContext?.Invoke();

    // ==================== 槽位 UI API ====================

    public bool AddSlotContent(string slotId, string itemId, object content, int order = 0) =>
        PluginSlotRegistry.AddSlotContent(slotId, _pluginId, itemId, content, order);

    public bool RemoveSlotContent(string slotId, string itemId) =>
        PluginSlotRegistry.RemoveSlotContent(slotId, _pluginId, itemId);

    public void ClearSlotContent(string slotId) => PluginSlotRegistry.ClearSlotContent(slotId, _pluginId);

    public IReadOnlyList<string> GetSlotIds() => PluginSlotRegistry.KnownSlots;

    public object? GetSlotHost(string slotId) => OnGetSlotHost?.Invoke(slotId);

    /// <summary>
    /// 主窗口（Avalonia Window）。插件可据此自行遍历/修改视觉树中的任意控件，
    /// 不受 <see cref="PluginSlotRegistry.KnownSlots"/> 限制。未接线（无 UI）时返回 null。
    /// </summary>
    public bool IsUiReady => HasUiReady;

    public object? GetUiRoot() => OnGetUiRoot?.Invoke();

    public object? TryFindControlByName(string name) =>
        string.IsNullOrWhiteSpace(name) ? null : OnFindControlByName?.Invoke(name);

    public void RunOnUiThread(Action action)
    {
        if (action is null) return;

        var handler = OnRunOnUiThread;
        if (handler != null)
        {
            handler(action);
            return;
        }

        // 未接线（例如无 UI 的宿主/测试）：直接执行，保证插件代码不会静默丢失
        action();
    }

    /// <summary>
    /// 执行插件注册的自定义命令
    /// </summary>
    /// <param name="fullCommandId">完整命令ID（pluginId.commandId）</param>
    /// <param name="payload">附加数据</param>
    /// <returns>是否找到并执行了命令</returns>
    public static bool ExecuteCommand(string fullCommandId, object? payload)
    {
        Action<object?>? handler = null;
        lock (_pluginCommandsLock)
        {
            if (_pluginCommands.TryGetValue(fullCommandId, out var h))
            {
                handler = h;
            }
        }

        if (handler != null)
        {
            try
            {
                handler(payload);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Error("PluginContext", $"命令执行异常 [{fullCommandId}]: {ex.Message}");
            }
        }
        return false;
    }

    /// <summary>
    /// 移除指定插件的所有命令（插件卸载时调用）
    /// </summary>
    /// <param name="pluginId">插件ID</param>
    public static void RemovePluginCommands(string pluginId)
    {
        var prefix = $"{pluginId}.";
        var keysToRemove = new List<string>();
        lock (_pluginCommandsLock)
        {
            foreach (var key in _pluginCommands.Keys)
            {
                if (key.StartsWith(prefix))
                    keysToRemove.Add(key);
            }
            foreach (var key in keysToRemove)
            {
                _pluginCommands.Remove(key);
            }
        }
    }

    /// <summary>
    /// 触发指定阶段的启动钩子。返回所有处理器合并后的最终上下文。
    /// </summary>
    /// <param name="phase">触发阶段</param>
    /// <param name="context">初始上下文（通常由启动器构造）</param>
    /// <returns>经过所有钩子处理后的上下文</returns>
    public static GameLaunchHookContext TriggerGameLaunchHooks(GameLaunchPhase phase, GameLaunchHookContext context)
    {
        if (context == null) return new GameLaunchHookContext();

        List<KeyValuePair<string, (GameLaunchPhase phase, Action<GameLaunchHookContext> handler)>> snapshot;
        lock (_launchHooksLock)
        {
            // 按 key 字典序触发，保证多次调用顺序稳定
            snapshot = _launchHooks.OrderBy(k => k.Key).ToList();
        }

        foreach (var kvp in snapshot)
        {
            if (kvp.Value.phase != phase) continue;
            try
            {
                kvp.Value.handler(context);
            }
            catch (Exception ex)
            {
                DebugLogger.Error("PluginContext", $"启动钩子异常 [{kvp.Key}] ({phase}): {ex.Message}");
            }

            // BeforeLaunch 阶段被某个钩子取消，则不再调用后续 BeforeLaunch 钩子
            if (phase == GameLaunchPhase.BeforeLaunch && context.CancelLaunch) break;
        }

        return context;
    }

    /// <summary>
    /// 触发指定阶段的启动钩子（先同步后异步，均按 key 字典序）。返回经过所有钩子处理后的最终上下文。
    /// </summary>
    public static async Task<GameLaunchHookContext> TriggerGameLaunchHooksAsync(GameLaunchPhase phase, GameLaunchHookContext context)
    {
        if (context == null) return new GameLaunchHookContext();

        // 先触发同步钩子
        TriggerGameLaunchHooks(phase, context);
        if (phase == GameLaunchPhase.BeforeLaunch && context.CancelLaunch) return context;

        List<KeyValuePair<string, (GameLaunchPhase phase, Func<GameLaunchHookContext, Task> handler)>> snapshot;
        lock (_asyncLaunchHooksLock)
        {
            snapshot = _asyncLaunchHooks.OrderBy(k => k.Key).ToList();
        }

        foreach (var kvp in snapshot)
        {
            if (kvp.Value.phase != phase) continue;
            try
            {
                await kvp.Value.handler(context).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DebugLogger.Error("PluginContext", $"异步启动钩子异常 [{kvp.Key}] ({phase}): {ex.Message}");
            }

            if (phase == GameLaunchPhase.BeforeLaunch && context.CancelLaunch) break;
        }

        return context;
    }
    public static int GetRegisteredHookCount()
    {
        lock (_launchHooksLock)
        {
            return _launchHooks.Count;
        }
    }

    /// <summary>
    /// 移除指定插件的所有启动钩子（插件卸载时调用）
    /// </summary>
    public static void RemovePluginLaunchHooks(string pluginId)
    {
        var prefix = $"{pluginId}.";
        List<string> keysToRemove;
        lock (_launchHooksLock)
        {
            keysToRemove = _launchHooks.Keys.Where(k => k.StartsWith(prefix)).ToList();
            foreach (var key in keysToRemove)
            {
                _launchHooks.Remove(key);
            }
        }
        lock (_asyncLaunchHooksLock)
        {
            keysToRemove = _asyncLaunchHooks.Keys.Where(k => k.StartsWith(prefix)).ToList();
            foreach (var key in keysToRemove)
            {
                _asyncLaunchHooks.Remove(key);
            }
        }
    }

    /// <summary>
    /// 移除指定插件的所有启动步骤（插件卸载时调用）
    /// </summary>
    public static void RemovePluginLaunchSteps(string pluginId)
    {
        var prefix = $"{pluginId}.";
        lock (_launchStepsLock)
        {
            var keysToRemove = _launchSteps.Keys.Where(k => k.StartsWith(prefix)).ToList();
            foreach (var key in keysToRemove)
            {
                _launchSteps.Remove(key);
            }
        }
    }

    /// <summary>
    /// 依次执行插件登记的启动步骤，按 key（{pluginId}.{stepId}）字典序。
    ///
    /// 所有步骤共占整个启动进度的一小段（由调用方决定换算），这里只负责算权重：
    /// 每个步骤分到的区间是 Weight / TotalWeight，步骤内百分比由插件自己上报。
    /// 步骤抛异常记 Failed，不中断启动；插件把 CancelLaunch 置 true 才中止。
    /// </summary>
    /// <param name="seed">种子上下文（版本信息等，会被复制给每个步骤）</param>
    /// <param name="onProgress">进度回调；没有登记任何步骤时一次都不会调用</param>
    public static async Task<LaunchStepResult> RunLaunchStepsAsync(PluginLaunchStepContext seed, Action<LaunchStepProgress>? onProgress)
    {
        var result = new LaunchStepResult();

        List<KeyValuePair<string, PluginLaunchStep>> snapshot;
        lock (_launchStepsLock)
        {
            snapshot = _launchSteps.OrderBy(k => k.Key).ToList();
        }

        if (snapshot.Count == 0) return result;
        result.StepCount = snapshot.Count;

        double totalWeight = 0;
        foreach (var kvp in snapshot)
        {
            totalWeight += NormalizeStepWeight(kvp.Value.Weight);
        }

        double completedWeight = 0;
        for (int index = 0; index < snapshot.Count; index++)
        {
            var step = snapshot[index].Value;
            var weight = NormalizeStepWeight(step.Weight);

            if (step.ExecuteAsync == null)
            {
                // 空步骤直接跳过，但仍要让它占的那段进度走完
                onProgress?.Invoke(BuildProgress(step, LaunchStepPhase.Skipped, index, snapshot.Count,
                    weight, completedWeight, totalWeight, 100, null));
                completedWeight += weight;
                continue;
            }

            var ctx = new PluginLaunchStepContext
            {
                VersionId = seed.VersionId,
                McVersion = seed.McVersion,
                GameDirectory = seed.GameDirectory,
                JavaPath = seed.JavaPath
            };

            double stepPercent = 0;
            string? message = null;
            ctx.ProgressCallback = (percent, msg) =>
            {
                if (!double.IsNaN(percent))
                {
                    stepPercent = percent < 0 ? 0 : percent > 100 ? 100 : percent;
                }
                if (msg != null) message = msg;
                onProgress?.Invoke(BuildProgress(step, LaunchStepPhase.Running, index, snapshot.Count,
                    weight, completedWeight, totalWeight, stepPercent, message));
            };

            onProgress?.Invoke(BuildProgress(step, LaunchStepPhase.Running, index, snapshot.Count,
                weight, completedWeight, totalWeight, 0, null));

            LaunchStepPhase phase;
            try
            {
                await step.ExecuteAsync(ctx).ConfigureAwait(false);
                phase = ctx.CancelLaunch ? LaunchStepPhase.Cancelled : LaunchStepPhase.Completed;
            }
            catch (Exception ex)
            {
                DebugLogger.Error("PluginContext", $"启动步骤异常 [{snapshot[index].Key}]: {ex.Message}");
                phase = LaunchStepPhase.Failed;
            }

            if (phase == LaunchStepPhase.Completed) stepPercent = 100;

            onProgress?.Invoke(BuildProgress(step, phase, index, snapshot.Count,
                weight, completedWeight, totalWeight, stepPercent, message));

            // 失败、跳过也按"这段走完了"算，进度条才不会卡在中间
            completedWeight += weight;

            if (phase == LaunchStepPhase.Cancelled)
            {
                result.Cancelled = true;
                result.CancelMessage = message;
                break;
            }
        }

        return result;
    }

    private static double NormalizeStepWeight(double weight)
    {
        if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0) return 1;
        return weight;
    }

    private static LaunchStepProgress BuildProgress(
        PluginLaunchStep step,
        LaunchStepPhase phase,
        int index,
        int total,
        double weight,
        double completedWeight,
        double totalWeight,
        double stepPercent,
        string? message)
    {
        return new LaunchStepProgress
        {
            StepId = step.StepId,
            DisplayName = step.DisplayName,
            Phase = phase,
            Index = index,
            Total = total,
            Weight = weight,
            CompletedWeight = completedWeight,
            TotalWeight = totalWeight,
            StepPercent = stepPercent,
            Message = message
        };
    }

    /// <summary>
    /// 移除指定插件的所有事件订阅（插件卸载时调用）
    /// </summary>
    public static void RemovePluginEventHandlers(string pluginId)
    {
        List<string> keysToRemove;
        lock (_eventHandlersLock)
        {
            keysToRemove = _eventHandlers
                .Where(kv => kv.Value.Any(e => e.pluginId == pluginId))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in keysToRemove)
            {
                _eventHandlers[key].RemoveAll(e => e.pluginId == pluginId);
                if (_eventHandlers[key].Count == 0)
                {
                    _eventHandlers.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// 清除启动钩子静态状态（仅用于单元测试隔离，不应在生产代码调用）
    /// 注意：仅清除新增的 _launchHooks，不清除 _eventHandlers / _pluginCommands
    /// 以避免影响并行运行的其他测试类
    /// </summary>
    public static void ClearAllStateForTests()
    {
        lock (_launchHooksLock)
        {
            _launchHooks.Clear();
        }
        lock (_asyncLaunchHooksLock)
        {
            _asyncLaunchHooks.Clear();
        }
        lock (_launchStepsLock)
        {
            _launchSteps.Clear();
        }
        lock (_uiReadyLock)
        {
            _hasUiReady = false;
        }
        PluginSlotRegistry.ResetForTests();
    }

    /// <summary>
    /// 清空指定插件注册的全部槽位内容（插件卸载时调用，否则会残留控件引用）
    /// </summary>
    /// <param name="pluginId">插件ID</param>
    /// <returns>被清除的内容条数</returns>
    public static int RemovePluginSlots(string pluginId) =>
        PluginSlotRegistry.ClearPluginSlotContent(pluginId);

    public static void TriggerGlobalEvent(string eventName, object? eventData)
    {
        List<Action<object?>>? handlers = null;
        lock (_eventHandlersLock)
        {
            if (_eventHandlers.TryGetValue(eventName, out var list))
            {
                handlers = list.Select(e => e.handler).ToList();
            }
        }

        if (handlers == null) return;
        foreach (var handler in handlers)
        {
            try
            {
                handler(eventData);
            }
            catch (Exception ex)
            {
                DebugLogger.Error("PluginContext", $"全局事件处理器异常: {ex.Message}");
            }
        }
    }
}
