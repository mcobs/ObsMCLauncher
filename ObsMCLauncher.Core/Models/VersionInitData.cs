using System.Collections.Generic;

namespace ObsMCLauncher.Core.Models;

/// <summary>
/// 版本目录下 OMCL/init.json 的数据模型，可扩展
/// </summary>
public class VersionInitData
{
    /// <summary>
    /// 分组ID
    /// </summary>
    public string Group { get; set; } = VersionGroup.AutoGroupId;

    /// <summary>
    /// 用户自定义标签
    /// </summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// 备注
    /// </summary>
    public string Notes { get; set; } = "";

    /// <summary>
    /// 版本隔离模式: "global"=跟随全局, "enabled"=开启, "disabled"=关闭
    /// </summary>
    public string IsolationMode { get; set; } = "global";

    /// <summary>
    /// 自定义最大内存(MB)，null 表示使用全局设置
    /// </summary>
    public int? MaxMemory { get; set; } = null;

    /// <summary>
    /// 自定义最小内存(MB)，null 表示使用全局设置
    /// </summary>
    public int? MinMemory { get; set; } = null;

    /// <summary>
    /// 版本描述
    /// </summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// 实例级 JVM 参数，空串表示跟随全局设置
    /// </summary>
    public string JvmArguments { get; set; } = "";

    /// <summary>
    /// 实例级 Java 路径，空串表示跟随全局设置
    /// </summary>
    public string CustomJavaPath { get; set; } = "";

    // ===== 启动参数（版本实例页 → 版本设置 → 启动参数） =====

    /// <summary>进入游戏后的去向："none"=主菜单，"server"=直接连接服务器，"world"=直接进入存档</summary>
    public string QuickPlayMode { get; set; } = "none";

    /// <summary>直接连接服务器的地址（QuickPlayMode = server 时生效）</summary>
    public string LaunchServerAddress { get; set; } = "";

    /// <summary>直接连接服务器的端口</summary>
    public int LaunchServerPort { get; set; } = 25565;

    /// <summary>直接进入的存档文件夹名（QuickPlayMode = world 时生效，需要 Minecraft 1.20+）</summary>
    public string LaunchWorldName { get; set; } = "";

    /// <summary>窗口模式："default" / "fullscreen" / "custom"</summary>
    public string WindowMode { get; set; } = "default";

    /// <summary>自定义窗口宽度（WindowMode = custom 时生效）</summary>
    public int? WindowWidth { get; set; } = null;

    /// <summary>自定义窗口高度（WindowMode = custom 时生效）</summary>
    public int? WindowHeight { get; set; } = null;

    /// <summary>附加游戏参数（原始字符串，先于可视化选项追加，可视化选项优先生效）</summary>
    public string ExtraGameArguments { get; set; } = "";
}
