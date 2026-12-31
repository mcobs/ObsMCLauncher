using Avalonia.Controls;

namespace ObsMCLauncher.Desktop.Windows;

/// <summary>
/// 启动器崩溃诊断内容（不含窗口外壳）。
/// 桌面端放在 CrashWindow 里显示，Android 端直接替换单视图根内容显示。
/// </summary>
public partial class CrashView : UserControl
{
    public CrashView()
    {
        InitializeComponent();
    }
}
