using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.PlayStats;

/// <summary>
/// 游戏时长与最近游玩统计（纯本地，写在 <c>OMCL/stats/playtime.json</c>）。
///
/// - 启动时 <see cref="BeginSession"/> 记一条「进行中」记录；游戏退出时 <see cref="EndSession"/> 结算成正式记录；
/// - 若启动器在游戏结束前就退出了（如「启动后关闭启动器」），下次启动时 <see cref="ReconcilePending"/> 补结算：
///   结束时间优先取游戏日志 <c>logs/latest.log</c> 的最后写入时间，否则用当前时间；
/// - 每新增一条记录都会广播插件事件 <c>GameSessionRecorded</c> 并触发 <see cref="StatsChanged"/>。
/// </summary>
public sealed class PlayStatsService
{
    private const int MaxSessions = 5000;

    private static PlayStatsService? _instance;

    /// <summary>默认单例（使用启动器数据目录下的 playtime.json）。</summary>
    public static PlayStatsService Instance => _instance ??= new PlayStatsService();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _filePath;
    private readonly object _gate = new();
    private PlayStatsData _data;

    public PlayStatsService(string? storagePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(storagePath)
            ? Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "stats", "playtime.json")
            : storagePath!;
        _data = LoadData();
    }

    public string StoragePath => _filePath;

    /// <summary>统计发生变化（新增记录 / 清空）时触发；可能来自后台线程，界面订阅方需切回 UI 线程。</summary>
    public event Action? StatsChanged;

    // ==================== 记录生命周期 ====================

    /// <summary>
    /// 游戏进程已真正跑起来后调用：把上一次遗留的进行中会话结算掉，再写入本次的进行中记录。
    /// </summary>
    public void BeginSession(string versionId, DateTime startedAt, int processId = 0, string? runDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return;

        PlaySessionRecord? reconciled = null;
        lock (_gate)
        {
            reconciled = ReconcilePendingLocked(DateTime.Now);
            _data.Pending = new PendingPlaySession
            {
                VersionId = versionId,
                StartedAt = startedAt,
                ProcessId = processId,
                RunDirectory = runDirectory ?? ""
            };
            SaveDataLocked();
        }

        if (reconciled != null) NotifyRecorded(reconciled);
    }

    /// <summary>
    /// 游戏进程退出时调用（正常 / 崩溃都记）。只有存在匹配本次启动的进行中记录时才写入；
    /// 启动后立即失败（没走到 <see cref="BeginSession"/>）不会被记录。
    /// </summary>
    public void EndSession(string versionId, DateTime startedAt, int exitCode)
    {
        PlaySessionRecord? record = null;
        lock (_gate)
        {
            var pending = _data.Pending;
            if (pending == null) return;
            if (!string.Equals(pending.VersionId, versionId, StringComparison.OrdinalIgnoreCase)) return;
            // 开始时间对不上：不是本次启动对应的进行中记录（如启动后立即退出），直接忽略
            if (Math.Abs((pending.StartedAt - startedAt).TotalSeconds) > 10) return;

            var duration = Math.Max(0, (long)(DateTime.Now - pending.StartedAt).TotalSeconds);
            record = new PlaySessionRecord
            {
                VersionId = pending.VersionId,
                StartedAt = pending.StartedAt,
                DurationSeconds = duration,
                ExitCode = exitCode,
                IsEstimated = false
            };
            _data.Sessions.Add(record);
            _data.Pending = null;
            TrimSessionsLocked();
            SaveDataLocked();
        }

        NotifyRecorded(record!);
    }

    /// <summary>
    /// 启动时调用：如果上次退出启动器时还有游戏没结束（或启动器被强杀），
    /// 在进程已结束的情况下补记一条估算时长的记录；进程仍在运行则保留到下次再看。
    /// </summary>
    public void ReconcilePending()
    {
        PlaySessionRecord? record;
        lock (_gate)
        {
            record = ReconcilePendingLocked(DateTime.Now);
        }

        if (record != null) NotifyRecorded(record);
    }

    // ==================== 查询 ====================

    /// <summary>最近的游玩记录（按开始时间倒序）。</summary>
    public IReadOnlyList<PlaySessionRecord> GetSessions(string? versionId = null, int limit = 0)
    {
        lock (_gate)
        {
            IEnumerable<PlaySessionRecord> query = _data.Sessions;
            if (!string.IsNullOrWhiteSpace(versionId))
                query = query.Where(s => string.Equals(s.VersionId, versionId, StringComparison.OrdinalIgnoreCase));

            query = query.OrderByDescending(s => s.StartedAt);
            if (limit > 0) query = query.Take(limit);

            return query.Select(Clone).ToList();
        }
    }

    /// <summary>整体统计快照。</summary>
    public PlayStatsSummary GetSummary()
    {
        lock (_gate)
        {
            var sessions = _data.Sessions;
            var summary = new PlayStatsSummary();
            if (sessions.Count == 0) return summary;

            summary.TotalSeconds = sessions.Sum(s => s.DurationSeconds);
            summary.TotalLaunches = sessions.Count;

            var last = sessions.OrderByDescending(s => s.StartedAt).First();
            summary.LastVersionId = last.VersionId;
            summary.LastPlayedAt = last.StartedAt.AddSeconds(Math.Max(0, last.DurationSeconds));

            summary.Versions = sessions
                .GroupBy(s => s.VersionId, StringComparer.OrdinalIgnoreCase)
                .Select(g => new VersionPlaySummary
                {
                    VersionId = g.Key,
                    TotalSeconds = g.Sum(s => s.DurationSeconds),
                    LaunchCount = g.Count(),
                    LastPlayedAt = g.Max(s => s.StartedAt.AddSeconds(Math.Max(0, s.DurationSeconds)))
                })
                .OrderByDescending(v => v.TotalSeconds)
                .ThenByDescending(v => v.LastPlayedAt)
                .ToList();

            return summary;
        }
    }

    /// <summary>清空全部已记录会话（保留进行中的会话，游戏退出时仍会记录）。</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            _data.Sessions.Clear();
            SaveDataLocked();
        }
        StatsChanged?.Invoke();
    }

    // ==================== 内部 ====================

    private PlaySessionRecord? ReconcilePendingLocked(DateTime now)
    {
        var pending = _data.Pending;
        if (pending == null) return null;

        if (string.IsNullOrWhiteSpace(pending.VersionId))
        {
            _data.Pending = null;
            SaveDataLocked();
            return null;
        }

        // 进程还在跑：保留，等下次再看
        if (IsProcessStillRunning(pending)) return null;

        var start = pending.StartedAt;
        var end = EstimateEndTime(pending, start, now);
        var duration = Math.Max(0, (long)(end - start).TotalSeconds);

        var record = new PlaySessionRecord
        {
            VersionId = pending.VersionId,
            StartedAt = start,
            DurationSeconds = duration,
            ExitCode = 0,
            IsEstimated = true
        };
        _data.Sessions.Add(record);
        _data.Pending = null;
        TrimSessionsLocked();
        SaveDataLocked();
        return record;
    }

    private static DateTime EstimateEndTime(PendingPlaySession pending, DateTime start, DateTime now)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(pending.RunDirectory))
            {
                var logPath = Path.Combine(pending.RunDirectory, "logs", "latest.log");
                if (File.Exists(logPath))
                {
                    var logTime = File.GetLastWriteTime(logPath);
                    if (logTime >= start && logTime <= now) return logTime;
                }
            }
        }
        catch
        {
            // 读日志时间失败就用当前时间
        }
        return now;
    }

    private static bool IsProcessStillRunning(PendingPlaySession pending)
    {
        if (pending.ProcessId <= 0) return false;

        try
        {
            using var process = Process.GetProcessById(pending.ProcessId);
            if (process.HasExited) return false;

            // 防 PID 复用：进程启动时间应与会话开始时间大致吻合
            try
            {
                var startTime = process.StartTime;
                if (Math.Abs((startTime - pending.StartedAt).TotalMinutes) > 30) return false;
            }
            catch
            {
                // 拿不到启动时间时按仍在运行处理，避免误结算
                return true;
            }

            return true;
        }
        catch (ArgumentException)
        {
            // 进程不存在
            return false;
        }
        catch
        {
            return false;
        }
    }

    private void TrimSessionsLocked()
    {
        if (_data.Sessions.Count <= MaxSessions) return;

        _data.Sessions = _data.Sessions
            .OrderByDescending(s => s.StartedAt)
            .Take(MaxSessions)
            .OrderBy(s => s.StartedAt)
            .ToList();
    }

    private PlayStatsData LoadData()
    {
        try
        {
            if (!File.Exists(_filePath)) return new PlayStatsData();
            var json = File.ReadAllText(_filePath);
            var data = JsonSerializer.Deserialize<PlayStatsData>(json, JsonOptions);
            if (data == null) return new PlayStatsData();
            data.Sessions ??= new List<PlaySessionRecord>();
            return data;
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("PlayStats", $"读取游玩统计失败，按空统计处理: {ex.Message}");
            return new PlayStatsData();
        }
    }

    private void SaveDataLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_data, JsonOptions));
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("PlayStats", $"保存游玩统计失败: {ex.Message}");
        }
    }

    private void NotifyRecorded(PlaySessionRecord record)
    {
        try
        {
            PluginContext.TriggerGlobalEvent(
                IPluginContext.EventNames.GameSessionRecorded,
                PluginPlayStatsMapper.ToPlugin(record));
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("PlayStats", $"广播游玩记录事件失败: {ex.Message}");
        }

        StatsChanged?.Invoke();
    }

    private static PlaySessionRecord Clone(PlaySessionRecord s) => new()
    {
        VersionId = s.VersionId,
        StartedAt = s.StartedAt,
        DurationSeconds = s.DurationSeconds,
        ExitCode = s.ExitCode,
        IsEstimated = s.IsEstimated
    };
}
