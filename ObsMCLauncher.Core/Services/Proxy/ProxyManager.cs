using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.Proxy;

/// <summary>代理设置的内存快照（GetProxy 高频读取，不每次读磁盘）。</summary>
public sealed record ProxySnapshot(ProxyMode Mode, ProxyType Type, string Host, int Port);

/// <summary>
/// 启动器自身的全局代理：
/// 启动时通过 <see cref="Install"/> 把本实例挂到 <see cref="HttpClient.DefaultProxy"/>，
/// 之后所有未显式指定 Proxy 的 HttpClient（下载、资源查询、Mod 更新、插件市场、启动器更新等）
/// 都会在发请求时来问 <see cref="GetProxy"/>，按当前设置返回「系统代理 / 直连 / 自定义地址」。
///
/// 设置的读取走内存快照：<see cref="LauncherConfig.Save"/> 时会同步刷新，
/// 因此改设置不需要重建各处已经建好的静态 HttpClient。
/// 仅影响启动器自身请求；游戏进程直连服务器不受影响。
/// </summary>
public sealed class ProxyManager : IWebProxy
{
    /// <summary>测试连接用的轻量探测地址（Modrinth 的 tag 接口，返回很小的 JSON）。</summary>
    public const string ProbeUrl = "https://api.modrinth.com/v2/tag/loader";

    private static readonly object InstallLock = new();
    private static bool _installed;
    private static IWebProxy? _systemProxy;
    private static volatile ProxySnapshot _current = new(ProxyMode.System, ProxyType.Http, "", 7890);

    public static ProxyManager Instance { get; } = new();

    private ProxyManager()
    {
    }

    public static ProxySnapshot Current => _current;

    /// <summary>
    /// 在任何网络请求发出之前调用（见 <c>LauncherBootstrap.Initialize</c>）：接管
    /// <see cref="HttpClient.DefaultProxy"/> 并载入当前配置。重复调用只会刷新配置。
    /// </summary>
    public static void Install()
    {
        lock (InstallLock)
        {
            if (!_installed)
            {
                _systemProxy = HttpClient.DefaultProxy;
                HttpClient.DefaultProxy = Instance;
                _installed = true;
            }
        }

        Refresh();
    }

    /// <summary>重新从磁盘配置刷新内存快照（启动时调用）。</summary>
    public static void Refresh()
    {
        try
        {
            ApplyConfig(LauncherConfig.Load());
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("Proxy", $"读取代理配置失败，保持当前设置: {ex.Message}");
        }
    }

    /// <summary>把配置同步进内存快照（<see cref="LauncherConfig.Save"/> 会自动调用）。</summary>
    public static void ApplyConfig(LauncherConfig config)
    {
        if (config == null) return;
        _current = new ProxySnapshot(
            config.ProxyMode,
            config.ProxyType,
            (config.ProxyHost ?? "").Trim(),
            config.ProxyPort);
    }

    /// <summary>直接设置快照（测试用 / 需要临时切换时使用）。</summary>
    public static void ApplyConfig(ProxySnapshot snapshot) => _current = snapshot;

    // ==================== IWebProxy ====================

    public ICredentials? Credentials { get; set; }

