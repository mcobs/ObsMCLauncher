using System;
using System.Collections.Generic;

namespace ObsMCLauncher.Core.Models;

/// <summary>一次游玩的记录（游戏进程退出后写入，或下次启动时补结算）。</summary>
public class PlaySessionRecord
{
    public string VersionId { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public long DurationSeconds { get; set; }
    public int ExitCode { get; set; }

    /// <summary>是否在下次启动时补结算（结束时间按游戏日志最后写入时间或下次启动时间估算）。</summary>
    public bool IsEstimated { get; set; }
}

/// <summary>「进行中」的游玩会话：启动时写入，正常退出时消掉；用于「启动后关闭启动器」场景补结算。</summary>
public class PendingPlaySession
{
    public string VersionId { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public int ProcessId { get; set; }
    public string RunDirectory { get; set; } = "";
}

/// <summary>playtime.json 的落盘结构。</summary>
public class PlayStatsData
{
    public List<PlaySessionRecord> Sessions { get; set; } = new();
    public PendingPlaySession? Pending { get; set; }
}

/// <summary>单个版本的累计游玩统计。</summary>
public class VersionPlaySummary
{
    public string VersionId { get; set; } = "";
    public long TotalSeconds { get; set; }
    public int LaunchCount { get; set; }
    public DateTime LastPlayedAt { get; set; }
}

/// <summary>整体游玩统计快照。</summary>
public class PlayStatsSummary
{
    public long TotalSeconds { get; set; }
    public int TotalLaunches { get; set; }
    public DateTime? LastPlayedAt { get; set; }
    public string? LastVersionId { get; set; }

    /// <summary>各版本累计，按累计时长从高到低。</summary>
    public List<VersionPlaySummary> Versions { get; set; } = new();
}

/// <summary>游玩时长 / 时间的显示格式化工具。</summary>
public static class PlayStatsFormat
{
    public static string Duration(long totalSeconds)
    {
        if (totalSeconds <= 0) return "0 秒";
        if (totalSeconds < 60) return $"{totalSeconds} 秒";

        var minutes = totalSeconds / 60;
        if (minutes < 60) return $"{minutes} 分钟";

        var hours = minutes / 60;
        var remainingMinutes = minutes % 60;
        return remainingMinutes == 0 ? $"{hours} 小时" : $"{hours} 小时 {remainingMinutes} 分";
    }

    public static string RelativeTime(DateTime time)
    {
        var diff = DateTime.Now - time;
        if (diff.TotalSeconds < 60) return "刚刚";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} 分钟前";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} 小时前";
        if (diff.TotalDays < 2) return "昨天";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays} 天前";
        return time.ToString("yyyy-MM-dd HH:mm");
    }
}
