using System;
using System.Threading.Tasks;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Utils;
using ObsMCLauncher.Desktop.Services;
using ObsMCLauncher.Desktop.ViewModels;
using ObsMCLauncher.Desktop.Views;
using ObsMCLauncher.Desktop.Views.SettingsPages;
using ObsMCLauncher.Desktop.Windows;

namespace ObsMCLauncher.Desktop;

public partial class App : Application
{
    private readonly object _crashLock = new();
    private bool _crashWindowShowing;
    private bool _crashExitRequested;
    private Grid? _singleViewHost;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            InitializeDesktop(desktop);
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activityLifetime)
        {
            activityLifetime.MainViewFactory = CreateSingleViewRoot;
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = CreateSingleViewRoot();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>桌面端与单视图共用的前期初始化（数据根、主题、异常处理）。</summary>
    private static LauncherConfig InitializeCore()
    {
        // ⚠️ 必须在读配置之前：macOS(.app 内) / Linux AppImage 上数据根会从程序目录换到用户目录，
        // 而 LauncherConfig.Load() 会顺手 CreateDirectory(新根/OMCL/config)。若先读配置，
        // 迁移就会看到"目标已存在"而跳过，老数据留在包里等下一次更新被整包替换掉。
        ObsMCLauncher.Core.Bootstrap.LauncherBootstrap.Initialize();
        PlatformShell.OpenUrlHandler = url => AppHost.OpenUrlFromCore(url);

        var config = LauncherConfig.Load();

        // 强制 FluentAvalonia 使用强调色，避免回退到系统蓝
        var faTheme = Application.Current?.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();
        if (faTheme != null)
        {
            faTheme.CustomAccentColor = ParseAccentColor(config.AccentColor);
        }

        // 首次启动：默认使用深色主题（0=深色），并立即落盘
        // （必须在创建 MainWindowViewModel 之前，主题由 SettingsViewModel 构造时应用）
        if (!config.WelcomeCompleted && config.ThemeMode != 0)
        {
            config.ThemeMode = 0;
            config.Save();
        }

        return config;
    }

    private void InitializeDesktop(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var config = InitializeCore();

        // 设置为显式关闭模式，防止异常时应用自动退出
        desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;

        SetupExceptionHandling();

        ObsMCLauncher.Core.Services.UpdateService.Initialize(config.UpdateChannel);

        // 标题栏策略必须在任何窗口创建前定好：默认自定义标题栏，配置里开了才用系统标题栏
        WindowChrome.Initialize(config.UseSystemTitleBar);

        // 欢迎向导在设置页里改过的选项会写进配置文件，而主界面的 VM 此时已经持有一份
        // 更早加载的副本；向导完成后必须让它重读一次，否则设置页之后任何一次自动保存
        // 都会把向导的改动整体覆盖回去（例如强调色被改回旧值）
        var mainViewModel = new MainWindowViewModel();
        var mainWindow = new MainWindow
        {
            DataContext = mainViewModel,
        };

        if (!config.WelcomeCompleted)
        {
            // 首次启动：只显示欢迎窗口，流程完成后才显示主界面
            var welcome = new WelcomeWindow(isFirstRun: true);
            welcome.Closed += (_, _) =>
            {
                if (welcome.IsCompleted)
                {
                    mainViewModel.Settings.Reload();

                    // MainWindow 是普通属性，运行期重新赋值不会自动 Show，需手动显示
                    desktop.MainWindow = mainWindow;
                    mainWindow.Show();
                }
                else if (!IsCrashFlowActive)
                {
                    // 未完成流程即关闭欢迎窗口：视为取消启动
                    desktop.Shutdown();
                }
            };
            desktop.MainWindow = welcome;
        }
        else
        {
            desktop.MainWindow = mainWindow;
        }
    }

    /// <summary>
    /// Android 等单视图宿主：返回根控件，并在欢迎页与主界面之间切换。
    /// </summary>
    private Control CreateSingleViewRoot()
    {
        var config = InitializeCore();
        SetupExceptionHandling();

        var mainViewModel = new MainWindowViewModel();

        var host = new Grid();
        _singleViewHost = host;
        AppHost.SetSingleViewRoot(host);

        void ShowMain()
        {
            host.Children.Clear();
            host.Children.Add(new MainShell { DataContext = mainViewModel });
        }

        void ShowWelcome()
        {
            var welcome = new WelcomeView { DataContext = new WelcomeViewModel(isFirstRun: true) };
            welcome.Completed += (_, _) =>
            {
                mainViewModel.Settings.Reload();
                ShowMain();
            };
            host.Children.Clear();
            host.Children.Add(welcome);
        }

        if (!config.WelcomeCompleted)
            ShowWelcome();
        else
            ShowMain();

        return host;
    }

    /// <summary>把配置中的强调色解析为 Color，非法或为空回退默认绿</summary>
    private static Color ParseAccentColor(string? hex)
        => Color.TryParse(hex, out var c) && hex != "#10B981" ? c : Color.Parse(Services.AppearanceApplier.DefaultAccentHex);

    /// <summary>开发者控制台 welcome 指令：手动打开欢迎窗口（不影响完成标记）。</summary>
    public static void ShowWelcomeWindow()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
            return;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var welcome = new WelcomeWindow(isFirstRun: false);
            welcome.Closed += (_, _) =>
            {
                if (welcome.IsCompleted)
                {
                    // 向导改过配置，主界面持有的旧副本要重读（同首次启动那条路径）
                    NavigationStore.MainWindow?.Settings.Reload();
                }
            };
            welcome.Show();
        });
    }

    /// <summary>崩溃窗口流程是否激活（此时关闭其他窗口不应触发退出逻辑）</summary>
    public bool IsCrashFlowActive
    {
        get
        {
            lock (_crashLock)
            {
                return _crashWindowShowing;
            }
        }
    }

    private void SetupExceptionHandling()
    {
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            ShowCrashWindow(e.ExceptionObject as Exception);
        };

        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (s, e) =>
        {
            ShowCrashWindow(e.Exception);
            e.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            ShowCrashWindow(e.Exception);
            e.SetObserved();
        };
    }

    private static string BuildCrashReport(Exception exception)
        => $@"=== ObsMCLauncher 崩溃报告 ===
