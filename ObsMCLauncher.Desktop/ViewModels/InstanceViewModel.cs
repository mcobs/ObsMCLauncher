using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Accounts;
using ObsMCLauncher.Core.Services.Minecraft;
using ObsMCLauncher.Core.Services.Modpack;
using ObsMCLauncher.Core.Services.ModUpdate;
using ObsMCLauncher.Core.Services.WorldBackup;
using ObsMCLauncher.Core.Utils;
using ObsMCLauncher.Desktop.Services;
using ObsMCLauncher.Desktop.ViewModels.Notifications;
using ObsMCLauncher.Desktop.ViewModels.Dialogs;

namespace ObsMCLauncher.Desktop.ViewModels;

public partial class InstanceViewModel : ViewModelBase
{
    private readonly NotificationService _notificationService;
    private readonly DialogService _dialogService;
    private readonly ModUpdateService _modUpdateService = new();
    private readonly WorldBackupService _worldBackupService = new();
    private WorldInfo? _backupDialogWorld;
    private string _launchSavedWorldName = string.Empty;
    private CancellationTokenSource? _modUpdateCts;
    private ObsMCLauncher.Core.Services.Minecraft.InstalledVersion? _version;
    private string _versionPath = string.Empty;
    private bool _isLoadingConfig;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _versionId = "-";

    [ObservableProperty]
    private string _actualVersion = "-";

    [ObservableProperty]
    private string _versionType = "-";

    /// <summary>当前版本的加载器图标（avares 资源路径），SetVersion 时同步。</summary>
    [ObservableProperty]
    private string _loaderIconPath = "";

    [ObservableProperty]
    private string _lastPlayed = "-";

    [ObservableProperty]
    private string _storagePath = "-";

    [ObservableProperty]
    private int _isolationMode;

    [ObservableProperty]
    private ObservableCollection<WorldInfo> _worlds = new();

    [ObservableProperty]
    private ObservableCollection<ModInfo> _mods = new();

    [ObservableProperty]
    private bool _hasWorlds;

    [ObservableProperty]
    private bool _hasMods;

    [ObservableProperty]
    private ObservableCollection<ShaderPackInfo> _shaderPacks = new();

    [ObservableProperty]
    private bool _hasShaderPacks;

    [ObservableProperty]
    private ObservableCollection<ResourcePackInfo> _resourcePacks = new();

    [ObservableProperty]
    private bool _hasResourcePacks;

    [ObservableProperty]
    private bool _isVisible;

    /// <summary>
    /// 「资源管理」标签页内部左侧导航的选中项：0=存档 1=Mod 2=材质包 3=光影。
    /// 左侧 ListBox 的 SelectedIndex 双向绑定到这里，四个内容面板靠它互斥显示。
    /// </summary>
    [ObservableProperty]
    private int _selectedResourceTabIndex;

    [ObservableProperty]
    private ObservableCollection<GroupListItem> _groupListItems = new();

    [ObservableProperty]
    private GroupListItem? _selectedGroupItem;

    /// <summary>
    /// 请求打开分组管理对话框（由视图订阅并显示 ContentDialog）。
    /// </summary>
    public event Action? GroupManagerRequested;

    [ObservableProperty]
    private string _newGroupName = string.Empty;

    [ObservableProperty]
    private ObservableCollection<VersionGroup> _managedGroups = new();

    // 内存配置
    [ObservableProperty]
    private bool _useCustomMemory;

    [ObservableProperty]
    private int _customMaxMemory = 4096;

    [ObservableProperty]
    private int _customMinMemory = 1024;

    [ObservableProperty]
    private string _globalMemoryText = "";

    [ObservableProperty]
    private string _memoryHint = "建议: 最小内存不超过最大内存的1/4，最大内存不超过系统可用内存的70%";

    [ObservableProperty]
    private bool _isMemoryHintWarning;

    // 实例级 Java 与 JVM 参数
    [ObservableProperty]
    private bool _useCustomJava;

    [ObservableProperty]
    private string _customJavaPath = "";

    /// <summary>自定义模式下的 Java 下拉列表（已探测列表 + 自定义路径）。</summary>
    [ObservableProperty]
    private ObservableCollection<JavaOption> _javaOptions = new();

    [ObservableProperty]
    private JavaOption? _selectedJavaOption;

    [ObservableProperty]
    private string _globalJavaText = "";

    /// <summary>Java 选择下方的提示/校验信息。</summary>
    [ObservableProperty]
    private string _javaPathHint = "";

    [ObservableProperty]
    private bool _isJavaPathWarning;

    /// <summary>当前选中的是否为「自定义路径」选项。</summary>
    public bool IsCustomJavaPath => SelectedJavaOption?.Type == JavaOptionType.Custom;

    [ObservableProperty]
    private bool _useCustomJvm;

    [ObservableProperty]
    private string _globalJvmText = "";

    /// <summary>实例级 JVM 参数编辑器（chips + 预设 + 自由编辑），供「版本设置」页使用。</summary>
    public JvmArgumentsEditorViewModel JvmArgumentsEditor { get; }

    // 描述
    [ObservableProperty]
    private string _description = "";

    [ObservableProperty]
    private string _editingDescription = "";

    [ObservableProperty]
    private bool _isEditingDescription;

    // ===== Mod 更新管理 =====

    [ObservableProperty]
    private bool _includePrereleaseModUpdates;

    [ObservableProperty]
    private bool _isCheckingModUpdates;

    [ObservableProperty]
    private bool _isUpdatingMods;

    [ObservableProperty]
    private int _modUpdateCount;

    [ObservableProperty]
    private string _modUpdateStatusMessage = string.Empty;

    /// <summary>检查更新按钮文字：检查中显示状态，有可更新项时带数量。</summary>
    public string CheckModUpdatesButtonText
    {
        get
        {
            if (IsCheckingModUpdates) return "检查中...";
            return ModUpdateCount > 0 ? $"检查更新 ({ModUpdateCount})" : "检查更新";
        }
    }

    public bool HasModUpdates => ModUpdateCount > 0;

    // ===== 存档备份与还原 =====

    [ObservableProperty]
    private bool _isWorldOperationRunning;

    [ObservableProperty]
    private string _worldBackupsDialogTitle = "存档备份";

    [ObservableProperty]
    private string _worldBackupsDialogHint = string.Empty;

    [ObservableProperty]
    private bool _worldBackupsEmpty;

    public ObservableCollection<WorldBackupItem> WorldBackups { get; } = new();

    /// <summary>请求打开存档备份弹窗（由视图订阅并显示 ContentDialog）。</summary>
    public event Action? WorldBackupsRequested;

    // ===== 启动参数可视化（版实例页 → 版本设置 → 启动参数） =====

    public ObservableCollection<LaunchChoiceOption> LaunchQuickPlayOptions { get; } = new()
    {
        new(LaunchOptionsService.QuickPlayNone, "停留在主菜单"),
        new(LaunchOptionsService.QuickPlayServer, "直接连接服务器"),
        new(LaunchOptionsService.QuickPlayWorld, "直接进入存档")
    };

    public ObservableCollection<LaunchChoiceOption> LaunchWindowOptions { get; } = new()
    {
        new(LaunchOptionsService.WindowDefault, "默认"),
        new(LaunchOptionsService.WindowFullscreen, "全屏"),
        new(LaunchOptionsService.WindowCustom, "自定义分辨率")
    };

    [ObservableProperty]
    private LaunchChoiceOption? _selectedLaunchQuickPlayOption;

    [ObservableProperty]
    private bool _isLaunchServerMode;

    [ObservableProperty]
    private bool _isLaunchWorldMode;

    [ObservableProperty]
    private string _launchServerAddress = string.Empty;

    [ObservableProperty]
    private string _launchServerPortText = LaunchOptionsService.DefaultServerPort.ToString();

    [ObservableProperty]
    private ObservableCollection<string> _launchWorldOptions = new();

    [ObservableProperty]
    private string? _selectedLaunchWorld;

    [ObservableProperty]
    private LaunchChoiceOption? _selectedLaunchWindowOption;

    [ObservableProperty]
    private bool _isLaunchWindowCustom;

    [ObservableProperty]
    private string _launchWindowWidthText = "1280";

    [ObservableProperty]
    private string _launchWindowHeightText = "720";

    [ObservableProperty]
    private string _extraGameArguments = string.Empty;

    [ObservableProperty]
    private string _launchArgumentsPreview = "不追加额外参数";

    [ObservableProperty]
    private string _launchArgumentsHint = string.Empty;

    partial void OnSelectedLaunchQuickPlayOptionChanged(LaunchChoiceOption? value)
    {
        IsLaunchServerMode = value?.Value == LaunchOptionsService.QuickPlayServer;
        IsLaunchWorldMode = value?.Value == LaunchOptionsService.QuickPlayWorld;

        if (IsLaunchWorldMode && string.IsNullOrEmpty(SelectedLaunchWorld) && LaunchWorldOptions.Count > 0)
            SelectedLaunchWorld = LaunchWorldOptions[0];

        OnLaunchOptionControlChanged();
    }

    partial void OnSelectedLaunchWorldChanged(string? value) => OnLaunchOptionControlChanged();

    partial void OnLaunchServerAddressChanged(string value) => OnLaunchOptionControlChanged();

    partial void OnLaunchServerPortTextChanged(string value) => OnLaunchOptionControlChanged();

    partial void OnSelectedLaunchWindowOptionChanged(LaunchChoiceOption? value)
    {
        IsLaunchWindowCustom = value?.Value == LaunchOptionsService.WindowCustom;
        OnLaunchOptionControlChanged();
    }

    partial void OnLaunchWindowWidthTextChanged(string value) => OnLaunchOptionControlChanged();

    partial void OnLaunchWindowHeightTextChanged(string value) => OnLaunchOptionControlChanged();

    partial void OnExtraGameArgumentsChanged(string value) => OnLaunchOptionControlChanged();

    private void OnLaunchOptionControlChanged()
    {
        RecalcLaunchArgumentsPreview();
        if (_isLoadingConfig) return;
        PersistLaunchOptions();
    }