    public Uri? GetProxy(Uri destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));

        var snapshot = _current;
        switch (snapshot.Mode)
        {
            case ProxyMode.Direct:
                return destination;

            case ProxyMode.Custom:
                return BuildProxyUri(snapshot.Type, snapshot.Host, snapshot.Port) ?? destination;

            default:
                return _systemProxy?.GetProxy(destination) ?? destination;
        }
    }

    public bool IsBypassed(Uri host)
    {
        if (host == null) throw new ArgumentNullException(nameof(host));

        var snapshot = _current;
        switch (snapshot.Mode)
        {
            case ProxyMode.Direct:
                return true;

            case ProxyMode.Custom:
                // 自定义配置无效时退化为直连（不在每次请求时抛异常）
                return BuildProxyUri(snapshot.Type, snapshot.Host, snapshot.Port) == null;

            default:
                return _systemProxy?.IsBypassed(host) ?? true;
        }
    }

    // ==================== 校验与地址 ====================

    public static bool ValidateHost(string? host, out string error)
    {
        error = "";
        var text = (host ?? "").Trim();
        if (text.Length == 0)
        {
            error = "代理主机不能为空";
            return false;
        }

        if (text.Any(char.IsWhiteSpace))
        {
            error = "代理主机不能包含空格";
            return false;
        }

        if (text.Contains("://", StringComparison.Ordinal))
        {
            error = "代理主机只填地址，不要带 http:// 或 socks5://";
            return false;
        }

        if (text.IndexOfAny(new[] { '/', '\\', '@', '#', '?' }) >= 0)
        {
            error = "代理主机格式不正确";
            return false;
        }

        // 允许 IPv6 字面量（如 ::1）；其余带冒号的情况多半是误把端口写进主机
        if (text.Contains(':') && !(IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6))
        {
            error = "代理主机只填地址，端口请填到「代理端口」里";
            return false;
        }

        return true;
    }

    public static bool Validate(string? host, int port, out string error)
    {
        if (!ValidateHost(host, out error)) return false;
        if (port < 1 || port > 65535)
        {
            error = "代理端口需在 1–65535 之间";
            return false;
        }

        error = "";
        return true;
    }

    /// <summary>按设置拼出代理 URI（http:// 或 socks5://）；配置无效返回 null。</summary>
    public static Uri? BuildProxyUri(ProxyType type, string? host, int port)
    {
        if (!Validate(host, port, out _)) return null;

        var scheme = type == ProxyType.Socks5 ? "socks5" : "http";
        var address = (host ?? "").Trim();
        // IPv6 字面量需要方括号
        if (address.Contains(':') && !address.StartsWith('['))
            address = $"[{address}]";

        return Uri.TryCreate($"{scheme}://{address}:{port}", UriKind.Absolute, out var uri) ? uri : null;
    }

    public static string BuildProxyAddress(ProxyType type, string? host, int port)
    {
        var scheme = type == ProxyType.Socks5 ? "socks5" : "http";
        return $"{scheme}://{(host ?? "").Trim()}:{port}";
    }

    // ==================== 测试连接 ====================

    /// <summary>
    /// 用传入配置建一个临时客户端访问 <see cref="ProbeUrl"/>，返回是否成功、可读的提示与耗时。
    /// </summary>
    public static async Task<(bool Success, string Message, long ElapsedMs)> TestConnectionAsync(
        LauncherConfig config,
        CancellationToken cancellationToken = default)
    {
        if (config.ProxyMode == ProxyMode.Custom && !Validate(config.ProxyHost, config.ProxyPort, out var error))
            return (false, error, 0);

        using var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        if (config.ProxyMode == ProxyMode.Direct)
        {
            handler.UseProxy = false;
        }
        else if (config.ProxyMode == ProxyMode.Custom)
        {
            var proxyUri = BuildProxyUri(config.ProxyType, config.ProxyHost, config.ProxyPort)!;
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(proxyUri) { BypassProxyOnLocal = false };
        }
        // System：保持 Proxy = null，由 HttpClient.DefaultProxy（即 ProxyManager）按当前快照走系统代理

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", VersionInfo.UserAgent);

        var sw = Stopwatch.StartNew();
        try
        {
            using var response = await client
                .GetAsync(ProbeUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            sw.Stop();

            if (response.IsSuccessStatusCode)
                return (true, $"连接成功，延迟约 {sw.ElapsedMilliseconds} ms", sw.ElapsedMilliseconds);

            return (false, $"已连上代理，但探测地址返回 HTTP {(int)response.StatusCode}", sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return (false, "连接超时（8 秒），请检查代理地址与端口", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var detail = ex.InnerException?.Message ?? ex.Message;
            return (false, $"连接失败：{detail}", sw.ElapsedMilliseconds);
        }
    }
}
