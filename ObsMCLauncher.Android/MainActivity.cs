using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using ObsMCLauncher.Core.Services.Launch;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Android;

[Activity(
    Label = "黑曜石MC启动器",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    Exported = true,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode |
                           ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density)]
public class MainActivity : AvaloniaMainActivity
{
    // 系统栏/刘海避让交给 Avalonia 的 AutoSafeAreaPadding（默认开启）处理，
    // 这里不手动给 Android 视图加 padding，让应用背景能铺满到系统栏后面

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // 注册 Core 的游戏宿主桥：HomeViewModel 等启动入口经 AndroidGameHost 拉起 GameActivity
        AndroidGameHost.SetLauncher(new AndroidGameActivityLauncher(this));
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode == AndroidGameActivityLauncher.RequestStartGame)
        {
            // 结果详情以状态文件为准（AndroidGameLauncher 轮询），这里只留一条日志线索
            DebugLogger.Info("AndroidGameHost", $"GameActivity finished, resultCode={(int)resultCode}");
        }
    }
}
