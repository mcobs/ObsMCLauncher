#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObsMCLauncher.Core.Media;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Download;
using ObsMCLauncher.Core.Services.Mirror;
using ObsMCLauncher.Core.Services.Proxy;
using ObsMCLauncher.Core.Utils;
using ObsMCLauncher.Desktop.Models;
using ObsMCLauncher.Desktop.Services;
using ObsMCLauncher.Desktop.ViewModels.Notifications;

namespace ObsMCLauncher.Desktop.ViewModels;

/// <summary>设置里「数值 + 文案」下拉项（下载限速 / 重试次数共用）。</summary>
public sealed record DownloadSettingOption(int Value, string Label);

/// <summary>字体下拉项：Family 供预览渲染，Display 供显示，IsDefault 标记默认字体</summary>
public sealed record FontFamilyItem(Avalonia.Media.FontFamily Family, string Display, bool IsDefault);

/// <summary>轮播间隔下拉项。<c>Seconds</c> 即写回 <c>WallpaperSlideIntervalSeconds</c> 的值</summary>
/// <param name="Seconds">秒数：正数 = 间隔，0 = 关闭，-1 = 每次启动</param>
/// <param name="Label">下拉显示文字</param>
public sealed record SlideIntervalOption(int Seconds, string Label)
{
    /// <summary>"自定义…"项的哨兵值。选到它时同一 Footer 内联显示 NumberBox</summary>
    public const int CustomSentinel = int.MinValue;

    /// <summary>是否是"自定义…"项</summary>
    public bool IsCustom => Seconds == CustomSentinel;
}

/// <summary>轮播顺序下拉项</summary>
/// <param name="Mode">写回 <c>WallpaperSlideMode</c> 的值</param>
/// <param name="Label">下拉显示文字</param>
public sealed record SlideModeOption(int Mode, string Label);

/// <summary>解码尺寸上限下拉项</summary>
/// <param name="Edge">长边像素，0 = 不限制</param>
/// <param name="Label">下拉显示文字</param>
public sealed record DecodeEdgeOption(int Edge, string Label);

public partial class SettingsViewModel : ViewModelBase, IDisposable, IWallpaperCardHost
{
    private readonly NotificationService _notificationService;
    private bool _isInitializing;
    private CancellationTokenSource? _saveNotifyCts;

    // ===== 背景壁纸（阶段 4 卡片网格）=====
    /// <summary>缩略图生成器（首帧 + 磁盘缓存），整个设置页共用一份</summary>
    private readonly WallpaperThumbnailer _thumbnailer = new();

    /// <summary>卡片重建的取消源：反复增删时作废旧一轮探测，避免旧结果盖新列表</summary>
    private CancellationTokenSource? _wallpaperCardsCts;

    /// <summary>已订阅的壁纸服务；<c>null</c> 表示主窗口尚未就绪</summary>
    private WallpaperService? _wallpaperService;

    /// <summary>当前正在显示的那一张（跟随服务与轮播实时变化）</summary>
    private WallpaperItemViewModel? _currentWallpaperCard;

    /// <summary>拖拽落点高亮的卡片。DragOver 每帧都触发，靠它去重避免通知风暴</summary>
    private WallpaperItemViewModel? _wallpaperDropTarget;

    [ObservableProperty]
    private int _selectedSettingsTab;

