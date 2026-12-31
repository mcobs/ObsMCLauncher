using System;
using Avalonia.Controls;
using FluentAvalonia.UI.Media.Animation;
using FluentAvalonia.UI.Navigation;
using ObsMCLauncher.Desktop.ViewModels;

namespace ObsMCLauncher.Desktop.Windows;

/// <summary>
/// 欢迎向导内容（不含窗口外壳），桌面 WelcomeWindow 与 Android 单视图共用。
/// DataContext 由宿主设为 <see cref="WelcomeViewModel"/>。
/// </summary>
public partial class WelcomeView : UserControl
{
    private WelcomeViewModel? _vm;
    private bool _isLoaded;
    private bool _frameNavigated;

    /// <summary>是否完成了欢迎流程</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>欢迎流程完成（桌面端据此关窗，Android 端据此切到主界面）</summary>
    public event EventHandler? Completed;

    public WelcomeView()
    {
        InitializeComponent();

        WelcomeFrame.NavigationPageFactory = new Views.ViewModelPageFactory();

        DataContextChanged += (_, _) => HookVm();
        Loaded += OnLoaded;
        HookVm();
    }

    private void HookVm()
    {
        if (_vm != null)
        {
            _vm.Completed -= OnVmCompleted;
            _vm.PageNavigationRequested -= OnPageNavigationRequested;
        }

        _vm = DataContext as WelcomeViewModel;

        if (_vm != null)
        {
            _vm.Completed += OnVmCompleted;
            _vm.PageNavigationRequested += OnPageNavigationRequested;
        }

        TryNavigateFirst();
    }

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _isLoaded = true;

        // 内容区淡入
        ContentRoot.Classes.Add("anim");

        TryNavigateFirst();
    }

    private void TryNavigateFirst()
    {
        if (!_isLoaded || _frameNavigated || _vm == null) return;

        _frameNavigated = true;
        WelcomeFrame.NavigateFromObject(_vm.Page, new FAFrameNavigationOptions
        {
            IsNavigationStackEnabled = false,
            TransitionInfoOverride = new FAEntranceNavigationTransitionInfo()
        });
    }

    private void OnVmCompleted(object? sender, EventArgs e)
    {
        IsCompleted = true;
        Completed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPageNavigationRequested(object? sender, object pageVm)
    {
        WelcomeFrame.NavigateFromObject(pageVm, new FAFrameNavigationOptions
        {
            IsNavigationStackEnabled = false,
            TransitionInfoOverride = new FAEntranceNavigationTransitionInfo()
        });
    }
}
