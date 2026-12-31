using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Android;

[Application]
public class AndroidApplication : AvaloniaAndroidApplication<ObsMCLauncher.Desktop.App>
{
    protected AndroidApplication(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        // 外部私有目录 /storage/emulated/0/Android/data/<包名>/files：
        // 应用可自由读写，不需要任何存储权限；OMCL 与 .minecraft 都放在这里
        var externalRoot = GetExternalFilesDir(null)?.AbsolutePath;
        var internalRoot = FilesDir?.AbsolutePath;

        VersionInfo.SetBaseDirectoryOverride(externalRoot);
        VersionInfo.SetInternalDirectoryOverride(internalRoot);

        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
