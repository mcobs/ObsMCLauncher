using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Desktop.Services;

/// <summary>
/// 平台宿主适配：桌面端是多窗口（IClassicDesktopStyleApplicationLifetime），
/// Android 端是单视图（IActivityApplicationLifetime.MainViewFactory）。
/// 所有需要"主窗口 / 剪贴板 / 文件选择器 / 打开链接"的地方统一从这里取。
/// </summary>
public static class AppHost
{
    public static bool IsAndroid => OperatingSystem.IsAndroid();

    private static Control? _singleViewRoot;

    /// <summary>Android 宿主登记当前根控件，供 TopLevel 查询使用。</summary>
    public static void SetSingleViewRoot(Control? root)
    {
        _singleViewRoot = root;
    }

    public static Control? SingleViewRoot => _singleViewRoot;

    /// <summary>主内容所在的 TopLevel：桌面为主窗口，Android 为单视图根的 TopLevel。</summary>
    public static TopLevel? MainTopLevel
    {
        get
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                return desktop.MainWindow;

            if (_singleViewRoot != null)
                return TopLevel.GetTopLevel(_singleViewRoot);

            return null;
        }
    }

    public static IStorageProvider? StorageProvider => MainTopLevel?.StorageProvider;

    public static IClipboard? Clipboard => MainTopLevel?.Clipboard;

    /// <summary>插件 API 用的 UI 根：桌面返回主窗口，Android 返回单视图根控件。</summary>
    public static object? GetUiRoot()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;

        return _singleViewRoot;
    }

    /// <summary>打开外部链接，Android 走系统浏览器。</summary>
    public static bool OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;

        if (MainTopLevel != null)
        {
            _ = OpenUrlAsync(url);
            return true;
        }

        return !IsAndroid && StartProcessUrl(url);
    }

    public static async Task<bool> OpenUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;

        try
        {
            var topLevel = MainTopLevel;
            if (topLevel != null)
                return await topLevel.Launcher.LaunchUriAsync(new Uri(url));

            return !IsAndroid && StartProcessUrl(url);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 供 Core 层（登录授权页、更新下载页）通过 PlatformShell 调用。
    /// 不回落 PlatformShell，避免和 OpenUrlHandler 形成递归。
    /// </summary>
    public static bool OpenUrlFromCore(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;

        if (MainTopLevel != null)
        {
            _ = OpenUrlAsync(url);
            return true;
        }

        return !IsAndroid && StartProcessUrl(url);
    }

    private static bool StartProcessUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
