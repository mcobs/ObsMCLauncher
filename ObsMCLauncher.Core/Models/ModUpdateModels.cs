using System;
using System.Collections.Generic;
using System.Linq;

namespace ObsMCLauncher.Core.Models;

/// <summary>Mod 更新的来源平台。</summary>
public enum ModUpdateSource
{
    Modrinth,
    CurseForge
}

/// <summary>单个 Mod 文件的更新检查结果状态。</summary>
public enum ModUpdateStatus
{
    /// <summary>找到了适配当前实例的新版本。</summary>
    UpdateAvailable,

    /// <summary>已收录，但没有更新的兼容版本。</summary>
    UpToDate,

    /// <summary>Modrinth / CurseForge 都查不到这个文件（自己改过、外置、未收录）。</summary>
    Unrecognized,

    /// <summary>找到了新版本，但作者禁止第三方下载，只能手动去网页下载。</summary>
    ManualOnly,

    /// <summary>计算哈希或查询接口失败。</summary>
    CheckFailed
}

/// <summary>一次检查的输入参数。</summary>
public class ModUpdateCheckRequest
{
    /// <summary>实例版本名（用于日志与备份目录命名）。</summary>
    public string VersionId { get; set; } = "";

    /// <summary>该实例的运行目录下的 mods 文件夹。</summary>
    public string ModsDirectory { get; set; } = "";

    /// <summary>Minecraft 游戏版本（如 1.21.1）；为空时不做版本过滤。</summary>
    public string MinecraftVersion { get; set; } = "";

    /// <summary>实例加载器类型（Forge / NeoForge / Fabric / Quilt / OptiFine）。</summary>
    public string? LoaderType { get; set; }

    /// <summary>是否把测试版（Beta / Alpha）也作为候选版本。</summary>
    public bool IncludePrerelease { get; set; }

    /// <summary>图标缓存目录（测试可指定临时目录）；为空时使用启动器缓存目录。</summary>
    public string? IconCacheDirectory { get; set; }
}

/// <summary>一个本地 Mod 文件的更新检查结果。</summary>
public class ModUpdateInfo
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ModId { get; set; } = "";

    /// <summary>本地元数据里的版本号（可能为空）。</summary>
    public string CurrentVersion { get; set; } = "";

    public bool IsEnabled { get; set; } = true;

    public ModUpdateStatus Status { get; set; } = ModUpdateStatus.Unrecognized;

    public ModUpdateSource? Source { get; set; }

    /// <summary>Modrinth project id 或 CurseForge modId（字符串形式）。</summary>
    public string? ProjectId { get; set; }

    /// <summary>远端最新兼容版本的显示名 / 版本号。</summary>
    public string? LatestVersion { get; set; }

    public string? LatestFileName { get; set; }
    public string? DownloadUrl { get; set; }
    public string? DownloadSha1 { get; set; }
    public long DownloadSize { get; set; }

    /// <summary>远端项目页面地址；查不到时为空。</summary>
    public string? PageUrl { get; set; }

    /// <summary>更新说明（目前 Modrinth 提供；CurseForge 通常为空）。</summary>
    public string? Changelog { get; set; }

    public DateTime? PublishedAt { get; set; }

    /// <summary>失败或不可更新时的原因说明。</summary>
    public string? ErrorMessage { get; set; }

    public bool HasUpdate => Status == ModUpdateStatus.UpdateAvailable;
}

/// <summary>一次检查的整体结果。</summary>
public class ModUpdateCheckResult
{
    public string VersionId { get; set; } = "";
    public string ModsDirectory { get; set; } = "";
    public bool IncludePrerelease { get; set; }

    /// <summary>扫描到的每个 Mod 都有一条记录，顺序与扫描结果一致。</summary>
    public List<ModUpdateInfo> Items { get; set; } = new();

    public int TotalCount => Items.Count;
    public int UpdateCount => Items.Count(i => i.Status == ModUpdateStatus.UpdateAvailable);
    public int ManualCount => Items.Count(i => i.Status == ModUpdateStatus.ManualOnly);
    public int UnrecognizedCount => Items.Count(i => i.Status == ModUpdateStatus.Unrecognized);
    public int FailedCount => Items.Count(i => i.Status == ModUpdateStatus.CheckFailed);
    public int UpToDateCount => Items.Count(i => i.Status == ModUpdateStatus.UpToDate);
}

/// <summary>执行一次 Mod 更新的结果。</summary>
public class ModUpdateApplyResult
{
    public bool Success { get; set; }

    /// <summary>更新前的文件名。</summary>
    public string FileName { get; set; } = "";

    /// <summary>更新后的文件名（含 .disabled 后缀，如果原来就是禁用状态）。</summary>
    public string? NewFileName { get; set; }

    public string? NewFilePath { get; set; }

    /// <summary>旧文件被移到的备份路径；成功时通常有值。</summary>
    public string? BackupPath { get; set; }

    public string? ErrorMessage { get; set; }
}