    private void LoadLaunchOptionsFromConfig()
    {
        if (_version == null) return;

        var data = VersionInitService.Load(_versionPath);

        SelectedLaunchQuickPlayOption = LaunchQuickPlayOptions.FirstOrDefault(o => o.Value == data.QuickPlayMode)
                                        ?? LaunchQuickPlayOptions[0];
        IsLaunchServerMode = SelectedLaunchQuickPlayOption.Value == LaunchOptionsService.QuickPlayServer;
        IsLaunchWorldMode = SelectedLaunchQuickPlayOption.Value == LaunchOptionsService.QuickPlayWorld;

        LaunchServerAddress = data.LaunchServerAddress ?? string.Empty;
        LaunchServerPortText = (data.LaunchServerPort is >= 1 and <= 65535
            ? data.LaunchServerPort
            : LaunchOptionsService.DefaultServerPort).ToString();

        _launchSavedWorldName = data.LaunchWorldName ?? string.Empty;
        if (!string.IsNullOrEmpty(_launchSavedWorldName) && LaunchWorldOptions.Contains(_launchSavedWorldName))
            SelectedLaunchWorld = _launchSavedWorldName;
        else if (string.IsNullOrEmpty(_launchSavedWorldName))
            SelectedLaunchWorld = LaunchWorldOptions.FirstOrDefault();

        SelectedLaunchWindowOption = LaunchWindowOptions.FirstOrDefault(o => o.Value == data.WindowMode)
                                    ?? LaunchWindowOptions[0];
        IsLaunchWindowCustom = SelectedLaunchWindowOption.Value == LaunchOptionsService.WindowCustom;
        LaunchWindowWidthText = (data.WindowWidth is >= 1 ? data.WindowWidth.Value : 1280).ToString();
        LaunchWindowHeightText = (data.WindowHeight is >= 1 ? data.WindowHeight.Value : 720).ToString();
        ExtraGameArguments = data.ExtraGameArguments ?? string.Empty;

        RecalcLaunchArgumentsPreview();
    }

    private void PersistLaunchOptions()
    {
        if (_version == null || _isLoadingConfig) return;

        int.TryParse(LaunchServerPortText.Trim(), out var port);
        int.TryParse(LaunchWindowWidthText.Trim(), out var width);
        int.TryParse(LaunchWindowHeightText.Trim(), out var height);

        VersionInitService.Update(_versionPath, data =>
        {
            data.QuickPlayMode = SelectedLaunchQuickPlayOption?.Value ?? LaunchOptionsService.QuickPlayNone;
            data.LaunchServerAddress = (LaunchServerAddress ?? string.Empty).Trim();
            data.LaunchServerPort = port is >= 1 and <= 65535 ? port : LaunchOptionsService.DefaultServerPort;
            data.LaunchWorldName = SelectedLaunchWorld ?? string.Empty;
            data.WindowMode = SelectedLaunchWindowOption?.Value ?? LaunchOptionsService.WindowDefault;
            data.WindowWidth = width > 0 ? width : null;
            data.WindowHeight = height > 0 ? height : null;
            data.ExtraGameArguments = ExtraGameArguments ?? string.Empty;
        });
    }

    private void RecalcLaunchArgumentsPreview()
    {
        if (_version == null)
        {
            LaunchArgumentsPreview = "不追加额外参数";
            LaunchArgumentsHint = string.Empty;
            return;
        }

        int.TryParse(LaunchServerPortText.Trim(), out var port);
        int.TryParse(LaunchWindowWidthText.Trim(), out var width);
        int.TryParse(LaunchWindowHeightText.Trim(), out var height);

        var temp = new VersionInitData
        {
            QuickPlayMode = SelectedLaunchQuickPlayOption?.Value ?? LaunchOptionsService.QuickPlayNone,
            LaunchServerAddress = (LaunchServerAddress ?? string.Empty).Trim(),
            LaunchServerPort = port,
            LaunchWorldName = SelectedLaunchWorld ?? string.Empty,
            WindowMode = SelectedLaunchWindowOption?.Value ?? LaunchOptionsService.WindowDefault,
            WindowWidth = width > 0 ? width : null,
            WindowHeight = height > 0 ? height : null,
            ExtraGameArguments = ExtraGameArguments ?? string.Empty
        };

        string mcVersion;
        try
        {
            mcVersion = ModpackLoaderResolver.Resolve(_versionPath, _version.Id).MinecraftVersion;
        }
        catch
        {
            mcVersion = string.Empty;
        }

        var warnings = new List<string>();
        var args = LaunchOptionsService.BuildArguments(
            temp,
            mcVersion,
            hasExplicitServer: false,
            savesDirectory: Path.Combine(GetGameDirectory(), "saves"),
            onWarning: w => warnings.Add(w));

        LaunchArgumentsPreview = string.IsNullOrEmpty(args) ? "不追加额外参数" : $"将追加：{args.Trim()}";
        LaunchArgumentsHint = string.Join("；", warnings);
    }

    partial void OnIsCheckingModUpdatesChanged(bool value) => OnPropertyChanged(nameof(CheckModUpdatesButtonText));

    partial void OnModUpdateCountChanged(int value)
    {
        OnPropertyChanged(nameof(CheckModUpdatesButtonText));
        OnPropertyChanged(nameof(HasModUpdates));
    }

    public Action? OnCloseRequested { get; set; }

    public InstanceViewModel(NotificationService notificationService)
    {
        _notificationService = notificationService;
        _dialogService = NavigationStore.MainWindow?.Dialogs ?? new DialogService();
        Export = new ModpackExportPageViewModel(notificationService);

        JvmArgumentsEditor = new JvmArgumentsEditorViewModel
        {
            ArgumentsCommit = args =>
            {
                if (_version == null || _isLoadingConfig) return;
                if (UseCustomJvm)
                {
                    Core.Services.VersionInitService.SetJvmArguments(_versionPath, args ?? "");
                }
            }
        };
    }

    /// <summary>实例页「导出」标签页的 VM（导出整合包）。</summary>
    public ModpackExportPageViewModel Export { get; }

    public void SetVersion(ObsMCLauncher.Core.Services.Minecraft.InstalledVersion version)
    {
        _version = version;
        _versionPath = version.Path;
        LoaderIconPath = version.LoaderIconPath;
        IsVisible = true;
        _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (_version == null) return;

        IsLoading = true;

        try
        {
            var data = await Task.Run(() => CollectLoadData());

            // 扫描 Java 列表（与设置页共用缓存，设置页扫过后此处几乎无耗时）
            List<JavaOption> javaList = new();
            try
            {
                javaList = await JavaOptionsProvider.ScanAsync().ConfigureAwait(false);
            }
            catch
            {
                // 扫描失败时仍可手动填写自定义路径
            }

            Dispatcher.UIThread.Post(() =>
            {
                ApplyVersionData(data);
                ApplyJavaOptions(javaList, data.CustomJavaPath);
                ApplyWorlds(data.Worlds);
                IsLoading = false;

                // 三个列表各自后台扫描、扫完再回填，页面不必等它们
                _ = LoadModsAsync();
                _ = LoadShaderPacksAsync();
                _ = LoadResourcePacksAsync();
            });
        }
        catch
        {
            Dispatcher.UIThread.Post(() => IsLoading = false);
        }
    }

    private LoadData CollectLoadData()
    {
        var data = new LoadData();

        if (_version == null) return data;

        data.VersionId = _version.Id;
        data.ActualVersion = _version.ActualVersionId ?? _version.Id;
        data.VersionType = _version.Type ?? "未知";

        var lastPlayedFile = Path.Combine(_versionPath, ".lastplayed");
        if (File.Exists(lastPlayedFile))
        {
            try
            {
                var lastPlayed = File.GetLastWriteTime(lastPlayedFile);
                data.LastPlayed = lastPlayed.ToString("yyyy-MM-dd HH:mm");
            }
            catch { data.LastPlayed = "从未"; }
        }
        else
        {
            data.LastPlayed = "从未";
        }

        var config = LauncherConfig.Load();

        // 从 init.json 读取隔离模式
        var initIsolation = Core.Services.VersionInitService.GetIsolationMode(_versionPath);
        data.IsolationMode = initIsolation switch
        {
            "enabled" => 1,
            "disabled" => 2,
            _ => 0
        };

        // 兼容旧的全局隔离配置
        if (initIsolation == "global")
        {
            var legacySetting = config.VersionIsolationSettings?.FirstOrDefault(v => v.VersionId == _version.Id);
            if (legacySetting != null)
            {
                data.IsolationMode = legacySetting.IsolationMode switch
                {
                    "enabled" => 1,
                    "disabled" => 2,
                    _ => 0
                };
                // 迁移到 init.json
                if (data.IsolationMode != 0)
                {
                    Core.Services.VersionInitService.SetIsolationMode(_versionPath, legacySetting.IsolationMode);
                }
            }
        }

        data.GameDir = config.GetRunDirectory(_version.Id);
        data.IsIsolated = config.IsVersionIsolated(_version.Id);
        data.StoragePath = Path.Combine(config.GameDirectory, "versions", _version.Id);

        // 收集分组数据
        data.Groups = Core.Services.VersionGroupService.GetAllGroups();
        data.CurrentGroupId = Core.Services.VersionGroupService.GetEffectiveGroupId(_version);

        // 内存配置
        var (max, min) = Core.Services.VersionInitService.GetMemory(_versionPath);
        data.UseCustomMemory = max.HasValue || min.HasValue;
        data.CustomMaxMemory = max ?? config.MaxMemory;
        data.CustomMinMemory = min ?? config.MinMemory;
        data.GlobalMaxMemory = config.MaxMemory;

        // 实例级 Java 与 JVM 参数
        data.CustomJavaPath = Core.Services.VersionInitService.GetCustomJavaPath(_versionPath);
        data.UseCustomJava = !string.IsNullOrWhiteSpace(data.CustomJavaPath);
        data.GlobalJavaText = $"全局: {config.GetActualJavaPath(data.ActualVersion)}";
        data.InstanceJvmArguments = Core.Services.VersionInitService.GetJvmArguments(_versionPath);
        data.UseCustomJvm = !string.IsNullOrWhiteSpace(data.InstanceJvmArguments);
        data.GlobalJvmArguments = config.JvmArguments;

        // 描述
        data.Description = Core.Services.VersionInitService.GetDescription(_versionPath);

        CollectWorlds(data);

        return data;
    }

    private void ApplyVersionData(LoadData data)
    {
        if (_version == null) return;

        VersionId = data.VersionId;
        ActualVersion = data.ActualVersion;
        VersionType = data.VersionType;
        LastPlayed = data.LastPlayed;
        StoragePath = data.StoragePath;

        _isLoadingConfig = true;
        IsolationMode = data.IsolationMode;
        UseCustomMemory = data.UseCustomMemory;
        CustomMaxMemory = data.CustomMaxMemory;
        CustomMinMemory = data.CustomMinMemory;
        GlobalMemoryText = $"全局: {data.GlobalMaxMemory} MB";
        UseCustomJava = data.UseCustomJava;
        CustomJavaPath = data.CustomJavaPath;
        GlobalJavaText = data.GlobalJavaText;
        UseCustomJvm = data.UseCustomJvm;
        JvmArgumentsEditor.SetArguments(data.InstanceJvmArguments);
        GlobalJvmText = $"全局: {data.GlobalJvmArguments}";
        Description = data.Description;
        EditingDescription = data.Description;

        // 如果描述为空，用版本信息重新生成默认描述
        if (string.IsNullOrEmpty(Description) && _version != null)
        {
            var defaultDesc = Core.Services.VersionInitService.GenerateDefaultDescription(
                _version.Type,
                _version.ActualVersionId,
                _version.LoaderType ?? "vanilla");
            Core.Services.VersionInitService.SetDescription(_versionPath, defaultDesc);
            Description = defaultDesc;
            EditingDescription = defaultDesc;
        }
        LoadLaunchOptionsFromConfig();
        _isLoadingConfig = false;
        UpdateMemoryHint();

        var items = new ObservableCollection<GroupListItem>();
        foreach (var g in data.Groups)
        {
            items.Add(new GroupListItem { Id = g.Id, Name = g.Name });
        }

        GroupListItems = items;
        SelectedGroupItem = items.FirstOrDefault(g => g.Id == data.CurrentGroupId);
        ManagedGroups = new ObservableCollection<VersionGroup>(data.Groups);

        // 导出页的上下文（运行目录随隔离模式变化，必须在这里同步）
        Export.SetContext(data.VersionId, _versionPath, data.GameDir, data.IsIsolated);
    }