时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}
版本: {Core.Utils.VersionInfo.DisplayVersion}
操作系统: {Environment.OSVersion}
运行时: {Environment.Version}

=== 异常类型 ===
{exception.GetType().FullName}

=== 异常消息 ===
{exception.Message}

=== 堆栈跟踪 ===
{exception.StackTrace}

=== 内部异常 ===
{(exception.InnerException != null ? $"{exception.InnerException.GetType().FullName}: {exception.InnerException.Message}\n{exception.InnerException.StackTrace}" : "无")}
";

    private void ShowCrashWindow(Exception? exception)
    {
        if (exception == null) return;

        lock (_crashLock)
        {
            if (_crashWindowShowing) return;
            _crashWindowShowing = true;
        }

        var summary = exception.Message ?? "未知错误";
        var report = BuildCrashReport(exception);

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // 单视图宿主（Android）没有第二个窗口可开，直接替换根内容
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            {
                ShowSingleViewCrash(summary, report);
                return;
            }

            try
            {
                // 崩溃窗口出现后，销毁主界面和其他窗口（保持 crash 指令预览窗口除外）
                foreach (var w in desktop.Windows.ToList())
                {
                    // 关闭所有非 CrashWindow 的窗口
                    if (w is not CrashWindow)
                    {
                        try { w.Close(); } catch { }
                    }
                }

                // 确保主窗口引用被清理，避免残留
                try { desktop.MainWindow = null; } catch { }
            }
            catch { }

            var crashWindow = new CrashWindow(summary, report);
            crashWindow.Closed += (_, _) =>
            {
                lock (_crashLock)
                {
                    _crashWindowShowing = false;
                }

                // 崩溃窗口关闭即退出应用（OnExplicitShutdown 不会自动退出）。
                // 防重入：Shutdown 会再次关闭本窗口，避免重复触发。
                if (!_crashExitRequested)
                {
                    _crashExitRequested = true;
                    (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(-1);
                }
            };
            crashWindow.Show();
        });
    }

    private void ShowSingleViewCrash(string summary, string report)
    {
        try
        {
            var host = _singleViewHost;
            var topLevel = host != null ? TopLevel.GetTopLevel(host) : null;

            if (host == null || topLevel == null)
            {
                Environment.Exit(-1);
                return;
            }

            host.Children.Clear();
            host.Children.Add(new CrashView
            {
                DataContext = new CrashWindowViewModel(summary, report, topLevel)
            });
        }
        catch
        {
            Environment.Exit(-1);
        }
    }

    // 仅用于开发者控制台的 crash 指令：不销毁其他窗口
    public static void ShowCrashWindowPreview(string summary, string report)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
            {
                if (Application.Current is App app)
                {
                    app.ShowSingleViewCrash(summary, report);
                }
                return;
            }

            var crashWindow = new CrashWindow(summary, report);
            crashWindow.Show();
        });
    }

    // 主页卡片点击（模板定义在 App 级，真实主页与设置页模拟器共用）
    public void Card_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: HomeComponentViewModel { Card: { } card } vm })
        {
            return;
        }

        // 编辑器预览里的点击只用于选择组件，不触发卡片命令
        if (sender is Control c && c.FindAncestorOfType<SettingsHomePage>() != null)
        {
            return;
        }

        vm.Owner.CardClickCommand.Execute(card);
    }
}
