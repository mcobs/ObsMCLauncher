using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ObsMCLauncher.Desktop.Services;
using ObsMCLauncher.Desktop.ViewModels;

namespace ObsMCLauncher.Desktop.Views;

/// <summary>
/// 桌面端主窗口：只负责窗口外观（标题栏 / 关闭退出）。
/// 界面内容在 <see cref="MainShell"/> 里，与 Android 单视图共用。
/// </summary>
public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private bool _shutdownRequested;

    public MainWindow()
    {
        InitializeComponent();

        WindowChrome.Apply(this);

        DataContextChanged += (_, _) => _vm = DataContext as MainWindowViewModel;
        _vm = DataContext as MainWindowViewModel;

        Closing += MainWindow_Closing;
    }

    private void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        // 防重入：desktop.Shutdown() 会再次对本窗口 CloseCore 并再次触发 Closing，
        // 不拦截会形成 关闭→Shutdown→再关闭 的无限递归，最终栈溢出。
        if (_shutdownRequested) return;

        // 崩溃流程会主动关闭主窗口：此时不能触发退出，否则崩溃窗口来不及显示
        if (Application.Current is App app && app.IsCrashFlowActive) return;

        // ShutdownMode 为 OnExplicitShutdown：关闭主窗口即视为退出应用。
        // 系统标题栏的关闭按钮与“启动后关闭启动器”设置都走这里，避免进程残留。
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _shutdownRequested = true;

            // 先停壁纸：它会 Join 后台解码线程并释放非托管帧缓冲，
            // 不能让解码线程在窗口/合成器拆除期间继续写内存（设计文档 §5.3「资源释放」）
            _vm?.Wallpaper.Dispose();

            desktop.Shutdown();
        }
    }
}
