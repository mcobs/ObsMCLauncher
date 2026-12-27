using System;
using System.ComponentModel;
using System.Threading;

namespace ObsMCLauncher.Core.Services.Download;

public enum DownloadTaskType
{
    Version,
    Assets,
    Mod,
    Resource
}

public enum DownloadTaskStatus
{
    Downloading,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public class DownloadTask : INotifyPropertyChanged
{
    public string Id { get; set; } = Guid.NewGuid().ToString();

    public string Name { get; set; } = "";

    public DownloadTaskType Type { get; set; }

    public CancellationTokenSource? CancellationTokenSource { get; set; }

    private bool _canPause;

    /// <summary>是否支持暂停 / 继续（只有走 <see cref="HttpDownloadService"/> 的单文件任务才支持）。</summary>
    public bool CanPause
    {
        get => _canPause;
        set
        {
            if (_canPause != value)
            {
                _canPause = value;
                OnPropertyChanged(nameof(CanPause));
                OnPropertyChanged(nameof(ShowPauseButton));
                OnPropertyChanged(nameof(ShowResumeButton));
            }
        }
    }

    /// <summary>暂停控制器；不支持暂停的任务为 null。</summary>
    internal DownloadPauseController? PauseController { get; set; }

    private DownloadTaskStatus _status = DownloadTaskStatus.Downloading;
    public DownloadTaskStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(StatusColor));
                OnPropertyChanged(nameof(IsFailed));
                OnPropertyChanged(nameof(IsPaused));
                OnPropertyChanged(nameof(ShowPauseButton));
                OnPropertyChanged(nameof(ShowResumeButton));
            }
        }
    }

    private double _progress;
    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) > 0.01)
            {
                _progress = value;
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(ProgressText));
            }
        }
    }

    private string _statusMessage = "";
    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            if (_statusMessage != value)
            {
                _statusMessage = value;
                OnPropertyChanged(nameof(StatusMessage));
            }
        }
    }

    private double _downloadSpeed;
    public double DownloadSpeed
    {
        get => _downloadSpeed;
        set
        {
            if (Math.Abs(_downloadSpeed - value) > 0.01)
            {
                _downloadSpeed = value;
                OnPropertyChanged(nameof(DownloadSpeed));
                OnPropertyChanged(nameof(SpeedText));
            }
        }
    }

    public string StatusText => Status switch
    {
        DownloadTaskStatus.Downloading => "下载中",
        DownloadTaskStatus.Paused => "已暂停",
        DownloadTaskStatus.Completed => "已完成",
        DownloadTaskStatus.Failed => "失败",
        DownloadTaskStatus.Cancelled => "已取消",
        _ => "未知"
    };

    public string ProgressText => $"{Progress:F0}%";

    public string SpeedText
    {
        get
        {
            if (DownloadSpeed == 0) return "";

            if (DownloadSpeed < 1024)
                return $"{DownloadSpeed:F0} B/s";
            if (DownloadSpeed < 1024 * 1024)
                return $"{DownloadSpeed / 1024:F1} KB/s";

            return $"{DownloadSpeed / 1024 / 1024:F1} MB/s";
        }
    }

    /// <summary>下载中或暂停中都可以取消。</summary>
    public bool CanCancel => Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Paused;

    public bool IsFailed => Status == DownloadTaskStatus.Failed;

    public bool IsPaused => Status == DownloadTaskStatus.Paused;

    /// <summary>界面：下载中且支持暂停时显示「暂停」按钮。</summary>
    public bool ShowPauseButton => CanPause && Status == DownloadTaskStatus.Downloading;

    /// <summary>界面：暂停中且支持暂停时显示「继续」按钮。</summary>
    public bool ShowResumeButton => CanPause && Status == DownloadTaskStatus.Paused;

    public string StatusColor => Status switch
    {
        DownloadTaskStatus.Downloading => "#1FA36B",
        DownloadTaskStatus.Paused => "#D99A2B",
        DownloadTaskStatus.Completed => "#3FAD7E",
        DownloadTaskStatus.Failed => "#E5484D",
        DownloadTaskStatus.Cancelled => "#7B827E",
        _ => "#7B827E"
    };

    public string TypeText => Type switch
    {
        DownloadTaskType.Version => "版本",
        DownloadTaskType.Assets => "资源",
        DownloadTaskType.Mod => "模组",
        DownloadTaskType.Resource => "资源包",
        _ => ""
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
