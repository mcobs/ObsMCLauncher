using System;
using System.IO;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Download;
using ObsMCLauncher.Core.Services.Proxy;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Bootstrap;

public static class LauncherBootstrap
{
    public static void Initialize()
    {
        // 必须在任何代码读写 OMCL 之前：macOS/AppImage 下数据根可能从程序目录换到用户目录
        LegacyDataMigration.MigrateIfDataRootChanged();
        EnsureOmclDirectories();

        // 安装全局代理（默认跟随系统，行为与原来一致）；要在任何 HttpClient 发请求之前
        ProxyManager.Install();

        // 载入下载限速配置（默认不限速）
        DownloadThrottle.Refresh();

        // 补结算上次启动器退出时还在进行的游戏会话（如「启动后关闭启动器」）
        try
        {
            Services.PlayStats.PlayStatsService.Instance.ReconcilePending();
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("PlayStats", $"启动时补结算游玩记录失败: {ex.Message}");
        }
    }

    private static void EnsureOmclDirectories()
    {
        try
        {
            var baseDir = VersionInfo.GetAppBaseDirectory();
            var configDir = Path.Combine(baseDir, "OMCL", "config");
            var configPluginsDir = Path.Combine(configDir, "plugins");
            var pluginsDir = Path.Combine(baseDir, "OMCL", "plugins");
            var pluginUpdatesDir = Path.Combine(baseDir, "OMCL", "plugin-updates");
            var cacheDir = Path.Combine(baseDir, "OMCL", "cache");
            var cacheCurseForgeDir = Path.Combine(cacheDir, "curseforge");
            var cacheModrinthDir = Path.Combine(cacheDir, "modrinth");
            var cacheIconsDir = Path.Combine(cacheDir, "icons");
            var cachePluginUpdatesDir = Path.Combine(cacheDir, "plugin-updates");

            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(configPluginsDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(pluginUpdatesDir);
            Directory.CreateDirectory(cacheCurseForgeDir);
            Directory.CreateDirectory(cacheModrinthDir);
            Directory.CreateDirectory(cacheIconsDir);
            Directory.CreateDirectory(cachePluginUpdatesDir);
        }
        catch (Exception ex)
        {
            DebugLogger.Error("Bootstrap", $"创建OMCL目录失败: {ex.Message}");
        }
    }
}