    private void CollectWorlds(LoadData data)
    {
        data.Worlds = ScanWorlds(Path.Combine(data.GameDir, "saves"), data.VersionId);
    }

    /// <summary>扫描 saves 目录里的存档文件夹（含备份数量）。</summary>
    private List<WorldInfo> ScanWorlds(string savesDir, string versionId)
    {
        var worlds = new List<WorldInfo>();
        if (!Directory.Exists(savesDir)) return worlds;

        foreach (var dir in Directory.GetDirectories(savesDir))
        {
            try
            {
                var levelDat = Path.Combine(dir, "level.dat");
                if (!File.Exists(levelDat)) continue;

                var name = Path.GetFileName(dir);
                var info = new WorldInfo
                {
                    Name = name,
                    Path = dir,
                    CreationTime = Directory.GetCreationTime(dir),
                    LastModified = Directory.GetLastWriteTime(dir),
                    GameVersion = NbtReader.ReadWorldVersionFromLevelDat(levelDat),
                    WorldSizeBytes = CalculateDirectorySize(dir),
                    BackupCount = _worldBackupService.GetBackups(versionId, name).Count
                };

                // 存档图标
                var iconFile = Path.Combine(dir, "icon.png");
                if (File.Exists(iconFile))
                    info.IconPath = iconFile;

                worlds.Add(info);
            }
            catch { }
        }

        return worlds;
    }

    /// <summary>重新扫描存档列表（导入存档后刷新用）。</summary>
    private async Task RefreshWorldsAsync()
    {
        if (_version == null) return;
        var savesDir = Path.Combine(GetGameDirectory(), "saves");
        var versionId = _version.Id;
        var worlds = await Task.Run(() => ScanWorlds(savesDir, versionId));
        await Dispatcher.UIThread.InvokeAsync(() => ApplyWorlds(worlds));
    }

    /// <summary>原地刷新单个存档的大小、修改时间与备份数量（备份 / 还原 / 删除备份后调用）。</summary>
    private void RefreshWorldInPlace(WorldInfo world)
    {
        try
        {
            if (Directory.Exists(world.Path))
            {
                world.LastModified = Directory.GetLastWriteTime(world.Path);
                world.WorldSizeBytes = CalculateDirectorySize(world.Path);
                var iconFile = Path.Combine(world.Path, "icon.png");
                world.IconPath = File.Exists(iconFile) ? iconFile : null;
            }
        }
        catch { }

        if (_version != null)
            world.BackupCount = _worldBackupService.GetBackups(_version.Id, world.Name).Count;
    }

