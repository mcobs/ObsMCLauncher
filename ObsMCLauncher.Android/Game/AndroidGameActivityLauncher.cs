using Android.Content;
using ObsMCLauncher.Core.Services.Launch;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Android;

/// <summary>
/// Core 的 Android 游戏宿主桥实现：拉起 <c>GameActivity</c>（独立 :game 进程）并支持按 pid 终止。
/// C# 绑定类来自 GameRuntime/java 的 AndroidJavaSource 自动生成（cn.mcobs.obsmclauncher.game.GameActivity）。
/// </summary>
public sealed class AndroidGameActivityLauncher : IAndroidGameActivityLauncher
{
    /// <summary>startActivityForResult 的请求码（GameActivity 是应用内唯一被 startActivityForResult 的目标）。</summary>
    public const int RequestStartGame = 9001;

    private readonly MainActivity _activity;

    public AndroidGameActivityLauncher(MainActivity activity)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
    }

    public string NativeLibraryDir => _activity.ApplicationInfo?.NativeLibraryDir ?? "";

    public void StartGameActivity(string specPath)
    {
        // spec 已由 Core 写盘（OMCL/logs/mc-<version>-spec.json），Intent 只传路径，避免令牌进 Intent 日志
        var intent = new Intent(_activity, typeof(CN.Mcobs.Obsmclauncher.Game.GameActivity));
        intent.PutExtra(GameActivityExtras.SpecPath, specPath);
        _activity.StartActivityForResult(intent, RequestStartGame);
        DebugLogger.Info("AndroidGameHost", $"GameActivity started, spec={specPath}");
    }

    public bool KillGameProcess(int pid)
    {
        try
        {
            // :game 进程与应用同 UID，shell kill 允许；GameActivity 返回键是另一条终止路径
            var runtime = Java.Lang.Runtime.GetRuntime();
            if (runtime == null)
            {
                return false;
            }
            using var process = runtime.Exec(new[] { "sh", "-c", "kill -9 " + pid });
            if (process == null)
            {
                return false;
            }
            process.WaitFor();
            return process.ExitValue() == 0;
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("AndroidGameHost", $"kill -9 {pid} failed: {ex.Message}");
            return false;
        }
    }
}

/// <summary>GameActivity Intent extra 的键（与 GameActivity.EXTRA_SPEC_PATH 对齐）。</summary>
internal static class GameActivityExtras
{
    public const string SpecPath = "spec";
}
