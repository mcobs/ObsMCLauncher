using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;

namespace ObsMCLauncher.Core.Services.Download;

/// <summary>
/// 全局下载限速（预约式令牌桶）。所有走 <see cref="HttpDownloadService"/> 的下载共享同一份额度。
/// 限额为 0 时不产生任何等待与锁竞争。
/// </summary>
public static class DownloadThrottle
{
    private static long _bytesPerSecond; // 0 = 不限速
    private static long _nextAvailableTimestamp;
    private static readonly object Gate = new();

    public static bool IsEnabled => Interlocked.Read(ref _bytesPerSecond) > 0;

    public static int LimitKBps
    {
        get
        {
            var rate = Interlocked.Read(ref _bytesPerSecond);
            return rate <= 0 ? 0 : (int)(rate / 1024);
        }
    }

    /// <summary>把配置里的限速同步到内存（<see cref="LauncherConfig.Save"/> 会自动调用）。</summary>
    public static void ApplyConfig(LauncherConfig config)
    {
        if (config == null) return;
        SetLimitKBps(config.DownloadSpeedLimitKBps);
    }

    /// <summary>启动时从磁盘配置载入限速。</summary>
    public static void Refresh()
    {
        try
        {
            ApplyConfig(LauncherConfig.Load());
        }
        catch (System.Exception ex)
        {
            Utils.DebugLogger.Warn("Download", $"读取下载限速配置失败: {ex.Message}");
        }
    }

    public static void SetLimitKBps(int kbps)
    {
        var bytes = kbps > 0 ? kbps * 1024L : 0;
        Interlocked.Exchange(ref _bytesPerSecond, bytes);
        lock (Gate)
        {
            // 换限额时重新起算，避免沿用旧限额攒下的等待时间
            _nextAvailableTimestamp = 0;
        }
    }

    /// <summary>
    /// 为即将写入的 <paramref name="bytes"/> 字节申请额度，需要时等到额度可用。
    /// 多个下载并发调用时按先后顺序共享同一个速率上限。
    /// </summary>
    public static async Task WaitAsync(int bytes, CancellationToken cancellationToken = default)
    {
        var rate = Interlocked.Read(ref _bytesPerSecond);
        if (rate <= 0 || bytes <= 0) return;

        long delayTicks;
        lock (Gate)
        {
            var now = Stopwatch.GetTimestamp();
            if (_nextAvailableTimestamp < now) _nextAvailableTimestamp = now;
            _nextAvailableTimestamp += (long)(bytes * (double)Stopwatch.Frequency / rate);
            delayTicks = _nextAvailableTimestamp - now;
        }

        if (delayTicks <= 0) return;

        var delayMs = (long)System.Math.Ceiling(delayTicks * 1000.0 / Stopwatch.Frequency);
        if (delayMs > 0)
            await Task.Delay((int)System.Math.Min(delayMs, int.MaxValue), cancellationToken).ConfigureAwait(false);
    }
}
