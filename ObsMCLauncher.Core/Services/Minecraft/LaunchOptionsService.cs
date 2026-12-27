using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services.Modpack;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.Minecraft;

/// <summary>
/// 版本实例的「启动参数可视化」：直连服务器 / 直接进入存档 / 窗口模式 / 附加游戏参数。
/// 纯函数负责生成追加参数与校验，供启动器启动、导出脚本与实例页预览共用。
/// </summary>
public static class LaunchOptionsService
{
    public const string QuickPlayNone = "none";
    public const string QuickPlayServer = "server";
    public const string QuickPlayWorld = "world";

    public const string WindowDefault = "default";
    public const string WindowFullscreen = "fullscreen";
    public const string WindowCustom = "custom";

    public const int DefaultServerPort = 25565;
    public const int MinWindowSize = 320;
    public const int MaxWindowSize = 7680;

    /// <summary>直接进入存档（quickPlay）需要 Minecraft 1.20 及以上。</summary>
    public static bool SupportsQuickPlay(string? mcVersion)
    {
        if (string.IsNullOrWhiteSpace(mcVersion)) return false;

        var parts = mcVersion.Trim().Split('.');
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor)) return false;

        if (major > 1) return true;
        return major == 1 && minor >= 20;
    }

    /// <summary>校验服务器地址；合法返回 null，否则返回原因。</summary>
    public static string? ValidateServerAddress(string? address)
    {
        var text = (address ?? string.Empty).Trim();
        if (text.Length == 0) return "服务器地址不能为空";
        if (text.Any(char.IsWhiteSpace)) return "服务器地址不能包含空格";
        if (text.Contains("://", StringComparison.Ordinal)) return "服务器地址只填域名或 IP，不要带 http:// 等前缀";
        if (text.IndexOfAny(new[] { '/', '\\', '"', '\'' }) >= 0) return "服务器地址格式不正确";

        // 允许 IPv6 字面量（如 ::1）；其余带冒号的多半是把端口写进了地址
        if (text.Contains(':') && !(IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6))
            return "服务器地址只填域名或 IP，端口请填到「服务器端口」里";

        return null;
    }

    public static bool ValidatePort(int port) => port is >= 1 and <= 65535;

    public static string? ValidateWindowSize(int width, int height)
    {
        if (width < MinWindowSize || width > MaxWindowSize) return $"窗口宽度需在 {MinWindowSize}–{MaxWindowSize} 之间";
        if (height < MinWindowSize || height > MaxWindowSize) return $"窗口高度需在 {MinWindowSize}–{MaxWindowSize} 之间";
        return null;
    }

    /// <summary>
    /// 生成该实例要追加到游戏参数末尾的字符串（已带引号与结尾空格，空串表示不追加）。
    /// </summary>
    /// <param name="data">版本 init.json 配置</param>
    /// <param name="mcVersion">该实例真正的 Minecraft 版本（决定是否支持 quickPlay）</param>
    /// <param name="hasExplicitServer">启动时是否已由外部指定服务器（如服务器收藏的「启动并连接」）；
    /// 为 true 时忽略实例的进入去向预设（含直接进存档），避免同时传 --server 与 --quickPlaySingleplayer</param>
    /// <param name="savesDirectory">该实例的 saves 目录；非空时会校验直接进入的存档是否存在</param>
    /// <param name="onWarning">参数因无效 / 不支持 / 存档不存在被跳过时的说明</param>
    public static string BuildArguments(
        VersionInitData data,
        string? mcVersion,
        bool hasExplicitServer = false,
        string? savesDirectory = null,
        Action<string>? onWarning = null)
    {
        var args = new List<string>();

        // 1) 附加游戏参数先追加，可视化选项在后（同名时后者生效）
        var extra = (data.ExtraGameArguments ?? string.Empty).Trim();
        if (extra.Length > 0)
            args.Add(extra);

        // 2) 进入游戏后的去向（与外部指定的服务器互斥）
        if (!hasExplicitServer)
        {
            var mode = (data.QuickPlayMode ?? QuickPlayNone).Trim().ToLowerInvariant();
            if (mode == QuickPlayServer)
            {
                var address = (data.LaunchServerAddress ?? string.Empty).Trim();
                var addressError = ValidateServerAddress(address);
                if (addressError != null)
                {
                    onWarning?.Invoke($"直接连接服务器已跳过：{addressError}");
                }
                else
                {
                    var port = ValidatePort(data.LaunchServerPort) ? data.LaunchServerPort : DefaultServerPort;
                    if (!ValidatePort(data.LaunchServerPort))
                        onWarning?.Invoke("服务器端口需在 1–65535 之间，已改用 25565");

                    args.Add($"--server {GameLauncher.QuoteArgument(address)}");
                    if (port != DefaultServerPort)
                        args.Add($"--port {port}");
                }
            }
            else if (mode == QuickPlayWorld)
            {
                var world = (data.LaunchWorldName ?? string.Empty).Trim();
                if (world.Length == 0)
                {
                    onWarning?.Invoke("直接进入存档已跳过：未选择存档");
                }
                else if (!SupportsQuickPlay(mcVersion))
                {
                    onWarning?.Invoke("直接进入存档需要 Minecraft 1.20 及以上，当前版本已跳过 --quickPlaySingleplayer");
                }
                else if (!string.IsNullOrEmpty(savesDirectory)
                         && !Directory.Exists(Path.Combine(savesDirectory, world)))
                {
                    onWarning?.Invoke($"直接进入存档已跳过：找不到存档「{world}」");
                }
                else
                {
                    args.Add($"--quickPlaySingleplayer {GameLauncher.QuoteArgument(world)}");
                }
            }
        }

        // 3) 窗口模式
        var windowMode = (data.WindowMode ?? WindowDefault).Trim().ToLowerInvariant();
        if (windowMode == WindowFullscreen)
        {
            args.Add("--fullscreen");
        }
        else if (windowMode == WindowCustom)
        {
            var width = data.WindowWidth ?? 0;
            var height = data.WindowHeight ?? 0;
            var sizeError = ValidateWindowSize(width, height);
            if (sizeError != null)
                onWarning?.Invoke($"自定义窗口分辨率已跳过：{sizeError}");
            else
            {
                args.Add($"--width {width}");
                args.Add($"--height {height}");
            }
        }

        return args.Count == 0 ? string.Empty : string.Join(" ", args) + " ";
    }

    /// <summary>启动器启动时调用：读实例 init.json + 解析 MC 版本 + 校验存档目录后生成追加参数。</summary>
    public static string BuildArgumentsForLaunch(
        string versionId,
        LauncherConfig config,
        bool hasExplicitServer,
        Action<string>? onWarning = null)
    {
        try
        {
            var versionDir = Path.Combine(config.GameDirectory, "versions", versionId);
            if (!Directory.Exists(versionDir)) return string.Empty;

            var data = VersionInitService.Load(versionDir);
            if (!HasAnyOption(data)) return string.Empty;

            var mcVersion = ResolveMinecraftVersion(versionDir, versionId);
            var savesDirectory = Path.Combine(config.GetRunDirectory(versionId), "saves");

            return BuildArguments(data, mcVersion, hasExplicitServer, savesDirectory, message =>
            {
                onWarning?.Invoke(message);
                DebugLogger.Warn("LaunchOptions", $"[{versionId}] {message}");
            });
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("LaunchOptions", $"生成启动参数失败: {ex.Message}");
            return string.Empty;
        }
    }

    private static bool HasAnyOption(VersionInitData data)
    {
        if (!string.IsNullOrWhiteSpace(data.ExtraGameArguments)) return true;
        if (!string.IsNullOrWhiteSpace(data.QuickPlayMode) && data.QuickPlayMode != QuickPlayNone) return true;
        if (!string.IsNullOrWhiteSpace(data.WindowMode) && data.WindowMode != WindowDefault) return true;
        return false;
    }

    private static string ResolveMinecraftVersion(string versionDir, string versionId)
    {
        try
        {
            var info = ModpackLoaderResolver.Resolve(versionDir, versionId);
            if (!string.IsNullOrWhiteSpace(info.MinecraftVersion)) return info.MinecraftVersion;
        }
        catch
        {
            // 解析失败时退回空串（quickPlay 会被视为不支持）
        }

        return string.Empty;
    }
}
