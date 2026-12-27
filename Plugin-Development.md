# ObsMCLauncher 插件开发指南

欢迎来到 ObsMCLauncher 插件开发！本文档将指导您如何开发、测试和发布插件。

---

## 📖 目录

- [插件系统介绍](#插件系统介绍)
- [开发环境要求](#开发环境要求)
- [插件目录位置](#插件目录位置)
- [插件结构](#插件结构)
- [插件接口](#插件接口)
- [API 参考](#api-参考)
  - [API 总览](#api-总览)
  - [1. 目录、版本与兼容性](#1-目录版本与兼容性)
  - [2. 事件系统](#2-事件系统)
  - [3. UI 扩展](#3-ui-扩展)
    - [3.1 注册标签页](#31-注册标签页)
    - [3.2 注册主页卡片](#32-注册主页卡片)
    - [3.3 自定义命令](#33-自定义命令)
    - [3.4 UI 槽位](#34-ui-槽位)
    - [3.5 任意 UI 访问](#35-任意-ui-访问)
    - [3.6 打开链接与页面跳转](#36-打开链接与页面跳转)
    - [3.7 界面就绪时机](#37-界面就绪时机)
  - [4. 通知系统](#4-通知系统)
  - [5. 游戏启动生命周期钩子](#5-游戏启动生命周期钩子)
  - [6. 下载](#6-下载)
  - [7. 崩溃系统](#7-崩溃系统)
  - [8. 日志与配置](#8-日志与配置)
  - [9. Mod 更新](#9-mod-更新)
  - [10. 存档备份](#10-存档备份)
  - [11. 实例克隆与重命名](#11-实例克隆与重命名)
  - [12. 游戏时长统计](#12-游戏时长统计)
- [开发流程](#开发流程)
- [测试插件](#测试插件)
- [用户安装插件](#用户安装插件)
- [发布流程](#发布流程)
- [示例插件](#示例插件)
- [UI 框架说明](#ui-框架说明)
- [常见问题](#常见问题)

---

## 🔌 插件系统介绍

ObsMCLauncher 采用基于 .NET Assembly 的插件系统，支持开发者使用 C# 编写插件来扩展启动器功能。

### 插件特性

- ✅ 原生性能，无沙箱限制
- ✅ 完整访问启动器 API
- ✅ 支持 UI 扩展（基于 Avalonia，可挂进既有页面，也可自行遍历修改界面）
- ✅ 崩溃报告读取与内置规则分析（可用于自建分析/上报服务）
- ✅ 崩溃后自动询问、可订阅崩溃事件
- ✅ 事件驱动架构
- ✅ 配置文件支持
- ✅ 跨平台支持（Windows/macOS/Linux）

### 插件类型

- **功能增强插件**：添加新功能（如皮肤管理、服务器监控）
- **UI 插件**：扩展用户界面
- **工具插件**：提供实用工具（如备份、性能监控）
- **集成插件**：与第三方服务集成

---

## 🛠️ 开发环境要求

### 必需工具

- **.NET 10 SDK** 或更高版本
- **Visual Studio 2022** 或 **Rider** 或 **VS Code**
- **Git**（用于版本控制）

> **版本说明（v1.2.0 起）**：自 v1.2.0 起，ObsMCLauncher 升级到 **.NET 10** 与 **Avalonia 12**（界面控件库 FluentAvalonia 3.1.0）。
> 插件请以 `net10.0` 为目标框架并使用 Avalonia 12 重新编译；针对 Avalonia 11 / .NET 8 编译的旧插件可能无法加载或运行时报错。
> 使用 FluentAvalonia 控件的插件需要注意：3.x 起控件类型统一带 `FA` 前缀（例如 `ContentDialog` → `FAContentDialog`）。

### 推荐安装

- **Avalonia VS Code Extension**（用于XAML预览）
- **ILSpy** 或 **dnSpy**（用于反编译和调试）

---

## 📁 插件目录位置

ObsMCLauncher 的插件目录是**固定的**，位于启动器运行目录下的 `OMCL\plugins\` 文件夹：

```
运行目录\OMCL\plugins\
```

**说明**：
- 插件目录位置是固定的，不支持自定义
- 所有插件都安装在同一个 `OMCL\plugins\` 目录下
- 每个插件有自己独立的子文件夹（文件夹名必须与插件ID一致）
- 这种设计便于便携使用和备份

### 目录结构

```
ObsMCLauncher/                           # 启动器运行目录
├── ObsMCLauncher.Desktop.dll
├── OMCL/                                # 启动器数据目录
│   ├── config/                          # 配置文件
│   │   ├── config.json
│   │   └── accounts.json
│   └── plugins/                         # 插件目录（默认位置）
│       ├── example-hello-plugin/        # 插件文件夹
│       │   ├── example-hello-plugin.dll # 插件程序集
│       │   ├── plugin.json              # 插件元数据
│       │   ├── icon.png                 # 插件图标（可选）
│       │   ├── config.json              # 插件配置（可选，由开发者自定义）
│       │   └── data/                    # 插件数据（可选，由开发者自定义）
│       └── another-plugin/              # 另一个插件
│           ├── another-plugin.dll
│           ├── plugin.json
│           ├── icon.png
│           └── settings.json            # 插件自定义的配置文件
└── (其他启动器文件)
```

### 插件命名规范

- **插件文件夹名**：必须与插件 ID 完全一致
- **DLL 文件名**：建议与插件 ID 一致（如 `my-plugin.dll`）
- **插件 ID 规则**：
  - 只能包含小写字母、数字和连字符 `-`
  - 必须以字母开头
  - 长度 3-50 个字符
  - 示例：`hello-plugin`, `skin-manager`, `backup-tool`

---

## 📦 插件结构

### 目录结构

```
YourPlugin/
├── YourPlugin.csproj          # 项目文件
├── Plugin.cs                  # 插件主类（实现 ILauncherPlugin）
├── plugin.json                # 插件元数据
├── icon.png                   # 插件图标（可选，128x128）
├── README.md                  # 插件说明（必需）
└── LICENSE                    # 开源协议
```

### plugin.json 格式

```json
{
  "id": "your-plugin-id",
  "name": "您的插件名称",
  "version": "1.0.0",
  "author": "您的名字",
  "description": "插件简要描述",
  "repository": "https://github.com/yourusername/your-plugin",
  "minPluginApiVersion": "1.0.0",
  "maxPluginApiVersion": "",
  "dependencies": [],
  "tags": ["Windows", "工具"],
  "category": "utility"
}
```

> 字段名一律 **camelCase**（`minPluginApiVersion`，不是 `MinPluginApiVersion`）。
> 缺少 `id` / `name` / `version` 的插件会被启动器拒绝加载。

### 字段说明

| 字段 | 类型 | 必需 | 说明 |
|------|------|------|------|
| `id` | string | ✅ | 插件唯一标识符（小写字母、数字、连字符） |
| `name` | string | ✅ | 插件显示名称 |
| `version` | string | ✅ | 版本号（遵循 SemVer） |
| `author` | string | ✅ | 作者名称 |
| `description` | string | ✅ | 简短描述（不超过 200 字） |
| `repository` | string | ⭕ | 源代码仓库 URL |
| `minPluginApiVersion` | string | ⭕ | 支持的最低插件 API 版本（留空 = 不设下限），见 [1. 目录、版本与兼容性](#1-目录版本与兼容性) |
| `maxPluginApiVersion` | string | ⭕ | 支持的最高插件 API 版本（**留空 = 支持到最新版**） |
| `dependencies` | array | ⭕ | 依赖的其他插件ID列表 |
| `tags` | array | ⭕ | 标签列表，支持平台标签：`Windows`、`Linux`、`macOS` |
| `category` | string | ⭕ | 分类ID |
| `homepage` | string | ⭕ | 插件主页 URL |
| `license` | string | ⭕ | 开源协议 |
| `icon` | string | ⭕ | 图标文件名（默认 icon.png） |

> 程序集查找：启动器按 `{插件ID}.dll` 查找入口程序集，找不到时回退到插件目录内任意 `.dll`。
> 是否启用由插件目录下的 `.disabled` 标记文件决定，见 [用户安装插件](#用户安装插件)。

### 加载机制

plugin.json 里**没有入口字段**，启动器也不需要你声明入口类：

1. 扫描 `OMCL\plugins\` 下的每个子文件夹
2. 读 `plugin.json` 并校验：`id` 与文件夹名一致、格式合规、不与已加载插件重复、插件 API 版本区间覆盖当前启动器、声明的依赖插件已加载
3. 要求根目录有 `README.md`（缺失会被判为加载失败）
4. 定位程序集 `{插件ID}.dll`（找不到则用目录里第一个 `.dll`）；目录里有 `.disabled` 文件则跳过加载
5. `Assembly.LoadFrom` 载入后，**取程序集中第一个实现了 `ILauncherPlugin` 的具体类**（非接口、非抽象），用 `Activator.CreateInstance` 创建实例，再调用 `OnLoad(context)`

因此有两条硬约束：

- 插件主类必须有 **public 无参构造函数**；
- **一个程序集只会被取一个插件类**——想在一个 DLL 里塞多个插件是不行的，请拆成多个插件文件夹。

校验失败、缺少 README、找不到插件类、或 `OnLoad` 抛异常时，启动器会在插件目录下写入 `.disabled` 标记，下次启动直接跳过（删掉该文件可重试）。
注意依赖是按文件夹枚举顺序加载的，所以 `dependencies` 里声明的插件若排在后面，依赖方会首次加载失败被禁用，重启一次通常即可正常。

---

## 🔧 插件接口

### ILauncherPlugin 接口

所有插件必须实现 `ILauncherPlugin` 接口：

```csharp
namespace ObsMCLauncher.Core.Plugins
{
    public interface ILauncherPlugin
    {
        string Id { get; }
        string Name { get; }
        string Version { get; }
        string Author { get; }
        string Description { get; }
        
        void OnLoad(IPluginContext context);
        void OnUnload();
        void OnShutdown();
    }
}
```

### IPluginContext 接口

通过插件上下文访问启动器功能。完整定义见 [`ObsMCLauncher.Core/Plugins/IPluginContext.cs`](ObsMCLauncher.Core/Plugins/IPluginContext.cs)，
下面各章按使用场景逐一说明。

```csharp
namespace ObsMCLauncher.Core.Plugins
{
    public interface IPluginContext
    {
        // 事件名称常量：IPluginContext.EventNames.GameLaunched 等
        public static class EventNames { /* ... */ }

        // 目录、版本（见 1）
        string LauncherVersion { get; }
        string PluginDataDirectory { get; }
        string LauncherBaseDirectory { get; }
        string LauncherDataDirectory { get; }
        string GameDirectory { get; }
        string ApiVersion { get; }          // 1.1.1+（此前为整数主版本号，1.1.1 起为字符串版本号）

        // 事件（见 2）
        void SubscribeEvent(string eventName, Action<object?> handler);
        void UnsubscribeEvent(string eventName, Action<object?> handler);
        void PublishEvent(string eventName, object? eventData);

        // UI 扩展（见 3）
        void RegisterTab(string title, string tabId, string? icon = null, object? payload = null);
        void RegisterTab(string title, string tabId, object? customContent, string? icon = null, object? payload = null);
        void UnregisterTab(string tabId);
        void RegisterHomeCard(string cardId, string title, string description,
            string? icon = null, string? commandId = null, object? payload = null);
        void RegisterHomeCard(string cardId, string title, string description,
            string? icon, string? commandId, object? payload, HomeCardSize defaultSize);
        void UnregisterHomeCard(string cardId);
        void RegisterCommand(string commandId, Action<object?> handler);
        void UnregisterCommand(string commandId);
        bool AddSlotContent(string slotId, string itemId, object content, int order = 0);
        bool RemoveSlotContent(string slotId, string itemId);
        void ClearSlotContent(string slotId);
        IReadOnlyList<string> GetSlotIds();
        object? GetSlotHost(string slotId);
        bool IsUiReady { get; }             // 1.1.1+，主界面是否已就绪
        object? GetUiRoot();
        object? TryFindControlByName(string name);
        void RunOnUiThread(Action action);
        bool OpenUrl(string url);
        void NavigateTo(string page);

        // 通知（见 4）
        string ShowNotification(string title, string message, string type = "info", int? durationSeconds = null);
        void UpdateNotification(string notificationId, string message, double? progress = null);
        void CloseNotification(string notificationId);

        // 启动生命周期钩子（见 5）
        void RegisterGameLaunchHook(string hookId, GameLaunchPhase phase, Action<GameLaunchHookContext> handler);
        void UnregisterGameLaunchHook(string hookId);
        void RegisterGameLaunchHookAsync(string hookId, GameLaunchPhase phase, Func<GameLaunchHookContext, Task> handler);
        void UnregisterGameLaunchHookAsync(string hookId);

        // 启动步骤（见 5，1.1.3+）
        void RegisterLaunchStep(PluginLaunchStep step);
        void UnregisterLaunchStep(string stepId);

        // 下载（见 6）
        string RequestDownload(PluginDownloadRequest request);
        PluginDownloadTaskStatus? GetDownloadTaskStatus(string taskId);

        // 崩溃（见 7，1.1.1+）
        IReadOnlyList<PluginCrashReportInfo> GetCrashReports(string? versionId = null);
        PluginCrashAnalysis? AnalyzeCrashReport(string reportPath);
        string? ReadCrashReportText(string reportPath, int maxChars = 200_000, bool sanitize = true);
        string SanitizeCrashReportText(string text);
        PluginSlotContext? GetActiveCrashContext();

        // 日志与配置（见 8）
        void LogMessage(PluginLogLevel level, string message);
        T? GetConfig<T>();                  // 1.1.0+
        void SaveConfig<T>(T config);       // 1.1.0+
        IReadOnlyList<PluginVersionInfo> GetInstalledVersions();
        PluginAccountInfo? GetCurrentAccount();

        // 查询（见 8，均为 1.1.1+）
        PluginVersionInfo? GetSelectedVersion();
        IReadOnlyList<PluginAccountInfo> GetAccounts();
        PluginGameStatus GetGameStatus();
        PluginLaunchSettings GetLaunchSettings();
        string GetVersionRunDirectory(string versionId);
        IReadOnlyList<PluginDownloadTaskStatus> GetDownloadTasks();
        PluginProxySettings GetProxySettings(); // 1.2.0+
        PluginLaunchOptions? GetLaunchOptions(string versionId); // 1.2.0+

        // 选中版本的内容（见 8，均为 1.1.2+）
        IReadOnlyList<PluginModInfo> GetMods();
        IReadOnlyList<PluginWorldInfo> GetWorlds();
        IReadOnlyList<PluginResourcePackInfo> GetResourcePacks();
        IReadOnlyList<PluginShaderPackInfo> GetShaderPacks();

        // Mod 更新（见 9，均为 1.2.0+）
        Task<IReadOnlyList<PluginModUpdateInfo>> CheckModUpdatesAsync(
            bool includePrerelease = false, CancellationToken cancellationToken = default);
        Task<PluginModUpdateResult?> UpdateModAsync(
            string fileName, bool includePrerelease = false, CancellationToken cancellationToken = default);

        // 存档备份（见 10，均为 1.2.0+）
        IReadOnlyList<PluginWorldBackupInfo> GetWorldBackups(string worldName);
        Task<PluginWorldBackupResult?> BackupWorldAsync(
            string worldName, CancellationToken cancellationToken = default);
        Task<PluginWorldBackupResult?> RestoreWorldBackupAsync(
            string worldName, string backupFileName, CancellationToken cancellationToken = default);

        // 实例克隆 / 重命名（见 11，均为 1.2.0+）
        Task<PluginVersionOperationResult> CloneVersionAsync(
            string versionId, string newVersionName, bool includeRunData = false, CancellationToken cancellationToken = default);
        Task<PluginVersionOperationResult> RenameVersionAsync(
            string versionId, string newVersionName, CancellationToken cancellationToken = default);

        // 游玩统计（见 12，均为 1.2.0+）
        PluginPlayStatsSummary GetPlayStats();
        IReadOnlyList<PluginPlaySessionInfo> GetPlaySessions(string? versionId = null, int limit = 0);
    }
}
```

---

## 🔧 API 参考

### API 总览

| 分组 | API | 一句话说明 | 引入版本 | 章节 |
|------|-----|-----------|---------|------|
| 目录 | `PluginDataDirectory` / `LauncherBaseDirectory` / `LauncherDataDirectory` / `GameDirectory` | 插件数据、启动器基础、启动器数据、当前游戏目录 | `1.0.0` | [1](#1-目录版本与兼容性) |
| 版本 | `LauncherVersion` | 完整版本字符串（含预发布标识） | `1.0.0` | [1](#1-目录版本与兼容性) |
| 版本 | `ApiVersion` | 插件 API 版本（去掉预发布后缀的版本号） | `1.1.1` | [1](#1-目录版本与兼容性) |
| 事件 | `SubscribeEvent` / `UnsubscribeEvent` / `PublishEvent` | 订阅、退订、发布事件 | `1.0.0` | [2](#2-事件系统) |
| UI | `RegisterTab` / `UnregisterTab` | 在「更多」页增删标签页 | `1.0.0` | [3.1](#31-注册标签页) |
| UI | `RegisterHomeCard` / `UnregisterHomeCard` | 在主页增删卡片 | `1.0.0` | [3.2](#32-注册主页卡片) |
| UI | `RegisterCommand` / `UnregisterCommand` | 注册供卡片点击触发的命令 | `1.0.0` | [3.3](#33-自定义命令) |
| UI | `AddSlotContent` / `RemoveSlotContent` / `ClearSlotContent` / `GetSlotIds` / `GetSlotHost` | 把控件挂进启动器预留槽位 | `1.1.1` | [3.4](#34-ui-槽位) |
| UI | `GetUiRoot` / `TryFindControlByName` / `RunOnUiThread` | 不受槽位限制地访问与修改任意 UI | `1.1.1` | [3.5](#35-任意-ui-访问) |
| UI | `IsUiReady` / `EventNames.UiReady` | 主界面何时就绪、何时才能改 UI | `1.1.1` | [3.7](#37-界面就绪时机) |
| UI | `OpenUrl` / `NavigateTo` | 打开外部链接 / 跳转内部页面 | `1.1.0` | [3.6](#36-打开链接与页面跳转) |
| 通知 | `ShowNotification` / `UpdateNotification` / `CloseNotification` | 显示、更新、关闭通知 | `1.0.0` | [4](#4-通知系统) |
| 钩子 | `RegisterGameLaunchHook` / `UnregisterGameLaunchHook` | 启动前/启动后/退出/崩溃时回调（同步） | `1.0.0` | [5](#5-游戏启动生命周期钩子) |
| 钩子 | `RegisterGameLaunchHookAsync` / `UnregisterGameLaunchHookAsync` | 同上，异步版本 | `1.1.0` | [5](#5-游戏启动生命周期钩子) |
| 钩子 | `RegisterLaunchStep` / `UnregisterLaunchStep` | 注册带进度的启动步骤（进度同步到主页启动遮罩） | `1.1.3` | [5](#5-游戏启动生命周期钩子) |
| 下载 | `RequestDownload` | 提交下载请求 | `1.0.0` | [6](#6-下载) |
| 下载 | `GetDownloadTaskStatus` | 查询单个任务状态 | `1.1.0` | [6](#6-下载) |
| 下载 | `GetDownloadTasks` | 查询全部任务列表 | `1.1.1` | [8](#8-日志与配置) |
| 崩溃 | `GetCrashReports` / `AnalyzeCrashReport` / `ReadCrashReportText` / `SanitizeCrashReportText` / `GetActiveCrashContext` | 列出、分析、读取、脱敏崩溃报告 | `1.1.1` | [7](#7-崩溃系统) |
| 日志 | `LogMessage` | 写入启动器统一日志 | `1.0.0` | [8](#8-日志与配置) |
| 配置 | `GetConfig<T>` / `SaveConfig<T>` | 读写插件自己的 config.json | `1.1.0` | [8](#8-日志与配置) |
| 查询 | `GetInstalledVersions` / `GetCurrentAccount` | 已安装版本列表 / 当前账户（不含令牌） | `1.0.0` | [8](#8-日志与配置) |
| 查询 | `GetSelectedVersion` | 用户当前选中的版本 | `1.1.1` | [8](#8-日志与配置) |
| 查询 | `GetAccounts` | 全部账户列表（不含令牌） | `1.1.1` | [8](#8-日志与配置) |
| 查询 | `GetGameStatus` | 游戏进程运行状态 | `1.1.1` | [8](#8-日志与配置) |
| 查询 | `GetLaunchSettings` | 当前启动设置（内存/JVM/Java 路径） | `1.1.1` | [8](#8-日志与配置) |
| 查询 | `GetVersionRunDirectory` | 指定版本的运行目录（按隔离设置解析） | `1.1.1` | [8](#8-日志与配置) |
| 查询 | `GetProxySettings` | 当前网络代理设置（模式 / 类型 / 主机 / 端口，不含凭据） | `1.2.0` | [8](#8-日志与配置) |
| 查询 | `GetLaunchOptions` | 指定版本保存的启动参数预设（进入去向 / 窗口 / 附加参数） | `1.2.0` | [8](#8-日志与配置) |
| 版本内容 | `GetMods` | 选中版本的模组列表 | `1.1.2` | [8](#8-日志与配置) |
| 版本内容 | `GetWorlds` | 选中版本的存档（世界）列表 | `1.1.2` | [8](#8-日志与配置) |
| 版本内容 | `GetResourcePacks` | 选中版本的材质包列表 | `1.1.2` | [8](#8-日志与配置) |
| 版本内容 | `GetShaderPacks` | 选中版本的光影包列表 | `1.1.2` | [8](#8-日志与配置) |
| 版本内容 | `CheckModUpdatesAsync` / `UpdateModAsync` | 检查选中版本的 Mod 更新 / 更新指定 Mod | `1.2.0` | [9](#9-mod-更新) |
| 事件 | `EventNames.ModUpdatesChecked` / `EventNames.ModUpdated` | Mod 更新检查完成 / 单个 Mod 更新结束 | `1.2.0` | [2](#2-事件系统) |
| 存档 | `GetWorldBackups` / `BackupWorldAsync` / `RestoreWorldBackupAsync` | 列出 / 创建 / 还原选中版本的存档备份 | `1.2.0` | [10](#10-存档备份) |
| 事件 | `EventNames.WorldBackupCreated` / `EventNames.WorldBackupRestored` | 存档备份完成 / 存档还原结束 | `1.2.0` | [2](#2-事件系统) |
| 实例 | `CloneVersionAsync` / `RenameVersionAsync` | 克隆 / 重命名已安装实例 | `1.2.0` | [11](#11-实例克隆与重命名) |
| 事件 | `EventNames.VersionCloned` / `EventNames.VersionRenamed` | 实例克隆结束 / 实例重命名结束 | `1.2.0` | [11](#11-实例克隆与重命名) |
| 统计 | `GetPlayStats` / `GetPlaySessions` | 整体游玩统计 / 最近游玩记录 | `1.2.0` | [12](#12-游戏时长统计) |
| 事件 | `EventNames.GameSessionRecorded` | 新记下一条游玩记录 | `1.2.0` | [12](#12-游戏时长统计) |

> 「引入版本」是该 API 可用的**最低插件 API 版本**：在更旧的启动器上，这些成员不存在，
> 调用会抛 `MissingMethodException`。用 `Context.ApiVersion` 判断即可，例如
> `if (new Version(context.ApiVersion) >= new Version("1.1.1")) { ... }`；
> 也可以在 `plugin.json` 里直接写 `minPluginApiVersion`（见 [版本与兼容性](#版本与兼容性)）。
> 未标注的成员一律从 `1.0.0` 起可用。

> 所有 API 调用（包括回调内部抛出的异常）都由启动器统一 try-catch，不会传播到调用方。

### 1. 目录、版本与兼容性

#### 目录 API

`IPluginContext` 提供以下目录 API（均已正确处理 Velopack 部署，不会返回会被更新整体替换的 `current` 目录）：

| API | 说明 | 引入版本 |
| --- | --- | --- |
| `PluginDataDirectory` | 当前插件的专属数据目录（`<启动器基础目录>/OMCL/config/plugins/{插件ID}`），插件配置和数据应保存在这里 | `1.0.0` |
| `LauncherBaseDirectory` | 启动器基础目录（Velopack 安装模式下定位到 `current` 的父级；macOS 安装版定位到 `~/Library/Application Support/ObsMCLauncher`，Linux AppImage 定位到 `~/.local/share/ObsMCLauncher`） | `1.0.0` |
| `LauncherDataDirectory` | 启动器数据目录（`<启动器基础目录>/OMCL`，存放启动器配置/账户/缓存） | `1.0.0` |
| `GameDirectory` | 当前激活的游戏目录（`.minecraft` 根目录，随用户在设置中的切换实时变化） | `1.0.0` |

> 升级后需要自己（或引导用户）把文件挪到 `PluginDataDirectory` 指向的新位置。
> 之后请只使用 `PluginDataDirectory` / `GetConfig<T>()` / `SaveConfig<T>()`——
> 写在插件安装目录里的文件会在插件更新时随目录一起被替换掉。

```csharp
public void OnLoad(IPluginContext context)
{
    // 1. 插件自己的数据目录（推荐：插件数据一律放在这里）
    string dataDir = context.PluginDataDirectory;

    var configPath = Path.Combine(dataDir, "config.json");
    File.WriteAllText(configPath, "{}");

    var dataFolder = Path.Combine(dataDir, "data");
    Directory.CreateDirectory(dataFolder);

    // 2. 启动器基础目录 / 数据目录
    string baseDir = context.LauncherBaseDirectory;   // 例如 .../ObsMCLauncher/
    string omclDir = context.LauncherDataDirectory;   // 例如 .../ObsMCLauncher/OMCL

    // 3. 当前游戏目录（.minecraft）
    string gameDir = context.GameDirectory;
    var modsDir = Path.Combine(gameDir, "mods");
}
```

> ⚠️ 生产环境下启动器运行在 Velopack 的 `current` 子目录中（更新时该目录会被整体替换）。
> 上述 API 返回的路径都已自动跳出 `current`。插件**不要**自行拼接
> `AppContext.BaseDirectory` 来定位数据目录，否则数据会写入 `current` 内并在更新时丢失。
>
> ⚠️ macOS 安装版运行在 `ObsMCLauncher.app/Contents/MacOS` 内，数据根已被重定向到
> `~/Library/Application Support/ObsMCLauncher`；Linux AppImage（`APPIMAGE` 环境变量存在时）
> 重定向到 `~/.local/share/ObsMCLauncher`。往应用包或只读挂载点里写文件会破坏签名、且随应用删除而丢失，
> 同样不要自行拼 `AppContext.BaseDirectory`。

#### 版本与兼容性

```csharp
// 完整版本字符串（含预发布标识）
string version = context.LauncherVersion;          // 如 "1.1.0-beta.1"
if (new Version(version) < new Version("1.1.0"))
{
    // 启动器版本过低
}

// 插件 API 版本 = 启动器版本去掉可选的 v 前缀、预发布 / 构建后缀
// （v1.1.0 → "1.1.0"；1.1.0-beta.1 → "1.1.0"；1.1.0+build → "1.1.0"）
string api = context.ApiVersion;
```

版本语义：

| 变化 | 含义 |
|------|------|
| **主版本递进**（1.x → 2.x） | 插件 API **可能发生破坏性变更**（删改已有成员），需要重新适配 |
| 次版本 / 修订号变化 | 只**新增**成员，不改动已有成员，已编译的插件继续可用 |
| 预发布 / 构建后缀（`-beta.1`、`+build`） | **不参与**插件 API 版本比较，已被剥离 |

因此插件侧的判断很简单：

```csharp
// 只在需要的 API 版本上启用某功能
if (new Version(_context.ApiVersion) >= new Version("1.1.0"))
{
    var reports = _context.GetCrashReports();
}
```

> 新能力只会往 `IPluginContext` **增加**成员（插件只是消费方，不需要自己实现该接口），
> 所以小版本升级不会让现有插件失效；出现破坏性变更时主版本会递进。

> **v1.2.0 起运行环境升级**：自 v1.2.0 起，启动器升级到 **.NET 10** 与 **Avalonia 12**（FluentAvalonia 3.1.0）。
> 插件需要使用 `net10.0` 目标框架并针对 Avalonia 12 重新编译；依赖该运行环境的插件请将 `minPluginApiVersion` 设为 `1.2.0`。

反方向——"本插件要求启动器至少多新 / 最多次新"——在 `plugin.json` 里声明（字段名 camelCase）：

```json
{
  "id": "my-plugin",
  "minPluginApiVersion": "1.1.0",
  "maxPluginApiVersion": ""
}
```

- `minPluginApiVersion`：支持的最低插件 API 版本，留空 = 不设下限；
- `maxPluginApiVersion`：支持的最高插件 API 版本，**留空 = 支持到最新版**。

启动器加载插件时会检查当前插件 API 版本是否落在 `[min, max]` 区间内，不满足则拒绝加载并写入 `.disabled`
标记（插件市场里这类插件也会标注「不兼容」并禁用安装按钮）。若某个新 API 在旧启动器上不存在，
调用它会在运行时抛出 `MissingMethodException`；不想写 try/catch 的话，就用上面的 `minPluginApiVersion` 把门槛立起来。

### 2. 事件系统

订阅和发布事件。建议使用 `IPluginContext.EventNames` 常量避免拼写错误：

```csharp
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Plugins.Events;

public void OnLoad(IPluginContext context)
{
    context.SubscribeEvent(IPluginContext.EventNames.GameLaunched, OnGameLaunched);
    context.SubscribeEvent(IPluginContext.EventNames.VersionInstalled, OnVersionInstalled);
    context.SubscribeEvent(IPluginContext.EventNames.AccountChanged, OnAccountChanged);
    context.SubscribeEvent(IPluginContext.EventNames.DownloadProgress, OnDownloadProgress);
}

private void OnGameLaunched(object? eventData)
{
    System.Diagnostics.Debug.WriteLine("游戏已启动");
}

private void OnVersionInstalled(object? eventData)
{
    if (eventData is VersionInstalledEventArgs args)
    {
        System.Diagnostics.Debug.WriteLine(
            args.Success
                ? $"版本 {args.VersionName} 安装成功，目录：{args.VersionDirectory}"
                : $"版本 {args.VersionName} 安装失败：{args.ErrorMessage}");
    }
}

private void OnAccountChanged(object? eventData)
{
    if (eventData is AccountChangedEventArgs args)
    {
        System.Diagnostics.Debug.WriteLine($"账户变更：{args.ChangeType} - {args.Username}");
    }
}

private void OnDownloadProgress(object? eventData)
{
    if (eventData is DownloadProgressEventArgs args)
    {
        System.Diagnostics.Debug.WriteLine($"下载进度：{args.TaskName} - {args.Progress:F1}%");
    }
}
```

**可用事件**：

| 事件名 | 常量 | 说明 | 事件数据类型 | 引入版本 |
|--------|------|------|-------------|---------|
| `GameLaunched` | `EventNames.GameLaunched` | 游戏启动成功 | `string`（versionId） | `1.0.0` |
| `GameClosed` | `EventNames.GameClosed` | 游戏进程关闭 | `int`（exitCode） | `1.0.0` |
| `VersionDownloaded` | `EventNames.VersionDownloaded` | 版本下载就绪 | `VersionInstalledEventArgs` | `1.0.0` |
| `VersionInstalling` | `EventNames.VersionInstalling` | 版本安装开始 | `VersionInstallingEventArgs` | `1.0.0` |
| `VersionInstalled` | `EventNames.VersionInstalled` | 版本安装完成/失败 | `VersionInstalledEventArgs` | `1.0.0` |
| `AccountChanged` | `EventNames.AccountChanged` | 账户变更 | `AccountChangedEventArgs` | `1.0.0` |
| `DownloadProgress` | `EventNames.DownloadProgress` | 下载进度更新 | `DownloadProgressEventArgs` | `1.0.0` |
| `VersionSelected` | `EventNames.VersionSelected` | 用户切换了选中的版本 | `VersionSelectedEventArgs` | `1.1.1` |
| `CrashDetected` | `EventNames.CrashDetected` | 崩溃已确认（报告落盘状态已确定） | `PluginCrashReportInfo`，见 [7. 崩溃系统](#7-崩溃系统) | `1.1.1` |
| `UiReady` | `EventNames.UiReady` | 主窗口已打开、首页已就绪（每个进程只触发一次） | `PluginUiReadyEventArgs`，见 [3.7](#37-界面就绪时机) | `1.1.1` |
| `ModUpdatesChecked` | `EventNames.ModUpdatesChecked` | 选中版本的 Mod 更新检查完成 | `PluginModUpdatesCheckedEventArgs`，见 [9. Mod 更新](#9-mod-更新) | `1.2.0` |
| `ModUpdated` | `EventNames.ModUpdated` | 单个 Mod 的更新流程结束（成功或失败） | `PluginModUpdatedEventArgs`，见 [9. Mod 更新](#9-mod-更新) | `1.2.0` |
| `WorldBackupCreated` | `EventNames.WorldBackupCreated` | 一个存档备份完成（成功或失败；含退出游戏自动备份） | `PluginWorldBackupCreatedEventArgs`，见 [10. 存档备份](#10-存档备份) | `1.2.0` |
| `WorldBackupRestored` | `EventNames.WorldBackupRestored` | 一个存档从备份还原结束（成功或失败） | `PluginWorldBackupRestoredEventArgs`，见 [10. 存档备份](#10-存档备份) | `1.2.0` |
| `VersionCloned` | `EventNames.VersionCloned` | 一个实例克隆结束（成功或失败） | `PluginVersionChangedEventArgs`，见 [11. 实例克隆与重命名](#11-实例克隆与重命名) | `1.2.0` |
| `VersionRenamed` | `EventNames.VersionRenamed` | 一个实例重命名结束（成功或失败） | `PluginVersionChangedEventArgs`，见 [11. 实例克隆与重命名](#11-实例克隆与重命名) | `1.2.0` |
| `GameSessionRecorded` | `EventNames.GameSessionRecorded` | 新记下一条游玩记录（游戏退出或下次启动补结算） | `PluginPlaySessionInfo`，见 [12. 游戏时长统计](#12-游戏时长统计) | `1.2.0` |

**VersionInstallingEventArgs** 属性：
- `McVersion` - Minecraft 版本号
- `VersionName` - 自定义版本名称
- `LoaderType` - 加载器类型（vanilla, forge, fabric, quilt, neoforge, optifine）
- `LoaderVersion` - 加载器版本
- `GameDirectory` - 游戏目录路径

**VersionInstalledEventArgs** 属性：
- 继承 `VersionInstallingEventArgs` 的所有属性
- `VersionDirectory` - 版本安装目录（完整路径）
- `Success` - 是否安装成功
- `ErrorMessage` - 失败时的错误信息

**AccountChangedEventArgs** 属性：
- `ChangeType` - 变更类型（`Switched` 切换默认、`Added` 添加、`Removed` 删除、`Updated` 更新）
- `AccountId` - 账户ID
- `Username` - 用户名
- `AccountType` - 账户类型（Offline, Microsoft, Yggdrasil）

**DownloadProgressEventArgs** 属性：
- `TaskId` - 下载任务ID
- `TaskName` - 任务名称
- `TaskType` - 任务类型（Version, Assets, Mod, Resource）
- `Progress` - 当前进度（0-100）
- `StatusMessage` - 状态消息
- `DownloadSpeed` - 下载速度（字节/秒）
- `Status` - 下载状态（`Downloading`, `Paused`, `Completed`, `Failed`, `Cancelled`；`Paused` 为 `1.2.0+`，仅支持暂停的单文件任务会出现）

**VersionSelectedEventArgs** 属性（`1.1.1+`）：
- `VersionId` - 新选中的版本ID
- `PreviousVersionId` - 切换前的版本ID；此前没有选中版本时为空字符串

```csharp
// 用户切换选中版本时收到通知（下载页、主页版本下拉框等入口都会触发）
context.SubscribeEvent(IPluginContext.EventNames.VersionSelected, OnVersionSelected);

private void OnVersionSelected(object? eventData)
{
    if (eventData is VersionSelectedEventArgs args)
    {
        // 也可以随时用 context.GetSelectedVersion() 主动查询当前选中版本
        System.Diagnostics.Debug.WriteLine($"选中版本：{args.PreviousVersionId} -> {args.VersionId}");
    }
}
```

> 切换成同一个版本不会触发该事件（启动器只在选中项真正变化时广播）。

**PluginUiReadyEventArgs** 属性（`1.1.1+`）：
- `Root` - UI 根（Avalonia `Window`），与 `GetUiRoot()` 返回同一实例；无 UI 宿主时为 `null`

```csharp
// 想在启动器界面上加东西就等这个事件——OnLoad 里窗口还没建，是拿不到 UI 的
context.SubscribeEvent(IPluginContext.EventNames.UiReady, OnUiReady);

private void OnUiReady(object? eventData)
{
    if (eventData is PluginUiReadyEventArgs args && args.Root is Window root)
    {
        // 事件在 UI 线程广播，可以直接遍历/修改视觉树
    }
}
```

> `UiReady` 每个进程只广播一次。如果订阅时 `context.IsUiReady` 已经是 `true`，
> 说明主界面早就绪了（比如插件是启动后才被启用的），这时候直接干活即可，不必等事件。
> 详见 [3.7 界面就绪时机](#37-界面就绪时机)。

插件也可以发布自定义事件。

插件还可以退订事件，避免不再需要时继续收到通知：

```csharp
public void OnLoad(IPluginContext context)
{
    context.SubscribeEvent(IPluginContext.EventNames.GameLaunched, OnGameLaunched);
    // ...
}

private void OnGameLaunched(object? eventData) { }

private void DisableSubscription(IPluginContext context)
{
    context.UnsubscribeEvent(IPluginContext.EventNames.GameLaunched, OnGameLaunched);
}
```

> 说明：插件卸载或禁用时，启动器会自动清理该插件的所有事件订阅，无需手动退订。
> `UnsubscribeEvent` 的 `handler` 须与订阅时传入的是同一个方法引用（实例方法会隐式捕获 `this`）。

### 3. UI 扩展

往启动器界面里加东西有四档自由度，越往下越自由、兼容性风险也越高：

| 方式 | 位置 | 生命周期 | 兼容性 |
|------|------|---------|--------|
| [3.1 标签页](#31-注册标签页) | 「更多」页新增一个 Tab | 启动器管理 | 稳定 |
| [3.2 主页卡片](#32-注册主页卡片) | 主页卡片网格 | 启动器管理 | 稳定 |
| [3.4 UI 槽位](#34-ui-槽位) | 既有页面的预留容器 | 启动器管理 | 稳定（槽位 id 有保证） |
| [3.5 任意 UI 访问](#35-任意-ui-访问) | 视觉树上任意位置 | 插件自己负责 | 随版本变化，需容错；需等 [3.7 UiReady](#37-界面就绪时机) |

四种方式都需要给插件项目加 Avalonia 包引用才能创建控件：

```xml
<ItemGroup>
  <ProjectReference Include="path\to\ObsMCLauncher.Core.csproj" />
  <PackageReference Include="Avalonia" Version="12.2.2" />
</ItemGroup>
```

#### 3.1 注册标签页

插件可以在"更多"页面添加自己的标签页：

```csharp
// 注册普通标签页（显示默认文本信息）
public void OnLoad(IPluginContext context)
{
    context.RegisterTab(
        "我的插件",           // 标签页标题
        "my-plugin-tab",     // 标签页ID（唯一）
        "Star",              // 图标名称（可选，Material Design 图标名）
        null                 // 自定义数据（可选）
    );
}
```

**注册带自定义UI的标签页**：

```csharp
using Avalonia.Controls;

public void OnLoad(IPluginContext context)
{
    // 创建自定义UI控件
    var panel = new StackPanel();
    panel.Children.Add(new TextBlock { Text = "Hello from plugin!" });
    panel.Children.Add(new Button { Content = "Click Me" });

    // 注册带自定义UI的标签页
    context.RegisterTab(
        "我的插件",           // 标签页标题
        "my-plugin-tab",     // 标签页ID（唯一）
        panel,               // 自定义UI控件（Avalonia Control）
        "Star",              // 图标名称（可选）
        null                 // 自定义数据（可选）
    );
}
```

**说明**：
- 标签页会显示在"更多"页面的顶部导航栏
- `tabId` 必须唯一，建议使用插件ID作为前缀
- 图标使用 Material Design 图标名称
- 传入 `Control` 对象时，标签页直接渲染该控件
- 不传 `Control` 时，标签页显示默认文本信息
- `UnregisterTab(tabId)` 可主动注销

#### 3.2 注册主页卡片

插件可以在主页添加自定义卡片：

```csharp
public void OnLoad(IPluginContext context)
{
    context.RegisterHomeCard(
        "my-card",                    // 卡片ID（在插件内唯一）
        "我的插件卡片",                // 卡片标题
        "这是一个示例卡片",            // 卡片描述
        "🌟",                          // 图标（可选，emoji或文本）
        "url:https://example.com",     // 命令ID（可选）
        null                           // 自定义数据（可选）
    );
}

public void OnUnload()
{
    _context?.UnregisterHomeCard("my-card");
}
```

**命令ID支持的格式**：
- `url:https://example.com` - 打开外部网页链接
- `navigate:multiplayer` - 跳转到启动器内部页面（支持的页面：`multiplayer`、`resources`、`accounts`、`versions`、`settings`、`more`）
- `command:{pluginId}.{commandId}` - 执行插件注册的自定义命令，见 [3.3](#33-自定义命令)
- 留空或null - 卡片不可点击（仅展示信息）

**示例**：
```csharp
// 打开外部链接
context.RegisterHomeCard(
    "wiki-card",
    "查看Wiki",
    "访问Minecraft Wiki",
    "📖",
    "url:https://zh.minecraft.wiki"
);

// 跳转到内部页面
context.RegisterHomeCard(
    "mods-card",
    "下载Mod",
    "浏览和下载Mod资源",
    "📦",
    "navigate:resources"
);

// 执行自定义命令
context.RegisterCommand("open-backup", OnOpenBackup);
context.RegisterHomeCard(
    "backup-card",
    "备份数据",
    "一键备份游戏存档",
    "💾",
    "command:backup-plugin.open-backup"
);

private void OnOpenBackup(object? payload)
{
    // 执行备份逻辑
    string dataDir = _context.PluginDataDirectory;
    // ...
}
```

**指定卡片默认尺寸**（重载）：

```csharp
context.RegisterHomeCard(
    "stats-card",                 // 卡片ID
    "服务器状态",                   // 卡片标题
    "查看服务器在线情况",            // 卡片描述
    "🌐",                          // 图标
    "command:my-plugin.check",     // 命令ID
    null,                          // 自定义数据
    HomeCardSize.Large             // 默认尺寸档位
);
```

尺寸档位 `HomeCardSize`（命名空间 `ObsMCLauncher.Core.Models`）：

| 档位 | 说明 |
| --- | --- |
| `Small` | 紧凑卡片 |
| `Medium` | 标准宽度（默认） |
| `Large` | 加宽，约两倍标准宽 |
| `Fill` | 占满整行 |

说明：
- 尺寸档位只是**默认值**，用户可以在"设置 → 主页自定义"中随意调整每张卡片的实际尺寸与位置
- 主页支持自定义布局：用户可以添加、删除、拖动卡片组件（账号选择、版本选择、启动按钮等操作区为固定结构，不参与自定义）
- 未指定尺寸的旧签名调用等同于 `Medium`

#### 3.3 自定义命令

插件可以注册自定义命令，供主页卡片或其他交互触发：

```csharp
public void OnLoad(IPluginContext context)
{
    // 注册命令
    context.RegisterCommand("open-backup", OnOpenBackup);
    context.RegisterCommand("check-update", OnCheckUpdate);

    // 在卡片中使用 command:{pluginId}.{commandId} 格式引用
    context.RegisterHomeCard(
        "backup-card",
        "备份数据",
        "一键备份游戏存档",
        "💾",
        "command:backup-plugin.open-backup"
    );
}

private void OnOpenBackup(object? payload)
{
    // payload 为卡片注册时的 Payload 参数
    _context?.ShowNotification("备份", "正在备份存档...", "info", 0);
}

private void OnCheckUpdate(object? payload)
{
    // 检查更新逻辑
}

public void OnUnload()
{
    // 命令会在插件卸载时自动清理，无需手动注销
    _context?.UnregisterHomeCard("backup-card");
}
```

**说明**：
- 命令ID在插件内唯一，系统会自动拼接为 `{pluginId}.{commandId}`
- 插件卸载/禁用时，所有命令自动清理
- 卡片使用 `command:{pluginId}.{commandId}` 格式引用命令
- `payload` 参数来自卡片的 `Payload` 属性

#### 3.4 UI 槽位

把自绘控件挂进启动器既有页面的预留位置。

> 引入版本：`1.1.1`（本小节全部槽位 API）

当前**保证有宿主容器**的槽位：

| slotId | 位置 |
|--------|------|
| `crash.dialog.actions` | 崩溃弹窗的按钮行 |
| `crash.dialog.analysis.after` | 崩溃弹窗里分析结论的下方 |
| `crash.page.analysis.after` | 「更多 → 崩溃分析」页分析详情下方 |
| `crash.page.toolbar` | 「更多 → 崩溃分析」页顶部工具栏 |

```csharp
using Avalonia.Controls;

public void OnLoad(IPluginContext context)
{
    var button = new Button { Content = "用我的插件分析" };
    button.Click += (_, _) => AnalyzeCurrent(context);

    // 注册进槽位；order 小的排前面
    context.AddSlotContent("crash.dialog.actions", "analyze-btn", button, order: -1);

    // 也可以拿到宿主容器自己增删（容器里同时有启动器控件和插件内容）
    if (context.GetSlotHost("crash.dialog.actions") is Panel host)
    {
        host.Children.Add(new TextBlock { Text = "插件已就绪" });
    }
}

public void OnUnload()
{
    // 卸载时清理：不清理的话会留下控件引用
    _context.ClearSlotContent("crash.dialog.actions");
}
```

说明：

- **slotId 是开放字符串**：不在上表里的 id 也能注册（记一条警告），但只有当该 id 的宿主出现时才会渲染。想完全自己决定挂在哪，请用 [3.5](#35-任意-ui-访问) 的 `GetUiRoot()`。
- 槽位内容的 `DataContext` 若为空，启动器会填一个 `PluginSlotContext`（`SlotId` / `CrashReportPath` / `VersionId`），插件据此知道"当前是哪份报告"；也可用 `GetActiveCrashContext()` 主动查询。
- 插件禁用 / 卸载时，启动器会自动清理其所有槽位内容。

#### 3.5 任意 UI 访问

> 引入版本：`1.1.1`（`GetUiRoot` / `TryFindControlByName` / `RunOnUiThread`）

> ⚠️ 这条路只在**主界面就绪之后**才走得通：`OnLoad` 里 `GetUiRoot()` 一定返回 `null`，
> 因为插件加载时主窗口还没创建。时机判断与完整写法见 [3.7 界面就绪时机](#37-界面就绪时机)。

**不需要启动器预先开槽位**——拿到 UI 根后，插件可以自己遍历视觉树、往任意容器增删控件、改任意控件属性：

```csharp
using Avalonia.Controls;
using Avalonia.VisualTree;

// 主窗口（Avalonia Window）；没有窗口时返回 null
if (_context.GetUiRoot() is Window root)
{
    // 按 x:Name 找控件（名字由启动器维护，比自己遍历稳一点）
    if (_context.TryFindControlByName("CrashDialogHeader") is TextBlock header)
    {
        header.Text = "插件改过的标题";
    }

    // 自己遍历：把某个按钮改成不可见
    var target = root.GetVisualDescendants()
                     .OfType<Button>()
                     .FirstOrDefault(b => b.Content is "打开游戏日志文件夹");
    if (target != null) target.IsVisible = false;
}

// 从别的线程操作 UI 时，用这个把回调调度到 UI 线程
_context.RunOnUiThread(() => MyUpdate());
```

风险与建议（这条路径是"完全自由"的，代价由插件承担）：

- 页面结构可能随版本变化，**找不到控件就跳过**，不要假设它一定存在；
- 改动启动器自己的控件（隐藏、改文案）会影响用户，请谨慎；
- 所有 UI 操作都要在 UI 线程执行（用 `RunOnUiThread`）；
- 插件卸载时不会自动撤销这类修改，请在 `OnUnload` 里还原。

#### 3.6 打开链接与页面跳转

> 引入版本：`1.1.0`（`OpenUrl` / `NavigateTo`）

```csharp
// 用系统默认浏览器打开链接（仅 http/https）
bool ok = _context.OpenUrl("https://example.com");

// 跳转到启动器内部页面：home / multiplayer / resources / accounts / versions / settings / more
_context.NavigateTo("resources");
```

> 卡片点击也能做到同样的事，用 `url:` / `navigate:` 命令 ID，见 [3.2](#32-注册主页卡片)。

#### 3.7 界面就绪时机

> 引入版本：`1.1.1`（`EventNames.UiReady` / `IsUiReady`）

插件是在 `MainWindowViewModel` 构造期间加载的，此时**主窗口还没创建、`desktop.MainWindow` 也没有赋值**。
所以 `OnLoad` 里调 `GetUiRoot()` / `TryFindControlByName()` 必然返回 `null`——这不是出错，只是时机没到。

启动器在主窗口打开、首页进入视觉树之后广播一次 `UiReady`，这时候动手才有效：

```csharp
using Avalonia.Controls;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Plugins.Events;

public void OnLoad(IPluginContext context)
{
    _context = context;

    if (context.IsUiReady)
    {
        // 加载/启用得很晚：主界面早就绪了，直接干活，不用等事件
        ApplyMyUiTweaks();
        return;
    }

    context.SubscribeEvent(IPluginContext.EventNames.UiReady, OnUiReady);
}

private void OnUiReady(object? eventData)
{
    if (eventData is not PluginUiReadyEventArgs args || args.Root is not Window) return;

    // 事件在 UI 线程广播，可以直接操作控件
    ApplyMyUiTweaks();
}

private void ApplyMyUiTweaks()
{
    if (_context.GetUiRoot() is not Window root) return;   // 兜底：没窗口就跳过
    // ...遍历视觉树、改控件
}
```

要点：

| 事项 | 说明 |
|------|------|
| 触发次数 | 每个进程**只广播一次**；页面来回切换、窗口重开都不会再触发 |
| 线程 | 在 **UI 线程**广播，处理器里可以直接操作控件 |
| 时机含义 | 主窗口已 `Show`、首页已导航并进入视觉树，所以能找到首页的控件 |
| 首次启动 | 先显示欢迎向导，**主窗口要等向导走完才出现**，`UiReady` 也在那时才触发 |
| `Root` 为 null | 只出现在无 UI 的宿主里（例如单元测试）；插件应原样视为"跳过" |
| 卸载还原 | `UiReady` 之后做的改动**不会自动回滚**，请在 `OnUnload` 里还原 |

> `UiReady` **只影响 [3.5 任意 UI 访问](#35-任意-ui-访问) 这条路**。
> [3.1 标签页](#31-注册标签页)、[3.2 主页卡片](#32-注册主页卡片)、[3.4 UI 槽位](#34-ui-槽位)
> 都是"先注册、后渲染"，启动器在页面出现时自己来拉，不受这个时机限制——在 `OnLoad` 里注册即可。
> 只有"我要自己去视觉树里找控件改"才需要等 `UiReady`。

### 4. 通知系统

插件可以显示、更新和关闭通知：

```csharp
public void OnLoad(IPluginContext context)
{
    // 显示简单通知（默认时长后自动关闭）
    context.ShowNotification("提示", "操作成功", "success");

    // 显示错误通知（5秒后关闭）
    context.ShowNotification("错误", "操作失败", "error", 5);

    // 显示进度通知（不自动关闭，需手动 CloseNotification）
    var notifId = context.ShowNotification("下载中", "正在下载...", "progress", 0);

    // 更新通知
    context.UpdateNotification(notifId, "下载中 50%", 50);

    // 关闭通知
    context.CloseNotification(notifId);
}
```

**通知类型**：
- `info` - 信息通知（蓝色）
- `success` - 成功通知（绿色）
- `warning` - 警告通知（黄色）
- `error` - 错误通知（红色）
- `progress` - 进度通知（带进度条）

**持续时间**（`durationSeconds`）：

| 取值 | 行为 |
|------|------|
| 不传 / `null` | 按类型取默认时长（进度类默认不自动关闭；其余约 3–5 秒，并尊重用户的通知设置） |
| 正数 | 指定秒数后自动关闭 |
| `0` 或负数 | **不自动关闭**，需显式 `CloseNotification` |

### 5. 游戏启动生命周期钩子

注册游戏启动生命周期钩子，在启动前/启动后/退出/崩溃时执行自定义逻辑。可在启动前修改 JVM/游戏参数，或拦截启动。

**方法签名**：

```csharp
// 同步版本（引入版本：1.0.0）
void RegisterGameLaunchHook(string hookId, GameLaunchPhase phase, Action<GameLaunchHookContext> handler);
void UnregisterGameLaunchHook(string hookId);

// 异步版本（引入版本：1.1.0）：回调需要执行耗时/网络操作时用异步版本，避免阻塞启动流程
void RegisterGameLaunchHookAsync(string hookId, GameLaunchPhase phase, Func<GameLaunchHookContext, Task> handler);
void UnregisterGameLaunchHookAsync(string hookId);
```

**参数**：

| 参数 | 类型 | 说明 |
|------|------|------|
| `hookId` | `string` | 钩子唯一标识（在插件内唯一） |
| `phase` | `GameLaunchPhase` | 触发阶段（见下表） |
| `handler` | `Action<GameLaunchHookContext>` / `Func<GameLaunchHookContext, Task>` | 回调函数，接收钩子上下文 |

**GameLaunchPhase 枚举**：

| 阶段 | 说明 | 可修改字段 |
|------|------|-----------|
| `BeforeLaunch` | 启动前（可拦截启动） | `CancelLaunch` / `ExtraJvmArguments` / `ExtraGameArguments` |
| `AfterLaunch` | 游戏进程已启动 | - |
| `OnExited` | 游戏进程退出 | `ExitCode` |
| `OnCrash` | 检测到崩溃 | `ExitCode` / `CrashReport` |

**GameLaunchHookContext 字段**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 启动的版本ID |
| `McVersion` | `string` | Minecraft 版本号 |
| `GameDirectory` | `string` | 游戏运行目录 |
| `JavaPath` | `string` | Java 可执行文件路径 |
| `ExitCode` | `int` | 进程退出码（仅 `OnExited` / `OnCrash` 有效；正常退出为 0） |
| `CrashReport` | `string?` | 崩溃报告内容（仅 `OnCrash` 有效，可能为 null） |
| `CancelLaunch` | `bool` | 设为 true 中止启动（仅 `BeforeLaunch` 有效） |
| `ExtraJvmArguments` | `List<string>` | 追加 JVM 参数（仅 `BeforeLaunch` 有效） |
| `ExtraGameArguments` | `List<string>` | 追加游戏参数（仅 `BeforeLaunch` 有效） |

**同步 vs 异步**：同步钩子会在启动流程中被阻塞等待，**回调里不要做网络请求、大量 IO 或 `.Wait()`**，
这类操作请改用 `RegisterGameLaunchHookAsync`。两者的其它规则（触发顺序、`CancelLaunch` 拦截、异常隔离）一致，
同步与异步钩子按 `{pluginId}.{hookId}` 字典序混合触发。

**触发顺序**：同一阶段有多个钩子时，按 `{pluginId}.{hookId}` 字典序触发。`BeforeLaunch` 阶段被某个钩子设为 `CancelLaunch = true` 后，后续 `BeforeLaunch` 钩子不再调用。

**异常处理**：单个钩子抛出异常不会影响其他钩子执行，异常由启动器统一记录。

**示例**：

```csharp
public void OnLoad(IPluginContext context)
{
    // 启动前追加 JVM 参数
    context.RegisterGameLaunchHook("add-jvm-args",
        GameLaunchPhase.BeforeLaunch, OnBeforeLaunch);

    // 启动后记录日志
    context.RegisterGameLaunchHook("log-launched",
        GameLaunchPhase.AfterLaunch, OnAfterLaunch);

    // 崩溃时上传报告（需要网络 → 异步钩子）
    context.RegisterGameLaunchHookAsync("upload-crash",
        GameLaunchPhase.OnCrash, OnCrashAsync);
}

private void OnBeforeLaunch(GameLaunchHookContext ctx)
{
    // 为低版本 Minecraft 强制使用 Java 8（演示用，实际应通过 JavaDetector）
    if (ctx.McVersion.StartsWith("1.12."))
    {
        ctx.ExtraJvmArguments.Add("-Djava.util.Arrays.useLegacyMergeSort=true");
    }

    // 危险操作：取消启动（需谨慎）
    // ctx.CancelLaunch = true;
}

private void OnAfterLaunch(GameLaunchHookContext ctx)
{
    _context?.LogMessage(PluginLogLevel.Info, $"游戏已启动: {ctx.VersionId}");
    _context?.LogMessage(PluginLogLevel.Debug, $"Java: {ctx.JavaPath}");
}

private async Task OnCrashAsync(GameLaunchHookContext ctx)
{
    _context?.LogMessage(PluginLogLevel.Error, $"游戏崩溃，退出码 {ctx.ExitCode}");

    // 需要确保拿到报告文件时，请改用 CrashDetected 事件，见「7. 崩溃系统」
    if (string.IsNullOrEmpty(ctx.CrashReport)) return;

    await UploadCrashReportAsync(ctx.VersionId, ctx.CrashReport);
}

public void OnUnload()
{
    // 钩子在插件卸载时自动清理，无需手动注销
    // 但如需动态卸载，可调用：
    // _context?.UnregisterGameLaunchHook("add-jvm-args");
    // _context?.UnregisterGameLaunchHookAsync("upload-crash");
}
```

#### 启动步骤（带进度）

钩子只负责时机，没有进度；如果插件想在启动遮罩的整体进度条上占一段，并在这段里持续上报百分比，
用启动步骤。适用于"更新模组"、"校验整合包配置"、"准备联机凭据"这类需要几秒到几十秒的准备动作。

**方法签名**：

```csharp
// 引入版本：1.1.3
void RegisterLaunchStep(PluginLaunchStep step);
void UnregisterLaunchStep(string stepId);
```

**PluginLaunchStep 字段**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `StepId` | `string` | 步骤标识，插件内唯一（启动器会自己加上 `{pluginId}.` 前缀） |
| `DisplayName` | `string` | 显示名称，出现在启动遮罩的状态行上 |
| `Weight` | `double` | 权重，默认 `1`；小于等于 0 按 `1` 处理。决定这一步在插件步骤区间里分到多少 |
| `ExecuteAsync` | `Func<PluginLaunchStepContext, Task>?` | 执行体；为空时这一步直接跳过 |

**PluginLaunchStepContext 字段与方法**：

| 成员 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 启动的版本ID |
| `McVersion` | `string` | Minecraft 版本号 |
| `GameDirectory` | `string` | 游戏运行目录 |
| `JavaPath` | `string` | Java 可执行文件路径 |
| `CancelLaunch` | `bool` | 设为 true 会停止执行剩余步骤并中止本次启动 |
| `ReportProgress(double percent, string? message = null)` | 方法 | 上报当前步骤的进度（0-100，越界会夹紧）；`message` 会显示在遮罩状态行 |
| `ReportStatus(string message)` | 方法 | 只更新状态文字，进度不动 |

**执行时机**：启动器完成游戏文件准备（完整性校验、补缺依赖、Java 与 natives、库文件、资源下载）之后，
构造启动参数、拉起进程之前。`BeforeLaunch` 钩子在启动步骤之后才触发。

**执行顺序**：所有插件步骤按 `{pluginId}.{stepId}` 字典序依次执行，与注册先后无关。

**进度如何显示**：插件步骤整体只占启动遮罩的 86%–96%（10 个百分点），多个步骤按 `Weight` 比例分配这 10 个点，
步骤内部再由 `ReportProgress` 的 0-100 换算。没有注册任何步骤时不占进度，直接跳到"准备启动参数"。

**异常与取消**：步骤抛异常记为该步骤失败，写日志后继续执行后续步骤，启动不会中断；
需要中止启动请显式设置 `ctx.CancelLaunch = true`。

**卸载清理**：插件卸载或禁用时，启动器会自动清掉该插件的全部步骤，正常情况下不需要手动注销。

**示例**：

```csharp
public void OnLoad(IPluginContext ctx)
{
    _context = ctx;

    ctx.RegisterLaunchStep(new PluginLaunchStep
    {
        StepId = "sync-config",
        DisplayName = "同步整合包配置",
        Weight = 2,
        ExecuteAsync = SyncConfigAsync
    });
}

private async Task SyncConfigAsync(PluginLaunchStepContext ctx)
{
    var files = CollectConfigFiles(ctx.GameDirectory);

    for (int i = 0; i < files.Count; i++)
    {
        await UploadAsync(files[i]);
        ctx.ReportProgress((i + 1) * 100.0 / files.Count, $"已同步 {i + 1}/{files.Count}");
    }
}

public void OnUnload()
{
    // 启动器会自动清理，这里只是演示手动注销
    _context?.UnregisterLaunchStep("sync-config");
}
```

### 6. 下载

将下载请求提交给启动器下载管理器统一调度，复用启动器的多线程下载、断点续传、SHA-1 校验能力。适用于插件更新自身资源、下载整合包、获取模组等场景。

**方法签名**：

```csharp
string RequestDownload(PluginDownloadRequest request);              // 引入版本：1.0.0
PluginDownloadTaskStatus? GetDownloadTaskStatus(string taskId);     // 引入版本：1.1.0

// 引入版本：1.1.1 —— 一次拿到全部任务（含启动器自己的任务），见 8. 查询下载任务
IReadOnlyList<PluginDownloadTaskStatus> GetDownloadTasks();
```

**PluginDownloadRequest 字段**：

| 字段 | 类型 | 必需 | 说明 |
|------|------|------|------|
| `Url` | `string` | ✅ | 下载 URL（**仅允许 http/https 协议**） |
| `FileName` | `string` | ✅ | 保存文件名（**禁含路径分隔符** `/` `\` `:`） |
| `TargetDirectory` | `string` | ✅ | 目标保存目录（启动器会校验是否在允许范围内） |
| `TaskName` | `string` | ⭕ | 任务显示名称（不传则使用 FileName） |
| `Sha1` | `string?` | ⭕ | SHA-1 校验值（提供时启动器会自动校验完整性） |
| `AutoStart` | `bool` | ⭕ | 是否立即开始下载，默认 `true`；`false` 表示仅创建任务 |

**返回值**：`string` - 下载任务ID；URL/文件名/目录非法或被拒绝时返回空字符串 `""`

**安全约束**：
- 仅允许 `http://` 和 `https://` 协议（拒绝 `file:///`、`ftp://`、`data:` 等）
- 文件名禁含路径分隔符，防止路径遍历攻击
- 目标目录需在启动器允许的范围内（一般为插件数据目录、游戏目录等）
- 回调异常时返回空字符串，不抛出异常

**查询任务状态 / 订阅进度**：

```csharp
public void OnLoad(IPluginContext context)
{
    // 下载插件资源到插件数据目录
    var dataDir = context.PluginDataDirectory;
    var resourcesDir = Path.Combine(dataDir, "resources");
    Directory.CreateDirectory(resourcesDir);

    var taskId = context.RequestDownload(new PluginDownloadRequest
    {
        Url = "https://example.com/plugin-assets/textures.zip",
        FileName = "textures.zip",
        TargetDirectory = resourcesDir,
        TaskName = "插件资源包",
        Sha1 = "a1b2c3d4e5f6...", // 可选，提供时自动校验
        AutoStart = true
    });

    if (string.IsNullOrEmpty(taskId))
    {
        context.LogMessage(PluginLogLevel.Error, "下载请求被拒绝");
        return;
    }

    context.LogMessage(PluginLogLevel.Info, $"下载任务已创建: {taskId}");

    // ① 订阅下载进度事件（推荐）
    context.SubscribeEvent(IPluginContext.EventNames.DownloadProgress, OnDownloadProgress);
}

private void OnDownloadProgress(object? eventData)
{
    if (eventData is DownloadProgressEventArgs args)
    {
        _context?.LogMessage(PluginLogLevel.Debug,
            $"[{args.TaskName}] {args.Progress:F1}% - {args.DownloadSpeed / 1024} KB/s");
    }
}

// ② 也可以按 taskId 主动轮询
var status = _context.GetDownloadTaskStatus(taskId);
if (status != null)
{
    // status.Status: Downloading / Paused / Completed / Failed / Cancelled（Paused 为 1.2.0+，仅单文件任务支持暂停）
    _context.LogMessage(PluginLogLevel.Info, $"{taskId} -> {status.Status} {status.Progress:F0}%");
}
```

**常见拒绝原因**：

| 原因 | 解决方案 |
|------|---------|
| URL 为空或非 http/https 协议 | 检查 URL 拼接，确保以 `http://` 或 `https://` 开头 |
| 文件名含 `/` `\` `:` | 仅传文件名，目录信息放到 `TargetDirectory` |
| 目标目录不在启动器允许范围 | 使用 `context.PluginDataDirectory` 或其子目录 |
| 下载管理器回调未注入 | 一般是启动器初始化未完成，稍后再试 |

### 7. 崩溃系统

> 引入版本：`1.1.1`（本章崩溃 API 与 `CrashDetected` 事件均为 `1.1.1` 起可用）

三个入口，按需选择：

| | `GameLaunchPhase.OnCrash` 钩子 | `EventNames.CrashDetected` 事件 | 崩溃数据 API |
|---|---|---|---|
| 触发时机 | 游戏进程一退出就触发 | 启动器**等过报告落盘**之后触发（约 1–3 秒） | 插件主动调用 |
| 报告路径 | `ctx.CrashReport`，**可能是 null**（报告还没写完） | `PluginCrashReportInfo.ReportFound` 明确告诉有没有找到 | `GetCrashReports()` 列出历史报告 |
| 适合 | 只想"知道游戏崩了" | 需要**拿到报告文件**才能干活 | 主动遍历/分析历史报告 |

```csharp
// ① 启动钩子：进程一退出就回调，ctx.CrashReport 是尽力查找的结果
_context.RegisterGameLaunchHookAsync("my-crash-hook", GameLaunchPhase.OnCrash, async ctx =>
{
    _context.LogMessage(PluginLogLevel.Warning, $"游戏崩溃，退出码 {ctx.ExitCode}");
    if (ctx.CrashReport != null) { /* 报告可能还没写完，这里只是尽力 */ }
});

// ② CrashDetected：报告落盘状态已确定
_context.SubscribeEvent(IPluginContext.EventNames.CrashDetected, data =>
{
    if (data is PluginCrashReportInfo info && info.ReportFound)
    {
        var text = _context.ReadCrashReportText(info.ReportPath);
        // 拿到内容后做你自己的处理
    }
});
```

**崩溃数据 API**（都在启动器内核中完成，无界面依赖、不会弹窗）：

```csharp
// 列出崩溃报告；传版本 ID 限定，传 null 查全部
IReadOnlyList<PluginCrashReportInfo> reports = _context.GetCrashReports();

// 用启动器内置规则引擎分析（同步、纯本地、无网络）
PluginCrashAnalysis? analysis = _context.AnalyzeCrashReport(reports[0].ReportPath);

// 读原文（默认脱敏、默认最多 20 万字符，上限 2,000,000）
string? text = _context.ReadCrashReportText(reports[0].ReportPath, maxChars: 100_000);

// 手动脱敏：发往外部服务前建议再过一遍
string safe = _context.SanitizeCrashReportText(text!);

// 取"用户当前正在看的崩溃上下文"（弹窗 / 崩溃分析页当前选中的报告）
PluginSlotContext? active = _context.GetActiveCrashContext();
```

**返回的数据（精简字段）**：

| 类型 | 字段 |
|------|------|
| `PluginCrashReportInfo` | `ReportPath`、`FileName`、`VersionId`、`Kind`（`Minecraft` / `JvmFatalError`）、`CreatedTime`、`SizeBytes`、`ReportFound`、`ExitCode` |
| `PluginCrashAnalysis` | `Headline`、`MinecraftVersion`、`LoaderInfo`、`JavaVersion`、`OperatingSystem`、`CrashTime`、`Description`、`ExceptionSummary`、`Causes`、`SuspectedMods`、`RawPreview` |
| `PluginCrashCause` | `Category`、`Title`、`Evidence`、`Suggestion`、`Confidence`（`High` / `Medium` / `Low`） |

注意：

- `ReadCrashReportText` 的 `sanitize` 默认 `true`，会抹掉用户名、`--accessToken`、用户目录路径等；**先脱敏再截断**，所以返回长度不会超过 `maxChars`。要原始内容请显式传 `sanitize: false`。
- 脱敏只处理"凭据 / 路径"这类**有明确模式**的字段，不会抹掉正文里任意出现的用户名。发给第三方前请自行检查。
- 报告文件可能已被用户删除，`ReadCrashReportText` / `AnalyzeCrashReport` 找不到文件时分别返回 `null`，请判空。
- 崩溃后启动器**总是**弹出询问是否分析的弹窗（没有开关），与插件的行为互不影响。

### 8. 日志与配置

本章包含日志写入、插件配置读写，以及一组只读查询 API（已安装版本、当前/全部账户、选中版本、
游戏运行状态、启动设置、版本运行目录、下载任务）。查询 API 全部只返回数据快照，不会改动启动器状态。

#### 日志写入

> 引入版本：`1.0.0`

将插件日志写入启动器统一日志系统，便于排查插件问题。日志与启动器自身日志同源，可在启动器的"开发控制台"或日志文件中查看。

**方法签名**：

```csharp
void LogMessage(PluginLogLevel level, string message);
```

**参数**：

| 参数 | 类型 | 说明 |
|------|------|------|
| `level` | `PluginLogLevel` | 日志级别：`Debug` / `Info` / `Warning` / `Error` |
| `message` | `string` | 日志消息内容（空字符串或 null 时不写入） |

**返回值**：无

**异常处理**：回调内部异常不会抛出到调用方，由启动器统一捕获记录。

**示例**：

```csharp
public void OnLoad(IPluginContext context)
{
    context.LogMessage(PluginLogLevel.Info, "插件已加载");

    try
    {
        // 业务逻辑
    }
    catch (Exception ex)
    {
        context.LogMessage(PluginLogLevel.Error, $"初始化失败: {ex.Message}");
    }
}
```

#### 插件配置读写

> 引入版本：`1.1.0`

配置存于插件数据目录下的 `config.json`（即 `<启动器基础目录>/OMCL/config/plugins/{插件ID}/config.json`）：

```csharp
public class MyConfig
{
    public string Name { get; set; } = "";
    public int Max { get; set; } = 10;
}

// 读取（文件不存在或解析失败时返回 default）
var cfg = _context.GetConfig<MyConfig>() ?? new MyConfig();

// 写入
_context.SaveConfig(new MyConfig { Name = "demo", Max = 20 });
```

#### 查询已安装版本

> 引入版本：`1.0.0`

获取启动器中已安装的 Minecraft 版本只读列表，用于插件展示版本信息、按版本执行操作（如备份、迁移、统计）。

```csharp
IReadOnlyList<PluginVersionInfo> GetInstalledVersions();
```

| 字段 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 版本ID（如 `1.20.1-Forge`） |
| `McVersion` | `string` | Minecraft 原版版本号（如 `1.20.1`） |
| `LoaderType` | `string` | 加载器类型：`vanilla` / `forge` / `fabric` / `quilt` / `neoforge` / `optifine` |
| `VersionDirectory` | `string` | 版本目录绝对路径 |
| `LastPlayed` | `DateTime?` | 最后游玩时间；从未游玩为 null |

**安全说明**：仅返回版本元数据，不包含任何账户、令牌、JVM 参数等敏感字段。回调异常或未注入时返回空列表。

```csharp
var versions = context.GetInstalledVersions();
context.LogMessage(PluginLogLevel.Info, $"共 {versions.Count} 个已安装版本");

// 仅备份 Forge 版本
foreach (var v in versions.Where(v => v.LoaderType == "forge"))
{
    BackupVersion(v.VersionDirectory);
}
```

#### 查询当前账户

> 引入版本：`1.0.0`

```csharp
PluginAccountInfo? GetCurrentAccount();
```

| 字段 | 类型 | 说明 |
|------|------|------|
| `AccountId` | `string` | 账户内部ID |
| `Username` | `string` | 用户名（离线模式为玩家自定义名，微软模式为 Xbox GT） |
| `AccountType` | `string` | 账户类型：`Offline` / `Microsoft` / `Yggdrasil` |
| `UUID` | `string` | Minecraft UUID（不带连字符的 32 位十六进制） |
| `IsDefault` | `bool` | 是否为默认账户 |

**安全说明**：**不返回任何令牌字段**（不含 Access Token / Xbox Live Token / Minecraft Services Token）。如需发起微软 API 请求，请让用户自行授权。

```csharp
var account = context.GetCurrentAccount();
if (account == null)
{
    context.LogMessage(PluginLogLevel.Warning, "未选中账户");
    return;
}

context.LogMessage(PluginLogLevel.Info, $"当前账户: {account.Username} ({account.AccountType})");
```

以上查询 API 都是「随时可问」的主动查询，配合第 2 章的事件使用效果最好：
`VersionSelected` / `AccountChanged` 负责通知"变了"，查询 API 负责"现在是什么"。

#### 查询选中版本

> 引入版本：`1.1.1`

返回用户在主页/下载页当前选中的版本（与 `GetInstalledVersions` 的元素结构相同）。

```csharp
PluginVersionInfo? GetSelectedVersion();
```

| 情况 | 返回值 |
|------|--------|
| 用户已选中某个已安装版本 | 该版本的 `PluginVersionInfo` |
| 未选中任何版本 | `null` |
| 选中的版本目录/JSON 已不存在 | `null` |

**实现说明**：直读配置与单个版本的 JSON，不会扫描整个版本目录，因此可以在事件回调里放心调用。
`LastPlayed` 取自版本目录的最后访问时间。

```csharp
// 用户切换版本时立刻拿到完整信息
context.SubscribeEvent(IPluginContext.EventNames.VersionSelected, _ =>
{
    var selected = context.GetSelectedVersion();
    if (selected != null)
    {
        context.LogMessage(PluginLogLevel.Info,
            $"当前选中：{selected.VersionId}（MC {selected.McVersion} / {selected.LoaderType}）");
        context.LogMessage(PluginLogLevel.Info, $"运行目录：{context.GetVersionRunDirectory(selected.VersionId)}");
    }
});
```

#### 查询全部账户

> 引入版本：`1.1.1`

```csharp
IReadOnlyList<PluginAccountInfo> GetAccounts();
```

返回启动器中保存的所有账户（元素结构与 `GetCurrentAccount()` 相同）。

**安全说明**：与 `GetCurrentAccount()` 一样**不包含任何令牌字段**。取不到时返回空列表。

```csharp
var accounts = context.GetAccounts();
var defaultAccount = accounts.FirstOrDefault(a => a.IsDefault);
context.LogMessage(PluginLogLevel.Info, $"共 {accounts.Count} 个账户，默认：{defaultAccount?.Username ?? "无"}");
```

#### 查询游戏运行状态

> 引入版本：`1.1.1`

```csharp
PluginGameStatus GetGameStatus();
```

| 字段 | 类型 | 说明 |
|------|------|------|
| `IsRunning` | `bool` | 游戏进程是否正在运行 |
| `VersionId` | `string` | 运行中的版本ID；未运行时为空字符串 |
| `McVersion` | `string` | 运行中的 Minecraft 版本号；未运行时为空字符串 |
| `ProcessId` | `int` | 游戏进程 PID；未运行时为 0 |
| `StartedAt` | `DateTime?` | 进程启动时间；未运行时为 null |

**说明**：启动器在每次查询时都会用 `HasExited` 复核一次进程状态，游戏已退出（即使启动器没收到退出回调）时会自动返回未运行。
仅限**当前启动器启动的**游戏进程；用户手动打开的其他实例看不到。

```csharp
var status = context.GetGameStatus();
if (status.IsRunning)
{
    context.LogMessage(PluginLogLevel.Info, $"游戏运行中：{status.VersionId}（PID {status.ProcessId}）");
}
```

#### 查询启动设置

> 引入版本：`1.1.1`

```csharp
PluginLaunchSettings GetLaunchSettings();
```

| 字段 | 类型 | 说明 |
|------|------|------|
| `MaxMemoryMb` / `MinMemoryMb` | `int` | 全局最大/最小内存（MB） |
| `JvmArguments` | `string` | 用户填写的附加 JVM 参数（原始字符串，未拆分） |
| `JavaPath` | `string` | 实际会使用的 Java 路径（已按"自动选择/手动指定"解析） |
| `GameDirectory` | `string` | 当前游戏目录 |
| `CloseAfterLaunch` | `bool` | 是否"启动后关闭启动器" |

**说明**：这是**只读**快照，插件无法通过 API 修改启动设置——需要改设置时请引导用户去设置页。
另外这里返回的是全局设置，不含版本级覆盖（版本级内存/JVM 参数存在版本目录的 `OMCL/init.json` 中）。

```csharp
var settings = context.GetLaunchSettings();
context.LogMessage(PluginLogLevel.Info, $"内存 {settings.MinMemoryMb}-{settings.MaxMemoryMb} MB，Java：{settings.JavaPath}");
```

#### 查询版本运行目录

> 引入版本：`1.1.1`

```csharp
string GetVersionRunDirectory(string versionId);
```

按该版本的隔离设置（版本级 `OMCL/init.json` 中的隔离开关 + 全局游戏目录类型）返回其运行目录：

| 情况 | 返回路径 |
|------|---------|
| 该版本启用了版本隔离（或全局设置为版本文件夹模式） | `<游戏目录>/versions/<版本ID>` |
| 未启用隔离 | `<游戏目录>`（`.minecraft` 根目录） |
| `versionId` 为空 | 空字符串 |

插件读写该版本的 `mods` / `saves` / `screenshots` 等目录时，请用这个结果拼路径，不要自己假设隔离设置：

```csharp
var runDir = context.GetVersionRunDirectory("1.20.1-Forge");
var modsDir = Path.Combine(runDir, "mods");
```

#### 查询选中版本的模组 / 存档 / 材质包 / 光影包

> 引入版本：`1.1.2`

上面四个 API 都针对**用户当前选中的版本**，按该版本的隔离设置解析运行目录，再去读取对应的子目录。
不需要传版本 ID；未选中版本或版本已被删除时一律返回**空列表**（不抛异常）。

```csharp
IReadOnlyList<PluginModInfo> GetMods();                    // <运行目录>/mods
IReadOnlyList<PluginWorldInfo> GetWorlds();                // <运行目录>/saves
IReadOnlyList<PluginResourcePackInfo> GetResourcePacks();  // <运行目录>/resourcepacks
IReadOnlyList<PluginShaderPackInfo> GetShaderPacks();      // <运行目录>/shaderpacks
```

**PluginModInfo**（模组）：

| 字段 | 类型 | 说明 |
|------|------|------|
| `ModId` | `string` | 模组 ID（读自 `fabric.mod.json` / `mods.toml` 等）；解析不到时为空 |
| `Name` | `string` | 显示名称；解析不到时退回文件名 |
| `Version` | `string` | 模组版本；解析不到时为空 |
| `Loader` | `string` | 加载器标识（如 `Fabric` / `Forge`）；模组没写时用所属版本的加载器 |
| `FileName` / `FilePath` | `string` | 文件名 / 完整路径（禁用的是 `.jar.disabled`） |
| `SizeBytes` | `long` | 文件大小 |
| `IsEnabled` | `bool` | 是否启用 |
| `IconPath` | `string?` | 图标缓存路径；没有图标时为 null |

**PluginWorldInfo**（存档，即「世界」）：

| 字段 | 类型 | 说明 |
|------|------|------|
| `Name` | `string` | 存档文件夹名 |
| `Path` | `string` | 存档文件夹完整路径 |
| `GameVersion` | `string` | 存档里的游戏版本（读自 `level.dat`）；解析不到时为空 |
| `SizeBytes` | `long` | 递归统计的占用空间 |
| `CreationTime` / `LastModified` | `DateTime` | 创建时间 / 最后修改时间 |
| `IconPath` | `string?` | 存档自带的 `icon.png`；没有时为 null |

**PluginResourcePackInfo**（材质包）与 **PluginShaderPackInfo**（光影包）字段一致：

| 字段 | 类型 | 说明 |
|------|------|------|
| `Name` | `string` | 启用时是去掉扩展名的文件名，禁用时是完整文件名（含 `.disabled`） |
| `FileName` / `FilePath` | `string` | 文件名 / 完整路径 |
| `SizeBytes` | `long` | 文件大小 |
| `IsEnabled` | `bool` | 是否启用（未被 `.disabled` 后缀禁用） |
| `IconPath` | `string?` | 图标缓存路径；没有图标时为 null |

**说明**：

- 都是**只读快照**，只有 `IsEnabled` 反映当前文件状态，插件改不了启用状态；要改请引导用户到版本页操作。
- 模组会复用启动器的扫描缓存，源文件没变就完全不解压；材质包/光影包图标也走启动器同一套缓存目录，
  所以反复调用不会重复解压。但**首次调用仍是同步 IO**（模组扫描可能解压 jar、存档要递归算大小），
  请不要在 UI 线程直接调用，建议 `await Task.Run(() => context.GetMods())`。

```csharp
var mods = await Task.Run(() => context.GetMods());
foreach (var mod in mods.Where(m => !m.IsEnabled))
{
    context.LogMessage(PluginLogLevel.Info, $"被禁用的模组：{mod.Name}（{mod.FileName}）");
}

var worlds = await Task.Run(() => context.GetWorlds());
context.LogMessage(PluginLogLevel.Info, $"共 {worlds.Count} 个存档，总占用 {worlds.Sum(w => w.SizeBytes) / 1024 / 1024} MB");
```

#### 查询下载任务

> 引入版本：`1.1.1`

```csharp
IReadOnlyList<PluginDownloadTaskStatus> GetDownloadTasks();
```

返回启动器当前全部下载任务的只读快照（含启动器自己的任务，不限于插件提交的）。任务不存在时用
`GetDownloadTaskStatus(taskId)` 单独查询，返回 null。

| 字段 | 类型 | 说明 |
|------|------|------|
| `TaskId` | `string` | 任务ID |
| `TaskName` | `string` | 任务显示名称（`1.1.1+`） |
| `TaskType` | `string` | 任务类型：`Version` / `Assets` / `Mod` / `Resource` 等（`1.1.1+`） |
| `Status` | `string` | `Downloading` / `Paused`（`1.2.0+`）/ `Completed` / `Failed` / `Cancelled`；未知为 `Unknown` |
| `Progress` | `double` | 进度（0-100） |
| `StatusMessage` | `string?` | 状态消息（失败时通常为错误信息） |

```csharp
foreach (var task in context.GetDownloadTasks().Where(t => t.Status == "Downloading"))
{
    context.LogMessage(PluginLogLevel.Info, $"{task.TaskName}：{task.Progress:F1}%");
}
```

> `Paused` 只读状态（`1.2.0+`）：资源、Mod、Mod 更新、插件下载等单文件任务被用户暂停时状态为 `Paused`，同时会收到一条 `DownloadProgress` 事件（`Status = Paused`），继续时再收到 `Status = Downloading`。批量任务（版本安装、整合包安装等）不支持暂停；插件不能控制暂停 / 继续，只能查询状态。

#### 查询网络代理设置

> 引入版本：`1.2.0`

```csharp
PluginProxySettings GetProxySettings();
```

返回启动器当前的代理设置（只读快照，不含任何凭据）。这些设置只影响启动器自身的请求（下载、资源查询、Mod 更新、插件市场、启动器更新等），游戏进程内联机不走启动器代理。

| 属性 | 类型 | 说明 |
|------|------|------|
| `Mode` | `string` | `System`（跟随系统）/ `Direct`（不使用代理）/ `Custom`（自定义） |
| `Type` | `string` | `Http` 或 `Socks5`（`Mode` 不是 Custom 时也返回已保存的类型） |
| `Host` | `string` | 自定义代理主机（`Mode` 不是 Custom 时也返回已保存的值） |
| `Port` | `int` | 自定义代理端口 |

```csharp
var proxy = context.GetProxySettings();
context.LogMessage(PluginLogLevel.Info,
    proxy.Mode == "Custom" ? $"当前走 {proxy.Type} 代理 {proxy.Host}:{proxy.Port}" : $"代理模式：{proxy.Mode}");
```

#### 查询版本启动参数预设

> 引入版本：`1.2.0`

```csharp
PluginLaunchOptions? GetLaunchOptions(string versionId);
```

返回指定版本实例在「版本设置 → 启动参数」里保存的预设（只读快照，来自该版本目录的 `OMCL/init.json`）；`versionId` 为空或版本不存在时返回 `null`。

| 属性 | 类型 | 说明 |
|------|------|------|
| `QuickPlayMode` | `string` | `none`（停留在主菜单）/ `server`（直接连接服务器）/ `world`（直接进入存档） |
| `ServerAddress` / `ServerPort` | `string` / `int` | 直接连接服务器的地址与端口（默认 25565） |
| `WorldName` | `string` | 直接进入的存档文件夹名 |
| `WindowMode` | `string` | `default` / `fullscreen` / `custom` |
| `Width` / `Height` | `int?` | 自定义窗口分辨率（`WindowMode = custom` 时有值） |
| `ExtraGameArguments` | `string` | 附加游戏参数（原始字符串） |

> 这些预设只在该实例启动时追加到游戏参数末尾。实际跳过规则由启动器处理：直接进入存档需要 Minecraft 1.20+、存档不存在会跳过、与服务器收藏的「启动并连接」同时存在时以服务器收藏为准、附加参数先于可视化选项追加。插件不能修改这些预设。

---

### 9. Mod 更新

> 引入版本：`1.2.0`

选中版本的 `mods` 目录里有可更新的 Mod 时，可以先检查再逐个更新。查询逻辑与界面上「资源管理 → Mod → 检查更新」完全一致：
先用 SHA-1 反查 Modrinth（优先）、用指纹反查 CurseForge（兜底），再按当前实例的 Minecraft 版本与加载器挑选最新的兼容版本。

#### 检查更新

```csharp
Task<IReadOnlyList<PluginModUpdateInfo>> CheckModUpdatesAsync(
    bool includePrerelease = false,
    CancellationToken cancellationToken = default);
```

- 只返回**有可更新版本**的条目；未选中版本、没有可更新项或检查失败时返回空列表。
- 检查完成会广播 `ModUpdatesChecked` 事件（即使没有可更新项）。
- `includePrerelease` 为 `false` 时只选正式版；为 `true` 时 Beta / Alpha 也作为候选。
- 会联网，**请勿在 UI 线程调用**。

**PluginModUpdateInfo 属性**：

| 属性 | 类型 | 说明 |
|------|------|------|
| `FileName` | `string` | mods 目录里的文件名（当前禁用时带 `.disabled` 后缀） |
| `ModId` | `string` | 模组 ID（来自元数据，可能为空） |
| `Name` | `string` | 显示名称 |
| `CurrentVersion` | `string` | 本地版本号（元数据） |
| `LatestVersion` | `string` | 远端最新兼容版本 |
| `Source` | `string` | `Modrinth` 或 `CurseForge` |
| `PageUrl` | `string` | 远端项目页面地址 |
| `Changelog` | `string` | 更新说明（目前仅 Modrinth 提供） |
| `IsEnabled` | `bool` | 当前是否启用（未被 `.disabled` 后缀禁用） |

#### 更新指定 Mod

```csharp
Task<PluginModUpdateResult?> UpdateModAsync(
    string fileName,
    bool includePrerelease = false,
    CancellationToken cancellationToken = default);
```

- 内部会先检查更新，再把 `fileName` 对应的 Mod 替换为新版本。`fileName` 就是 `GetMods()` 返回的 `FileName`（含 `.disabled` 后缀）。
- 旧文件自动备份到 `OMCL/backup/mods/<版本名>/<时间戳>/`（每个实例保留最近 5 次）；下载后会校验 SHA-1（远端提供时），写入失败会自动恢复旧文件。
- 原来处于禁用状态的 Mod，更新后仍保持禁用（文件名保留 `.disabled`）。
- 没有可用更新时返回 `null`；有结果时无论成功失败都会广播 `ModUpdated` 事件，并返回 `PluginModUpdateResult`：
  `Success` / `FileName`（更新前）/ `NewFileName`（更新后）/ `OldVersion` / `NewVersion` / `Source` / `ErrorMessage`。
- 会联网并修改磁盘文件，**请勿在 UI 线程调用**。

#### 事件负载

**ModUpdatesChecked**（`PluginModUpdatesCheckedEventArgs`）：

| 属性 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 被检查的实例版本名 |
| `IncludePrerelease` | `bool` | 本次是否包含测试版 |
| `TotalMods` | `int` | 参与检查的 Mod 总数 |
| `UpdateCount` | `int` | 可更新数量 |
| `UnrecognizedCount` | `int` | Modrinth / CurseForge 都查不到来源的数量 |
| `FailedCount` | `int` | 查询失败的数量 |
| `Updates` | `List<PluginModUpdateInfo>` | 可更新项 |

**ModUpdated**（`PluginModUpdatedEventArgs`）：

| 属性 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 实例版本名 |
| `FileName` | `string` | 更新前的文件名 |
| `ModId` / `ModName` | `string` | 模组 ID / 显示名称 |
| `OldVersion` / `NewVersion` | `string` | 更新前版本号 / 更新后版本号 |
| `Source` | `string` | `Modrinth` 或 `CurseForge` |
| `Success` | `bool` | 是否更新成功 |
| `ErrorMessage` | `string?` | 失败原因 |

单个更新触发一次；界面上的「全部更新」会为每个 Mod 各触发一次。事件回调在触发操作的线程上执行——界面操作时是 UI 线程，插件自己后台调用时是后台线程；要在事件里改界面，请先 `context.RunOnUiThread(...)`。

#### 示例：检查可更新项并更新前三个

```csharp
context.SubscribeEvent(IPluginContext.EventNames.ModUpdatesChecked, data =>
{
    if (data is not PluginModUpdatesCheckedEventArgs e) return;
    context.LogMessage(PluginLogLevel.Info, $"共 {e.TotalMods} 个 Mod，{e.UpdateCount} 个可更新");
});

context.SubscribeEvent(IPluginContext.EventNames.ModUpdated, data =>
{
    if (data is not PluginModUpdatedEventArgs e) return;
    context.LogMessage(PluginLogLevel.Info,
        e.Success ? $"{e.ModName} 已更新到 {e.NewVersion}" : $"{e.ModName} 更新失败：{e.ErrorMessage}");
});

var updates = await context.CheckModUpdatesAsync();
foreach (var update in updates.Take(3))
{
    var result = await context.UpdateModAsync(update.FileName);
    if (result is { Success: true })
        context.ShowNotification("Mod 已更新", $"{update.Name} → {result.NewVersion}", "success");
}
```

---

### 10. 存档备份

> 引入版本：`1.2.0`

选中版本的存档支持备份与还原。备份保存在 `OMCL/backup/saves/<版本名>/<存档名>/<时间戳>.zip`，每个存档保留最近 5 份；备份内容就是存档文件夹（跳过 `session.lock`），还原时要求压缩包里有 `level.dat`。

#### 列出备份

```csharp
IReadOnlyList<PluginWorldBackupInfo> GetWorldBackups(string worldName);
```

按时间倒序返回；未选中版本或没有备份时返回空列表。`worldName` 就是 `GetWorlds()` 返回的 `Name`（存档文件夹名）。

**PluginWorldBackupInfo 属性**：

| 属性 | 类型 | 说明 |
|------|------|------|
| `FileName` | `string` | 备份文件名（不含目录）；还原时传给 `RestoreWorldBackupAsync` |
| `FilePath` | `string` | 备份文件完整路径 |
| `VersionId` | `string` | 所属实例版本名 |
| `WorldName` | `string` | 存档文件夹名 |
| `CreatedAt` | `DateTime` | 备份时间 |
| `SizeBytes` | `long` | 备份文件大小 |

#### 创建备份

```csharp
Task<PluginWorldBackupResult?> BackupWorldAsync(string worldName, CancellationToken cancellationToken = default);
```

- 未选中版本或存档不存在时返回 `null`（不广播事件）。
- 有结果时无论成功失败都会广播 `WorldBackupCreated` 事件。
- 与界面上的「备份」走同一套流程：超过 5 份自动清理最旧的；禁用的 `.omcl-*` 临时目录不会纳入。

#### 用备份还原

```csharp
Task<PluginWorldBackupResult?> RestoreWorldBackupAsync(
    string worldName,
    string backupFileName,
    CancellationToken cancellationToken = default);
```

- `backupFileName` 只能是 `GetWorldBackups` 返回的 `FileName`（不能带路径）；找不到时返回 `null`。
- 还原前会自动把当前存档再备份一份（占用一次保留名额）；游戏正在运行时会失败，`ErrorMessage` 说明原因。
- 无论成功失败都会广播 `WorldBackupRestored` 事件。
- 会修改磁盘上的存档，请勿在 UI 线程调用。

**PluginWorldBackupResult 属性**：

| 属性 | 类型 | 说明 |
|------|------|------|
| `Success` | `bool` | 是否成功 |
| `ErrorMessage` | `string?` | 失败原因 |
| `WorldName` | `string` | 涉及的存档名 |
| `Backup` | `PluginWorldBackupInfo?` | 创建备份成功时新生成的那份备份；其它情况为 null |

#### 事件负载

**WorldBackupCreated**（`PluginWorldBackupCreatedEventArgs`）：

| 属性 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 实例版本名 |
| `WorldName` | `string` | 存档名 |
| `BackupFileName` / `BackupPath` | `string` | 新备份的文件名 / 完整路径（失败时为空） |
| `SizeBytes` | `long` | 备份大小（失败时为 0） |
| `CreatedAt` | `DateTime` | 备份时间 |
| `Success` | `bool` | 是否成功 |
| `ErrorMessage` | `string?` | 失败原因 |

**WorldBackupRestored**（`PluginWorldBackupRestoredEventArgs`）：

| 属性 | 类型 | 说明 |
|------|------|------|
| `VersionId` | `string` | 实例版本名 |
| `WorldName` | `string` | 存档名 |
| `BackupFileName` | `string` | 被还原的备份文件名 |
| `Success` | `bool` | 是否成功 |
| `ErrorMessage` | `string?` | 失败原因 |

> 设置里开启「退出游戏后自动备份存档」（默认关闭）后，退出游戏时对本次有改动的存档自动备份也会广播 `WorldBackupCreated`。

#### 示例：备份并还原一个存档

```csharp
context.SubscribeEvent(IPluginContext.EventNames.WorldBackupRestored, data =>
{
    if (data is not PluginWorldBackupRestoredEventArgs e) return;
    context.LogMessage(PluginLogLevel.Info,
        e.Success ? $"{e.WorldName} 已还原到 {e.BackupFileName}" : $"还原失败：{e.ErrorMessage}");
});

var world = context.GetWorlds().FirstOrDefault(w => w.Name == "主生存档");
if (world != null)
{
    var backup = await context.BackupWorldAsync(world.Name);
    if (backup is { Success: true, Backup: not null })
        context.LogMessage(PluginLogLevel.Info, $"已备份：{backup.Backup.FileName}");

    var latest = context.GetWorldBackups(world.Name).FirstOrDefault();
    if (latest != null)
    {
        var restored = await context.RestoreWorldBackupAsync(world.Name, latest.FileName);
        context.LogMessage(PluginLogLevel.Info,
            restored?.Success == true ? "还原成功" : restored?.ErrorMessage ?? "未找到备份");
    }
}
```

---

### 11. 实例克隆与重命名

> 引入版本：`1.2.0`

用 `CloneVersionAsync` / `RenameVersionAsync` 可以程序化地克隆或重命名已安装实例。界面版本行上的「克隆 / 重命名」与插件调用共用同一套逻辑。

#### 克隆实例

```csharp
Task<PluginVersionOperationResult> CloneVersionAsync(
    string versionId,
    string newVersionName,
    bool includeRunData = false,
    CancellationToken cancellationToken = default);
```

- `versionId` 是版本文件夹名（与 `GetInstalledVersions()` 的 `VersionId` 一致）；`newVersionName` 是新版本名（非空、不含路径字符、不能与已有版本重名、不能与原名称相同）。
- 默认只复制版本本体（JSON / JAR 等）；若源版本开启了版本隔离且 `includeRunData = true`，会连同 mods / saves / 材质包 / 光影 / 配置一起复制（跳过 `session.lock`）。
- 新实例继承原版本的分组与版本设置（`OMCL/init.json`）；**不会**切换当前选中版本。
- 正在运行的版本会被拒绝；来源不存在、名称非法、重名、取消（`ErrorMessage` 为「已取消」）等都以 `Success = false` 返回，并清理未完成的克隆目录。

#### 重命名实例

```csharp
Task<PluginVersionOperationResult> RenameVersionAsync(
    string versionId,
    string newVersionName,
    CancellationToken cancellationToken = default);
```

- 同步重命名版本文件夹、`<名称>.json` / `<名称>.jar` 文件与 JSON 里的 `id`，并更新配置里的选中版本、分组映射与遗留隔离列表；失败自动回滚。
- 以下情况拒绝：版本不存在、正在运行、新名称非法 / 重名 / 与原名称相同、**有其他版本 `inheritsFrom` 指向它**（重命名会导致那些版本无法启动）。
- 若改的是当前选中版本，会同步更新配置并额外广播 `VersionSelected`。

**PluginVersionOperationResult 属性**：

| 属性 | 类型 | 说明 |
|------|------|------|
| `Success` | `bool` | 是否成功 |
| `ErrorMessage` | `string?` | 失败原因 |
| `SourceVersionId` | `string` | 操作前的版本名 |
| `NewVersionId` | `string` | 操作后的版本名 |
| `SelectedVersionChanged` | `bool` | 重命名时是否同步改了当前选中的版本 |

#### 事件负载

`VersionCloned` 与 `VersionRenamed` 共用 `PluginVersionChangedEventArgs`：

| 属性 | 类型 | 说明 |
|------|------|------|
| `Operation` | `string` | `Clone` 或 `Rename` |
| `SourceVersionId` / `NewVersionId` | `string` | 操作前后的版本名 |
| `Success` | `bool` | 是否成功 |
| `ErrorMessage` | `string?` | 失败原因 |

界面上的版本行「克隆 / 重命名」与插件调用这两个方法都会触发对应事件（成功与失败都会触发，包括校验失败）。

#### 示例：克隆选中版本并改名

```csharp
var source = context.GetSelectedVersion();
if (source != null)
{
    var clone = await context.CloneVersionAsync(source.VersionId, $"{source.VersionId}-copy");
    if (clone.Success)
        context.LogMessage(PluginLogLevel.Info, $"已克隆为 {clone.NewVersionId}");
    else
        context.LogMessage(PluginLogLevel.Warn, $"克隆失败：{clone.ErrorMessage}");

    if (clone.Success)
    {
        var rename = await context.RenameVersionAsync(clone.NewVersionId, "My Instance");
        context.ShowNotification("版本操作",
            rename.Success ? $"已重命名为 {rename.NewVersionId}" : rename.ErrorMessage ?? "重命名失败",
            rename.Success ? "success" : "error");
    }
}
```

---

### 12. 游戏时长统计

> 引入版本：`1.2.0`

启动器会在本地记录每次游戏的游玩时长（`OMCL/stats/playtime.json`，不上传、不联网）。

#### 查询整体统计

```csharp
PluginPlayStatsSummary GetPlayStats();
```

**PluginPlayStatsSummary 属性**：

| 属性 | 类型 | 说明 |
|------|------|------|
| `TotalSeconds` | `long` | 累计游玩秒数（全部版本） |
| `TotalLaunches` | `int` | 累计启动次数 |
| `LastPlayedAt` | `DateTime?` | 最近一次游玩的结束时间；没有记录时为 null |
| `LastVersionId` | `string?` | 最近游玩的版本；没有记录时为 null |
| `Versions` | `List<PluginVersionPlayStats>` | 各版本累计，按累计时长从高到低（包含已删除版本） |

**PluginVersionPlayStats 属性**：`VersionId`、`TotalSeconds`、`LaunchCount`、`LastPlayedAt`。

#### 查询最近游玩记录

```csharp
IReadOnlyList<PluginPlaySessionInfo> GetPlaySessions(string? versionId = null, int limit = 0);
```

- 按开始时间倒序；`versionId` 传 null 表示全部版本；`limit <= 0` 表示不限。
- 每条 `PluginPlaySessionInfo`：`VersionId`、`StartedAt`、`DurationSeconds`、`ExitCode`、`IsEstimated`。
- 正常退出与崩溃退出都会记录（崩溃时 `ExitCode` 非 0）；启动后立即失败（进程没真正跑起来）不会产生记录。
- 开启「游戏启动后关闭启动器」时启动器提前退出，下一次启动启动器会补结算：结束时间优先取 `logs/latest.log` 的最后写入时间，否则按当前时间估算，此时 `IsEstimated = true`。

#### 事件负载

`GameSessionRecorded`（`PluginPlaySessionInfo`）：每新增一条游玩记录触发一次（正常退出、崩溃退出、下一次启动补结算都会触发）。

```csharp
context.SubscribeEvent(IPluginContext.EventNames.GameSessionRecorded, data =>
{
    if (data is not PluginPlaySessionInfo s) return;
    context.LogMessage(PluginLogLevel.Info, $"本次游玩 {s.VersionId}：{s.DurationSeconds / 60} 分钟（退出码 {s.ExitCode}）");
});

var stats = context.GetPlayStats();
context.LogMessage(PluginLogLevel.Info, $"累计游玩 {stats.TotalSeconds / 3600} 小时，共启动 {stats.TotalLaunches} 次");

foreach (var session in context.GetPlaySessions(limit: 5))
    context.LogMessage(PluginLogLevel.Info, $"{session.StartedAt:yyyy-MM-dd HH:mm} · {session.VersionId} · {session.DurationSeconds}s");
```

> 统计在用户本地产生，插件只能查询，不能修改或清空（清空入口在主页「游戏时长」组件）。

---

## 💻 开发流程

### 1. 创建项目

```bash
dotnet new classlib -n YourPlugin -f net10.0

cd YourPlugin

dotnet add reference path/to/ObsMCLauncher.Core.dll
```

### 2. 项目文件配置

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="path\to\ObsMCLauncher.Core.csproj" />
  </ItemGroup>
</Project>
```

用到 UI 扩展（[3. UI 扩展](#3-ui-扩展)）时再加 Avalonia 包引用。

### 3. 实现插件接口

创建 `Plugin.cs`：

```csharp
using ObsMCLauncher.Core.Plugins;
using System;
using System.IO;

namespace YourPlugin
{
    public class Plugin : ILauncherPlugin
    {
        public string Id => "your-plugin-id";
        public string Name => "Your Plugin Name";
        public string Version => "1.0.0";
        public string Author => "Your Name";
        public string Description => "A brief description of your plugin.";

        private IPluginContext? _context;

        public void OnLoad(IPluginContext context)
        {
            _context = context;

            context.LogMessage(PluginLogLevel.Info, $"[{Name}] 插件已加载");

            // 推荐用 EventNames 常量，避免拼写错误
            context.SubscribeEvent(IPluginContext.EventNames.GameLaunched, OnGameLaunched);

            context.RegisterHomeCard(
                "example-card",
                "示例卡片",
                "这是一个插件卡片示例",
                "🌟"
            );
        }

        public void OnUnload()
        {
            _context?.UnregisterHomeCard("example-card");
            _context?.LogMessage(PluginLogLevel.Info, $"[{Name}] 插件已卸载");
        }

        public void OnShutdown()
        {
            // 用配置 API 落盘，省得自己拼路径
            _context?.SaveConfig(new { LastExit = DateTime.Now });
        }

        private void OnGameLaunched(object? eventData)
        {
            _context?.LogMessage(PluginLogLevel.Debug, $"[{Name}] 游戏已启动: {eventData}");
        }
    }
}
```

### 4. 创建 plugin.json

字段名与格式见 [插件结构 › plugin.json 格式](#pluginjson-格式)，复制到插件项目根目录即可。

### 5. 编译插件

```bash
dotnet build -c Release
```

---

## 🧪 测试插件

### 本地测试

1. **找到启动器运行目录**
   - 开发环境：`ObsMCLauncher.Desktop` 的编译输出目录（如 `{仓库}/ObsMCLauncher.Desktop/bin/Debug/net10.0/`）
   - 正式环境：启动器安装目录下的 `current` 同级目录（见 [1. 目录、版本与兼容性](#1-目录版本与兼容性)）

2. **创建插件文件夹**
   ```
   启动器目录\OMCL\plugins\your-plugin-id\
   ```

3. **复制插件文件**
   - `YourPlugin.dll`
   - `plugin.json`
   - `icon.png`（可选）
   - `README.md`（必需）

4. **重启启动器**

### 调试

使用 Visual Studio 附加到 `ObsMCLauncher.Desktop` 进程进行调试。配合 `context.LogMessage(PluginLogLevel.Debug, ...)` 输出调试信息，可在启动器的"开发控制台"或日志文件中查看。

---

## 📥 用户安装插件

1. 从插件市场或 Release 页面下载插件 ZIP
2. 解压到 `OMCL\plugins\` 下，**文件夹名必须与插件 ID 一致**：
   ```
   OMCL\plugins\your-plugin-id\
       ├── your-plugin-id.dll
       ├── plugin.json
       └── README.md
   ```
3. 重启启动器

**临时禁用**：在插件文件夹里放一个名为 `.disabled` 的空文件，启动器会跳过该插件；删掉这个文件即可重新启用。
启动器在插件加载失败时也会自动写入 `.disabled`，避免反复崩溃。

**卸载**：在启动器里删除插件时，启动器会先热卸载插件实例（调用 `OnUnload` 并清理它注册的命令 / 钩子 / 事件订阅 / 槽位内容），再删除插件文件夹。
由于程序集是 `Assembly.LoadFrom` 载入的、DLL 在进程生命周期内被占用，删除有时会失败——此时启动器会在插件目录留下一个
`.delete_on_restart` 标记，**下次启动扫描插件时删掉整个目录**。

插件的数据目录（`OMCL/config/plugins/{插件ID}`）**不在插件文件夹内**，所以卸载不会连带删掉它：
启动器会单独弹窗询问"是：连配置与数据一起删 / 否：只移除插件本体 / 取消：不卸载"，默认保留。
也就是说，用户重装同一个插件后 `config.json` 通常还在——想彻底清干净，卸载时选「是」即可。

| 标记文件 | 含义 |
|----------|------|
| `.disabled` | 跳过加载（下次启动生效）；删掉即可恢复 |
| `.delete_on_restart` | 下次启动扫描时删除整个插件目录（卸载时文件被占用才会留下） |

> 对插件作者的含义：不要在 `OnUnload` 里假设文件还能访问或还能重新加载；也不要指望卸载后程序集能被真正释放——同一个进程里同一插件不会被二次加载。

**更新**：启动器内置插件更新。在「更多 → 插件 → 已安装」里，有新版本的插件会显示"可更新"角标，
点「更新」或「全部更新」即可下载，**重启启动器后生效**（界面会提供「立即重启」）。
更新会保留插件数据与禁用状态，替换失败会自动回滚到旧版本。作者侧需要做什么见 [发布流程 › 4. 发布新版本](#4-发布新版本)。

---

## 🚀 发布流程

### 1. 准备发布包

```bash
dotnet build -c Release
```

Windows（PowerShell）：

```powershell
Compress-Archive -Path YourPlugin.dll,plugin.json,README.md -DestinationPath YourPlugin.zip
```

macOS / Linux：

```bash
zip YourPlugin.zip YourPlugin.dll plugin.json README.md
```

> ZIP 里的文件应在**根目录**——用户解压后应直接得到插件文件夹，而不是多套一层目录。

### 2. GitHub Release

1. 创建新 Release
2. Tag: `v1.0.0`
3. 上传 ZIP 文件

### 3. 提交到插件市场

在 [ObsMCLauncher-PluginMarket](https://github.com/mcobs/ObsMCLauncher-PluginMarket) 提交 PR 或 Issue。

### 4. 发布新版本

用户端的插件更新只依赖「插件包 + 版本号」，所以发新版本只需要三步：

1. **改版本号**：`plugin.json` 的 `version` 递增（如 `1.0.0` → `1.1.0`）。
   启动器按语义化版本比较（忽略 `-beta` 之类的预发布后缀），只要高于用户本地版本就提示更新。
2. **打新包并发 Release**：ZIP 根目录仍要有 `plugin.json`（见 [1. 准备发布包](#1-准备发布包)），上传到新的 Release（Tag 建议 `v1.1.0`）。
3. **更新市场索引**：把 `plugins.json` 里该插件的 `version` 改成 `1.1.0`。
   用户打开插件页即可看到"可更新"角标——这一步是纯本地版本比对，不会产生任何额外网络请求。

> 若不想依赖市场索引的人工更新，可额外填 `releaseUrl` + `assetPattern`：
> 用户点「检查更新」时启动器会直接查该仓库最新 Release 的 tag（结果缓存 6 小时）。
>
> ```json
> {
>   "releaseUrl": "https://api.github.com/repos/username/example-plugin/releases/latest",
>   "assetPattern": "example-plugin"
> }
> ```

#### 更新时启动器做了什么

1. **运行期**：下载 ZIP → 校验（压缩包根目录必须能解析出 `plugin.json`，且 `id` 与市场登记一致）→
   解压到待应用目录 → 落盘待更新标记 → 提示"重启后生效"。
   此时**不会改动已加载的插件文件**——`Assembly.LoadFrom` 载入的 DLL 在进程内一直被占用，运行期替换必然被文件锁挡住。
2. **下次启动**（在任何插件 DLL 被加载之前）：备份旧目录 → 复制新版本 →
   **保留旧目录里新版没有的文件**（`config.json` 等插件数据）→ 恢复 `.disabled` 禁用状态 → 清理待更新标记。
   任一步失败都会**自动回滚**到旧版本，并在启动后弹出失败通知。

相关目录：

```
OMCL/
├── plugins/{插件ID}/              已安装插件（更新会替换这里）
├── plugin-updates/{插件ID}/
│   ├── new/                       已下载校验、等待应用的新版本
│   ├── backup/                    上一版本备份（保留一代，便于排查）
│   └── pending.json               待更新标记；存在即表示下次启动会替换
└── cache/plugin-updates/          检查节流时间戳与 Release 查询缓存（可随时删）
```

对插件作者的含义：

- ✅ 更新不会丢插件配置，也不会把用户禁用过的插件悄悄打开
- ✅ 替换失败时插件仍可用（自动回滚）
- ⚠️ **不要**把数据写在插件安装目录里——更新会替换该目录。数据一律走 `PluginDataDirectory` 或 `GetConfig<T>` / `SaveConfig<T>`
- ⚠️ 更新必须重启启动器才生效

---

## 📝 示例插件

### 简单通知插件

```csharp
using ObsMCLauncher.Core.Plugins;

namespace HelloPlugin
{
    public class Plugin : ILauncherPlugin
    {
        public string Id => "hello-plugin";
        public string Name => "Hello Plugin";
        public string Version => "1.0.0";
        public string Author => "Your Name";
        public string Description => "A simple example plugin.";

        public void OnLoad(IPluginContext context)
        {
            context.ShowNotification("Hello", "插件已加载", "success");
        }

        public void OnUnload() { }
        public void OnShutdown() { }
    }
}
```

### 事件订阅插件

```csharp
using ObsMCLauncher.Core.Plugins;

namespace EventPlugin
{
    public class Plugin : ILauncherPlugin
    {
        public string Id => "event-plugin";
        public string Name => "Event Plugin";
        public string Version => "1.0.0";
        public string Author => "Your Name";
        public string Description => "Demonstrates event subscription.";

        private IPluginContext? _context;

        public void OnLoad(IPluginContext context)
        {
            _context = context;

            // 用 EventNames 常量，不写魔法字符串
            context.SubscribeEvent(IPluginContext.EventNames.GameLaunched, OnGameLaunched);
            context.SubscribeEvent(IPluginContext.EventNames.GameClosed, OnGameClosed);

            context.LogMessage(PluginLogLevel.Debug, "[EventPlugin] Subscribed to events");
        }

        public void OnUnload()
        {
            _context?.LogMessage(PluginLogLevel.Debug, "[EventPlugin] Unloaded");
        }

        public void OnShutdown() { }

        private void OnGameLaunched(object? eventData)
        {
            _context?.LogMessage(PluginLogLevel.Debug, $"[EventPlugin] Game launched: {eventData}");
        }

        private void OnGameClosed(object? eventData)
        {
            _context?.LogMessage(PluginLogLevel.Debug, $"[EventPlugin] Game closed: {eventData}");
        }
    }
}
```

### 启动钩子插件（扩展 API 综合）

演示使用启动钩子在游戏启动前追加 JVM 参数、崩溃时异步上传报告：

```csharp
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Plugins;

namespace CrashReporterPlugin
{
    public class Plugin : ILauncherPlugin
    {
        public string Id => "crash-reporter";
        public string Name => "Crash Reporter";
        public string Version => "1.0.0";
        public string Author => "Your Name";
        public string Description => "自动收集并上传崩溃报告。";

        private IPluginContext? _context;

        public void OnLoad(IPluginContext context)
        {
            _context = context;
            context.LogMessage(PluginLogLevel.Info, "Crash Reporter 已加载");

            // 启动前追加 JVM 参数（启用堆栈追踪打印）
            context.RegisterGameLaunchHook("add-args",
                GameLaunchPhase.BeforeLaunch, OnBeforeLaunch);

            // 启动后展示当前账户信息
            context.RegisterGameLaunchHook("show-account",
                GameLaunchPhase.AfterLaunch, OnAfterLaunch);

            // 上传报告要走网络 → 用异步钩子，不要阻塞启动流程
            context.RegisterGameLaunchHookAsync("upload-report",
                GameLaunchPhase.OnCrash, OnCrashAsync);
        }

        private void OnBeforeLaunch(GameLaunchHookContext ctx)
        {
            ctx.ExtraJvmArguments.Add("-XX:+ShowMessageBoxOnError");
            _context?.LogMessage(PluginLogLevel.Debug,
                $"已追加 JVM 参数，版本: {ctx.VersionId}");
        }

        private void OnAfterLaunch(GameLaunchHookContext ctx)
        {
            var account = _context?.GetCurrentAccount();
            if (account != null)
            {
                _context?.LogMessage(PluginLogLevel.Info,
                    $"以 {account.Username} ({account.AccountType}) 启动 {ctx.VersionId}");
            }
        }

        private async Task OnCrashAsync(GameLaunchHookContext ctx)
        {
            var context = _context;
            if (context == null) return;

            context.LogMessage(PluginLogLevel.Error, $"检测到崩溃，退出码 {ctx.ExitCode}");

            // ctx.CrashReport 是尽力查找的结果，可能还没落盘；
            // 一定要拿到报告文件时请改订阅 EventNames.CrashDetected。
            if (string.IsNullOrEmpty(ctx.CrashReport)) return;

            try
            {
                using var http = new HttpClient();
                var content = new MultipartFormDataContent
                {
                    { new StringContent(ctx.VersionId), "version" },
                    // 发往自己的服务前先脱敏
                    { new StringContent(context.SanitizeCrashReportText(ctx.CrashReport)), "report" }
                };
                await http.PostAsync("https://your-server.com/api/crash", content);
            }
            catch (Exception ex)
            {
                context.LogMessage(PluginLogLevel.Error, $"上传崩溃报告失败: {ex.Message}");
            }
        }

        public void OnUnload()
        {
            _context?.LogMessage(PluginLogLevel.Info, "Crash Reporter 已卸载");
        }

        public void OnShutdown() { }
    }
}
```

### 版本备份插件（综合使用扩展 API）

演示综合使用 `GetInstalledVersions` / `RegisterCommand` / `LogMessage`：

```csharp
using System;
using System.IO;
using System.IO.Compression;
using ObsMCLauncher.Core.Plugins;

namespace BackupPlugin
{
    public class Plugin : ILauncherPlugin
    {
        public string Id => "backup-tool";
        public string Name => "Backup Tool";
        public string Version => "1.0.0";
        public string Author => "Your Name";
        public string Description => "一键备份已安装版本到 ZIP。";

        private IPluginContext? _context;

        public void OnLoad(IPluginContext context)
        {
            _context = context;

            context.RegisterCommand("backup-all", OnBackupAll);
            context.RegisterHomeCard(
                "backup-card",
                "一键备份",
                $"备份全部 {context.GetInstalledVersions().Count} 个版本",
                "💾",
                "command:backup-tool.backup-all"
            );
        }

        private void OnBackupAll(object? payload)
        {
            var ctx = _context!;
            var versions = ctx.GetInstalledVersions();
            ctx.LogMessage(PluginLogLevel.Info, $"开始备份 {versions.Count} 个版本");

            var backupDir = Path.Combine(ctx.PluginDataDirectory, "backups");
            Directory.CreateDirectory(backupDir);

            foreach (var v in versions)
            {
                try
                {
                    var zipPath = Path.Combine(backupDir,
                        $"{v.VersionId}-{DateTime.Now:yyyyMMdd_HHmmss}.zip");
                    ZipFile.CreateFromDirectory(v.VersionDirectory, zipPath);
                    ctx.LogMessage(PluginLogLevel.Info, $"已备份: {v.VersionId}");
                }
                catch (Exception ex)
                {
                    ctx.LogMessage(PluginLogLevel.Error,
                        $"备份失败 {v.VersionId}: {ex.Message}");
                }
            }

            ctx.ShowNotification("备份完成", $"已备份 {versions.Count} 个版本", "success");
        }

        public void OnUnload() { }
        public void OnShutdown() { }
    }
}
```

### 崩溃分析插件（崩溃 API + UI 槽位）

崩溃后从弹窗里提供一个"交给我的服务分析"的入口：

```csharp
using Avalonia.Controls;
using ObsMCLauncher.Core.Plugins;

public class MyCrashPlugin : ILauncherPlugin
{
    private IPluginContext _context = null!;

    public string Id => "my.crashplugin";
    public string Name => "崩溃分析示例";
    public string Version => "1.0.0";
    public string Author => "You";
    public string Description => "把崩溃日志交给自己的服务分析";

    public void OnLoad(IPluginContext context)
    {
        _context = context;

        var button = new Button { Content = "用我的服务分析" };
        button.Click += async (_, _) =>
        {
            // 取当前上下文（用户正在看哪份报告）
            var path = context.GetActiveCrashContext()?.CrashReportPath;
            if (string.IsNullOrEmpty(path)) return;

            // 默认已脱敏，再手动过一遍更保险
            var text = context.SanitizeCrashReportText(
                context.ReadCrashReportText(path, maxChars: 100_000) ?? "");

            var result = await CallMyServiceAsync(text);   // 你自己的实现
            context.ShowNotification("分析结果", result, "info");
        };

        context.AddSlotContent("crash.dialog.actions", "analyze-btn", button);
    }

    public void OnUnload() => _context?.ClearSlotContent("crash.dialog.actions");
    public void OnShutdown() { }
}
```

---

## ⚠️ UI 框架说明

ObsMCLauncher 使用 **Avalonia UI** 框架开发，支持跨平台运行（Windows/macOS/Linux）。自 v1.2.0 起使用 Avalonia 12（.NET 10），插件引用 Avalonia 包时请使用 12.x。

插件开发时请注意：
- 使用 `Path.Combine()` 处理文件路径，确保跨平台兼容性
- UI 操作需在 UI 线程执行，用 `context.RunOnUiThread(...)`（不必自行引用 `Avalonia.Threading.Dispatcher`），参见 [3.5 任意 UI 访问](#35-任意-ui-访问)

---

## ❓ 常见问题

### Q: 插件可以访问哪些启动器功能？

A: 见 [API 总览](#api-总览)，按场景的说明在 [API 参考](#api-参考) 各章。

### Q: 插件如何拿到崩溃日志？

A: 两种时机——只想"知道游戏崩了"用 `GameLaunchPhase.OnCrash` 钩子（报告可能为 null）；需要**拿到报告文件**就订阅 `EventNames.CrashDetected`。详见 [7. 崩溃系统](#7-崩溃系统)。

### Q: 插件怎么把 UI 放进启动器已有页面？

A: 优先用 [3.4 UI 槽位](#34-ui-槽位)（生命周期由启动器管理，`OnLoad` 里注册即可）；槽位不够用再走 [3.5 任意 UI 访问](#35-任意-ui-访问)（自由但兼容性自负，且要等 [3.7 UiReady](#37-界面就绪时机) 之后再动手）。

### Q: 为什么 `OnLoad` 里 `GetUiRoot()` 一直返回 null？

A: 因为插件是在主窗口创建之前加载的——这时窗口还不存在，不存在"拿不到"以外的可能。订阅 `EventNames.UiReady`（主窗口打开、首页就绪后广播一次），或先用 `context.IsUiReady` 判断当前是否已经就绪。详见 [3.7 界面就绪时机](#37-界面就绪时机)。

### Q: 插件如何保存数据？

A: 用 `context.PluginDataDirectory`（`OMCL/config/plugins/{插件ID}`）下的自有文件，或直接用配置 API `GetConfig<T>` / `SaveConfig<T>`，见 [8. 日志与配置](#8-日志与配置)。**不要写在插件安装目录里**：插件更新会整体替换该目录，写在那里的文件会丢。

### Q: 插件可以添加新的 UI 页面吗？

A: 可以，用 `context.RegisterTab()` 在"更多"页面注册标签页，支持传入 Avalonia `Control` 作为自定义 UI，见 [3.1](#31-注册标签页)。

### Q: 插件可以拦截游戏启动吗？

A: 可以，注册 `GameLaunchPhase.BeforeLaunch` 钩子，在回调中设置 `ctx.CancelLaunch = true` 即可中止启动（后续 `BeforeLaunch` 钩子也会停止调用）。请谨慎使用，避免影响用户体验。

### Q: 插件可以获取用户的微软访问令牌吗？

A: **不能**。`GetCurrentAccount()` 仅返回 `Username` / `AccountType` / `UUID` / `IsDefault`，不含任何令牌字段。如需调用微软 API，请引导用户在插件内独立完成 OAuth 授权。

### Q: 插件下载文件会被沙箱限制吗？

A: `RequestDownload` 强制要求 `http://` 或 `https://` 协议、文件名禁含路径分隔符、目标目录需在启动器允许范围内。见 [6. 下载](#6-下载)。

### Q: 插件钩子触发顺序是怎样的？

A: 同一阶段按 `{pluginId}.{hookId}` 字典序触发，同步与异步钩子混排。`BeforeLaunch` 被取消后，后续 `BeforeLaunch` 钩子不再调用；其他阶段的所有钩子都会被调用。见 [5](#5-游戏启动生命周期钩子)。

### Q: 用户怎么临时禁用插件？

A: 在插件目录下放一个 `.disabled` 文件即可，见 [用户安装插件](#用户安装插件)。

### Q: 插件出错会导致启动器崩溃吗？

A: 不会，启动器会捕获插件异常并隔离错误，只会禁用有问题的插件。所有 API 调用（包括回调内部异常）都由启动器统一 try-catch，不会传播到调用方。

### Q: 如何调试插件？

A: 使用 Visual Studio 附加到 `ObsMCLauncher.Desktop` 进程进行调试；同时推荐用 `context.LogMessage(PluginLogLevel.Debug, ...)` 输出调试信息，可在启动器的"开发控制台"或日志文件中查看。

---

## 参考资源

- [ObsMCLauncher 官方仓库](https://github.com/mcobs/ObsMCLauncher)
- [.NET 10 文档](https://learn.microsoft.com/zh-cn/dotnet/)
- [Avalonia UI 文档](https://docs.avaloniaui.net/)
- [Material Design Icons](https://pictogrammers.com/library/mdi/)

---

## 支持

- **GitHub Issues**: [提交问题](https://github.com/mcobs/ObsMCLauncher/issues)
- **讨论区**: [GitHub Discussions](https://github.com/mcobs/ObsMCLauncher/discussions)
- **黑曜石论坛**: [https://mcobs.cn/](https://mcobs.cn/)

---

## 许可证

本文档采用 [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) 许可协议。

插件开发者可以选择任何开源协议发布插件，推荐使用 MIT License 或 GPL-3.0。

**注意**：ObsMCLauncher 本身采用 GPL-3.0 许可证，如果您的插件与启动器深度集成，可能需要考虑使用兼容的许可证。

---

**祝您开发愉快！**

如有任何问题，欢迎在 GitHub 上提问或参与讨论。
