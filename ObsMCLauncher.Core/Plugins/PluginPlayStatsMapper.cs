using System.Linq;
using ObsMCLauncher.Core.Models;

namespace ObsMCLauncher.Core.Plugins;

/// <summary>内部游玩统计模型 → 面向插件的 DTO 映射（无 UI 可单测）。</summary>
public static class PluginPlayStatsMapper
{
    public static PluginPlaySessionInfo ToPlugin(PlaySessionRecord record) => new()
    {
        VersionId = record.VersionId,
        StartedAt = record.StartedAt,
        DurationSeconds = record.DurationSeconds,
        ExitCode = record.ExitCode,
        IsEstimated = record.IsEstimated
    };

    public static PluginVersionPlayStats ToPlugin(VersionPlaySummary summary) => new()
    {
        VersionId = summary.VersionId,
        TotalSeconds = summary.TotalSeconds,
        LaunchCount = summary.LaunchCount,
        LastPlayedAt = summary.LastPlayedAt
    };

    public static PluginPlayStatsSummary ToPlugin(PlayStatsSummary summary) => new()
    {
        TotalSeconds = summary.TotalSeconds,
        TotalLaunches = summary.TotalLaunches,
        LastPlayedAt = summary.LastPlayedAt,
        LastVersionId = summary.LastVersionId,
        Versions = summary.Versions.Select(ToPlugin).ToList()
    };
}
