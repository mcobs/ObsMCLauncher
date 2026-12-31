using System;

namespace ObsMCLauncher.Core.Utils;

/// <summary>
/// 平台外壳交互（打开外部链接等）。桌面端默认走 Process.Start，
/// Android 宿主启动时把 <see cref="OpenUrlHandler"/> 换成系统 Intent/Launcher 实现。
/// </summary>
public static class PlatformShell
{
    public static Func<string, bool>? OpenUrlHandler { get; set; }

    public static bool OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;

        if (OpenUrlHandler != null)
        {
            try
            {
                return OpenUrlHandler(url);
            }
            catch
            {
                return false;
            }
        }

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
