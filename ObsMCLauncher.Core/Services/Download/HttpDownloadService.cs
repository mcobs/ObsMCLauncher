using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.Download;

public static class HttpDownloadService
{
    private static readonly HttpClient _httpClient;

    /// <summary>配置提供者（测试可注入构造出的配置对象；生产默认读磁盘）</summary>
    internal static Func<LauncherConfig> ConfigProvider { get; set; } = LauncherConfig.Load;

    static HttpDownloadService()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
            MaxConnectionsPerServer = 10,
            UseProxy = true,
            UseCookies = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        _httpClient.DefaultRequestHeaders.Add("User-Agent", VersionInfo.UserAgent);
        _httpClient.DefaultRequestHeaders.ConnectionClose = false;
    }

    /// <summary>
    /// 下载一个文件到指定路径。
    /// - 任务支持暂停时（<c>CanPause</c>），复制循环会在每次读下一块前等待暂停解除；
    /// - 受全局限速约束（<see cref="DownloadThrottle"/>）；
    /// - 遇到网络 / IO 类瞬时失败会按设置里的次数自动重试（退避 1s、2s、3s…），
    ///   调用方取消、或文件校验类失败（4xx）不重试。
    /// </summary>
    public static async Task DownloadFileToPathAsync(string url, string savePath, string taskId, CancellationToken cancellationToken)
    {
        int maxRetries;
        try
        {
            maxRetries = Math.Clamp(ConfigProvider().DownloadRetryCount, 0, 5);
        }
        catch
        {
            maxRetries = 2;
        }

        var task = DownloadTaskManager.Instance.GetTask(taskId);
        var pauseController = task?.PauseController;
        var attempt = 0;

        while (true)
        {
            try
            {
                await DownloadOnceAsync(url, savePath, taskId, pauseController, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < maxRetries && IsRetryable(ex, cancellationToken))
            {
                attempt++;
                TryDeleteFile(savePath);
                DownloadTaskManager.Instance.UpdateTaskProgress(
                    taskId, 0, $"下载失败，正在自动重试（{attempt}/{maxRetries}）...", 0);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
            }
        }
    }

    /// <summary>判断异常是否值得自动重试（调用方取消不算）。</summary>
    internal static bool IsRetryable(Exception ex, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return false;

        return ex switch
        {
            HttpRequestException http => IsRetryableStatusCode(http.StatusCode),
            IOException => true,
            System.Net.Sockets.SocketException => true,
            // 调用方未取消的 OperationCanceledException 通常来自 HttpClient 超时
            OperationCanceledException => true,
            _ => false
        };
    }

    private static bool IsRetryableStatusCode(HttpStatusCode? statusCode)
    {
        if (statusCode == null) return true; // 连接层错误没有状态码

        var code = (int)statusCode.Value;
        return code == 408 || code == 429 || code >= 500;
    }

    private static async Task DownloadOnceAsync(
        string url,
        string savePath,
        string taskId,
        DownloadPauseController? pauseController,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);

        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? 0;
        using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var fileStream = new FileStream(savePath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);

        var buffer = new byte[8192];
        long downloadedBytes = 0;

        var lastReportTime = DateTime.UtcNow;
        var lastReportedBytes = 0L;

        while (true)
        {
            if (pauseController != null)
                await pauseController.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            var bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            if (bytesRead <= 0) break;

            // 全局限速：额度不够就在这里等（暂停期间不会走到这里，不会消耗额度）
            await DownloadThrottle.WaitAsync(bytesRead, cancellationToken).ConfigureAwait(false);

            await fileStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
            downloadedBytes += bytesRead;

            var now = DateTime.UtcNow;
            if ((now - lastReportTime).TotalMilliseconds >= 200)
            {
                var elapsedSeconds = (now - lastReportTime).TotalSeconds;
                var bytesInPeriod = downloadedBytes - lastReportedBytes;
                var speed = elapsedSeconds > 0 ? bytesInPeriod / elapsedSeconds : 0;

                var progress = totalBytes > 0 ? downloadedBytes * 100.0 / totalBytes : 0;
                DownloadTaskManager.Instance.UpdateTaskProgress(
                    taskId,
                    progress,
                    totalBytes > 0
                        ? $"{downloadedBytes / 1024.0 / 1024.0:F1}MB / {totalBytes / 1024.0 / 1024.0:F1}MB"
                        : $"{downloadedBytes / 1024.0 / 1024.0:F1}MB",
                    speed);

                lastReportTime = now;
                lastReportedBytes = downloadedBytes;
            }
        }

        DownloadTaskManager.Instance.UpdateTaskProgress(taskId, 100, "完成", 0);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理失败不阻塞重试
        }
    }
}