    partial void OnSelectedSettingsTabChanged(int value)
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsGameTab)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsAppearanceTab)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsDownloadTab)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsGeneralTab)));
    }

    public bool IsGeneralTab => SelectedSettingsTab == 0;
    public bool IsAppearanceTab => SelectedSettingsTab == 1;
    public bool IsGameTab => SelectedSettingsTab == 2;
    public bool IsDownloadTab => SelectedSettingsTab == 3;

    public void Save() => AutoSave();

    public void Reload()
    {
        _isInitializing = true;
        _config = LauncherConfig.Load();
        _proxyPortText = _config.ProxyPort > 0 ? _config.ProxyPort.ToString() : string.Empty;
        SyncDownloadSpeedLimitFromConfig();

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ThemeMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColor)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColorValue)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColorPreview)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CornerRadius)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Density)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AnimationLevel)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperEnabled)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPlayAnimated)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperSlideIntervalSeconds)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideIntervalOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideModeOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDecodeEdgeOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperTransitionMs)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperMaxFps)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPauseOnUnfocused)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPauseOnBattery)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperOpacity)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperBlurRadius)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperBlurLabel)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperStretch)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperExtendToNav)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(NavBackgroundOpacity)));
        SyncSlideIntervalSelection();
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedFontItem)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedFontWeight)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MaxMemory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MinMemory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadSource)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadSourceDescription)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MirrorSourceMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MirrorSourceModeDescription)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MaxDownloadThreads)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadAssetsWithGame)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoCheckUpdate)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedUpdateChannel)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(UpdateChannelDisplayName)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SkipSslValidation)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(EnableFileHashVerification)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CloseAfterLaunch)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoBackupWorldsOnExit)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomProxy)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyType)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHost)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyPortText)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHint)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyTestStatus)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDownloadSpeedLimitOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomDownloadSpeedLimit)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitText)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitHint)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDownloadRetryCountOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryLocation)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomGameDirectory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomGameDirectory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryType)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(JavaSelectionMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(JavaPath)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomJavaPath)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomJava)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(JvmArguments)));
        JvmArgumentsEditor.SetArguments(_config.JvmArguments);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsNavCollapsed)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(NotificationPosition)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(NotificationAutoCloseSeconds)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(UseSystemTitleBar)));

        // 配置可能刚被换掉，标题栏策略跟着回一次
        WindowChrome.SetUseSystemTitleBar(_config.UseSystemTitleBar);

        UpdateGameDirectoryDisplayText();
        _ = ReloadJavaOptionsAsync();

        // 壁纸卡片随配置重来：缩略图与"当前显示"徽标都要重新对齐
        AttachWallpaperService();
        LoadWallpaperCards();

        Status = "设置已重新加载";
        _isInitializing = false;
    }

    private LauncherConfig _config;
    private HomeViewModel? _homeViewModel;
    private string _proxyPortText = string.Empty;
    private string _proxyTestStatus = string.Empty;
    private bool _isTestingProxy;
    private bool _useCustomDownloadSpeedLimit;
    private string _customDownloadSpeedLimitText = string.Empty;

    /// <summary>主页自定义编辑器的视图模型（复用主页数据，改动直接生效）</summary>
    public SettingsHomeViewModel SettingsHome => _settingsHome ??= new SettingsHomeViewModel(_homeViewModel!);

    private SettingsHomeViewModel? _settingsHome;

    public SettingsViewModel(NotificationService notificationService, HomeViewModel? homeViewModel = null)
    {
        _notificationService = notificationService;
        _homeViewModel = homeViewModel;

        DownloadSourceOptions = new ObservableCollection<DownloadSource>(((DownloadSource[])Enum.GetValues(typeof(DownloadSource)))
            .Where(x => x != DownloadSource.MCBBS && x != DownloadSource.Custom));
        MirrorSourceModeOptions = new ObservableCollection<MirrorSourceMode>((MirrorSourceMode[])Enum.GetValues(typeof(MirrorSourceMode)));
        GameDirectoryLocationOptions = new ObservableCollection<DirectoryLocation>((DirectoryLocation[])Enum.GetValues(typeof(DirectoryLocation)));
        GameDirectoryTypeOptions = new ObservableCollection<GameDirectoryType>((GameDirectoryType[])Enum.GetValues(typeof(GameDirectoryType)));
        MaxDownloadThreadsOptions = new ObservableCollection<int> { 4, 8, 16, 32, 64 };
        UpdateChannelOptions = new ObservableCollection<UpdateChannel>((UpdateChannel[])Enum.GetValues(typeof(UpdateChannel)));
        ProxyModeOptions = new ObservableCollection<ProxyMode>((ProxyMode[])Enum.GetValues(typeof(ProxyMode)));
        ProxyTypeOptions = new ObservableCollection<ProxyType>((ProxyType[])Enum.GetValues(typeof(ProxyType)));
        DownloadSpeedLimitOptions = new ObservableCollection<DownloadSettingOption>(new[]
        {
            new DownloadSettingOption(0, "不限速（默认）"),
            new DownloadSettingOption(512, "512 KB/s"),
            new DownloadSettingOption(1024, "1 MB/s"),
            new DownloadSettingOption(2048, "2 MB/s"),
            new DownloadSettingOption(5120, "5 MB/s"),
            new DownloadSettingOption(10240, "10 MB/s"),
            new DownloadSettingOption(-1, "自定义...")
        });
        DownloadRetryCountOptions = new ObservableCollection<DownloadSettingOption>(new[]
        {
            new DownloadSettingOption(0, "不重试"),
            new DownloadSettingOption(1, "1 次"),
            new DownloadSettingOption(2, "2 次（默认）"),
            new DownloadSettingOption(3, "3 次")
        });
        JavaOptions = new ObservableCollection<JavaOption>();

        _isInitializing = true;
        _config = LauncherConfig.Load();
        _proxyPortText = _config.ProxyPort > 0 ? _config.ProxyPort.ToString() : string.Empty;
        SyncDownloadSpeedLimitFromConfig();

        JvmArgumentsEditor = new JvmArgumentsEditorViewModel
        {
            ArgumentsCommit = args =>
            {
                if (_isInitializing) return;
                _config.JvmArguments = args ?? "";
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(JvmArguments)));
                AutoSave();
            }
        };

        // 外观（主题 / 强调色 / 圆角 / 密度 / 动画）统一走 AppearanceApplier
        ApplyThemeMode(_config);

        // 启动时应用已保存的自定义强调色
        ApplyAccentColor();

        // 应用已保存的圆角 / 密度 / 动画
        ApplyCornerRadius();
        ApplyDensity();
        ApplyAnimationLevel();

        // 应用已保存的壁纸配置
        ApplyWallpaper();

        // 「轮播间隔」下拉的选中项是**反查**出来的（没有后备字段），但"是不是自定义档"
        // 落在 IsCustomSlideInterval 上，只有 setter / Reload / ResetDefaults 会写它。
        // 构造时不补一次，配置里存着非档位值（如 5 秒）就会出现
        // "下拉显示「自定义…」、右边的秒数输入框却不显示"——等于数值看不见也改不了。
        SyncSlideIntervalSelection();

        // 卡片网格：订阅服务以跟随"当前正在显示"的那一张，并异步装载缩略图
        AttachWallpaperService();
        LoadWallpaperCards();

        // 字体列表与应用已保存的字体设置
        LoadFontFamilies();
        ApplyFont();

        // 监听系统主题变化
        if (Application.Current != null)
        {
            Application.Current.ActualThemeVariantChanged += OnSystemThemeChanged;
        }

        BrowseGameDirectoryCommand = new AsyncRelayCommand(BrowseGameDirectoryAsync);
        BrowseJavaPathCommand = new AsyncRelayCommand(BrowseJavaPathAsync);
        AddWallpapersCommand = new AsyncRelayCommand(AddWallpapersAsync);
        DismissWallpaperRejectionCommand = new RelayCommand(DismissWallpaperRejection);
        SwitchToNextWallpaperCommand = new RelayCommand(() => _wallpaperService?.AdvanceNow());
        TestDownloadSourceCommand = new AsyncRelayCommand(TestDownloadSourceAsync);
        ResetDefaultsCommand = new RelayCommand(ResetDefaults);
        SelectCenterNotificationCommand = new RelayCommand(() => NotificationPosition = NotificationPosition.Center);
        SelectBottomRightNotificationCommand = new RelayCommand(() => NotificationPosition = NotificationPosition.BottomRight);
        SelectTabCommand = new RelayCommand<string>(tab =>
        {
            if (int.TryParse(tab, out var index))
                SelectedSettingsTab = index;
        });

        TestDialogCommand = new AsyncRelayCommand(async () =>
        {
            try
            {
                var main = NavigationStore.MainWindow;
                if (main == null)
                {
                    Status = "MainWindow 未就绪";
                    return;
                }

                var result = await main.Dialogs.ShowQuestion(
                    "测试对话框",
                    "这是一个测试对话框，用于验证模态遮罩、按钮与关闭逻辑是否正常。",
                    ViewModels.Dialogs.DialogButtons.YesNoCancel);

                Status = $"对话框返回: {result}";
            }
            catch (Exception ex)
            {
                Status = $"弹出对话框失败: {ex.Message}";
            }
        });

        UpdateGameDirectoryDisplayText();
        _ = ReloadJavaOptionsAsync();

        Status = "设置已加载";
        _isInitializing = false;
    }

    public IAsyncRelayCommand TestDialogCommand { get; }

    public IAsyncRelayCommand BrowseGameDirectoryCommand { get; }
    public IAsyncRelayCommand BrowseJavaPathCommand { get; }
    public IAsyncRelayCommand TestDownloadSourceCommand { get; }
    public IRelayCommand ResetDefaultsCommand { get; }
    public IRelayCommand SelectCenterNotificationCommand { get; }
    public IRelayCommand SelectBottomRightNotificationCommand { get; }
    public IRelayCommand<string> SelectTabCommand { get; }

    public ObservableCollection<DownloadSource> DownloadSourceOptions { get; }

    public ObservableCollection<ProxyMode> ProxyModeOptions { get; }

    public ObservableCollection<ProxyType> ProxyTypeOptions { get; }

    public ObservableCollection<DownloadSettingOption> DownloadSpeedLimitOptions { get; }

    public ObservableCollection<DownloadSettingOption> DownloadRetryCountOptions { get; }

    public ObservableCollection<MirrorSourceMode> MirrorSourceModeOptions { get; }

    public ObservableCollection<DirectoryLocation> GameDirectoryLocationOptions { get; }

    public ObservableCollection<GameDirectoryType> GameDirectoryTypeOptions { get; }

    public ObservableCollection<int> MaxDownloadThreadsOptions { get; }

    public ObservableCollection<UpdateChannel> UpdateChannelOptions { get; }

    public ObservableCollection<JavaOption> JavaOptions { get; }

    private JavaOption? _selectedJavaOption;
    public JavaOption? SelectedJavaOption
    {
        get => _selectedJavaOption;
        set
        {
            if (SetProperty(ref _selectedJavaOption, value))
            {
                if (value == null) return;

                switch (value.Type)
                {
                    case JavaOptionType.Auto:
                        JavaSelectionMode = 0;
                        JavaPath = "";
                        break;
                    case JavaOptionType.Custom:
                        JavaSelectionMode = 2;
                        break;
                    case JavaOptionType.Detected:
                        JavaSelectionMode = 1;
                        JavaPath = value.Path;
                        break;
                }

                if (!_isInitializing)
                {
                    AutoSave();
                }
            }
        }
    }

    public int ThemeMode
    {
        get => _config.ThemeMode;
        set
        {
            if (_config.ThemeMode != value)
            {
                _config.ThemeMode = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ThemeMode)));

                ApplyThemeMode(_config);
                AutoSave();
            }
        }
    }

    /// <summary>强调色十六进制字符串，非法值回退默认绿</summary>
    public string AccentColor
    {
        get => ResolveAccentHex();
        set
        {
            var hex = AppearanceApplier.NormalizeHex(value);
            if (hex == null) return;
            SetAccentHex(hex);
        }
    }

    /// <summary>强调色（Color 类型），供取色器绑定</summary>
    public Color AccentColorValue
    {
        get => ResolveAccentColor();
        set => SetAccentHex($"#{value.R:X2}{value.G:X2}{value.B:X2}");
    }

    /// <summary>写入配置并应用到全局</summary>
    private void SetAccentHex(string hex)
    {
        if (string.Equals(_config.AccentColor, hex, StringComparison.OrdinalIgnoreCase)) return;
        _config.AccentColor = hex;
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColor)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColorValue)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColorPreview)));
        ApplyAccentColor();
        AutoSave();
    }

    /// <summary>当前强调色的预览画刷</summary>
    public IBrush AccentColorPreview => new SolidColorBrush(ResolveAccentColor());

    /// <summary>圆角半径（0-28），应用到主要容器</summary>
    public int CornerRadius
    {
        get => _config.CornerRadius;
        set
        {
            var clamped = Math.Clamp(value, 0, 28);
            if (_config.CornerRadius != clamped)
            {
                _config.CornerRadius = clamped;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(CornerRadius)));
                ApplyCornerRadius();
                AutoSave();
            }
        }
    }

    /// <summary>密度：0=紧凑 1=标准 2=宽松，影响主要界面留白</summary>
    public int Density
    {
        get => _config.Density;
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (_config.Density != clamped)
            {
                _config.Density = clamped;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(Density)));
                ApplyDensity();
                AutoSave();
            }
        }
    }

    /// <summary>动画级别：0=禁用 1=标准 2=华丽</summary>
    public int AnimationLevel
    {
        get => _config.AnimationLevel;
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (_config.AnimationLevel != clamped)
            {
                _config.AnimationLevel = clamped;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(AnimationLevel)));
                ApplyAnimationLevel();
                AutoSave();
            }
        }
    }

    public bool WallpaperEnabled
    {
        get => _config.WallpaperEnabled;
        set
        {
            if (_config.WallpaperEnabled != value)
            {
                _config.WallpaperEnabled = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperEnabled)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    public double WallpaperOpacity
    {
        get => _config.WallpaperOpacity;
        set
        {
            var v = Math.Clamp(value, 0, 1);
            if (_config.WallpaperOpacity != v)
            {
                _config.WallpaperOpacity = v;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperOpacity)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    public int WallpaperStretch
    {
        get => _config.WallpaperStretch;
        set
        {
            var v = Math.Clamp(value, 0, 3);
            if (_config.WallpaperStretch != v)
            {
                _config.WallpaperStretch = v;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperStretch)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    /// <summary>
    /// 背景模糊半径（DIP，0 = 关闭）。
    /// </summary>
    /// <remarks>
    /// 模糊对静态图与动图统一生效，滑到 0 就等价于"没开这个功能"——
    /// 渲染层会整个摘掉效果，不会留下一次全屏离屏合成。
    /// </remarks>
    public double WallpaperBlurRadius
    {
        get => _config.WallpaperBlurRadius;
        set
        {
            var v = Math.Clamp(value, 0, WallpaperSnapshot.MaxBlurRadius);
            if (Math.Abs(_config.WallpaperBlurRadius - v) < 0.01) return;

            _config.WallpaperBlurRadius = v;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperBlurRadius)));
            // 文案是计算属性，必须跟着发一次通知，否则滑块动了、标签还停在旧值
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperBlurLabel)));
            ApplyWallpaper();
            AutoSave();
        }
    }

    /// <summary>模糊半径的展示文案；0 时说「关闭」而不是「0 px」</summary>
    public string WallpaperBlurLabel
        => _config.WallpaperBlurRadius <= 0.01 ? "关闭" : $"{_config.WallpaperBlurRadius:0} px";

    public bool WallpaperExtendToNav
    {
        get => _config.WallpaperExtendToNav;
        set
        {
            if (_config.WallpaperExtendToNav != value)
            {
                _config.WallpaperExtendToNav = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperExtendToNav)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    public double NavBackgroundOpacity
    {
        get => _config.NavBackgroundOpacity;
        set
        {
            var v = Math.Clamp(value, 0.1, 1);
            if (_config.NavBackgroundOpacity != v)
            {
                _config.NavBackgroundOpacity = v;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(NavBackgroundOpacity)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    // ===== 背景壁纸：卡片网格与参数（§8.3 区块结构）=====

    /// <summary>卡片网格数据源。顺序即显示 / 轮播顺序</summary>
    public ObservableCollection<WallpaperItemViewModel> WallpaperCards { get; } = [];

    /// <summary>添加壁纸（多选）。APNG 与无法读取的文件在添加阶段就被拒收并汇总提示（§5.5 / D7）</summary>
    public IAsyncRelayCommand AddWallpapersCommand { get; }

    /// <summary>关闭拒收提示条</summary>
    public IRelayCommand DismissWallpaperRejectionCommand { get; }

    /// <summary>
    /// 立刻切到下一张（不等定时器）。
    /// </summary>
    /// <remarks>
    /// 存在的理由：轮播间隔以分钟计，让用户干等一个完整间隔才能确认"轮播到底有没有在工作"
    /// 是不合理的。**看不见的状态等于不存在的功能**——这是"轮播好像没用"最常见的原因。
    /// </remarks>
    public IRelayCommand SwitchToNextWallpaperCommand { get; }

    /// <summary>当前是否真的在轮播（≥2 张候选且间隔为正数）</summary>
    [ObservableProperty]
    private bool _isWallpaperRotating;

    /// <summary>
    /// 轮播状态的一行说明。空串表示不显示（列表不足 2 张时轮播本身无意义）。
    /// </summary>
    [ObservableProperty]
    private string _wallpaperRotationStatus = "";

    /// <summary>是否显示轮播状态行（列表不足 2 张时隐藏——单张谈不上轮播）</summary>
    [ObservableProperty]
    private bool _showWallpaperRotationStatus;

    /// <summary>拒收提示条是否显示</summary>
    [ObservableProperty]
    private bool _hasWallpaperRejection;

    /// <summary>拒收汇总文案（添加阶段 + 服务端探测两条来源合并，每行一条）</summary>
    [ObservableProperty]
    private string _wallpaperRejectionMessage = "";

    /// <summary>列表为空时，在添加卡下方补一行格式说明（§8.4 空态）</summary>
    [ObservableProperty]
    private bool _showWallpaperFormatsHint;

    /// <summary>列表含 ≥3 张动图时的资源占用提示（§8.5）</summary>
    [ObservableProperty]
    private bool _showAnimatedHeavyHint;

    /// <summary>轮播间隔处于"自定义…"档：同一 Footer 内联显示 NumberBox</summary>
    [ObservableProperty]
    private bool _isCustomSlideInterval;

    /// <summary>轮播间隔预设档位（§8.5 / D1）</summary>
    public ObservableCollection<SlideIntervalOption> SlideIntervalOptions { get; } =
    [
        new(0, "关闭"),
        new(30, "30 秒"),
        new(60, "1 分钟"),
        new(300, "5 分钟"),
        new(900, "15 分钟"),
        new(WallpaperRotationPlan.IntervalEachStartup, "每次启动"),
        new(SlideIntervalOption.CustomSentinel, "自定义…")
    ];

    /// <summary>轮播顺序预设</summary>
    public ObservableCollection<SlideModeOption> SlideModeOptions { get; } =
    [
        new(0, "顺序"),
        new(1, "随机"),
        new(2, "每次启动随机起点")
    ];

    /// <summary>解码尺寸上限预设（0 = 不限制）</summary>
    public ObservableCollection<DecodeEdgeOption> DecodeEdgeOptions { get; } =
    [
        new(0, "不限制"),
        new(1280, "1280 px"),
        new(1920, "1920 px"),
        new(2560, "2560 px"),
        new(3840, "3840 px")
    ];

    /// <summary>添加阶段被拒收的条目（未入列表、未生成卡片）</summary>
    private readonly List<WallpaperRejection> _addRejections = new();

    /// <summary>用户已关掉服务端拒收提示；服务端拒收集合再变化时自动解除</summary>
    private bool _serviceRejectionsAcknowledged;

    /// <summary>
    /// 是否播放动图动画。关闭时只显示首帧（与全局动画级别为 0 的效果一致）。
    /// </summary>
    public bool WallpaperPlayAnimated
    {
        get => _config.WallpaperPlayAnimated;
        set
        {
            if (_config.WallpaperPlayAnimated != value)
            {
                _config.WallpaperPlayAnimated = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPlayAnimated)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    /// <summary>轮播间隔（秒）：正数 = 间隔，0 = 关闭，-1 = 每次启动（只影响起点）</summary>
    public int WallpaperSlideIntervalSeconds
    {
        get => _config.WallpaperSlideIntervalSeconds;
        set
        {
            // "自定义"档的 NumberBox 限定了 Minimum=5；越界值在这里再兜一次，
            // 但 0 与 -1 是两个有语义的特殊值，必须原样放行
            var v = value > 0 ? Math.Clamp(value, 5, 86400) : value;
            if (_config.WallpaperSlideIntervalSeconds == v) return;

            _config.WallpaperSlideIntervalSeconds = v;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperSlideIntervalSeconds)));
            SyncSlideIntervalSelection();
            ApplyWallpaper();
            AutoSave();
        }
    }

    /// <summary>
    /// 轮播间隔下拉选中项。无后备字段——始终由配置值反查预设项，
    /// 这样"配置里是 90 秒（不在档位内）"会自动落到「自定义…」。
    /// </summary>
    public SlideIntervalOption? SelectedSlideIntervalOption
    {
        get => ResolveSlideIntervalOption();
        set
        {
            if (value is null) return;

            if (value.IsCustom)
            {
                // 切到自定义时**不改数值**：保留原值作为 NumberBox 的起点
                IsCustomSlideInterval = true;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideIntervalOption)));
                return;
            }

            IsCustomSlideInterval = false;
            WallpaperSlideIntervalSeconds = value.Seconds;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideIntervalOption)));
        }
    }

    /// <summary>轮播顺序下拉选中项</summary>
    public SlideModeOption? SelectedSlideModeOption
    {
        get
        {
            var mode = _config.WallpaperSlideMode;
            foreach (var option in SlideModeOptions)
                if (option.Mode == mode) return option;
            // 越界值（手改配置）在 WallpaperRotationPlan 里按"顺序"处理，UI 也如实回落到顺序
            return SlideModeOptions.Count > 0 ? SlideModeOptions[0] : null;
        }
        set
        {
            if (value is null) return;
            if (_config.WallpaperSlideMode == value.Mode) return;

            _config.WallpaperSlideMode = value.Mode;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideModeOption)));
            ApplyWallpaper();
            AutoSave();
        }
    }

    /// <summary>解码尺寸上限（长边像素，0 = 不限制）</summary>
    public DecodeEdgeOption? SelectedDecodeEdgeOption
    {
        get
        {
            var edge = _config.WallpaperMaxDecodeEdge;
            foreach (var option in DecodeEdgeOptions)
                if (option.Edge == edge) return option;
            return null;
        }
        set
        {
            if (value is null) return;
            if (_config.WallpaperMaxDecodeEdge == value.Edge) return;

            _config.WallpaperMaxDecodeEdge = value.Edge;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDecodeEdgeOption)));
            ApplyWallpaper();
            AutoSave();
        }
    }

    /// <summary>切换过渡时长（毫秒）</summary>
    public int WallpaperTransitionMs
    {
        get => _config.WallpaperTransitionMs;
        set
        {
            var v = Math.Clamp(value, 0, 2000);
            if (_config.WallpaperTransitionMs != v)
            {
                _config.WallpaperTransitionMs = v;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperTransitionMs)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    /// <summary>动图帧率上限</summary>
    public int WallpaperMaxFps
    {
        get => _config.WallpaperMaxFps;
        set
        {
            var v = Math.Clamp(value, 1, 60);
            if (_config.WallpaperMaxFps != v)
            {
                _config.WallpaperMaxFps = v;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperMaxFps)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    /// <summary>窗口失焦时暂停动图</summary>
    public bool WallpaperPauseOnUnfocused
    {
        get => _config.WallpaperPauseOnUnfocused;
        set
        {
            if (_config.WallpaperPauseOnUnfocused != value)
            {
                _config.WallpaperPauseOnUnfocused = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPauseOnUnfocused)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    /// <summary>电池供电时暂停动图（轮播定时器一并停排定）</summary>
    public bool WallpaperPauseOnBattery
    {
        get => _config.WallpaperPauseOnBattery;
        set
        {
            if (_config.WallpaperPauseOnBattery != value)
            {
                _config.WallpaperPauseOnBattery = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPauseOnBattery)));
                ApplyWallpaper();
                AutoSave();
            }
        }
    }

    /// <summary>把配置值反查成下拉项；不在档位内则返回「自定义…」那一项</summary>
    private SlideIntervalOption ResolveSlideIntervalOption()
    {
        var seconds = _config.WallpaperSlideIntervalSeconds;
        foreach (var option in SlideIntervalOptions)
            if (!option.IsCustom && option.Seconds == seconds) return option;

        return SlideIntervalOptions.First(o => o.IsCustom);
    }

    /// <summary>配置里的间隔值变了（含 Reload）之后，刷新下拉选中态与自定义态</summary>
    private void SyncSlideIntervalSelection()
    {
        // 直接问"反查结果是不是自定义项"，避免把档位表在两个地方各写一遍
        IsCustomSlideInterval = ResolveSlideIntervalOption().IsCustom;
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideIntervalOption)));
    }

    // ===== IWallpaperCardHost：卡片上的上移 / 下移 / 移除 / 拖拽排序 =====

    /// <summary>
    /// 按路径找卡片。拖拽负载里放的是路径而不是对象引用，
    /// 落点回查走这里（路径在列表内唯一——添加阶段已拒收重复项）。
    /// </summary>
    public WallpaperItemViewModel? FindWallpaperCard(string path)
        => WallpaperCards.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public void MoveWallpaper(WallpaperItemViewModel item, int delta)
    {
        var index = WallpaperCards.IndexOf(item);
        if (index < 0) return;

        var target = index + delta;
        if (target < 0 || target >= WallpaperCards.Count) return;

        WallpaperCards.Move(index, target);
        CommitWallpaperOrder();
    }

    /// <inheritdoc />
    public void RemoveWallpaper(WallpaperItemViewModel item)
    {
        if (!WallpaperCards.Remove(item)) return;

        item.PropertyChanged -= OnWallpaperCardPropertyChanged;
        item.ReleaseThumbnail();
        CommitWallpaperOrder();
    }

    /// <inheritdoc />
    public void MoveWallpaperTo(WallpaperItemViewModel source, WallpaperItemViewModel target)
    {
        var from = WallpaperCards.IndexOf(source);
        var to = WallpaperCards.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;

        // ObservableCollection.Move 会把目标位置"让"给 source（目标原条目顺延一位），
        // 与用户"插到这一张的位置上"的直觉一致
        WallpaperCards.Move(from, to);
        CommitWallpaperOrder();
    }

    /// <inheritdoc />
    public void MoveWallpaperToEnd(WallpaperItemViewModel source)
    {
        var from = WallpaperCards.IndexOf(source);
        if (from < 0 || from == WallpaperCards.Count - 1) return;

        WallpaperCards.Move(from, WallpaperCards.Count - 1);
        CommitWallpaperOrder();
    }

    /// <inheritdoc />
    public void SetWallpaperDropTarget(WallpaperItemViewModel? item)
    {
        if (ReferenceEquals(_wallpaperDropTarget, item)) return;

        if (_wallpaperDropTarget is { } previous) previous.IsDropTarget = false;
        _wallpaperDropTarget = item;
        if (item is not null) item.IsDropTarget = true;
    }

    /// <summary>卡片顺序变了：写回配置、刷新卡片状态、立刻应用到渲染层</summary>
    private void CommitWallpaperOrder()
    {
        // 顺序一落地，落点高亮就没有意义了（拖拽期间 CommitWallpaperOrder 只会在 Drop 里被调一次）
        SetWallpaperDropTarget(null);

        // 按卡片顺序重排配置条目，但**复用原实例**（保住会话内的 Id，拖拽排序要用）
        var remaining = new List<WallpaperItem>(_config.WallpaperItems);
        var ordered = new List<WallpaperItem>(WallpaperCards.Count);
        foreach (var card in WallpaperCards)
        {
            var match = remaining.FirstOrDefault(i => string.Equals(i.Path, card.Path, StringComparison.OrdinalIgnoreCase));
            if (match is null) continue;
            remaining.Remove(match);
            ordered.Add(match);
        }

        _config.WallpaperItems.Clear();
        _config.WallpaperItems.AddRange(ordered);
        if (remaining.Count > 0)
        {
            // 理论上到不了这里（卡片由配置生成）；真出现了也如实写回，宁可多留不可静默丢用户配置
            _config.WallpaperItems.AddRange(remaining);
        }

        RefreshWallpaperCards();
        ApplyWallpaper();
        AutoSave();
    }

    /// <summary>按配置重建卡片集合（添加 / 重载 / 顺序变更后调用）</summary>
    private void LoadWallpaperCards()
    {
        _wallpaperCardsCts?.Cancel();
        _wallpaperCardsCts?.Dispose();
        _wallpaperCardsCts = new CancellationTokenSource();
        var token = _wallpaperCardsCts.Token;

        foreach (var card in WallpaperCards)
        {
            card.PropertyChanged -= OnWallpaperCardPropertyChanged;
            card.ReleaseThumbnail();
        }

        // 卡片对象即将全部作废，落点高亮引用必须跟着断，否则会挂在一张已脱离列表的卡上
        _wallpaperDropTarget = null;
        WallpaperCards.Clear();

        foreach (var item in _config.WallpaperItems)
        {
            var card = new WallpaperItemViewModel(item.Path, _thumbnailer, this);
            card.PropertyChanged += OnWallpaperCardPropertyChanged;
            WallpaperCards.Add(card);
            _ = card.LoadAsync(token);
        }

        RefreshWallpaperCards();
    }

    /// <summary>刷新位置、动图计数、"当前显示"徽标与空态</summary>
    private void RefreshWallpaperCards()
    {
        for (var i = 0; i < WallpaperCards.Count; i++)
        {
            WallpaperCards[i].Index = i;
            WallpaperCards[i].Total = WallpaperCards.Count;
        }

        ShowWallpaperFormatsHint = WallpaperCards.Count == 0;
        ShowAnimatedHeavyHint = WallpaperCards.Count(c => c.IsAnimated) >= 3;

        UpdateCurrentWallpaperCard();
        UpdateRotationStatus();
    }

    /// <summary>探测是异步完成的，动图计数要等 <c>IsAnimated</c> 落定后重算</summary>
    private void OnWallpaperCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WallpaperItemViewModel.IsAnimated))
            ShowAnimatedHeavyHint = WallpaperCards.Count(c => c.IsAnimated) >= 3;
    }

    /// <summary>
    /// 把"正在显示"的徽标对齐到渲染层当前那张。
    /// </summary>
    /// <remarks>
    /// 徽标反映的是**真实显示状态**（含轮播自动切换），不是用户的点选——
    /// 开着轮播时让用户"选中"某一张，下一次自动切换就会把它推翻，那种选中态是骗人的。
    /// </remarks>
    private void UpdateCurrentWallpaperCard()
    {
        var path = _wallpaperService?.Request?.Path;

        WallpaperItemViewModel? match = null;
        if (!string.IsNullOrEmpty(path))
        {
            match = WallpaperCards.FirstOrDefault(
                c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var card in WallpaperCards) card.IsCurrent = ReferenceEquals(card, match);
        _currentWallpaperCard = match;
    }

    /// <summary>订阅壁纸服务：跟随"当前显示"与拒收提示。主窗口未就绪时静默跳过</summary>
    private void AttachWallpaperService()
    {
        var service = NavigationStore.MainWindow?.Wallpaper;
        if (ReferenceEquals(service, _wallpaperService)) return;

        if (_wallpaperService is not null)
        {
            _wallpaperService.PropertyChanged -= OnWallpaperServicePropertyChanged;
            _wallpaperService.RejectionsChanged -= OnServiceRejectionsChanged;
        }

        _wallpaperService = service;
        if (service is not null)
        {
            service.PropertyChanged += OnWallpaperServicePropertyChanged;
            service.RejectionsChanged += OnServiceRejectionsChanged;
        }

        UpdateCurrentWallpaperCard();
        RefreshWallpaperRejectionBar();
    }

    private void OnWallpaperServicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WallpaperService.Request)) return;
        UpdateCurrentWallpaperCard();

        // 轮播状态跟着"服务真的推进了没有"刷新：只有解析落地之后 IsRotating 才是准的
        UpdateRotationStatus();
    }

    /// <summary>
    /// 刷新"轮播到底开没开、多久切一次"这行说明。
    /// </summary>
    /// <remarks>
    /// 刻意做成常显的一行文字而不是只留在折叠栏里：轮播默认关闭，参数又收在
    /// 「背景壁纸 → 轮播」分组中，用户找不到入口时只会得出"这个功能没做"的结论。
    /// </remarks>
    private void UpdateRotationStatus()
    {
        IsWallpaperRotating = _wallpaperService?.IsRotating == true;
        ShowWallpaperRotationStatus = WallpaperCards.Count >= 2;

        if (!ShowWallpaperRotationStatus)
        {
            // 单张谈不上轮播，给一行说明反而是噪音
            WallpaperRotationStatus = "";
            return;
        }

        var mode = WallpaperRotationPlan.ParseOrder(_config.WallpaperSlideMode) switch
        {
            WallpaperSlideOrder.Random => "随机",
            WallpaperSlideOrder.RandomStart => "每次启动随机起点",
            _ => "顺序"
        };

        var seconds = _config.WallpaperSlideIntervalSeconds;

        // 设了间隔却还是没轮播，只有一种可能：可用的图不足 2 张（其余被拒收或已损坏）。
        // 这种情况必须说破——否则用户看到"间隔 30 秒"却等不到切换，只会以为功能坏了。
        if (seconds > 0 && !IsWallpaperRotating)
        {
            WallpaperRotationStatus = "已设置间隔，但可用图片不足 2 张，暂不轮播";
            return;
        }

        WallpaperRotationStatus = seconds switch
        {
            WallpaperRotationPlan.IntervalDisabled
                => "未启用轮播 · 可在「轮播」分组中设置间隔",
            WallpaperRotationPlan.IntervalEachStartup
                => $"每次启动时换一张 · {mode}",
            _ => $"切换间隔 {DescribeInterval(seconds)} · {mode}"
        };
    }

    /// <summary>间隔的人类可读写法；不在预设档位里（自定义值）时退回「N 秒」</summary>
    private string DescribeInterval(int seconds)
    {
        foreach (var option in SlideIntervalOptions)
            if (!option.IsCustom && option.Seconds == seconds) return option.Label;

        return $"{seconds} 秒";
    }

    private void OnServiceRejectionsChanged(object? sender, EventArgs e)
    {
        // 服务端拒收集合变了 → 之前"已关闭提示"的判断作废
        _serviceRejectionsAcknowledged = false;
        RefreshWallpaperRejectionBar();
    }

    /// <summary>合并"添加阶段拒收"与"服务端探测拒收"两条来源</summary>
    private void RefreshWallpaperRejectionBar()
    {
        var messages = new List<string>();
        foreach (var rejection in _addRejections) messages.Add(rejection.Message);

        if (!_serviceRejectionsAcknowledged && _wallpaperService is { } service)
        {
            foreach (var rejection in service.Rejections) messages.Add(rejection.Message);
        }

        WallpaperRejectionMessage = string.Join("\n", messages);
        HasWallpaperRejection = messages.Count > 0;
    }

    private void DismissWallpaperRejection()
    {
        _addRejections.Clear();
        _serviceRejectionsAcknowledged = true;
        RefreshWallpaperRejectionBar();
    }

    // ===== 字体 =====

    /// <summary>可选字重，与 ClassIsland 一致去掉别名项（100-950）</summary>
    public static Avalonia.Media.FontWeight[] FontWeightOptions { get; } =
    [
        Avalonia.Media.FontWeight.Thin,
        Avalonia.Media.FontWeight.ExtraLight,
        Avalonia.Media.FontWeight.Light,
        Avalonia.Media.FontWeight.Normal,
        Avalonia.Media.FontWeight.Medium,
        Avalonia.Media.FontWeight.SemiBold,
        Avalonia.Media.FontWeight.Bold,
        Avalonia.Media.FontWeight.ExtraBold,
        Avalonia.Media.FontWeight.Black,
        Avalonia.Media.FontWeight.ExtraBlack
    ];

    /// <summary>系统字体列表，首项为默认字体</summary>
    public ObservableCollection<FontFamilyItem> FontFamilies { get; } = [];

    public FontFamilyItem? SelectedFontItem
    {
        get
        {
            var name = _config.CustomFontFamily;
            return FontFamilies.FirstOrDefault(f =>
                string.IsNullOrEmpty(name) ? f.IsDefault : (!f.IsDefault && f.Family.Name == name));
        }
        set
        {
            if (value is null) return;
            var name = value.IsDefault ? null : value.Family.Name;
            if (_config.CustomFontFamily != name)
            {
                _config.CustomFontFamily = name;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedFontItem)));
                ApplyFont();
                AutoSave();
            }
        }
    }

    public Avalonia.Media.FontWeight SelectedFontWeight
    {
        get => (Avalonia.Media.FontWeight)Math.Clamp(_config.CustomFontWeight, 100, 950);
        set
        {
            if (_config.CustomFontWeight != (int)value)
            {
                _config.CustomFontWeight = (int)value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedFontWeight)));
                ApplyFont();
                AutoSave();
            }
        }
    }

    private void LoadFontFamilies()
    {
        try
        {
            // 首项固定为内置 HarmonyOS 默认字体
            var defaultName = "HarmonyOS Sans SC";
            FontFamilies.Add(new FontFamilyItem(DefaultFontFamily, $"{defaultName}（默认）", true));
            foreach (var f in FontManager.Current.SystemFonts.OrderBy(x => x.Name, StringComparer.CurrentCulture))
            {
                if (string.IsNullOrEmpty(f.Name) ||
                    f.Name.Equals(defaultName, StringComparison.OrdinalIgnoreCase)) continue;
                FontFamilies.Add(new FontFamilyItem(f, f.Name, false));
            }
        }
        catch
        {
            // 拿不到系统字体列表时仅保留空列表，默认字体仍可用
        }
    }

    private CancellationTokenSource? _fontApplyCts;

    // 同名字体复用同一实例：频繁切换时反复 new FontFamily 会触发全界面
    // 字形重排，容易出现残影/合成粗体叠加等渲染异常，缓存可显著缓解
    private readonly Dictionary<string, FontFamily> _fontFamilyCache = [];

    // 主字体缺字形时的回退链，末尾的中文字体保证中文不乱码
    private static readonly string[] CjkFallbackFonts =
        ["Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans SC"];

    // 内置默认字体：内嵌 HarmonyOS Sans SC 优先，缺字形时按序回退到其它系统中文字体
    private static readonly FontFamily DefaultFontFamily = new(
        "avares://ObsMCLauncher.Desktop/Assets/Fonts/#HarmonyOS Sans SC, HarmonyOS Sans SC, " +
        "Microsoft YaHei UI, PingFang SC, Noto Sans SC, Segoe UI, sans-serif");

    // 构造「主字体, 平台默认, 中文字体」复合字体，缺字形时按顺序回退
    private static FontFamily BuildFontFamily(string primary)
    {
        var names = new List<string> { primary };
        var defaultName = FontManager.Current.DefaultFontFamily?.Name;
        if (!string.IsNullOrEmpty(defaultName) && !names.Contains(defaultName))
        {
            names.Add(defaultName);
        }
        foreach (var f in CjkFallbackFonts)
        {
            if (!names.Contains(f)) names.Add(f);
        }
        return new FontFamily(string.Join(", ", names));
    }

    private void ApplyFont()
    {
        _fontApplyCts?.Cancel();
        _fontApplyCts = new CancellationTokenSource();
        var token = _fontApplyCts.Token;
        Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested) return;
            if (Application.Current?.Resources is not { } resources) return;

            FontFamily family;
            if (string.IsNullOrWhiteSpace(_config.CustomFontFamily))
            {
                // 恢复默认：显式写回内置 HarmonyOS 字体，而不是 Remove。
                // 移除键时 DynamicResource 不一定重新解析，FA 控件会残留旧字体，
                // 表现为切回默认后仍是上次字体、反复切换也恢复不了
                family = DefaultFontFamily;
            }
            else
            {
                if (!_fontFamilyCache.TryGetValue(_config.CustomFontFamily, out var cached))
                {
                    cached = BuildFontFamily(_config.CustomFontFamily);
                    _fontFamilyCache[_config.CustomFontFamily] = cached;
                }
                family = cached;
            }

            resources["GlobalFontFamily"] = family;
            // FA 控件样式显式引用该令牌，不写的话导航栏等不跟随自定义字体；
            // 恢复默认时也写回同一默认字体，保证彻底还原
            resources["ContentControlThemeFontFamily"] = family;
            resources["GlobalFontWeight"] = (FontWeight)Math.Clamp(_config.CustomFontWeight, 100, 950);
        });
    }

    /// <summary>
    /// 把最新配置推给 <c>WallpaperService</c>：解析、绘制、动图生命周期、导航栏让位与省电策略
    /// 全部收口在服务里，设置页只负责"配置改了就推一份快照"。
    /// </summary>
    /// <remarks>
    /// 原先这里同时做"解码 → 写 <c>MainWallpaperBrush</c> 全局资源 → 算导航栏透明度"三件事，
    /// 那套结构承载不了动图（<c>ImageBrush.Source</c> 只接受单帧位图，动图没有单一帧的概念），
    /// 因此在本阶段整体搬进服务；设置页只留下这一个推送点。
    /// </remarks>
    private void ApplyWallpaper()
    {
        // 顺带确保订阅已建立：构造期主窗口若尚未就绪，这里会在第一次推送时补上
        AttachWallpaperService();

        var service = NavigationStore.MainWindow?.Wallpaper;
        if (service is null) return;   // 没有主窗口（设计期 / 单测）时静默跳过

        Dispatcher.UIThread.Post(() => service.Apply(_config));
    }

    /// <summary>
    /// 添加壁纸（多选）。每个候选文件先做内容探测，**APNG 与无法读取的文件在入列之前就被拒收**，
    /// 其余照常入列——绝不静默降级成"一张不动的图"（D7 / §5.5）。
    /// </summary>
    private async Task AddWallpapersAsync()
    {
        try
        {
            var storage = Services.AppHost.StorageProvider;
            if (storage == null)
                return;
            var result = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择背景壁纸",
                AllowMultiple = true,
                // apng 与 png 共用扩展名：动画 PNG 会在探测阶段被识别并拒收，并给出可操作提示（D7）
                FileTypeFilter = new List<FilePickerFileType>
                {
                    new FilePickerFileType("图片")
                    {
                        Patterns = new[] { "*.png", "*.apng", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif" }
                    }
                }
            });
            if (result.Count == 0) return;

            _addRejections.Clear();
            var added = 0;

            // Android 上选择器返回的是 content:// 地址，复制到应用目录后再写入配置
            var wallpaperDir = Path.Combine(_config.GetDataDirectory(), "wallpapers");

            foreach (var file in result)
            {
                var path = await Services.StorageHelper.GetReadablePathAsync(file, wallpaperDir);
                if (string.IsNullOrWhiteSpace(path)) continue;

                // 同一文件重复添加没有意义（轮播会出现两张一样的图），静默跳过
                if (_config.WallpaperItems.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var fileName = Path.GetFileName(path);

                if (!BackgroundResolver.IsSupportedExtension(path))
                {
                    _addRejections.Add(new WallpaperRejection(path, $"「{fileName}」不是支持的图片格式，已跳过。"));
                    continue;
                }

                if (!File.Exists(path))
                {
                    _addRejections.Add(new WallpaperRejection(path, $"「{fileName}」不存在或已被移动，已跳过。"));
                    continue;
                }

                var info = await Task.Run(() => BackgroundResolver.Probe(path));

                if (info.IsRejected)
                {
                    _addRejections.Add(new WallpaperRejection(path,
                        $"「{fileName}」是动画 PNG（APNG），当前版本不支持播放，已跳过。另存为 GIF 或动画 WebP 后即可添加。"));
                    continue;
                }

                if (info.IsFailed)
                {
                    _addRejections.Add(new WallpaperRejection(path, $"「{fileName}」无法读取：{info.Error}"));
                    continue;
                }

                _config.WallpaperItems.Add(new WallpaperItem { Path = path });
                added++;
            }

            if (added > 0)
            {
                // 直接改配置再统一推一次，避免经由 WallpaperEnabled 的 setter 触发多轮应用与保存
                if (!_config.WallpaperEnabled)
                {
                    _config.WallpaperEnabled = true;
                    OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperEnabled)));
                }

                LoadWallpaperCards();
                ApplyWallpaper();
                AutoSave();
            }

            _serviceRejectionsAcknowledged = false;
            RefreshWallpaperRejectionBar();
        }
        catch (Exception ex)
        {
            Status = $"添加壁纸失败: {ex.Message}";
        }
    }

    // ===== 外观应用 =====
    // 实现统一在 AppearanceApplier（设置页与设置向导「外观」页共用同一套，避免两份实现漂移）。
    // 下面这几个包装只负责把「当前配置 + 壁纸推送回调」传进去：主题资源会重写导航/内容背景，
    // 壁纸必须在其之后重新推送，所以回调不能省。

    private string ResolveAccentHex() => AppearanceApplier.ResolveAccentHex(_config);

    private Color ResolveAccentColor() => AppearanceApplier.ResolveAccentColor(_config);

    private void ApplyThemeMode(LauncherConfig config) => AppearanceApplier.ApplyThemeMode(config, ApplyWallpaper);

    private void ApplyAccentColor() => AppearanceApplier.ApplyAccentColor(_config, ApplyWallpaper);

    private void UpdateThemeResources() => AppearanceApplier.UpdateThemeResources(_config, ApplyWallpaper);

    private void ApplyCornerRadius() => AppearanceApplier.ApplyCornerRadius(_config);

    private void ApplyDensity() => AppearanceApplier.ApplyDensity(_config);

    private void ApplyAnimationLevel() => AppearanceApplier.ApplyAnimationLevel(_config);

    public int MaxMemory
    {
        get => _config.MaxMemory;
        set
        {
            if (_config.MaxMemory != value)
            {
                _config.MaxMemory = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MaxMemory)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MemoryHint)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsMemoryHintWarning)));
                AutoSave();
            }
        }
    }

    public int MinMemory
    {
        get => _config.MinMemory;
        set
        {
            if (_config.MinMemory != value)
            {
                _config.MinMemory = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MinMemory)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MemoryHint)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsMemoryHintWarning)));
                AutoSave();
            }
        }
    }

    /// <summary>
    /// 全局内存配置联动提示
    /// </summary>
    public string MemoryHint =>
        MaxMemory <= MinMemory
            ? $"最大内存应大于最小内存（当前最小内存 {MinMemory} MB）"
            : "建议最大内存不超过系统可用内存的 70%";

    public bool IsMemoryHintWarning => MaxMemory <= MinMemory;

    public DownloadSource DownloadSource
    {
        get => _config.DownloadSource;
        set
        {
            if (_config.DownloadSource != value)
            {
                _config.DownloadSource = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadSource)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadSourceDescription)));
                AutoSave();
            }
        }
    }

    public string DownloadSourceDescription
        => DownloadSource == DownloadSource.BMCLAPI
            ? "使用BMCLAPI镜像加速下载，适合中国大陆用户"
            : "使用官方源（可能较慢，但更稳定）";

    public MirrorSourceMode MirrorSourceMode
    {
        get => _config.MirrorSourceMode;
        set
        {
            if (_config.MirrorSourceMode != value)
            {
                _config.MirrorSourceMode = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MirrorSourceMode)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MirrorSourceModeDescription)));
                AutoSave();

                if (value == MirrorSourceMode.PreferMirror)
                {
                    Task.Run(async () =>
                    {
                        try
                        {
                            await MirrorHealthChecker.CheckAvailabilityAsync().ConfigureAwait(false);
                        }
                        catch { }
                    });
                }
            }
        }
    }

    public string MirrorSourceModeDescription
        => MirrorSourceMode == MirrorSourceMode.PreferMirror
            ? "优先从MCIM镜像源下载Mod资源，失败时自动回退至官方源"
            : "所有资源均从官方源下载，不使用镜像加速";

    public int MaxDownloadThreads
    {
        get => _config.MaxDownloadThreads;
        set
        {
            if (_config.MaxDownloadThreads != value)
            {
                _config.MaxDownloadThreads = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(MaxDownloadThreads)));
                AutoSave();
            }
        }
    }

    public bool DownloadAssetsWithGame
    {
        get => _config.DownloadAssetsWithGame;
        set
        {
            if (_config.DownloadAssetsWithGame != value)
            {
                _config.DownloadAssetsWithGame = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadAssetsWithGame)));
                AutoSave();
            }
        }
    }

    public bool AutoCheckUpdate
    {
        get => _config.AutoCheckUpdate;
        set
        {
            if (_config.AutoCheckUpdate != value)
            {
                _config.AutoCheckUpdate = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoCheckUpdate)));
                AutoSave();
            }
        }
    }

    public UpdateChannel SelectedUpdateChannel
    {
        get => _config.UpdateChannel;
        set
        {
            if (_config.UpdateChannel != value)
            {
                _config.UpdateChannel = value;
                if (!OperatingSystem.IsAndroid())
                    UpdateService.SetChannel(value);
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedUpdateChannel)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(UpdateChannelDisplayName)));
                AutoSave();
            }
        }
    }

    public string UpdateChannelDisplayName => UpdateService.GetChannelDisplayName(SelectedUpdateChannel);

    /// <summary>桌面专属设置（Java、JVM 参数、标题栏等）在 Android 上隐藏</summary>
    public bool IsDesktopPlatform => !OperatingSystem.IsAndroid();

    public bool SkipSslValidation
    {
        get => _config.SkipSslValidation;
        set
        {
            if (_config.SkipSslValidation != value)
            {
                _config.SkipSslValidation = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(SkipSslValidation)));
                AutoSave();

                if (value)
                {
                    _notificationService.Show("安全警告",
                        "已禁用SSL证书验证，这会使你的网络请求面临中间人攻击风险。仅在信任的网络环境下使用此选项。",
                        ViewModels.Notifications.NotificationType.Warning, 8);
                }
            }
        }
    }

    public bool EnableFileHashVerification
    {
        get => _config.EnableFileHashVerification;
        set
        {
            if (_config.EnableFileHashVerification != value)
            {
                _config.EnableFileHashVerification = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(EnableFileHashVerification)));
                AutoSave();
            }
        }
    }

    // ===== 网络代理 =====

    public ProxyMode ProxyMode
    {
        get => _config.ProxyMode;
        set
        {
            if (_config.ProxyMode != value)
            {
                _config.ProxyMode = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyMode)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomProxy)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHint)));
                ProxyTestStatus = string.Empty;
                AutoSave();
            }
        }
    }

    public bool IsCustomProxy => ProxyMode == ProxyMode.Custom;

    public ProxyType ProxyType
    {
        get => _config.ProxyType;
        set
        {
            if (_config.ProxyType != value)
            {
                _config.ProxyType = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyType)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHint)));
                ProxyTestStatus = string.Empty;
                AutoSave();
            }
        }
    }

    public string ProxyHost
    {
        get => _config.ProxyHost;
        set
        {
            var text = value ?? string.Empty;
            if (_config.ProxyHost != text)
            {
                _config.ProxyHost = text;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHost)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHint)));
                ProxyTestStatus = string.Empty;
                AutoSave();
            }
        }
    }

    public string ProxyPortText
    {
        get => _proxyPortText;
        set
        {
            var text = value ?? string.Empty;
            if (_proxyPortText == text) return;

            _proxyPortText = text;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyPortText)));
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHint)));
            ProxyTestStatus = string.Empty;

            if (int.TryParse(text.Trim(), out var port) && port >= 1 && port <= 65535)
            {
                if (_config.ProxyPort != port)
                {
                    _config.ProxyPort = port;
                    AutoSave();
                }
            }
        }
    }

    /// <summary>代理模式说明 / 当前配置校验提示。</summary>
    public string ProxyHint
    {
        get
        {
            switch (ProxyMode)
            {
                case ProxyMode.System:
                    return "跟随系统代理设置，行为与之前一致";
                case ProxyMode.Direct:
                    return "不使用代理，所有请求直连";
                default:
                    if (!ProxyManager.ValidateHost(ProxyHost, out var hostError)) return hostError;
                    if (!int.TryParse(ProxyPortText.Trim(), out var port) || port < 1 || port > 65535)
                        return "代理端口需在 1–65535 之间";
                    return $"将通过 {ProxyManager.BuildProxyAddress(ProxyType, ProxyHost, port)} 访问下载、资源查询与更新";
            }
        }
    }

    public string ProxyTestStatus
    {
        get => _proxyTestStatus;
        set
        {
            if (_proxyTestStatus != value)
            {
                _proxyTestStatus = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyTestStatus)));
            }
        }
    }

    public bool IsTestingProxy
    {
        get => _isTestingProxy;
        set
        {
            if (_isTestingProxy != value)
            {
                _isTestingProxy = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsTestingProxy)));
            }
        }
    }

    [RelayCommand]
    private async Task TestProxyAsync()
    {
        if (IsTestingProxy) return;

        var port = int.TryParse(ProxyPortText.Trim(), out var parsed) ? parsed : 0;
        var testConfig = new LauncherConfig
        {
            ProxyMode = ProxyMode,
            ProxyType = ProxyType,
            ProxyHost = (ProxyHost ?? string.Empty).Trim(),
            ProxyPort = port
        };

        IsTestingProxy = true;
        ProxyTestStatus = "正在测试连接...";
        try
        {
            var (success, message, _) = await ProxyManager.TestConnectionAsync(testConfig);
            ProxyTestStatus = message;
            _notificationService.Show(success ? "代理连接正常" : "代理连接失败", message,
                success ? NotificationType.Success : NotificationType.Error, 3);
        }
        catch (Exception ex)
        {
            ProxyTestStatus = $"连接失败：{ex.Message}";
        }
        finally
        {
            IsTestingProxy = false;
        }
    }

    // ===== 下载限速与重试 =====

    public DownloadSettingOption? SelectedDownloadSpeedLimitOption
    {
        get => _useCustomDownloadSpeedLimit
            ? DownloadSpeedLimitOptions.FirstOrDefault(o => o.Value == -1)
            : (DownloadSpeedLimitOptions.FirstOrDefault(o => o.Value == _config.DownloadSpeedLimitKBps)
               ?? DownloadSpeedLimitOptions.FirstOrDefault(o => o.Value == -1)
               ?? DownloadSpeedLimitOptions.FirstOrDefault());
        set
        {
            if (value == null) return;

            if (value.Value == -1)
            {
                if (!_useCustomDownloadSpeedLimit)
                {
                    _useCustomDownloadSpeedLimit = true;
                    if (string.IsNullOrEmpty(_customDownloadSpeedLimitText) && _config.DownloadSpeedLimitKBps > 0)
                        _customDownloadSpeedLimitText = _config.DownloadSpeedLimitKBps.ToString();
                }
                NotifyDownloadSpeedLimitProperties();
                return;
            }

            _useCustomDownloadSpeedLimit = false;
            _customDownloadSpeedLimitText = string.Empty;
            if (_config.DownloadSpeedLimitKBps != value.Value)
            {
                _config.DownloadSpeedLimitKBps = value.Value;
                AutoSave();
            }
            NotifyDownloadSpeedLimitProperties();
        }
    }

    /// <summary>是否处于「自定义限速」输入状态。</summary>
    public bool IsCustomDownloadSpeedLimit => _useCustomDownloadSpeedLimit;

    public string CustomDownloadSpeedLimitText
    {
        get => _customDownloadSpeedLimitText;
        set
        {
            var text = value ?? string.Empty;
            if (_customDownloadSpeedLimitText == text) return;

            _customDownloadSpeedLimitText = text;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitText)));

            if (_useCustomDownloadSpeedLimit
                && int.TryParse(text.Trim(), out var kbps)
                && kbps >= 1 && kbps <= 1048576
                && _config.DownloadSpeedLimitKBps != kbps)
            {
                _config.DownloadSpeedLimitKBps = kbps;
                AutoSave();
            }

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitHint)));
        }
    }

    /// <summary>自定义限速输入框下方的提示 / 校验信息。</summary>
    public string CustomDownloadSpeedLimitHint
    {
        get
        {
            var text = (_customDownloadSpeedLimitText ?? string.Empty).Trim();
            if (text.Length == 0) return "请输入 1–1048576 的整数，单位 KB/s（例如 1536 表示 1.5 MB/s）";
            if (!int.TryParse(text, out var value) || value < 1 || value > 1048576)
                return "自定义限速需为 1–1048576 的整数（单位 KB/s）";
            return $"当前自定义限速：{value} KB/s（约 {value / 1024.0:F1} MB/s）";
        }
    }

    private void NotifyDownloadSpeedLimitProperties()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDownloadSpeedLimitOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomDownloadSpeedLimit)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitText)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitHint)));
    }

    /// <summary>从配置同步限速下拉 / 自定义输入框的初始状态（构造与 Reload 时调用）。</summary>
    private void SyncDownloadSpeedLimitFromConfig()
    {
        var presetValues = new[] { 0, 512, 1024, 2048, 5120, 10240 };
        _useCustomDownloadSpeedLimit = !presetValues.Contains(_config.DownloadSpeedLimitKBps);
        _customDownloadSpeedLimitText = _config.DownloadSpeedLimitKBps > 0
            ? _config.DownloadSpeedLimitKBps.ToString()
            : string.Empty;
    }

    public DownloadSettingOption? SelectedDownloadRetryCountOption
    {
        get => DownloadRetryCountOptions.FirstOrDefault(o => o.Value == _config.DownloadRetryCount)
               ?? DownloadRetryCountOptions.FirstOrDefault(o => o.Value == 2)
               ?? DownloadRetryCountOptions.FirstOrDefault();
        set
        {
            if (value == null || _config.DownloadRetryCount == value.Value) return;
            _config.DownloadRetryCount = value.Value;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDownloadRetryCountOption)));
            AutoSave();
        }
    }

    public bool CloseAfterLaunch
    {
        get => _config.CloseAfterLaunch;
        set
        {
            if (_config.CloseAfterLaunch != value)
            {
                _config.CloseAfterLaunch = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(CloseAfterLaunch)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoBackupWorldsOnExit)));
                AutoSave();
            }
        }
    }

    public bool AutoBackupWorldsOnExit
    {
        get => _config.AutoBackupWorldsOnExit;
        set
        {
            if (_config.AutoBackupWorldsOnExit != value)
            {
                _config.AutoBackupWorldsOnExit = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoBackupWorldsOnExit)));
                AutoSave();
            }
        }
    }

    public DirectoryLocation GameDirectoryLocation
    {
        get => _config.GameDirectoryLocation;
        set
        {
            if (_config.GameDirectoryLocation != value)
            {
                _config.GameDirectoryLocation = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryLocation)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomGameDirectory)));
                UpdateGameDirectoryDisplayText();
                AutoSave();
            }
        }
    }

    public bool IsCustomGameDirectory => GameDirectoryLocation == DirectoryLocation.Custom;

    public string CustomGameDirectory
    {
        get => _config.CustomGameDirectory;
        set
        {
            if (_config.CustomGameDirectory != value)
            {
                _config.CustomGameDirectory = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomGameDirectory)));
                UpdateGameDirectoryDisplayText();
                AutoSave();
            }
        }
    }

    private string _gameDirectoryDisplayText = "";
    public string GameDirectoryDisplayText
    {
        get => _gameDirectoryDisplayText;
        private set
        {
            if (_gameDirectoryDisplayText != value)
            {
                _gameDirectoryDisplayText = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryDisplayText)));
            }
        }
    }

    public GameDirectoryType GameDirectoryType
    {
        get => _config.GameDirectoryType;
        set
        {
            if (_config.GameDirectoryType != value)
            {
                _config.GameDirectoryType = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryType)));
                AutoSave();
            }
        }
    }

    public int JavaSelectionMode
    {
        get => _config.JavaSelectionMode;
        set
        {
            if (_config.JavaSelectionMode != value)
            {
                _config.JavaSelectionMode = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(JavaSelectionMode)));
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomJava)));
                AutoSave();
            }
        }
    }

    public bool IsCustomJava => JavaSelectionMode == 2;

    public string JavaPath
    {
        get => _config.JavaPath;
        set
        {
            if (_config.JavaPath != value)
            {
                _config.JavaPath = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(JavaPath)));
                AutoSave();
            }
        }
    }

    public string CustomJavaPath
    {
        get => _config.CustomJavaPath;
        set
        {
            if (_config.CustomJavaPath != value)
            {
                _config.CustomJavaPath = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomJavaPath)));
                AutoSave();
            }
        }
    }

    public string JvmArguments
    {
        get => _config.JvmArguments;
        set
        {
            if (_config.JvmArguments != value)
            {
                _config.JvmArguments = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(JvmArguments)));
                AutoSave();
            }
        }
    }

    /// <summary>全局 JVM 参数编辑器（快捷参数 + 预设 + 自由编辑），供「游戏设置」页使用。</summary>
    public JvmArgumentsEditorViewModel JvmArgumentsEditor { get; }

    public bool IsNavCollapsed
    {
        get => _config.IsNavCollapsed;
        set
        {
            if (_config.IsNavCollapsed != value)
            {
                _config.IsNavCollapsed = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsNavCollapsed)));
                AutoSave();
            }
        }
    }

    public NotificationPosition NotificationPosition
    {
        get => _config.NotificationPosition;
        set
        {
            if (_config.NotificationPosition != value)
            {
                _config.NotificationPosition = value;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(NotificationPosition)));

                if (NavigationStore.MainWindow != null)
                {
                    NavigationStore.MainWindow.NotificationPosition = value;
                }

                AutoSave();
            }
        }
    }

    public int NotificationAutoCloseSeconds
    {
        get => _config.NotificationAutoCloseSeconds;
        set
        {
            if (_config.NotificationAutoCloseSeconds != value)
            {
                var clamped = Math.Clamp(value, 3, 30);
                _config.NotificationAutoCloseSeconds = clamped;
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(NotificationAutoCloseSeconds)));

                if (NavigationStore.MainWindow != null)
                {
                    NavigationStore.MainWindow.Notifications.AutoCloseSeconds = clamped;
                }

                AutoSave();
            }
        }
    }

    /// <summary>是否使用操作系统原生标题栏。开关直接驱动 WindowChrome，现存窗口即时换框</summary>
    public bool UseSystemTitleBar
    {
        get => _config.UseSystemTitleBar;
        set
        {
            if (_config.UseSystemTitleBar == value) return;

            _config.UseSystemTitleBar = value;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(UseSystemTitleBar)));

            WindowChrome.SetUseSystemTitleBar(value);
            AutoSave();
        }
    }

    public static string GetDirectoryLocationText(DirectoryLocation location) => location switch
    {
        DirectoryLocation.AppData => OperatingSystem.IsWindows() ? "%APPDATA%\\.minecraft（默认）"
            : OperatingSystem.IsMacOS() ? "~/Library/Application Support/minecraft（默认）"
            : "~/.minecraft（默认）",
        DirectoryLocation.RunningDirectory => "运行目录\\.minecraft",
        DirectoryLocation.Custom => "自定义路径",
        _ => location.ToString()
    };

    public static string GetGameDirectoryTypeText(GameDirectoryType type) => type switch
    {
        GameDirectoryType.RootFolder => "关闭 - 所有版本共享mods文件夹",
        GameDirectoryType.VersionFolder => "开启 - 每个版本使用独立mods文件夹",
        _ => type.ToString()
    };

    private string _status = "";
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    private bool _isSaveNotificationVisible;
    public bool IsSaveNotificationVisible
    {
        get => _isSaveNotificationVisible;
        set => SetProperty(ref _isSaveNotificationVisible, value);
    }

    private int _saveProgress;
    public int SaveProgress
    {
        get => _saveProgress;
        set => SetProperty(ref _saveProgress, value);
    }

    private void AutoSave()
    {
        try
        {
            _config.Save();

            if (!_isInitializing)
            {
                _saveNotifyCts?.Cancel();
                _saveNotifyCts?.Dispose();
                _saveNotifyCts = new CancellationTokenSource();
                _ = DebouncedSaveNotificationAsync(_saveNotifyCts.Token);
            }
        }
        catch (Exception ex)
        {
            Status = $"自动保存失败: {ex.Message}";
            _notificationService.Show("保存失败", ex.Message, ViewModels.Notifications.NotificationType.Error);
        }
    }

    private async Task DebouncedSaveNotificationAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Status = "设置已自动保存";
            _notificationService.ShowCountdown("设置已自动保存", "修改已生效，3秒后确认", 3);
        });
    }

    private void UpdateGameDirectoryDisplayText()
    {
        GameDirectoryDisplayText = $"当前目录：{_config.GameDirectory}";
    }

    private async Task ReloadJavaOptionsAsync()
    {
        try
        {
            Status = "正在扫描 Java...";

            var found = await JavaOptionsProvider.ScanAsync().ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                JavaOptions.Clear();

                foreach (var j in JavaOptionsProvider.BuildOptionList(found))
                    JavaOptions.Add(j);

                // 根据配置选中（直接设置字段，避免触发AutoSave）
                _selectedJavaOption = PickSelectedJavaOption(found);
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedJavaOption)));

                Status = $"Java 扫描完成：{found.Count} 个";
            });
        }
        catch (Exception ex)
        {
            Status = $"Java 扫描失败: {ex.Message}";
        }
    }

    private JavaOption PickSelectedJavaOption(List<JavaOption> found)
    {
        var auto = JavaOption.Auto();
        var custom = JavaOption.Custom();

        return JavaSelectionMode switch
        {
            0 => auto,
            2 => custom,
            _ => found.FirstOrDefault(x => string.Equals(x.Path, JavaPath, StringComparison.OrdinalIgnoreCase))
                 ?? found.FirstOrDefault()
                 ?? auto
        };
    }


    private async Task BrowseGameDirectoryAsync()
    {
        try
        {
            if (OperatingSystem.IsAndroid())
            {
                Status = "安卓版游戏目录固定在应用私有目录，暂不支持修改";
                return;
            }

            var storage = Services.AppHost.StorageProvider;
            if (storage == null)
                return;

            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择游戏目录",
                AllowMultiple = false
            });

            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;

            if (!string.IsNullOrWhiteSpace(path))
            {
                CustomGameDirectory = path;
            }
        }
        catch (Exception ex)
        {
            Status = $"浏览失败: {ex.Message}";
        }
    }

    private async Task BrowseJavaPathAsync()
    {
        try
        {
            if (OperatingSystem.IsAndroid())
            {
                Status = "安卓版暂不支持选择 Java 路径";
                return;
            }

            var storage = Services.AppHost.StorageProvider;
            if (storage == null)
                return;

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 Java 可执行文件",
                AllowMultiple = false,
                FileTypeFilter = new List<FilePickerFileType>
                {
                    new FilePickerFileType("Java") { Patterns = new[] { "*.exe" } }
                }
            });

            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                JavaSelectionMode = 2;
                CustomJavaPath = path;
                SelectedJavaOption = JavaOptions.FirstOrDefault(x => x.Type == JavaOptionType.Custom) ?? JavaOption.Custom();
            }
        }
        catch (Exception ex)
        {
            Status = $"浏览失败: {ex.Message}";
        }
    }

    private async Task TestDownloadSourceAsync()
    {
        var main = NavigationStore.MainWindow;
        if (main == null)
        {
            Status = "MainWindow 未就绪";
            return;
        }

        // 根据当前选择的下载源取对应的服务，并以其版本清单接口作为连通性测试目标
        var sourceName = DownloadSource == DownloadSource.Official ? "官方源" : "BMCLAPI 镜像";
        var service = DownloadSource == DownloadSource.Official
            ? (IDownloadSourceService)new MojangDownloadSourceService()
            : new BmclapiDownloadSourceService();
        var url = service.GetVersionManifestUrl();

        string message;
        NotificationType type;
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = HttpClientFactory.CreateClient(timeout: TimeSpan.FromSeconds(10));
            using var response = await client.GetAsync(url).ConfigureAwait(false);
            sw.Stop();

            if (response.IsSuccessStatusCode)
            {
                message = $"{sourceName}连接正常，延迟约 {sw.ElapsedMilliseconds} ms";
                type = NotificationType.Success;
            }
            else
            {
                message = $"{sourceName}响应异常（HTTP {(int)response.StatusCode}）";
                type = NotificationType.Warning;
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            message = $"{sourceName}连接失败：{ex.Message}";
            type = NotificationType.Error;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Status = $"下载源测试：{message}";
            main.Notifications.Show("下载源测试", message, type, 5);
        });
    }

    private void ResetDefaults()
    {
        _config = new LauncherConfig();

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ThemeMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColor)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColorValue)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AccentColorPreview)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CornerRadius)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Density)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AnimationLevel)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperEnabled)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperOpacity)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperBlurRadius)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperBlurLabel)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperStretch)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperExtendToNav)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(NavBackgroundOpacity)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPlayAnimated)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperSlideIntervalSeconds)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideIntervalOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedSlideModeOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDecodeEdgeOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperTransitionMs)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperMaxFps)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPauseOnUnfocused)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(WallpaperPauseOnBattery)));
        SyncSlideIntervalSelection();
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedFontItem)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedFontWeight)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MaxMemory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MinMemory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadSource)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadSourceDescription)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(MaxDownloadThreads)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(DownloadAssetsWithGame)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoCheckUpdate)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedUpdateChannel)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(UpdateChannelDisplayName)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SkipSslValidation)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(EnableFileHashVerification)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CloseAfterLaunch)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutoBackupWorldsOnExit)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomProxy)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyType)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHost)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyPortText)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyHint)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ProxyTestStatus)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDownloadSpeedLimitOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomDownloadSpeedLimit)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitText)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomDownloadSpeedLimitHint)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedDownloadRetryCountOption)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryLocation)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomGameDirectory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomGameDirectory)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(GameDirectoryType)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(JavaSelectionMode)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(JavaPath)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CustomJavaPath)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomJava)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(JvmArguments)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsNavCollapsed)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(NotificationPosition)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(NotificationAutoCloseSeconds)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(UseSystemTitleBar)));

        // 配置可能刚被换掉，标题栏策略跟着回一次
        WindowChrome.SetUseSystemTitleBar(_config.UseSystemTitleBar);

        UpdateGameDirectoryDisplayText();
        _ = ReloadJavaOptionsAsync();

        if (NavigationStore.MainWindow != null)
        {
            NavigationStore.MainWindow.NotificationPosition = NotificationPosition.Center;
            NavigationStore.MainWindow.Notifications.AutoCloseSeconds = 5;
        }

        // 主题与强调色同样要落回全局资源。旧实现这里只重算了圆角/密度/动画，
        // 于是「恢复默认设置」后主题与强调色视觉上要等到重启才生效
        ApplyThemeMode(_config);
        ApplyAccentColor();

        ApplyCornerRadius();
        ApplyDensity();
        ApplyAnimationLevel();
        LoadWallpaperCards();
        ApplyWallpaper();
        ApplyFont();

        AutoSave();
    }

    private void OnSystemThemeChanged(object? sender, EventArgs e)
    {
        // 只有在跟随系统模式下才响应系统主题变化
        if (_config.ThemeMode == 2)
        {
            UpdateThemeResources();
        }
    }

    public void Dispose()
    {
        if (Application.Current != null)
        {
            Application.Current.ActualThemeVariantChanged -= OnSystemThemeChanged;
        }

        if (_wallpaperService is not null)
        {
            _wallpaperService.PropertyChanged -= OnWallpaperServicePropertyChanged;
            _wallpaperService.RejectionsChanged -= OnServiceRejectionsChanged;
            _wallpaperService = null;
        }

        _wallpaperCardsCts?.Cancel();
        _wallpaperCardsCts?.Dispose();

        // 卡片持有的缩略图位图是托管+非托管混合资源，交给 GC 前先显式放掉
        foreach (var card in WallpaperCards)
        {
            card.PropertyChanged -= OnWallpaperCardPropertyChanged;
            card.ReleaseThumbnail();
        }

        // 卡片对象即将全部作废，落点高亮引用必须跟着断，否则会挂在一张已脱离列表的卡上
        _wallpaperDropTarget = null;
        WallpaperCards.Clear();

        _saveNotifyCts?.Cancel();
        _saveNotifyCts?.Dispose();
        _fontApplyCts?.Cancel();
        _fontApplyCts?.Dispose();
        GC.SuppressFinalize(this);
    }

}
