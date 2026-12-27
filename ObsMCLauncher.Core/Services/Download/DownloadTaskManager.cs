using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Plugins.Events;
using ObsMCLauncher.Core.Services.Ui;

namespace ObsMCLauncher.Core.Services.Download;

public class DownloadTaskManager : INotifyPropertyChanged
{
    private static DownloadTaskManager? _instance;
    public static DownloadTaskManager Instance => _instance ??= new DownloadTaskManager();

    private IDispatcher _dispatcher = new ImmediateDispatcher();

    private DownloadTaskManager()
    {
    }

    /// <summary>
    /// 设置 UI 派发器（用于 Avalonia 联动）
    /// </summary>
    public void SetDispatcher(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    private readonly ObservableCollection<DownloadTask> _tasks = new();

    /// <summary>任务 ID → 任务对象。供下载线程安全地取暂停控制器（不碰界面集合）。</summary>
    private readonly ConcurrentDictionary<string, DownloadTask> _taskLookup = new();

    // 进度上报节流：同一任务 100ms 内最多派发一次，避免高频下载刷新压满 UI 线程
    private const long ProgressThrottleMs = 100;
    private readonly ConcurrentDictionary<string, long> _lastProgressReportAt = new();

    public ObservableCollection<DownloadTask> Tasks => _tasks;

    /// <summary>正在下载的任务数（不含已暂停）。</summary>
    public int DownloadingCount => _tasks.Count(t => t.Status == DownloadTaskStatus.Downloading);

    /// <summary>已暂停的任务数。</summary>
    public int PausedTaskCount => _tasks.Count(t => t.Status == DownloadTaskStatus.Paused);

    /// <summary>还有下载中或已暂停的任务（暂停的任务仍算进行中）。</summary>
    public bool HasActiveTasks => _tasks.Any(t => t.Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Paused);

    /// <summary>进行中的任务数（下载中 + 已暂停），用于角标与面板状态。</summary>
    public int ActiveTaskCount => DownloadingCount + PausedTaskCount;

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? TasksChanged;

    /// <summary>
    /// 新增下载任务。
    /// <paramref name="canPause"/> 只有走 <see cref="HttpDownloadService"/> 的单文件任务才传 true，
    /// 批量任务（版本安装、整合包安装等）保持只支持取消。
    /// </summary>
    public DownloadTask AddTask(string name, DownloadTaskType type, CancellationTokenSource? cts = null, bool canPause = false)
    {
        var task = new DownloadTask
        {
            Name = name,
            Type = type,
            CancellationTokenSource = cts,
            CanPause = canPause,
            PauseController = canPause ? new DownloadPauseController() : null,
            Status = DownloadTaskStatus.Downloading
        };

        _taskLookup[task.Id] = task;

        _dispatcher.Post(() =>
        {
            _tasks.Insert(0, task);
            NotifyTasksChanged();
        });

        return task;
    }

    /// <summary>按任务 ID 取任务（线程安全，不遍历界面集合）。</summary>
    public DownloadTask? GetTask(string taskId)
    {
        if (string.IsNullOrEmpty(taskId)) return null;
        return _taskLookup.TryGetValue(taskId, out var task) ? task : null;
    }

    public void RemoveTask(string taskId)
    {
        _taskLookup.TryRemove(taskId, out _);
        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
            {
                _tasks.Remove(task);
                NotifyTasksChanged();
            }
        });
    }

    public void CancelTask(string taskId)
    {
        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null && task.CanCancel)
            {
                try
                {
                    if (task.CancellationTokenSource != null && !task.CancellationTokenSource.IsCancellationRequested)
                    {
                        task.CancellationTokenSource.Cancel();
                    }
                }
                catch (ObjectDisposedException)
                {
                }

                task.PauseController?.Resume();
                task.Status = DownloadTaskStatus.Cancelled;
                NotifyTasksChanged();
            }
        });
    }

    /// <summary>暂停一个支持暂停的单文件任务（批量任务忽略）。</summary>
    public void PauseTask(string taskId)
    {
        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task == null || !task.CanPause || task.PauseController == null) return;
            if (task.Status != DownloadTaskStatus.Downloading) return;

            task.PauseController.Pause();
            task.Status = DownloadTaskStatus.Paused;
            task.StatusMessage = "已暂停";
            task.DownloadSpeed = 0;
            NotifyTasksChanged();

            PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.DownloadProgress,
                new DownloadProgressEventArgs
                {
                    TaskId = taskId,
                    TaskName = task.Name,
                    TaskType = task.Type.ToString(),
                    Progress = task.Progress,
                    StatusMessage = "已暂停",
                    Status = DownloadStatus.Paused
                });
        });
    }

    /// <summary>继续一个已暂停的任务。</summary>
    public void ResumeTask(string taskId)
    {
        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task == null || task.Status != DownloadTaskStatus.Paused || task.PauseController == null) return;

            task.PauseController.Resume();
            task.Status = DownloadTaskStatus.Downloading;
            task.StatusMessage = "继续下载";
            NotifyTasksChanged();

            PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.DownloadProgress,
                new DownloadProgressEventArgs
                {
                    TaskId = taskId,
                    TaskName = task.Name,
                    TaskType = task.Type.ToString(),
                    Progress = task.Progress,
                    StatusMessage = "继续下载",
                    Status = DownloadStatus.Downloading
                });
        });
    }

    public void UpdateTaskProgress(string taskId, double progress, string? message = null, double speed = 0)
    {
        // 节流：丢弃高频中间值，最终状态由 CompleteTask/FailTask/CancelTask 保证
        // 首次上报不丢弃（GetOrAdd 初始值为 now - 阈值），避免快速完成的任务详情从未显示
        var now = Environment.TickCount64;
        var lastReport = _lastProgressReportAt.GetOrAdd(taskId, now - ProgressThrottleMs);
        if (now - lastReport < ProgressThrottleMs)
        {
            return;
        }
        _lastProgressReportAt[taskId] = now;

        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
            {
                task.Progress = progress;
                if (message != null)
                    task.StatusMessage = message;
                task.DownloadSpeed = speed;

                PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.DownloadProgress,
                    new DownloadProgressEventArgs
                    {
                        TaskId = taskId,
                        TaskName = task.Name,
                        TaskType = task.Type.ToString(),
                        Progress = progress,
                        StatusMessage = message,
                        DownloadSpeed = speed,
                        Status = DownloadStatus.Downloading
                    });
            }
        });
    }

    public void CompleteTask(string taskId)
    {
        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
            {
                task.Status = DownloadTaskStatus.Completed;
                task.Progress = 100;
                task.DownloadSpeed = 0;
                NotifyTasksChanged();

                PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.DownloadProgress,
                    new DownloadProgressEventArgs
                    {
                        TaskId = taskId,
                        TaskName = task.Name,
                        TaskType = task.Type.ToString(),
                        Progress = 100,
                        Status = DownloadStatus.Completed
                    });
            }
        });
    }

    public void FailTask(string taskId, string errorMessage)
    {
        _dispatcher.Post(() =>
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
            {
                task.Status = DownloadTaskStatus.Failed;
                task.StatusMessage = errorMessage;
                task.DownloadSpeed = 0;
                NotifyTasksChanged();

                PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.DownloadProgress,
                    new DownloadProgressEventArgs
                    {
                        TaskId = taskId,
                        TaskName = task.Name,
                        TaskType = task.Type.ToString(),
                        Progress = task.Progress,
                        StatusMessage = errorMessage,
                        Status = DownloadStatus.Failed
                    });
            }
        });
    }

    public void ClearInactiveTasks()
    {
        _dispatcher.Post(() =>
        {
            var inactiveTasks = _tasks.Where(t =>
                    t.Status == DownloadTaskStatus.Completed ||
                    t.Status == DownloadTaskStatus.Cancelled ||
                    t.Status == DownloadTaskStatus.Failed)
                .ToList();

            foreach (var task in inactiveTasks)
            {
                _tasks.Remove(task);
                _taskLookup.TryRemove(task.Id, out _);
            }

            NotifyTasksChanged();
        });
    }

    private void NotifyTasksChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasActiveTasks)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveTaskCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadingCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PausedTaskCount)));
        TasksChanged?.Invoke(this, EventArgs.Empty);
    }

    private class ImmediateDispatcher : IDispatcher
    {
        public void Post(Action action) => action();
        public System.Threading.Tasks.Task InvokeAsync(Action action)
        {
            action();
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }
}
