using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using ObsMCLauncher.Desktop.Services;
using ObsMCLauncher.Desktop.ViewModels;

namespace ObsMCLauncher.Desktop.Windows;

/// <summary>
/// 欢迎窗口：首次启动时在主窗口显示前打开（流程不过完不显示主界面）。
/// 界面内容在 <see cref="WelcomeView"/> 中，与 Android 单视图共用。
/// 流程未完成就手动关闭时弹确认框，确认退出才真正关窗。
/// </summary>
public partial class WelcomeWindow : Window
{
    private readonly WelcomeViewModel _vm;
    private bool _forceClose;
    private bool _closePromptShowing;

    /// <summary>是否完成了欢迎流程（未完成即关闭窗口视为取消启动）</summary>
    public bool IsCompleted => WelcomeRoot.IsCompleted;

    public WelcomeWindow() : this(isFirstRun: false)
    {
    }

    public WelcomeWindow(bool isFirstRun = false)
    {
        InitializeComponent();

        WindowChrome.Apply(this);

        _vm = new WelcomeViewModel(isFirstRun);
        DataContext = _vm;

        WelcomeRoot.Completed += (_, _) => Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        // 流程完成、已确认退出或崩溃流程中的关闭直接放行
        if (IsCompleted || _forceClose || (Application.Current as App)?.IsCrashFlowActive == true)
            return;

        // 未完成就手动关闭：先弹确认框
        e.Cancel = true;
        if (!_closePromptShowing)
        {
            _ = ConfirmCloseAsync();
        }
    }

    private async Task ConfirmCloseAsync()
    {
        _closePromptShowing = true;
        try
        {
            var dialog = new FAContentDialog
            {
                Title = "退出 ObsMCLauncher",
                Content = new TextBlock
                {
                    Text = "您需要完成设置才能开始使用本应用。关闭此窗口将直接退出应用。",
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420
                },
                PrimaryButtonText = "退出",
                CloseButtonText = "取消",
                DefaultButton = FAContentDialogButton.Close
            };

            var result = await dialog.ShowAsync(this);
            if (result == FAContentDialogResult.Primary)
            {
                _forceClose = true;
                Close();
            }
        }
        finally
        {
            _closePromptShowing = false;
        }
    }
}