    /// <summary>
    /// 递归计算目录大小
    /// </summary>
    private static long CalculateDirectorySize(string dirPath)
    {
        long size = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                try { size += new FileInfo(file).Length; }
                catch { }
            }
        }
        catch { }
        return size;
    }

    private void ApplyWorlds(List<WorldInfo> worlds)
    {
        Worlds.Clear();
        foreach (var w in worlds) Worlds.Add(w);
        HasWorlds = Worlds.Count > 0;

        // 启动参数里的「直接进入存档」下拉选项跟着存档列表刷新
        var wasLoading = _isLoadingConfig;
        _isLoadingConfig = true;
        LaunchWorldOptions.Clear();
        foreach (var w in worlds) LaunchWorldOptions.Add(w.Name);

        if (!string.IsNullOrEmpty(_launchSavedWorldName) && LaunchWorldOptions.Contains(_launchSavedWorldName))
            SelectedLaunchWorld = _launchSavedWorldName;
        else if (SelectedLaunchWorld != null && LaunchWorldOptions.Contains(SelectedLaunchWorld))
        {
            // 保持用户当前选择
        }
        else
            SelectedLaunchWorld = LaunchWorldOptions.FirstOrDefault();

        _isLoadingConfig = wasLoading;
        RecalcLaunchArgumentsPreview();
    }

    private static readonly string ModIconCacheDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "mod_icons");

    /// <summary>
    /// 生成稳定的十六进制哈希（SHA256 前 4 字节），用于图标缓存文件名。
    /// 避免 string.GetHashCode 跨进程随机化导致缓存永远失效、每次打开实例都重新解压图标。
    /// </summary>
    private static string StableHash(string input)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
    }

    private void ApplyMods(List<ModInfo> mods)
    {
        Mods.Clear();
        foreach (var m in mods) Mods.Add(m);
        HasMods = Mods.Count > 0;

        // 列表重建后旧的更新检查结果已失效
        ModUpdateCount = 0;
        ModUpdateStatusMessage = string.Empty;
    }

    partial void OnSelectedGroupItemChanged(GroupListItem? value)
    {
        if (_version == null || value == null) return;

        var existingGroupId = Core.Services.VersionGroupService.GetEffectiveGroupId(_version);
        if (existingGroupId == value.Id) return;

        Core.Services.VersionGroupService.SetVersionGroup(_version.Id, _versionPath, value.Id);
        _notificationService.Show("分组已更新", $"版本 {_version.Id} 已移动到 \"{value.Name}\"", NotificationType.Success, 2);
    }

    [RelayCommand]
    private void OpenGroupManager()
    {
        GroupManagerRequested?.Invoke();
    }

    [RelayCommand]
    private void CreateGroup()
    {
        if (string.IsNullOrWhiteSpace(NewGroupName)) return;

        var group = Core.Services.VersionGroupService.CreateGroup(NewGroupName.Trim());
        NewGroupName = string.Empty;
        LoadGroupInfo();
        SelectedGroupItem = GroupListItems.FirstOrDefault(g => g.Id == group.Id);
        _notificationService.Show("分组已创建", $"分组 \"{group.Name}\" 已创建", NotificationType.Success);
    }

    [RelayCommand]
    private async Task RenameGroupAsync(VersionGroup? group)
    {
        if (group == null || group.IsSystem) return;

        var (result, newName) = await _dialogService.ShowInputAsync("重命名分组", "请输入新的分组名称", group.Name);
        if (result != DialogResult.OK || string.IsNullOrWhiteSpace(newName)) return;

        Core.Services.VersionGroupService.RenameGroup(group.Id, newName.Trim());
        LoadGroupInfo();
        SelectedGroupItem = GroupListItems.FirstOrDefault(g => g.Id == group.Id);
        _notificationService.Show("分组已重命名", $"分组已重命名为 \"{newName.Trim()}\"", NotificationType.Success);
    }

    [RelayCommand]
    private async Task DeleteGroupAsync(VersionGroup? group)
    {
        if (group == null || !group.IsDeletable) return;

        var result = await _dialogService.ShowQuestion("确认删除", $"确定要删除分组 \"{group.Name}\" 吗？\n组内版本将归入\"自动\"分组。");
        if (result != DialogResult.Yes) return;

        var config = LauncherConfig.Load();
        Core.Services.VersionGroupService.DeleteGroup(group.Id, config.GameDirectory);
        LoadGroupInfo();
        SelectedGroupItem = GroupListItems.FirstOrDefault();
        _notificationService.Show("分组已删除", $"分组 \"{group.Name}\" 已删除", NotificationType.Success);
    }

    private string GetGameDirectory()
    {
        if (_version == null) return "-";

        var config = LauncherConfig.Load();
        return config.GetRunDirectory(_version.Id);
    }

    private void LoadGroupInfo()
    {
        if (_version == null) return;

        var groups = Core.Services.VersionGroupService.GetAllGroups();
        var currentGroupId = Core.Services.VersionGroupService.GetEffectiveGroupId(_version);

        var items = new ObservableCollection<GroupListItem>();
        foreach (var g in groups)
        {
            items.Add(new GroupListItem { Id = g.Id, Name = g.Name });
        }

        GroupListItems = items;
        SelectedGroupItem = items.FirstOrDefault(g => g.Id == currentGroupId);
        ManagedGroups = new ObservableCollection<VersionGroup>(groups);
    }

    [RelayCommand]
    private void Close()
    {
        IsVisible = false;
        OnCloseRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        OpenFolderInExplorer(StoragePath);
    }

    [RelayCommand]
    private void OpenSavesFolder()
    {
        var gameDir = GetGameDirectory();
        var savesDir = Path.Combine(gameDir, "saves");
        if (!Directory.Exists(savesDir)) Directory.CreateDirectory(savesDir);
        OpenFolderInExplorer(savesDir);
    }

    [RelayCommand]
    private async Task DeleteWorldAsync(WorldInfo world)
    {
        if (world == null) return;

        var result = await _dialogService.ShowQuestion("确认删除",
            $"确定要删除存档 \"{world.Name}\" 吗？整个存档文件夹都会被删除，无法恢复。");
        if (result != DialogResult.Yes) return;

        try
        {
            if (Directory.Exists(world.Path))
            {
                Directory.Delete(world.Path, true);
                Worlds.Remove(world);
                HasWorlds = Worlds.Count > 0;
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("删除失败", ex.Message, NotificationType.Error);
        }
    }

    // ==================== 存档备份与还原 ====================

    [RelayCommand]
    private async Task BackupWorldAsync(WorldInfo? world)
    {
        if (world == null) return;
        if (await RunBackupWorldAsync(world) && ReferenceEquals(_backupDialogWorld, world))
            ReloadWorldBackupDialog(world);
    }

    [RelayCommand]
    private void OpenWorldBackups(WorldInfo? world)
    {
        if (world == null || _version == null) return;
        _backupDialogWorld = world;
        ReloadWorldBackupDialog(world);
        WorldBackupsRequested?.Invoke();
    }

    [RelayCommand]
    private async Task BackupWorldFromDialogAsync()
    {
        var world = _backupDialogWorld;
        if (world == null) return;
        await RunBackupWorldAsync(world);
        if (ReferenceEquals(_backupDialogWorld, world))
            ReloadWorldBackupDialog(world);
    }

    [RelayCommand]
    private async Task RestoreWorldBackupAsync(WorldBackupItem? item)
    {
        if (item == null || _backupDialogWorld == null || _version == null || IsWorldOperationRunning) return;

        var world = _backupDialogWorld;
        var versionId = _version.Id;
        var savesDir = Path.Combine(GetGameDirectory(), "saves");

        IsWorldOperationRunning = true;
        try
        {
            var result = await _worldBackupService.RestoreAsync(versionId, world.Name, savesDir, item.Info.FilePath);
            PluginContext.TriggerGlobalEvent(
                IPluginContext.EventNames.WorldBackupRestored,
                PluginWorldBackupMapper.ToRestoredEvent(versionId, world.Name, item.Info.FileName, result));

            if (result.Success)
            {
                RefreshWorldInPlace(world);
                ReloadWorldBackupDialog(world);
                _notificationService.Show("还原完成",
                    $"“{world.Name}” 已还原到 {item.CreatedAt:yyyy-MM-dd HH:mm:ss} 的备份", NotificationType.Success, 3);
            }
            else
            {
                _notificationService.Show("还原失败", result.ErrorMessage ?? "请稍后重试", NotificationType.Error, 4);
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("还原失败", ex.Message, NotificationType.Error, 4);
        }
        finally
        {
            IsWorldOperationRunning = false;
        }
    }

    [RelayCommand]
    private async Task ExportWorldBackupAsync(WorldBackupItem? item)
    {
        if (item == null || IsWorldOperationRunning) return;

        try
        {
            var storageProvider = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;
            if (storageProvider == null) return;

            var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出存档备份",
                DefaultExtension = ".zip",
                SuggestedFileName = item.FileName,
                FileTypeChoices = new[] { new FilePickerFileType("Zip 压缩包") { Patterns = new[] { "*.zip" } } }
            });
            if (file == null) return;

            var result = await _worldBackupService.ExportBackupAsync(item.Info.FilePath, file.Path.LocalPath);
            if (result.Success)
                _notificationService.Show("导出成功", $"备份已导出到 {file.Name}", NotificationType.Success, 3);
            else
                _notificationService.Show("导出失败", result.ErrorMessage ?? "请稍后重试", NotificationType.Error, 4);
        }
        catch (Exception ex)
        {
            _notificationService.Show("导出失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private void RequestDeleteWorldBackup(WorldBackupItem? item)
    {
        if (item != null) item.IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDeleteWorldBackup(WorldBackupItem? item)
    {
        if (item != null) item.IsConfirmingDelete = false;
    }

    [RelayCommand]
    private void DeleteWorldBackup(WorldBackupItem? item)
    {
        if (item == null || _backupDialogWorld == null || IsWorldOperationRunning) return;

        var world = _backupDialogWorld;
        var result = _worldBackupService.DeleteBackup(item.Info.FilePath);
        if (result.Success)
        {
            RefreshWorldInPlace(world);
            ReloadWorldBackupDialog(world);
            _notificationService.Show("已删除备份", $"已删除 {item.Info.FileName}", NotificationType.Success, 2);
        }
        else
        {
            item.IsConfirmingDelete = false;
            _notificationService.Show("删除失败", result.ErrorMessage ?? "请稍后重试", NotificationType.Error, 4);
        }
    }

    [RelayCommand]
    private async Task ImportWorldAsync()
    {
        if (_version == null || IsWorldOperationRunning) return;

        try
        {
            var storageProvider = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;
            if (storageProvider == null) return;

            var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入存档（选择 zip 压缩包）",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Zip 压缩包") { Patterns = new[] { "*.zip" } } }
            });
            var file = files.FirstOrDefault();
            if (file == null) return;

            IsWorldOperationRunning = true;
            var savesDir = Path.Combine(GetGameDirectory(), "saves");
            var result = await _worldBackupService.ImportWorldAsync(file.Path.LocalPath, savesDir);

            if (result.Success)
            {
                await RefreshWorldsAsync();
                _notificationService.Show("导入成功", $"已导入为存档“{result.WorldName}”", NotificationType.Success, 3);
            }
            else
            {
                _notificationService.Show("导入失败", result.ErrorMessage ?? "请检查压缩包内容", NotificationType.Error, 4);
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("导入失败", ex.Message, NotificationType.Error);
        }
        finally
        {
            IsWorldOperationRunning = false;
        }
    }

    private async Task<bool> RunBackupWorldAsync(WorldInfo world)
    {
        if (_version == null || IsWorldOperationRunning) return false;

        var versionId = _version.Id;
        IsWorldOperationRunning = true;
        try
        {
            var result = await _worldBackupService.CreateBackupAsync(versionId, world.Name, world.Path);
            PluginContext.TriggerGlobalEvent(
                IPluginContext.EventNames.WorldBackupCreated,
                PluginWorldBackupMapper.ToCreatedEvent(versionId, world.Name, result));

            if (result.Success)
            {
                RefreshWorldInPlace(world);
                _notificationService.Show("备份完成",
                    $"“{world.Name}” 已备份（{result.Backup?.SizeDisplay ?? "0 B"}）", NotificationType.Success, 3);
                return true;
            }

            _notificationService.Show("备份失败", result.ErrorMessage ?? "请稍后重试", NotificationType.Error, 4);
            return false;
        }
        catch (Exception ex)
        {
            _notificationService.Show("备份失败", ex.Message, NotificationType.Error, 4);
            return false;
        }
        finally
        {
            IsWorldOperationRunning = false;
        }
    }

    private void ReloadWorldBackupDialog(WorldInfo world)
    {
        WorldBackups.Clear();
        if (_version != null)
        {
            foreach (var backup in _worldBackupService.GetBackups(_version.Id, world.Name))
                WorldBackups.Add(new WorldBackupItem(backup));
        }

        WorldBackupsEmpty = WorldBackups.Count == 0;
        WorldBackupsDialogTitle = $"存档备份 · {world.Name}";
        WorldBackupsDialogHint = WorldBackups.Count == 0
            ? $"还没有备份。点「立即备份」创建第一份；每个存档保留最近 {WorldBackupService.KeepBackupCount} 份。"
            : $"共 {WorldBackups.Count} 份备份，每个存档保留最近 {WorldBackupService.KeepBackupCount} 份；还原前会自动备份当前存档。";
    }

    [RelayCommand]
    private void OpenModsFolder()
    {
        var gameDir = GetGameDirectory();
        var modsDir = Path.Combine(gameDir, "mods");
        if (!Directory.Exists(modsDir)) Directory.CreateDirectory(modsDir);
        OpenFolderInExplorer(modsDir);
    }

    [RelayCommand]
    private void ToggleModEnabled(ModInfo mod)
    {
        if (mod == null) return;

        try
        {
            mod.IsEnabled = !mod.IsEnabled;
        }
        catch (Exception ex)
        {
            _notificationService.Show("操作失败", $"无法更改Mod状态: {ex.Message}", NotificationType.Error, 3);
        }
    }

    [RelayCommand]
    private async Task DeleteModAsync(ModInfo mod)
    {
        if (mod == null) return;

        var result = await _dialogService.ShowQuestion("确认删除", $"确定要删除 Mod \"{mod.DisplayName}\" 吗？");
        if (result != DialogResult.Yes) return;

        try
        {
            if (File.Exists(mod.Path))
            {
                File.Delete(mod.Path);
                Mods.Remove(mod);
                HasMods = Mods.Count > 0;

                // 重新扫描一次，让其余模组的冲突标记跟着更新
                await LoadModsAsync();
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("删除失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task RefreshModsAsync()
    {
        await LoadModsAsync();
        _notificationService.Show("已刷新", "模组列表已重新加载", NotificationType.Success, 2);
    }

    // ==================== Mod 更新管理 ====================

    [RelayCommand]
    private async Task CheckModUpdatesAsync()
    {
        if (_version == null || IsCheckingModUpdates || IsUpdatingMods) return;

        var request = BuildModUpdateCheckRequest();
        if (request == null) return;

        IsCheckingModUpdates = true;
        ModUpdateStatusMessage = "正在检查 Mod 更新...";

        try
        {
            var result = await _modUpdateService.CheckUpdatesAsync(request);
            ApplyModUpdateResults(result);
            ModUpdateStatusMessage = BuildModUpdateSummary(result);

            PluginContext.TriggerGlobalEvent(
                IPluginContext.EventNames.ModUpdatesChecked,
                PluginModUpdateMapper.ToCheckedEvent(result));

            if (result.UpdateCount > 0)
            {
                _notificationService.Show("发现 Mod 更新", $"有 {result.UpdateCount} 个 Mod 可以更新", NotificationType.Info, 3);
            }
            else if (result.TotalCount > 0 && result.FailedCount > 0)
            {
                _notificationService.Show("检查部分失败", $"{result.FailedCount} 个 Mod 查询失败，可稍后重试", NotificationType.Warning, 4);
            }
        }
        catch (Exception ex)
        {
            ModUpdateStatusMessage = $"检查更新失败：{ex.Message}";
            _notificationService.Show("检查更新失败", ex.Message, NotificationType.Error, 4);
        }
        finally
        {
            IsCheckingModUpdates = false;
        }
    }

    [RelayCommand]
    private async Task UpdateModAsync(ModInfo? mod)
    {
        if (mod == null || _version == null || !mod.HasUpdate || mod.IsUpdating || IsUpdatingMods) return;

        var ok = await ApplyModUpdateToModAsync(mod, CancellationToken.None);
        if (ok)
        {
            var displayName = mod.DisplayName;
            await LoadModsAsync();
            ModUpdateStatusMessage = "已更新 1 个 Mod";
            _notificationService.Show("更新完成", $"“{displayName}” 已更新，旧文件已备份", NotificationType.Success, 3);
        }
        else
        {
            _notificationService.Show("更新失败", string.IsNullOrWhiteSpace(mod.UpdateStatusText) ? "请稍后重试" : mod.UpdateStatusText, NotificationType.Error, 4);
        }
    }

    [RelayCommand]
    private async Task UpdateAllModsAsync()
    {
        if (_version == null || IsUpdatingMods || IsCheckingModUpdates) return;

        var targets = Mods.Where(m => m.HasUpdate && m.UpdateInfo != null).ToList();
        if (targets.Count == 0)
        {
            ModUpdateStatusMessage = "没有可更新的 Mod";
            return;
        }

        var preview = string.Join("\n", targets.Take(8).Select(m => $"· {m.DisplayName}：{m.Version} → {m.LatestVersion}"));
        if (targets.Count > 8) preview += $"\n… 等共 {targets.Count} 个";

        var message = $"将更新 {targets.Count} 个 Mod：\n\n{preview}\n\n旧文件会自动备份，更新失败会自动恢复。继续吗？";
        var answer = await _dialogService.ShowQuestion("更新全部 Mod", message);
        if (answer != DialogResult.Yes) return;

        IsUpdatingMods = true;
        ModUpdateStatusMessage = $"正在更新 Mod（0/{targets.Count}）...";
        _modUpdateCts = new CancellationTokenSource();

        var success = 0;
        var failures = new List<string>();
        var cancelled = false;

        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                if (_modUpdateCts.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var mod = targets[i];
                ModUpdateStatusMessage = $"正在更新 Mod（{i + 1}/{targets.Count}）：{mod.DisplayName}";

                try
                {
                    if (await ApplyModUpdateToModAsync(mod, _modUpdateCts.Token))
                        success++;
                    else
                        failures.Add(mod.DisplayName);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
            }
        }
        finally
        {
            _modUpdateCts.Dispose();
            _modUpdateCts = null;
            IsUpdatingMods = false;
        }

        await LoadModsAsync();

        var failSummary = failures.Count > 0 ? $"，失败 {failures.Count} 个" : string.Empty;
        if (cancelled)
        {
            ModUpdateStatusMessage = $"已取消更新：成功 {success} 个{failSummary}";
            _notificationService.Show("已取消更新", $"成功 {success} 个{failSummary}", NotificationType.Info, 3);
        }
        else
        {
            var failedNames = failures.Count > 0 ? $"（{string.Join("、", failures.Take(3))}{(failures.Count > 3 ? " 等" : "")}）" : string.Empty;
            ModUpdateStatusMessage = $"更新完成：成功 {success} 个{failSummary}{failedNames}";
            _notificationService.Show(
                failures.Count == 0 ? "更新完成" : "部分更新失败",
                $"成功 {success} 个{failSummary}",
                failures.Count == 0 ? NotificationType.Success : NotificationType.Warning,
                4);
        }
    }

    [RelayCommand]
    private void CancelModUpdates()
    {
        try
        {
            _modUpdateCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 更新流程刚好结束，无需处理
        }
    }

    [RelayCommand]
    private void OpenModUpdatePage(ModInfo? mod)
    {
        var url = mod?.UpdatePageUrl;
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch
        {
            // 打开浏览器失败不影响其他操作
        }
    }

    private ModUpdateCheckRequest? BuildModUpdateCheckRequest()
    {
        if (_version == null) return null;

        string mcVersion;
        try
        {
            var loaderInfo = ModpackLoaderResolver.Resolve(_versionPath, _version.Id);
            mcVersion = string.IsNullOrWhiteSpace(loaderInfo.MinecraftVersion)
                ? (_version.ActualVersionId ?? _version.Id)
                : loaderInfo.MinecraftVersion;
        }
        catch
        {
            mcVersion = _version.ActualVersionId ?? _version.Id;
        }

        return new ModUpdateCheckRequest
        {
            VersionId = _version.Id,
            ModsDirectory = Path.Combine(GetGameDirectory(), "mods"),
            MinecraftVersion = mcVersion,
            LoaderType = _version.LoaderType,
            IncludePrerelease = IncludePrereleaseModUpdates
        };
    }

    private void ApplyModUpdateResults(ModUpdateCheckResult result)
    {
        var lookup = new Dictionary<string, ModUpdateInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in result.Items)
        {
            if (!string.IsNullOrEmpty(item.FilePath)) lookup[item.FilePath] = item;
        }

        foreach (var mod in Mods)
        {
            if (lookup.TryGetValue(mod.Path, out var info)
                && (info.HasUpdate || info.Status == ModUpdateStatus.ManualOnly))
            {
                mod.SetUpdateInfo(info);
            }
            else
            {
                mod.ClearUpdateInfo();
            }
        }

        ModUpdateCount = Mods.Count(m => m.HasUpdate);
    }

    private static string BuildModUpdateSummary(ModUpdateCheckResult result)
    {
        if (result.TotalCount == 0) return "这个实例的 mods 文件夹里没有 Mod";

        var parts = new List<string> { $"共 {result.TotalCount} 个 Mod" };
        if (result.UpdateCount > 0) parts.Add($"{result.UpdateCount} 个可更新");
        if (result.UpToDateCount > 0) parts.Add($"{result.UpToDateCount} 个已是最新");
        if (result.ManualCount > 0) parts.Add($"{result.ManualCount} 个需手动更新");
        if (result.UnrecognizedCount > 0) parts.Add($"{result.UnrecognizedCount} 个未收录");
        if (result.FailedCount > 0) parts.Add($"{result.FailedCount} 个查询失败");
        return string.Join("，", parts);
    }

    /// <summary>下载并替换一个 Mod；成功返回 true，失败时把原因写进 mod.UpdateStatusText。</summary>
    private async Task<bool> ApplyModUpdateToModAsync(ModInfo mod, CancellationToken cancellationToken)
    {
        if (_version == null || mod.UpdateInfo == null || !mod.HasUpdate) return false;

        // 检查之后用户可能又切换过启用状态，以当前文件状态为准
        var update = mod.UpdateInfo;
        update.FilePath = mod.Path;
        update.FileName = mod.FileName;
        update.IsEnabled = mod.IsEnabled;

        mod.IsUpdating = true;
        mod.UpdateStatusText = "正在更新...";

        try
        {
            var modsDir = Path.Combine(GetGameDirectory(), "mods");
            var result = await _modUpdateService.ApplyUpdateAsync(_version.Id, modsDir, update, cancellationToken);

            PluginContext.TriggerGlobalEvent(
                IPluginContext.EventNames.ModUpdated,
                PluginModUpdateMapper.ToUpdatedEvent(_version.Id, update, result));

            if (result.Success)
            {
                mod.UpdateStatusText = "已更新";
                return true;
            }

            mod.UpdateStatusText = string.IsNullOrWhiteSpace(result.ErrorMessage) ? "更新失败" : $"更新失败：{result.ErrorMessage}";
            return false;
        }
        catch (OperationCanceledException)
        {
            mod.UpdateStatusText = "已取消";
            throw;
        }
        catch (Exception ex)
        {
            mod.UpdateStatusText = $"更新失败：{ex.Message}";
            return false;
        }
        finally
        {
            mod.IsUpdating = false;
        }
    }

    [RelayCommand]
    private async Task RefreshShaderPacksAsync()
    {
        await LoadShaderPacksAsync();
        _notificationService.Show("已刷新", "Shader Pack 列表已重新加载", NotificationType.Success, 2);
    }

    [RelayCommand]
    private async Task RefreshResourcePacksAsync()
    {
        await LoadResourcePacksAsync();
        _notificationService.Show("已刷新", "材质包列表已重新加载", NotificationType.Success, 2);
    }

    private async Task LoadShaderPacksAsync()
    {
        var gameDir = GetGameDirectory();
        var shaderDir = Path.Combine(gameDir, "shaderpacks");

        var list = await Task.Run(() => ScanShaderPacks(shaderDir));

        ShaderPacks.Clear();
        foreach (var p in list) ShaderPacks.Add(p);
        HasShaderPacks = ShaderPacks.Count > 0;
    }

    private static List<ShaderPackInfo> ScanShaderPacks(string shaderDir)
    {
        var list = new List<ShaderPackInfo>();
        if (!Directory.Exists(shaderDir)) return list;

        foreach (var file in Directory.GetFiles(shaderDir, "*.zip"))
        {
            try
            {
                list.Add(new ShaderPackInfo
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    FileName = Path.GetFileName(file),
                    Path = file,
                    Size = new FileInfo(file).Length,
                    IsEnabled = true,
                    IconPath = ExtractShaderPackIcon(file)
                });
            }
            catch { }
        }

        foreach (var file in Directory.GetFiles(shaderDir, "*.zip.disabled"))
        {
            try
            {
                var fileName = Path.GetFileName(file);
                list.Add(new ShaderPackInfo
                {
                    Name = fileName,
                    FileName = fileName,
                    Path = file,
                    Size = new FileInfo(file).Length,
                    IsEnabled = false,
                    IconPath = ExtractShaderPackIcon(file)
                });
            }
            catch { }
        }

        return list;
    }

    private static readonly string ShaderIconCacheDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "shader_icons");

    /// <summary>
    /// 从光影包 zip 中提取图标，返回缓存文件路径，未找到则返回 null。
    /// 光影包图标没有强制路径规范，按以下顺序查找：
    ///   根目录 → shaders/ → textures/ → gui/
    /// 文件名候选：pack.png → logo.png → icon.png
    /// </summary>
    private static string? ExtractShaderPackIcon(string zipPath)
    {
        try
        {
            var tmpPath = Path.Combine(ShaderIconCacheDir, $"{StableHash(zipPath)}.png");

            // 缓存比源文件新就直接复用，不必开 zip 去找图标条目
            if (File.Exists(tmpPath) &&
                File.GetLastWriteTimeUtc(tmpPath) >= File.GetLastWriteTimeUtc(zipPath))
                return tmpPath;

            using var archive = ZipFile.OpenRead(zipPath);
            string[] dirs = ["", "shaders/", "textures/", "gui/"];
            string[] names = ["pack.png", "logo.png", "icon.png"];

            foreach (var dir in dirs)
            {
                foreach (var name in names)
                {
                    var entry = archive.GetEntry(dir + name);
                    if (entry != null)
                    {
                        Directory.CreateDirectory(ShaderIconCacheDir);
                        entry.ExtractToFile(tmpPath, true);
                        return tmpPath;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    [RelayCommand]
    private void ToggleShaderPack(ShaderPackInfo pack)
    {
        if (pack == null) return;
        try
        {
            pack.IsEnabled = !pack.IsEnabled;
        }
        catch (Exception ex)
        {
            _notificationService.Show("操作失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteShaderPackAsync(ShaderPackInfo pack)
    {
        if (pack == null) return;

        var result = await _dialogService.ShowQuestion("确认删除", $"确定要删除 Shader Pack \"{pack.DisplayName}\" 吗？");
        if (result != DialogResult.Yes) return;

        try
        {
            if (File.Exists(pack.Path))
            {
                File.Delete(pack.Path);
                ShaderPacks.Remove(pack);
                HasShaderPacks = ShaderPacks.Count > 0;
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("删除失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private void OpenShaderPacksFolder()
    {
        var gameDir = GetGameDirectory();
        var shaderDir = Path.Combine(gameDir, "shaderpacks");
        if (!Directory.Exists(shaderDir)) Directory.CreateDirectory(shaderDir);
        OpenFolderInExplorer(shaderDir);
    }

    private async Task LoadResourcePacksAsync()
    {
        var gameDir = GetGameDirectory();
        var dir = Path.Combine(gameDir, "resourcepacks");

        var list = await Task.Run(() => ScanResourcePacks(dir));

        ResourcePacks.Clear();
        foreach (var p in list) ResourcePacks.Add(p);
        HasResourcePacks = ResourcePacks.Count > 0;
    }

    private static List<ResourcePackInfo> ScanResourcePacks(string dir)
    {
        var list = new List<ResourcePackInfo>();
        if (!Directory.Exists(dir)) return list;

        foreach (var file in Directory.GetFiles(dir, "*.zip"))
        {
            try
            {
                list.Add(new ResourcePackInfo
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    FileName = Path.GetFileName(file),
                    Path = file,
                    Size = new FileInfo(file).Length,
                    IsEnabled = true,
                    IconPath = ExtractResourcePackIcon(file)
                });
            }
            catch { }
        }

        foreach (var file in Directory.GetFiles(dir, "*.zip.disabled"))
        {
            try
            {
                var fileName = Path.GetFileName(file);
                list.Add(new ResourcePackInfo
                {
                    Name = fileName,
                    FileName = fileName,
                    Path = file,
                    Size = new FileInfo(file).Length,
                    IsEnabled = false,
                    IconPath = ExtractResourcePackIcon(file)
                });
            }
            catch { }
        }

        return list;
    }

    private static readonly string ResourcePackIconCacheDir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "resourcepack_icons");

    /// <summary>
    /// 从材质包 zip 中提取图标，返回缓存文件路径，未找到则返回 null。
    /// 材质包遵循资源包规范，图标通常位于根目录 pack.png。
    /// </summary>
    private static string? ExtractResourcePackIcon(string zipPath)
    {
        try
        {
            var tmpPath = Path.Combine(ResourcePackIconCacheDir, $"{StableHash(zipPath)}.png");

            // 缓存比源文件新就直接复用，不必开 zip 去找图标条目
            if (File.Exists(tmpPath) &&
                File.GetLastWriteTimeUtc(tmpPath) >= File.GetLastWriteTimeUtc(zipPath))
                return tmpPath;

            using var archive = ZipFile.OpenRead(zipPath);
            string[] names = ["pack.png", "logo.png", "icon.png"];
            foreach (var name in names)
            {
                var entry = archive.GetEntry(name);
                if (entry != null)
                {
                    Directory.CreateDirectory(ResourcePackIconCacheDir);
                    entry.ExtractToFile(tmpPath, true);
                    return tmpPath;
                }
            }
        }
        catch { }
        return null;
    }

    [RelayCommand]
    private void ToggleResourcePack(ResourcePackInfo pack)
    {
        if (pack == null) return;
        try
        {
            pack.IsEnabled = !pack.IsEnabled;
        }
        catch (Exception ex)
        {
            _notificationService.Show("操作失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteResourcePackAsync(ResourcePackInfo pack)
    {
        if (pack == null) return;

        var result = await _dialogService.ShowQuestion("确认删除", $"确定要删除材质包 \"{pack.DisplayName}\" 吗？");
        if (result != DialogResult.Yes) return;

        try
        {
            if (File.Exists(pack.Path))
            {
                File.Delete(pack.Path);
                ResourcePacks.Remove(pack);
                HasResourcePacks = ResourcePacks.Count > 0;
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("删除失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private void OpenResourcePacksFolder()
    {
        var gameDir = GetGameDirectory();
        var dir = Path.Combine(gameDir, "resourcepacks");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        OpenFolderInExplorer(dir);
    }

    [RelayCommand]
    private void OpenConfigFolder()
    {
        var gameDir = GetGameDirectory();
        var dir = Path.Combine(gameDir, "config");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        OpenFolderInExplorer(dir);
    }

    partial void OnIsolationModeChanged(int value)
    {
        if (_version == null || _isLoadingConfig) return;

        var mode = value switch
        {
            1 => "enabled",
            2 => "disabled",
            _ => "global"
        };

        Core.Services.VersionInitService.SetIsolationMode(_versionPath, mode);
        _notificationService.Show("已保存", "版本隔离设置已更新", NotificationType.Success, 2);

        // 隔离模式变更后刷新模组列表
        _ = LoadModsAsync();
    }

    partial void OnUseCustomMemoryChanged(bool value)
    {
        if (_version == null || _isLoadingConfig) return;
        SaveMemoryConfig();
        UpdateMemoryHint();
    }

    partial void OnCustomMaxMemoryChanged(int value)
    {
        if (_version == null || _isLoadingConfig) return;
        // 限制最小值
        if (value < 512) CustomMaxMemory = 512;
        SaveMemoryConfig();
        UpdateMemoryHint();
    }

    partial void OnCustomMinMemoryChanged(int value)
    {
        if (_version == null || _isLoadingConfig) return;
        if (value < 256) CustomMinMemory = 256;
        SaveMemoryConfig();
        UpdateMemoryHint();
    }

    private void UpdateMemoryHint()
    {
        if (UseCustomMemory && CustomMinMemory >= CustomMaxMemory)
        {
            MemoryHint = "最小内存应小于最大内存";
            IsMemoryHintWarning = true;
            return;
        }

        if (UseCustomMemory && CustomMinMemory > CustomMaxMemory / 4)
        {
            MemoryHint = "最小内存建议不超过最大内存的 1/4";
            IsMemoryHintWarning = true;
            return;
        }

        MemoryHint = "建议: 最小内存不超过最大内存的1/4，最大内存不超过系统可用内存的70%";
        IsMemoryHintWarning = false;
    }

    private void SaveMemoryConfig()
    {
        if (_version == null) return;

        if (UseCustomMemory)
        {
            // 保证 min <= max
            var min = Math.Min(CustomMinMemory, CustomMaxMemory);
            var max = Math.Max(CustomMinMemory, CustomMaxMemory);
            Core.Services.VersionInitService.SetMemory(_versionPath, max, min);
        }
        else
        {
            // 清除自定义配置，回退到全局
            Core.Services.VersionInitService.SetMemory(_versionPath, null, null);
        }
    }

    partial void OnUseCustomJavaChanged(bool value)
    {
        if (_version == null || _isLoadingConfig) return;

        var path = value
            ? (SelectedJavaOption?.Type == JavaOptionType.Detected ? SelectedJavaOption.Path : CustomJavaPath)
            : "";
        Core.Services.VersionInitService.SetCustomJavaPath(_versionPath, path ?? "");
        UpdateJavaPathHint();
    }

    partial void OnCustomJavaPathChanged(string value)
    {
        if (_version == null || _isLoadingConfig) return;

        if (UseCustomJava && SelectedJavaOption?.Type == JavaOptionType.Custom)
        {
            Core.Services.VersionInitService.SetCustomJavaPath(_versionPath, value ?? "");
        }
        UpdateJavaPathHint();
    }

    partial void OnSelectedJavaOptionChanged(JavaOption? value)
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsCustomJavaPath)));
        if (_version == null || _isLoadingConfig) return;

        if (value?.Type == JavaOptionType.Detected && UseCustomJava)
        {
            CustomJavaPath = value.Path;
            Core.Services.VersionInitService.SetCustomJavaPath(_versionPath, value.Path);
        }
        UpdateJavaPathHint();
    }

    partial void OnUseCustomJvmChanged(bool value)
    {
        if (_version == null || _isLoadingConfig) return;
        Core.Services.VersionInitService.SetJvmArguments(_versionPath, value ? JvmArgumentsEditor.Arguments : "");
    }

    /// <summary>加载 Java 下拉列表并恢复选中项（实例已存路径优先匹配探测结果）。</summary>
    private void ApplyJavaOptions(List<JavaOption> found, string customPath)
    {
        var list = new ObservableCollection<JavaOption>();
        foreach (var j in found)
            list.Add(j);
        list.Add(JavaOption.Custom());
        JavaOptions = list;

        JavaOption? selection = null;
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            selection = found.FirstOrDefault(j =>
                            string.Equals(j.Path, customPath, StringComparison.OrdinalIgnoreCase))
                        ?? JavaOptions.FirstOrDefault(x => x.Type == JavaOptionType.Custom);
        }

        _isLoadingConfig = true;
        SelectedJavaOption = selection;
        _isLoadingConfig = false;
        UpdateJavaPathHint();
    }

    /// <summary>刷新 Java 选择区下方的提示信息（版本详情 / 路径校验警告）。</summary>
    private void UpdateJavaPathHint()
    {
        if (!UseCustomJava)
        {
            JavaPathHint = "";
            IsJavaPathWarning = false;
            return;
        }

        if (SelectedJavaOption?.Type == JavaOptionType.Detected)
        {
            var o = SelectedJavaOption;
            JavaPathHint = $"Java {o.MajorVersion} · {o.Architecture} · {o.Source}";
            IsJavaPathWarning = false;
            return;
        }

        var path = CustomJavaPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            JavaPathHint = "请选择或输入 Java 可执行文件路径（留空则按全局设置）";
            IsJavaPathWarning = false;
            return;
        }

        if (!File.Exists(path))
        {
            JavaPathHint = "该路径不存在或不是有效的 Java 可执行文件，启动时将失败";
            IsJavaPathWarning = true;
            return;
        }

        JavaPathHint = "";
        IsJavaPathWarning = false;
    }

    [RelayCommand]
    private async Task BrowseJavaAsync()
    {
        try
        {
            var storageProvider = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;
            if (storageProvider == null) return;

            var patterns = OperatingSystem.IsWindows()
                ? new[] { "javaw.exe", "java.exe" }
                : new[] { "java" };

            var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 Java 可执行文件",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Java 可执行文件") { Patterns = patterns } }
            });

            var file = files.FirstOrDefault();
            if (file == null) return;

            var path = file.Path.LocalPath;

            // 尝试读取版本信息用于展示（失败则仅按自定义路径处理）
            var info = await Task.Run(() => JavaOptionsProvider.Inspect(path)).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // 若恰好命中已探测的 Java，直接选中对应条目，版本信息更完整
                var detected = JavaOptions.FirstOrDefault(x =>
                    x.Type == JavaOptionType.Detected &&
                    string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));

                UseCustomJava = true;
                CustomJavaPath = path;

                if (detected != null)
                {
                    SelectedJavaOption = detected;
                }
                else
                {
                    // 构造新的 Custom 实例（Equals 按 Type 匹配，仍会高亮列表中的「自定义路径...」条目）
                    var custom = new JavaOption
                    {
                        Type = JavaOptionType.Custom,
                        Display = info != null
                            ? $"自定义: Java {info.MajorVersion} ({info.Architecture}) - {info.Source}"
                            : "自定义路径..."
                    };
                    SelectedJavaOption = custom;
                }
            });
        }
        catch (Exception ex)
        {
            _notificationService.Show("浏览失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private void StartEditDescription()
    {
        EditingDescription = Description;
        IsEditingDescription = true;
    }

    [RelayCommand]
    private void SaveDescription()
    {
        if (_version == null) return;

        var text = EditingDescription?.Trim() ?? "";
        Core.Services.VersionInitService.SetDescription(_versionPath, text);
        Description = text;
        IsEditingDescription = false;
        _notificationService.Show("已保存", "版本描述已更新", NotificationType.Success, 2);
    }

    [RelayCommand]
    private void CancelEditDescription()
    {
        IsEditingDescription = false;
        EditingDescription = Description;
    }

    [RelayCommand]
    private async Task ExportLaunchScript()
    {
        try
        {
            if (_version == null) return;

            var config = LauncherConfig.Load();
            var account = AccountService.Instance.GetDefaultAccount();
            if (account == null)
            {
                _notificationService.Show("导出失败", "请先登录账号", NotificationType.Error);
                return;
            }

            var arguments = GameLauncher.BuildLaunchScriptContent(_version.Id, config, account);

            var storageProvider = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;
            if (storageProvider == null) return;

            var defaultName = $"启动_{_version.Id}.bat";
            var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出启动脚本",
                DefaultExtension = ".bat",
                SuggestedFileName = defaultName,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Windows 批处理") { Patterns = new[] { "*.bat" } },
                    new FilePickerFileType("Shell 脚本") { Patterns = new[] { "*.sh" } }
                }
            });

            if (file == null) return;

            var isWindows = file.Name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var gameDir = config.GetRunDirectory(_version.Id);

            var script = isWindows
                ? $"@echo off{Environment.NewLine}cd /d \"{gameDir}\"{Environment.NewLine}java {arguments}{Environment.NewLine}pause"
                : $"#!/bin/bash{Environment.NewLine}cd \"{gameDir}\"{Environment.NewLine}java {arguments}";

            await File.WriteAllTextAsync(file.Path.LocalPath, script);
            _notificationService.Show("导出成功", $"启动脚本已导出到 {file.Name}", NotificationType.Success, 3);
        }
        catch (Exception ex)
        {
            _notificationService.Show("导出失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task CompleteFiles()
    {
        try
        {
            if (_version == null) return;

            var config = LauncherConfig.Load();
            var (missingLibs, missingAssets) = GameLauncher.CheckVersionIntegrity(config.GameDirectory, _version.Id);

            if (missingLibs == -1)
            {
                _notificationService.Show("补全文件", "未找到版本信息文件，无法检测", NotificationType.Error);
                return;
            }

            if (missingLibs == 0 && missingAssets == 0)
            {
                _notificationService.Show("补全文件", "所有文件已完整，无需补全", NotificationType.Success);
                return;
            }

            var msg = new System.Text.StringBuilder();
            if (missingLibs > 0) msg.AppendLine($"缺失 {missingLibs} 个库文件");
            if (missingAssets > 0) msg.AppendLine($"缺失 {missingAssets} 个资源文件");
            if (missingAssets == -1) msg.AppendLine("资源索引文件缺失，将重新下载");

            var result = await _dialogService.ShowQuestion("补全文件", $"{msg}\n是否自动下载补全这些文件？");
            if (result != DialogResult.Yes) return;

            _notificationService.Show("补全文件", "正在下载缺失文件...", NotificationType.Info);

            var (downloaded, failed, assetsOk) = await GameLauncher.CompleteVersionFilesAsync(
                config.GameDirectory, _version.Id);

            if (failed > 0)
            {
                _notificationService.Show("补全文件", $"库文件下载完成: {downloaded} 成功, {failed} 失败。请检查网络后重试", NotificationType.Warning);
            }
            else if (!assetsOk)
            {
                _notificationService.Show("补全文件", "库文件下载完成，资源文件下载失败，请检查网络后重试", NotificationType.Warning);
            }
            else
            {
                _notificationService.Show("补全文件", $"补全完成，已下载 {downloaded} 个文件", NotificationType.Success);
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("补全失败", ex.Message, NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteVersion()
    {
        try
        {
            if (_version == null) return;

            var result = await _dialogService.ShowQuestion("确认删除", $"确定要删除版本 {_version.Id} 吗？\n此操作将永久删除版本文件，不可恢复。");
            if (result != DialogResult.Yes) return;

            var config = LauncherConfig.Load();
            var versionDir = Path.Combine(config.GameDirectory, "versions", _version.Id);

            if (Directory.Exists(versionDir))
            {
                Directory.Delete(versionDir, true);
            }

            _notificationService.Show("删除成功", $"版本 {_version.Id} 已删除", NotificationType.Success);

            OnCloseRequested?.Invoke();
        }
        catch (Exception ex)
        {
            _notificationService.Show("删除失败", ex.Message, NotificationType.Error);
        }
    }

    private async Task LoadModsAsync()
    {
        if (_version == null) return;

        var gameDir = GetGameDirectory();
        var modsDir = Path.Combine(gameDir, "mods");
        var instanceLoader = _version.LoaderType?.ToLowerInvariant() ?? "";

        // 扫描器内部带缓存：源文件没变就完全不解压，且每个 jar 最多只开一次
        var scanned = await Task.Run(() => LocalModScanner.Scan(modsDir, ModIconCacheDir));

        var list = new List<ModInfo>(scanned.Count);
        var metadataList = new List<(string FilePath, ModMetadata Meta, bool Enabled)>(scanned.Count);

        foreach (var item in scanned)
        {
            var meta = item.Metadata;
            var fallbackName = item.IsEnabled
                ? Path.GetFileNameWithoutExtension(item.FileName)
                : item.FileName;

            list.Add(new ModInfo
            {
                Name = meta?.Name ?? fallbackName,
                FileName = item.FileName,
                Path = item.FilePath,
                Size = item.Size,
                IsEnabled = item.IsEnabled,
                ModId = meta?.ModId ?? "",
                Version = meta?.Version ?? "",
                Loader = DetermineEffectiveLoader(meta?.Loader ?? "", instanceLoader),
                IconPath = item.IconCachePath
            });

            if (meta != null)
                metadataList.Add((item.FilePath, meta, item.IsEnabled));
        }

        ApplyMods(list);
        ApplyModConflicts(list, metadataList);
    }

    /// <summary>
    /// 冲突检测直接复用扫描阶段已经解析好的元数据，不再为了检测把整个目录解压第二遍。
    /// </summary>
    private void ApplyModConflicts(
        List<ModInfo> list,
        List<(string FilePath, ModMetadata Meta, bool Enabled)> metadataList)
    {
        var conflicts = ModConflictDetector.DetectConflicts(metadataList);
        if (conflicts.Count == 0) return;

        var conflictModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var conflict in conflicts)
        {
            if (!string.IsNullOrEmpty(conflict.ModId1)) conflictModIds.Add(conflict.ModId1);
            if (!string.IsNullOrEmpty(conflict.ModId2)) conflictModIds.Add(conflict.ModId2);
        }

        foreach (var mod in list)
        {
            if (!conflictModIds.Contains(mod.ModId)) continue;

            mod.HasConflict = true;
            var relatedConflicts = conflicts
                .Where(c => c.ModId1.Equals(mod.ModId, StringComparison.OrdinalIgnoreCase) ||
                            c.ModId2.Equals(mod.ModId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            mod.ConflictDescription = string.Join("\n", relatedConflicts.Select(c => c.Description));
            mod.ConflictSuggestion = string.Join("\n",
                relatedConflicts
                    .Where(c => !string.IsNullOrEmpty(c.Suggestion))
                    .Select(c => c.Suggestion));
        }

        // 冲突只在列表里打标记，不再每次进入实例页弹通知
    }

    private static string DetermineEffectiveLoader(string modLoader, string instanceLoader)
    {
        if (string.IsNullOrEmpty(modLoader)) return "";

        // 某些模组（如Sodium等）同时支持 Fabric 和 Quilt，根据实例加载器显示
        var loaders = modLoader;
        if ((instanceLoader == "fabric" || instanceLoader == "quilt") &&
            (loaders.Equals("Fabric", StringComparison.OrdinalIgnoreCase) ||
             loaders.Equals("Quilt", StringComparison.OrdinalIgnoreCase)))
        {
            return char.ToUpper(instanceLoader[0]) + instanceLoader[1..];
        }

        return loaders;
    }

    private class LoadData
    {
        public string VersionId { get; set; } = "-";
        public string ActualVersion { get; set; } = "-";
        public string VersionType { get; set; } = "-";
        public string LastPlayed { get; set; } = "-";
        public string GameDir { get; set; } = "-";
        public string StoragePath { get; set; } = "-";
        public int IsolationMode { get; set; }

        /// <summary>实际生效的版本隔离（版本级配置优先，缺省回落全局），导出页判断候选范围用。</summary>
        public bool IsIsolated { get; set; } = true;
        public List<VersionGroup> Groups { get; set; } = new();
        public string CurrentGroupId { get; set; } = "";
        public List<WorldInfo> Worlds { get; set; } = new();
        public bool UseCustomMemory { get; set; }
        public int CustomMaxMemory { get; set; }
        public int CustomMinMemory { get; set; }
        public int GlobalMaxMemory { get; set; }

        public bool UseCustomJava { get; set; }
        public string CustomJavaPath { get; set; } = "";
        public string GlobalJavaText { get; set; } = "";
        public bool UseCustomJvm { get; set; }
        public string InstanceJvmArguments { get; set; } = "";
        public string GlobalJvmArguments { get; set; } = "";
        public string Description { get; set; } = "";
    }

    /// <summary>
    /// 跨平台打开文件夹。Windows 用 explorer.exe，macOS 用 open，Linux 用 xdg-open。
    /// </summary>
    private static void OpenFolderInExplorer(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "explorer.exe"
                         : OperatingSystem.IsMacOS() ? "open"
                         : "xdg-open",
                Arguments = path,
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }
}

public class WorldInfo : ObservableObject
{
    private string _name = string.Empty;
    private string _path = string.Empty;
    private DateTime _creationTime;
    private DateTime _lastModified;
    private string _gameVersion = "";
    private long _worldSizeBytes;
    private string? _iconPath;
    private int _backupCount;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string Path
    {
        get => _path;
        set => SetProperty(ref _path, value);
    }

    public DateTime CreationTime
    {
        get => _creationTime;
        set => SetProperty(ref _creationTime, value);
    }

    public DateTime LastModified
    {
        get => _lastModified;
        set => SetProperty(ref _lastModified, value);
    }

    public string GameVersion
    {
        get => _gameVersion;
        set => SetProperty(ref _gameVersion, value);
    }

    public long WorldSizeBytes
    {
        get => _worldSizeBytes;
        set
        {
            if (SetProperty(ref _worldSizeBytes, value))
                OnPropertyChanged(nameof(WorldSizeDisplay));
        }
    }

    public string? IconPath
    {
        get => _iconPath;
        set => SetProperty(ref _iconPath, value);
    }

    /// <summary>该存档已有的备份份数。</summary>
    public int BackupCount
    {
        get => _backupCount;
        set
        {
            if (SetProperty(ref _backupCount, value))
            {
                OnPropertyChanged(nameof(HasBackups));
                OnPropertyChanged(nameof(BackupSummary));
            }
        }
    }

    public bool HasBackups => _backupCount > 0;

    public string BackupSummary => $"{_backupCount} 份备份";

    public string WorldSizeDisplay => WorldSizeBytes switch
    {
        < 1024 => $"{WorldSizeBytes} B",
        < 1024 * 1024 => $"{WorldSizeBytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{WorldSizeBytes / (1024.0 * 1024):F1} MB",
        _ => $"{WorldSizeBytes / (1024.0 * 1024 * 1024):F2} GB"
    };
}

/// <summary>实例页下拉选项（启动参数可视化等）：Value 存配置，Label 显示。</summary>
public sealed record LaunchChoiceOption(string Value, string Label);

/// <summary>存档备份弹窗里的一行。</summary>
public partial class WorldBackupItem : ObservableObject
{
    public WorldBackupInfo Info { get; }

    public WorldBackupItem(WorldBackupInfo info)
    {
        Info = info;
    }

    public string FileName => Info.FileName;

    public DateTime CreatedAt => Info.CreatedAt;

    public string SizeDisplay => Info.SizeDisplay;

    /// <summary>是否处于"再次点击确认删除"状态。</summary>
    [ObservableProperty]
    private bool _isConfirmingDelete;
}

public class ModInfo : ObservableObject
{
    private string _name = string.Empty;
    private string _fileName = string.Empty;
    private string _path = string.Empty;
    private long _size;
    private bool _isEnabled;
    private string? _iconPath;
    private string _modId = string.Empty;
    private string _version = string.Empty;
    private string _loader = string.Empty;
    private bool _hasConflict;
    private string _conflictDescription = string.Empty;
    private string _conflictSuggestion = string.Empty;

    // 更新检查结果（仅在 SetUpdateInfo 后有值）
    private ModUpdateInfo? _updateInfo;
    private bool _hasUpdate;
    private bool _isUpdating;
    private string _latestVersion = string.Empty;
    private string _updateSourceText = string.Empty;
    private string _updateChangelog = string.Empty;
    private string _updatePageUrl = string.Empty;
    private string _updateStatusText = string.Empty;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string Path
    {
        get => _path;
        set => SetProperty(ref _path, value);
    }

    public long Size
    {
        get => _size;
        set => SetProperty(ref _size, value);
    }

    /// <summary>
    /// 是否启用。setter 会同步重命名文件（追加/移除 .disabled 后缀）。
    /// 文件操作失败时抛出异常，由调用方处理；此时字段不更新，双向绑定会自动回滚 UI。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;

            // 判断文件当前状态是否已与目标状态一致（初始化场景：加载时直接设置字段）
            bool fileAlreadyAtTarget = value
                ? !_path.EndsWith(".disabled")
                : _path.EndsWith(".disabled");

            if (fileAlreadyAtTarget)
            {
                // 文件已是目标状态，仅同步字段（如加载时设置已启用的 .jar 模组）
                _isEnabled = value;
                OnPropertyChanged(nameof(IsEnabled));
                OnPropertyChanged(nameof(DisplayName));
                return;
            }

            // 需要重命名文件
            string newPath = value
                ? _path[..^".disabled".Length]
                : _path + ".disabled";

            System.IO.File.Move(_path, newPath);

            _path = newPath;
            _isEnabled = value;
            _fileName = System.IO.Path.GetFileName(newPath);
            _name = value
                ? System.IO.Path.GetFileNameWithoutExtension(newPath)
                : System.IO.Path.GetFileName(newPath);

            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(Path));
        }
    }

    public string DisplayName => IsEnabled ? Name : Name.Replace(".jar.disabled", "").Replace(".disabled", "");

    public string? IconPath
    {
        get => _iconPath;
        set => SetProperty(ref _iconPath, value);
    }

    public string ModId
    {
        get => _modId;
        set => SetProperty(ref _modId, value);
    }

    public string Version
    {
        get => _version;
        set => SetProperty(ref _version, value);
    }

    public string Loader
    {
        get => _loader;
        set => SetProperty(ref _loader, value);
    }

    public bool HasConflict
    {
        get => _hasConflict;
        set => SetProperty(ref _hasConflict, value);
    }

    public string ConflictDescription
    {
        get => _conflictDescription;
        set => SetProperty(ref _conflictDescription, value);
    }

    public string ConflictSuggestion
    {
        get => _conflictSuggestion;
        set => SetProperty(ref _conflictSuggestion, value);
    }

    /// <summary>最近一次检查得到的更新信息；没有可更新内容时为 null。</summary>
    public ModUpdateInfo? UpdateInfo
    {
        get => _updateInfo;
        private set => SetProperty(ref _updateInfo, value);
    }

    /// <summary>是否有可下载的新版本。</summary>
    public bool HasUpdate
    {
        get => _hasUpdate;
        private set => SetProperty(ref _hasUpdate, value);
    }

    /// <summary>来源找到新版本但作者不允许第三方下载（需手动去网页更新）。</summary>
    public bool HasManualUpdate => UpdateInfo?.Status == ModUpdateStatus.ManualOnly;

    /// <summary>正在下载 / 替换中（禁用更新按钮并显示状态）。</summary>
    public bool IsUpdating
    {
        get => _isUpdating;
        set => SetProperty(ref _isUpdating, value);
    }

    public string LatestVersion
    {
        get => _latestVersion;
        private set => SetProperty(ref _latestVersion, value);
    }

    public string UpdateSourceText
    {
        get => _updateSourceText;
        private set => SetProperty(ref _updateSourceText, value);
    }

    public string UpdateChangelog
    {
        get => _updateChangelog;
        private set
        {
            if (SetProperty(ref _updateChangelog, value))
                OnPropertyChanged(nameof(HasUpdateChangelog));
        }
    }

    public bool HasUpdateChangelog => !string.IsNullOrEmpty(_updateChangelog);

    public string UpdatePageUrl
    {
        get => _updatePageUrl;
        private set
        {
            if (SetProperty(ref _updatePageUrl, value))
                OnPropertyChanged(nameof(HasUpdatePageUrl));
        }
    }

    public bool HasUpdatePageUrl => !string.IsNullOrEmpty(_updatePageUrl);

    /// <summary>行内状态文字：正在更新 / 更新失败原因 / 需手动更新的说明。</summary>
    public string UpdateStatusText
    {
        get => _updateStatusText;
        set => SetProperty(ref _updateStatusText, value);
    }

    public void SetUpdateInfo(ModUpdateInfo info)
    {
        UpdateInfo = info;
        HasUpdate = info.HasUpdate;
        LatestVersion = info.LatestVersion ?? string.Empty;
        UpdateSourceText = info.Source switch
        {
            ModUpdateSource.Modrinth => "Modrinth",
            ModUpdateSource.CurseForge => "CurseForge",
            _ => string.Empty
        };
        UpdateChangelog = BuildChangelogSummary(info.Changelog);
        UpdatePageUrl = info.PageUrl ?? string.Empty;
        UpdateStatusText = info.Status == ModUpdateStatus.ManualOnly
            ? (string.IsNullOrWhiteSpace(info.ErrorMessage) ? "请到来源页面手动下载新版本" : info.ErrorMessage!)
            : string.Empty;
        OnPropertyChanged(nameof(HasManualUpdate));
    }

    public void ClearUpdateInfo()
    {
        UpdateInfo = null;
        HasUpdate = false;
        LatestVersion = string.Empty;
        UpdateSourceText = string.Empty;
        UpdateChangelog = string.Empty;
        UpdatePageUrl = string.Empty;
        UpdateStatusText = string.Empty;
        OnPropertyChanged(nameof(HasManualUpdate));
    }

    /// <summary>把 Markdown 更新日志压成一段不超过 220 字的纯文本摘要，供行内展示。</summary>
    private static string BuildChangelogSummary(string? changelog)
    {
        if (string.IsNullOrWhiteSpace(changelog)) return string.Empty;

        var lines = changelog
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.TrimStart('#', '-', '*', '+', '>', ' ', '\t').Trim())
            .Where(l => l.Length > 0);

        var summary = string.Join(" ", lines);
        const int maxLength = 220;
        return summary.Length <= maxLength ? summary : summary[..maxLength].TrimEnd() + "…";
    }
}

public class ShaderPackInfo : ObservableObject
{
    private string _name = string.Empty;
    private string _fileName = string.Empty;
    private string _path = string.Empty;
    private long _size;
    private bool _isEnabled;
    private string? _iconPath;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string Path
    {
        get => _path;
        set => SetProperty(ref _path, value);
    }

    public long Size
    {
        get => _size;
        set => SetProperty(ref _size, value);
    }

    public string? IconPath
    {
        get => _iconPath;
        set => SetProperty(ref _iconPath, value);
    }

    /// <summary>
    /// 是否启用。setter 会同步重命名文件（追加/移除 .disabled 后缀）。
    /// 文件操作失败时抛出异常，由调用方处理；此时字段不更新，双向绑定会自动回滚 UI。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;

            bool fileAlreadyAtTarget = value
                ? !_path.EndsWith(".disabled")
                : _path.EndsWith(".disabled");

            if (fileAlreadyAtTarget)
            {
                _isEnabled = value;
                OnPropertyChanged(nameof(IsEnabled));
                OnPropertyChanged(nameof(DisplayName));
                return;
            }

            string newPath = value
                ? _path[..^".disabled".Length]
                : _path + ".disabled";

            System.IO.File.Move(_path, newPath);

            _path = newPath;
            _isEnabled = value;
            _fileName = System.IO.Path.GetFileName(newPath);
            _name = value
                ? System.IO.Path.GetFileNameWithoutExtension(newPath)
                : System.IO.Path.GetFileName(newPath);

            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(Path));
        }
    }

    public string DisplayName => IsEnabled ? Name : Name.Replace(".zip.disabled", "").Replace(".disabled", "");
}

/// <summary>
/// 材质包信息。启用/禁用通过追加/移除 .disabled 后缀实现。
/// </summary>
public class ResourcePackInfo : ObservableObject
{
    private string _name = string.Empty;
    private string _fileName = string.Empty;
    private string _path = string.Empty;
    private long _size;
    private bool _isEnabled;
    private string? _iconPath;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string Path
    {
        get => _path;
        set => SetProperty(ref _path, value);
    }

    public long Size
    {
        get => _size;
        set => SetProperty(ref _size, value);
    }

    public string? IconPath
    {
        get => _iconPath;
        set => SetProperty(ref _iconPath, value);
    }

    /// <summary>
    /// 是否启用。setter 会同步重命名文件（追加/移除 .disabled 后缀）。
    /// 文件操作失败时抛出异常，由调用方处理；此时字段不更新，双向绑定会自动回滚 UI。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;

            bool fileAlreadyAtTarget = value
                ? !_path.EndsWith(".disabled")
                : _path.EndsWith(".disabled");

            if (fileAlreadyAtTarget)
            {
                _isEnabled = value;
                OnPropertyChanged(nameof(IsEnabled));
                OnPropertyChanged(nameof(DisplayName));
                return;
            }

            string newPath = value
                ? _path[..^".disabled".Length]
                : _path + ".disabled";

            System.IO.File.Move(_path, newPath);

            _path = newPath;
            _isEnabled = value;
            _fileName = System.IO.Path.GetFileName(newPath);
            _name = value
                ? System.IO.Path.GetFileNameWithoutExtension(newPath)
                : System.IO.Path.GetFileName(newPath);

            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(Path));
        }
    }

    public string DisplayName => IsEnabled ? Name : Name.Replace(".zip.disabled", "").Replace(".disabled", "");
}

/// <summary>
/// 分组下拉框列表项模型
/// </summary>
public class GroupListItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}
