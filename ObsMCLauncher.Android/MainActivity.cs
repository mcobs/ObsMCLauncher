using Android.App;
using Android.Content.PM;
using Avalonia.Android;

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
}
