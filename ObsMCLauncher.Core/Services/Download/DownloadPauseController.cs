using System.Threading;
using System.Threading.Tasks;

namespace ObsMCLauncher.Core.Services.Download;

/// <summary>
/// 单个下载任务的暂停 / 继续控制器。
/// 下载循环在每次读下一块之前 <see cref="WaitIfPausedAsync"/>；暂停时原地等待，
/// 继续时放行，取消（通过传入的 CancellationToken）时立即抛出 <see cref="System.OperationCanceledException"/>。
/// </summary>
public sealed class DownloadPauseController
{
    private readonly object _gate = new();
    private TaskCompletionSource<bool>? _resumeSource;
    private bool _isPaused;

    public bool IsPaused
    {
        get
        {
            lock (_gate) return _isPaused;
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_isPaused) return;
            _isPaused = true;
            _resumeSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource<bool>? source;
        lock (_gate)
        {
            if (!_isPaused) return;
            _isPaused = false;
            source = _resumeSource;
            _resumeSource = null;
        }
        source?.TrySetResult(true);
    }

    public async Task WaitIfPausedAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task? waitTask;
            lock (_gate)
            {
                if (!_isPaused) return;
                waitTask = _resumeSource?.Task;
            }

            if (waitTask == null)
            {
                await Task.Yield();
                continue;
            }

            await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
