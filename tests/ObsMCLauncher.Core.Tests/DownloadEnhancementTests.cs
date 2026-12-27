using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services.Download;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 下载管理器增强的单元测试：暂停控制器、任务暂停/继续状态、可重试判断、限速，
/// 以及用本地假 HTTP 服务验证单文件下载的暂停/继续与自动重试。全部本地运行，不访问外网。
/// </summary>
public class DownloadEnhancementTests : IDisposable
{
    private static readonly Func<LauncherConfig> OriginalConfigProvider = HttpDownloadService.ConfigProvider;
    private readonly System.Collections.Generic.List<string> _taskIds = new();
    private readonly System.Collections.Generic.List<string> _tempFiles = new();

    public DownloadEnhancementTests()
    {
        DownloadThrottle.SetLimitKBps(0);
        HttpDownloadService.ConfigProvider = () => new LauncherConfig { DownloadRetryCount = 2 };
    }

    public void Dispose()
    {
        DownloadThrottle.SetLimitKBps(0);
        HttpDownloadService.ConfigProvider = OriginalConfigProvider;

        foreach (var id in _taskIds)
        {
            try { DownloadTaskManager.Instance.RemoveTask(id); } catch { }
        }

        foreach (var file in _tempFiles)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    // ==================== 暂停控制器 ====================

    [Fact]
    public async Task PauseController_WaitsWhilePaused_AndCancelsOnTokenCancel()
    {
        var controller = new DownloadPauseController();
        controller.Pause();

        var wait = controller.WaitIfPausedAsync();
        await Task.Delay(40);
        Assert.False(wait.IsCompleted);

        controller.Resume();
        await wait.WaitAsync(TimeSpan.FromSeconds(2));

        controller.Pause();
        using var cts = new CancellationTokenSource();
        var wait2 = controller.WaitIfPausedAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait2);
    }

    // ==================== 任务管理器状态 ====================

    [Fact]
    public void TaskManager_PauseResume_OnlyAppliesToPausableTasks()
    {
        var manager = DownloadTaskManager.Instance;
        var cts = new CancellationTokenSource();
        var single = manager.AddTask("single-file", DownloadTaskType.Mod, cts, canPause: true);
        _taskIds.Add(single.Id);

        Assert.True(single.CanPause);
        Assert.True(single.ShowPauseButton);
        Assert.False(single.ShowResumeButton);

        manager.PauseTask(single.Id);
        Assert.Equal(DownloadTaskStatus.Paused, single.Status);
        Assert.True(single.IsPaused);
        Assert.True(single.CanCancel);
        Assert.False(single.ShowPauseButton);
        Assert.True(single.ShowResumeButton);

        manager.ResumeTask(single.Id);
        Assert.Equal(DownloadTaskStatus.Downloading, single.Status);
        Assert.True(single.ShowPauseButton);
        Assert.False(single.ShowResumeButton);

        // 暂停中也能取消
        manager.PauseTask(single.Id);
        manager.CancelTask(single.Id);
        Assert.Equal(DownloadTaskStatus.Cancelled, single.Status);
        Assert.True(cts.IsCancellationRequested);
        Assert.True(single.PauseController!.IsPaused == false || single.Status == DownloadTaskStatus.Cancelled);

        // 批量任务不支持暂停，但仍可取消
        var batchCts = new CancellationTokenSource();
        var batch = manager.AddTask("batch-install", DownloadTaskType.Version, batchCts);
        _taskIds.Add(batch.Id);

        Assert.False(batch.CanPause);
        Assert.False(batch.ShowPauseButton);
        manager.PauseTask(batch.Id);
        Assert.Equal(DownloadTaskStatus.Downloading, batch.Status);
        manager.CancelTask(batch.Id);
        Assert.Equal(DownloadTaskStatus.Cancelled, batch.Status);
        Assert.True(batchCts.IsCancellationRequested);
    }

    // ==================== 重试判断与限速 ====================

    [Fact]
    public void IsRetryable_ClassifiesExceptions()
    {
        var notCanceled = CancellationToken.None;

        Assert.True(HttpDownloadService.IsRetryable(new HttpRequestException("x"), notCanceled));
        Assert.True(HttpDownloadService.IsRetryable(
            new HttpRequestException("x", null, HttpStatusCode.ServiceUnavailable), notCanceled));
        Assert.True(HttpDownloadService.IsRetryable(
            new HttpRequestException("x", null, HttpStatusCode.TooManyRequests), notCanceled));
        Assert.False(HttpDownloadService.IsRetryable(
            new HttpRequestException("x", null, HttpStatusCode.NotFound), notCanceled));
        Assert.True(HttpDownloadService.IsRetryable(new IOException("reset"), notCanceled));
        Assert.True(HttpDownloadService.IsRetryable(new OperationCanceledException(), notCanceled));
        Assert.False(HttpDownloadService.IsRetryable(new InvalidOperationException("boom"), notCanceled));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(HttpDownloadService.IsRetryable(new OperationCanceledException(), cts.Token));
    }

