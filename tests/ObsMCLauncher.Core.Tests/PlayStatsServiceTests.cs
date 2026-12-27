using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services.PlayStats;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 游玩时长统计测试：会话开始/结束、立即失败不记、补结算（日志时间估算 / 进程仍在运行则不结算）、
/// 统计聚合、清空、持久化与损坏容错，以及插件 API 与 GameSessionRecorded 事件。全部使用临时文件。
/// </summary>
public class PlayStatsServiceTests : IDisposable
{
    private const string PluginId = "playstats-test";

    private static readonly Func<PlayStatsService> OriginalPluginFactory = PluginContext.PlayStatsServiceFactory;

    private readonly string _root;
    private readonly string _storagePath;

    public PlayStatsServiceTests()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);
        _root = Path.Combine(Path.GetTempPath(), "omcl_playstats_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _storagePath = Path.Combine(_root, "OMCL", "stats", "playtime.json");
    }

    public void Dispose()
    {
        PluginContext.RemovePluginEventHandlers(PluginId);
        PluginContext.PlayStatsServiceFactory = OriginalPluginFactory;

        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 清理失败不影响测试结果
        }
    }

    private PluginContext SubscribeEvents(List<PluginPlaySessionInfo> events)
    {
        var ctx = new PluginContext(PluginId);
        ctx.SubscribeEvent(IPluginContext.EventNames.GameSessionRecorded,
            data => { if (data is PluginPlaySessionInfo e) events.Add(e); });
        return ctx;
    }

    // ==================== 基本记录 ====================

    [Fact]
    public void BeginAndEndSession_RecordsDurationAndBroadcastsEvent()
    {
        var service = new PlayStatsService(_storagePath);
        var events = new List<PluginPlaySessionInfo>();
        SubscribeEvents(events);

        var startedAt = DateTime.Now.AddSeconds(-120);
        service.BeginSession("1.21.1-Fabric", startedAt, processId: 0);
        service.EndSession("1.21.1-Fabric", startedAt, exitCode: 1);

        var sessions = service.GetSessions();
        var record = Assert.Single(sessions);
        Assert.Equal("1.21.1-Fabric", record.VersionId);
        Assert.InRange(record.DurationSeconds, 115, 130);
        Assert.Equal(1, record.ExitCode);
        Assert.False(record.IsEstimated);

        var summary = service.GetSummary();
        Assert.Equal(1, summary.TotalLaunches);
        Assert.InRange(summary.TotalSeconds, 115, 130);
        Assert.Equal("1.21.1-Fabric", summary.LastVersionId);
        Assert.NotNull(summary.LastPlayedAt);

        var evt = Assert.Single(events);
        Assert.Equal("1.21.1-Fabric", evt.VersionId);
        Assert.InRange(evt.DurationSeconds, 115, 130);
        Assert.Equal(1, evt.ExitCode);
        Assert.False(evt.IsEstimated);
    }

    [Fact]
    public void EndSession_WithoutBegin_DoesNotRecord()
    {
        var service = new PlayStatsService(_storagePath);
        var startedAt = DateTime.Now.AddSeconds(-10);

        service.EndSession("v", startedAt, 1);

        Assert.Empty(service.GetSessions());
        Assert.Equal(0, service.GetSummary().TotalLaunches);
    }

    [Fact]
    public void EndSession_WithMismatchedStartTime_IsIgnored()
    {
        var service = new PlayStatsService(_storagePath);
        var beginAt = DateTime.Now.AddSeconds(-5);
        service.BeginSession("v1", beginAt);

        // 开始时间对不上（不是本次启动对应的进行中记录）
        service.EndSession("v1", beginAt.AddSeconds(-60), 0);
        Assert.Empty(service.GetSessions());

        // 版本对不上也忽略
        service.EndSession("v2", beginAt, 0);
        Assert.Empty(service.GetSessions());
    }

    // ==================== 聚合与持久化 ====================

    [Fact]
    public void Summary_AggregatesPerVersion_AndSessionsSupportFilterAndLimit()
    {
        // 直接写文件构造历史数据再读取，避免等待真实时间
        var data = new PlayStatsData
        {
            Sessions = new List<PlaySessionRecord>
            {
                new() { VersionId = "A", StartedAt = DateTime.Now.AddHours(-5), DurationSeconds = 3600, ExitCode = 0 },
                new() { VersionId = "B", StartedAt = DateTime.Now.AddHours(-3), DurationSeconds = 7200, ExitCode = 1 },
                new() { VersionId = "A", StartedAt = DateTime.Now.AddHours(-1), DurationSeconds = 1800, ExitCode = 0 }
            }
        };
        Directory.CreateDirectory(Path.GetDirectoryName(_storagePath)!);
        File.WriteAllText(_storagePath, JsonSerializer.Serialize(data));

        var loaded = new PlayStatsService(_storagePath);
        var summary = loaded.GetSummary();

        Assert.Equal(3, summary.TotalLaunches);
        Assert.Equal(12600, summary.TotalSeconds);
        Assert.Equal("A", summary.LastVersionId);
        Assert.NotNull(summary.LastPlayedAt);
        Assert.True(summary.LastPlayedAt > DateTime.Now.AddMinutes(-120));

        Assert.Equal(2, summary.Versions.Count);
        Assert.Equal("B", summary.Versions[0].VersionId); // 7200 秒最多
        Assert.Equal(7200, summary.Versions[0].TotalSeconds);
        Assert.Equal(1, summary.Versions[0].LaunchCount);
        Assert.Equal("A", summary.Versions[1].VersionId);
        Assert.Equal(5400, summary.Versions[1].TotalSeconds);
        Assert.Equal(2, summary.Versions[1].LaunchCount);

        // 过滤与限制，按开始时间倒序
        var onlyA = loaded.GetSessions("A");
        Assert.Equal(2, onlyA.Count);
        Assert.True(onlyA[0].StartedAt > onlyA[1].StartedAt);
        Assert.All(onlyA, s => Assert.Equal("A", s.VersionId));

        var latest1 = loaded.GetSessions(limit: 1);
        Assert.Single(latest1);
        Assert.Equal("A", latest1[0].VersionId);
        Assert.Equal(1800, latest1[0].DurationSeconds);

        Assert.Equal(2, loaded.GetSessions("A", limit: 2).Count);
        Assert.Empty(loaded.GetSessions("missing"));
    }

    [Fact]
    public void CorruptFile_LoadsAsEmpty_AndCanRecordAgain()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_storagePath)!);
        File.WriteAllText(_storagePath, "{ this is not valid json");

        var service = new PlayStatsService(_storagePath);
        Assert.Empty(service.GetSessions());
        Assert.Equal(0, service.GetSummary().TotalLaunches);

        var startedAt = DateTime.Now.AddSeconds(-5);
        service.BeginSession("v", startedAt);
        service.EndSession("v", startedAt, 0);
        Assert.Single(service.GetSessions());

        // 落盘的是合法 JSON，重新加载仍可读
        var reloaded = new PlayStatsService(_storagePath);
        Assert.Single(reloaded.GetSessions());
    }

    [Fact]
    public void ClearAll_ClearsSessions_ButKeepsPendingSession()
    {
        var service = new PlayStatsService(_storagePath);
        var events = new List<PluginPlaySessionInfo>();
        SubscribeEvents(events);

        var first = DateTime.Now.AddSeconds(-30);
        service.BeginSession("old", first);
        service.EndSession("old", first, 0);
        Assert.Single(service.GetSessions());

        // 开始一局新的、尚未结束的会话后清空统计
        var current = DateTime.Now.AddSeconds(-5);
        service.BeginSession("running", current);
        service.ClearAll();

        Assert.Empty(service.GetSessions());
        Assert.Equal(0, service.GetSummary().TotalLaunches);

        // 清空不丢弃进行中的会话：结束后仍会被记下
        service.EndSession("running", current, 0);
        var record = Assert.Single(service.GetSessions());
        Assert.Equal("running", record.VersionId);
    }

    // ==================== 补结算（启动后关闭启动器等场景） ====================

    [Fact]
    public void ReconcilePending_UsesGameLogTime_WhenProcessIsGone()
    {
        var runDir = Path.Combine(_root, "run");
        Directory.CreateDirectory(Path.Combine(runDir, "logs"));
        var startedAt = DateTime.Now.AddMinutes(-20);

        var service1 = new PlayStatsService(_storagePath);
        service1.BeginSession("v", startedAt, processId: 0, runDirectory: runDir);

        // 游戏日志最后写入时间 = 开始后 10 分钟
        var logPath = Path.Combine(runDir, "logs", "latest.log");
        File.WriteAllText(logPath, "log", Encoding.UTF8);
        File.SetLastWriteTime(logPath, startedAt.AddMinutes(10));

        var service2 = new PlayStatsService(_storagePath);
        var events = new List<PluginPlaySessionInfo>();
        SubscribeEvents(events);
        service2.ReconcilePending();

        var record = Assert.Single(service2.GetSessions());
        Assert.Equal("v", record.VersionId);
        Assert.True(record.IsEstimated);
        Assert.InRange(record.DurationSeconds, 595, 610);

        var evt = Assert.Single(events);
        Assert.True(evt.IsEstimated);
        Assert.Equal("v", evt.VersionId);

        // 进行中记录已清理，再次结算不会重复添加
        service2.ReconcilePending();
        Assert.Single(service2.GetSessions());
    }

    [Fact]
    public void ReconcilePending_FallsBackToNow_WhenNoLogOrProcessIsRunning()
    {
        // 没有日志文件 → 用当前时间估算
        var startedAt = DateTime.Now.AddMinutes(-30);
        var service1 = new PlayStatsService(_storagePath);
        service1.BeginSession("v-now", startedAt, processId: 0);
        var service2 = new PlayStatsService(_storagePath);
        service2.ReconcilePending();
        var record = Assert.Single(service2.GetSessions());
        Assert.True(record.IsEstimated);
        Assert.InRange(record.DurationSeconds, 1795, 1810);

        // 进程仍在运行（使用当前测试进程 PID）→ 不结算
        var storage2 = Path.Combine(_root, "running.json");
        var runner = new PlayStatsService(storage2);
        runner.BeginSession("v-running", DateTime.Now, processId: Environment.ProcessId);
        var reloaded = new PlayStatsService(storage2);
        reloaded.ReconcilePending();
        Assert.Empty(reloaded.GetSessions());
    }

    [Fact]
    public void ReconcilePending_FromInsideBeginSession_SettlesOldPendingBeforeNewOne()
    {
        var service = new PlayStatsService(_storagePath);
        var oldStart = DateTime.Now.AddMinutes(-15);
        service.BeginSession("old", oldStart, processId: 0);

        // 本身份再次启动游戏：BeginSession 先结算旧的进行中会话
        var newStart = DateTime.Now.AddSeconds(-1);
        service.BeginSession("new", newStart, processId: 0);

        var oldRecord = Assert.Single(service.GetSessions());
        Assert.Equal("old", oldRecord.VersionId);
        Assert.True(oldRecord.IsEstimated);

        // 再结束新会话 → 两条记录
        service.EndSession("new", newStart, 0);
        Assert.Equal(2, service.GetSessions().Count);
    }

    // ==================== 格式化 ====================

    [Theory]
    [InlineData(0, "0 秒")]
    [InlineData(45, "45 秒")]
    [InlineData(60, "1 分钟")]
    [InlineData(3599, "59 分钟")]
    [InlineData(3600, "1 小时")]
    [InlineData(3660, "1 小时 1 分")]
    [InlineData(9000, "2 小时 30 分")]
    public void FormatDuration_ProducesReadableText(long seconds, string expected)
    {
        Assert.Equal(expected, PlayStatsFormat.Duration(seconds));
    }

    // ==================== 插件 API ====================

    [Fact]
    public void PluginApi_GetPlayStatsAndSessions_ReturnSnapshotsAndEvents()
    {
        var service = new PlayStatsService(_storagePath);
        PluginContext.PlayStatsServiceFactory = () => service;

        var events = new List<PluginPlaySessionInfo>();
        var ctx = SubscribeEvents(events);

        // 空统计
        var empty = ctx.GetPlayStats();
        Assert.Equal(0, empty.TotalLaunches);
        Assert.Equal(0, empty.TotalSeconds);
        Assert.Null(empty.LastPlayedAt);
        Assert.Empty(empty.Versions);
        Assert.Empty(ctx.GetPlaySessions());

        // 记两条
        var t1 = DateTime.Now.AddMinutes(-40);
        service.BeginSession("alpha", t1);
        service.EndSession("alpha", t1, 0);

        var t2 = DateTime.Now.AddMinutes(-10);
        service.BeginSession("beta", t2);
        service.EndSession("beta", t2, 2);

        var stats = ctx.GetPlayStats();
        Assert.Equal(2, stats.TotalLaunches);
        Assert.True(stats.TotalSeconds >= 2900);
        Assert.Equal("beta", stats.LastVersionId);
        Assert.NotNull(stats.LastPlayedAt);
        Assert.Equal(2, stats.Versions.Count);

        var all = ctx.GetPlaySessions();
        Assert.Equal(2, all.Count);
        Assert.Equal("beta", all[0].VersionId); // 倒序
        Assert.Equal("alpha", all[1].VersionId);

        var onlyAlpha = ctx.GetPlaySessions("alpha");
        var alpha = Assert.Single(onlyAlpha);
        Assert.Equal("alpha", alpha.VersionId);
        Assert.Equal(0, alpha.ExitCode);

        var limited = ctx.GetPlaySessions(limit: 1);
        Assert.Single(limited);
        Assert.Equal("beta", limited[0].VersionId);

        Assert.Equal(2, events.Count);
        Assert.Equal("beta", events[1].VersionId);
        Assert.Equal(2, events[1].ExitCode);
    }
}
