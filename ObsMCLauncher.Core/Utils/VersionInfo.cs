using System;
using System.IO;

namespace ObsMCLauncher.Core.Utils;

public enum VersionStatus
{
    Testing,
    Preview,
    PreRelease,
    Release
}

public static class VersionInfo
{
    /// <summary>
    /// 版本号：发布前由人工在此更新，格式为 semver（如 1.0.1-pre.1）
    /// </summary>
    public static readonly string Version = "1.2.0-pre.2";

    public static readonly string CodeName = "GrassBlock";

    public static readonly VersionStatus Status = VersionStatus.Testing;

    public static readonly string ProductName = "ObsMCLauncher";

    public static readonly string FullProductName = "黑曜石MC启动器";

    public static readonly DateTime ReleaseDate = new DateTime(2026, 12, 31);

    public static string ShortVersion => Version;

    public static string UserAgent => $"{ProductName}/{Version}";

    public static string DisplayVersion
    {
        get
        {
            var statusText = Status switch
            {
                VersionStatus.Testing => "测试版",
                VersionStatus.Preview => "预览版",
                VersionStatus.PreRelease => "预发布版",
                VersionStatus.Release => "正式版",
                _ => "未知"
            };
            return $"{Version} ({statusText})";
        }
    }

    public static string VersionStatusText => Status switch
    {
        VersionStatus.Testing => "测试版",
        VersionStatus.Preview => "预览版",
        VersionStatus.PreRelease => "预发布版",
        VersionStatus.Release => "正式版",
        _ => "未知"
    };

    public static string Copyright => $"© {ReleaseDate.Year} {ProductName}";

    public static string GetDetailedVersionInfo()
    {
        return $@"
产品名称: {FullProductName}
版本号: {Version}
版本状态: {VersionStatusText}
版本代号: {CodeName}
发布日期: {ReleaseDate:yyyy-MM-dd}
            ".Trim();
    }

    /// <summary>
    /// 获取应用基础目录，用于定位OMCL等数据目录。
    /// Velopack部署模式下程序在 current/ 子目录运行。标准安装中 current 是
    /// junction/symlink，但解压部署或文件系统不支持 reparse point 时它是普通文件夹；
    /// 无论哪种情况 current 都会被更新流程整体替换。因此只要基目录名为 current
    /// 就一律向上退一层，避免数据目录（OMCL、.minecraft 等）落在会被覆盖的目录里。
    /// 便携模式和开发模式直接使用 BaseDirectory。
    ///
    /// macOS 与 Linux(AppImage) 例外：程序目录在 .app 包内 / 只读挂载点里——
    /// 写进去会破坏签名，删除应用时数据也会一起没。这两种情况改用用户数据目录。
    /// </summary>
    private static string? _baseDirectoryOverride;
    private static string? _internalDirectoryOverride;

    /// <summary>
    /// 平台宿主（如 Android）在启动最早期覆盖数据根目录。
    /// 桌面端不调用此方法，仍按各平台默认规则解析。
    /// </summary>
    public static void SetBaseDirectoryOverride(string? path)
    {
        _baseDirectoryOverride = string.IsNullOrWhiteSpace(path)
            ? null
            : EnsureTrailingSeparator(Path.GetFullPath(path));
    }

    /// <summary>
    /// 平台宿主覆盖应用内部私有目录（Android 用它存放令牌密钥等不应暴露在共享存储中的文件）。
    /// 未覆盖时回落到 <see cref="GetAppBaseDirectory"/>。
    /// </summary>
    public static void SetInternalDirectoryOverride(string? path)
    {
        _internalDirectoryOverride = string.IsNullOrWhiteSpace(path)
            ? null
            : EnsureTrailingSeparator(Path.GetFullPath(path));
    }

    /// <summary>应用内部私有目录：Android 下为 Context.FilesDir，其余平台等同数据根目录。</summary>
    public static string GetInternalDirectory()
    {
        return _internalDirectoryOverride ?? GetAppBaseDirectory();
    }

    private static string EnsureTrailingSeparator(string path)
    {
        if (path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
            return path;
        return path + Path.DirectorySeparatorChar;
    }

    public static string GetAppBaseDirectory()
    {
        if (_baseDirectoryOverride != null)
            return _baseDirectoryOverride;

        return ResolveDataRoot(
            AppDomain.CurrentDomain.BaseDirectory,
            CurrentPlatform,
            GetUserDataRoot(),
            IsRunningFromAppImage);
    }

    /// <summary>
    /// 迁移前使用的旧数据根（不做 .app / AppImage 重定向）。
    /// 只给「把老数据从程序目录搬出来」用，业务代码不要拿它拼路径。
    /// </summary>
    internal static string GetLegacyBaseDirectory()
    {
        return ResolveAppBaseDirectory(AppDomain.CurrentDomain.BaseDirectory);
    }

    internal enum HostPlatform
    {
        Windows,
        MacOS,
        Linux
    }

    internal static HostPlatform CurrentPlatform =>
        OperatingSystem.IsWindows() ? HostPlatform.Windows
        : OperatingSystem.IsMacOS() ? HostPlatform.MacOS
        : HostPlatform.Linux;

    /// <summary>AppImage 运行时由 AppImage runtime 注入，指向 .AppImage 文件本身。</summary>
    internal static bool IsRunningFromAppImage =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPIMAGE"));

    /// <summary>
    /// 各平台的可写数据根；Windows 返回 null（Windows 不需要重定向）。
    /// </summary>
    internal static string? GetUserDataRoot()
    {
        // Windows 不需要重定向：先短路，避免每次取路径都多一次 GetFolderPath
        if (OperatingSystem.IsWindows()) return null;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) return null;

        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", ProductName) + Path.DirectorySeparatorChar;

        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var root = string.IsNullOrWhiteSpace(xdg) ? Path.Combine(home, ".local", "share") : xdg;
            return Path.Combine(root, ProductName) + Path.DirectorySeparatorChar;
        }

        return null;
    }

    /// <summary>
    /// 解析数据根目录（纯函数，便于测试）。
    /// </summary>
    internal static string ResolveDataRoot(
        string baseDirectory, HostPlatform platform, string? userDataRoot, bool isAppImage)
    {
        var resolved = ResolveAppBaseDirectory(baseDirectory);

        if (userDataRoot is null) return resolved;
        if (platform == HostPlatform.MacOS && IsInsideAppBundle(baseDirectory)) return userDataRoot;
        if (platform == HostPlatform.Linux && isAppImage) return userDataRoot;

        return resolved;
    }

    /// <summary>
    /// 程序是否运行在 macOS 的 .app 包内部（Contents/MacOS 下）。
    /// </summary>
    internal static bool IsInsideAppBundle(string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        return normalized.Contains(".app/Contents/", StringComparison.OrdinalIgnoreCase)
               || normalized.EndsWith(".app/Contents", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 解析应用基础目录（纯函数，便于测试）。
    /// </summary>
    internal static string ResolveAppBaseDirectory(string baseDirectory)
    {
        var baseDir = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dirName = Path.GetFileName(baseDir);
        var parentDir = Path.GetDirectoryName(baseDir);

        if (dirName == "current" && parentDir != null)
        {
            // Velopack部署目录标记：current 可能是junction/symlink，也可能是普通文件夹，
            // 统一向上退一层，确保OMCL等数据目录落在 current 之外
            return parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }

        return baseDir + Path.DirectorySeparatorChar;
    }
}