    [Fact]
    public async Task DownloadThrottle_AppliesConfigAndDelaysWhenLimited()
    {
        DownloadThrottle.SetLimitKBps(0);
        await DownloadThrottle.WaitAsync(64 * 1024);

        DownloadThrottle.ApplyConfig(new LauncherConfig { DownloadSpeedLimitKBps = 100 });
        Assert.Equal(100, DownloadThrottle.LimitKBps);
        Assert.True(DownloadThrottle.IsEnabled);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await DownloadThrottle.WaitAsync(10 * 1024); // 100 KB/s 下约 100ms
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds >= 40, $"期望被限速等待，实际仅 {sw.ElapsedMilliseconds}ms");
        DownloadThrottle.SetLimitKBps(0);
        Assert.False(DownloadThrottle.IsEnabled);
    }

    // ==================== 本地假 HTTP 服务：暂停/继续 & 自动重试 ====================

    private sealed class FakeFileServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly byte[] _payload;
        private readonly int _dropFirstRequests;
        private readonly int _chunkDelayMs;
        private int _requests;

        public int Port { get; }
        public int RequestCount => Volatile.Read(ref _requests);
        public byte[] Payload => _payload;

        public FakeFileServer(byte[] payload, int dropFirstRequests = 0, int chunkDelayMs = 0)
        {
            _payload = payload;
            _dropFirstRequests = dropFirstRequests;
            _chunkDelayMs = chunkDelayMs;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[2048];
                    await stream.ReadAsync(buffer);

                    var requestNo = Interlocked.Increment(ref _requests);
                    if (requestNo <= _dropFirstRequests)
                    {
                        // 直接关闭连接，模拟网络中断（客户端应自动重试）
                        return;
                    }

                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Length: {_payload.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header);

                    for (var offset = 0; offset < _payload.Length; offset += 4096)
                    {
                        var count = Math.Min(4096, _payload.Length - offset);
                        await stream.WriteAsync(_payload.AsMemory(offset, count));
                        await stream.FlushAsync();
                        if (_chunkDelayMs > 0) await Task.Delay(_chunkDelayMs);
                    }
                }
                catch
                {
                    // 客户端提前断开（如取消）时忽略
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }

    private string TempFile(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"omcl_dl_test_{Guid.NewGuid():N}_{name}");
        _tempFiles.Add(path);
        return path;
    }

    [Fact]
    public async Task Download_PauseAndResume_FreezesProgressThenCompletes()
    {
        var payload = Enumerable.Range(0, 64 * 1024).Select(i => (byte)(i % 251)).ToArray();
        using var server = new FakeFileServer(payload, chunkDelayMs: 25);
        var url = $"http://127.0.0.1:{server.Port}/file.bin";
        var savePath = TempFile("paused.bin");

        var manager = DownloadTaskManager.Instance;
        using var cts = new CancellationTokenSource();
        var task = manager.AddTask("pause-resume", DownloadTaskType.Mod, cts, canPause: true);
        _taskIds.Add(task.Id);

        var download = HttpDownloadService.DownloadFileToPathAsync(url, savePath, task.Id, cts.Token);

        // 等下载开始并推进一点进度
        var waitStart = DateTime.UtcNow;
        while (task.Progress <= 0 && (DateTime.UtcNow - waitStart).TotalMilliseconds < 3000)
            await Task.Delay(20);
        Assert.True(task.Progress > 0, "下载进度应已开始推进");

        manager.PauseTask(task.Id);
        Assert.Equal(DownloadTaskStatus.Paused, task.Status);
        await Task.Delay(100);
        var frozenProgress = task.Progress;
        await Task.Delay(250);
        Assert.InRange(task.Progress, frozenProgress - 0.01, frozenProgress + 0.01);
        Assert.Equal(DownloadTaskStatus.Paused, task.Status);

        manager.ResumeTask(task.Id);
        Assert.Equal(DownloadTaskStatus.Downloading, task.Status);

        await download.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DownloadTaskStatus.Downloading, task.Status); // 完成态由调用方提交，测试只验证下载返回

        var saved = await File.ReadAllBytesAsync(savePath);
        Assert.Equal(payload, saved);
    }

    [Fact]
    public async Task Download_TransientNetworkDrop_RetriesAndSucceeds()
    {
        var payload = Encoding.UTF8.GetBytes(new string('a', 16 * 1024));
        using var server = new FakeFileServer(payload, dropFirstRequests: 1);
        var url = $"http://127.0.0.1:{server.Port}/retry.bin";
        var savePath = TempFile("retry.bin");

        HttpDownloadService.ConfigProvider = () => new LauncherConfig { DownloadRetryCount = 1 };

        var manager = DownloadTaskManager.Instance;
        using var cts = new CancellationTokenSource();
        var task = manager.AddTask("retry-download", DownloadTaskType.Mod, cts, canPause: true);
        _taskIds.Add(task.Id);

        await HttpDownloadService.DownloadFileToPathAsync(url, savePath, task.Id, cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.True(server.RequestCount >= 2, $"应至少请求两次（首次失败后重试），实际 {server.RequestCount}");
        Assert.Equal(payload, await File.ReadAllBytesAsync(savePath));
    }

    [Fact]
    public async Task Download_CancelledWhilePaused_ThrowsOperationCanceled()
    {
        var payload = Enumerable.Range(0, 64 * 1024).Select(i => (byte)i).ToArray();
        using var server = new FakeFileServer(payload, chunkDelayMs: 40);
        var url = $"http://127.0.0.1:{server.Port}/cancel.bin";
        var savePath = TempFile("cancel.bin");

        var manager = DownloadTaskManager.Instance;
        using var cts = new CancellationTokenSource();
        var task = manager.AddTask("cancel-paused", DownloadTaskType.Mod, cts, canPause: true);
        _taskIds.Add(task.Id);

        var download = HttpDownloadService.DownloadFileToPathAsync(url, savePath, task.Id, cts.Token);
        await Task.Delay(120);

        manager.PauseTask(task.Id);
        manager.CancelTask(task.Id);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
