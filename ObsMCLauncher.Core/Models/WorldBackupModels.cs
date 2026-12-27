using System;

namespace ObsMCLauncher.Core.Models;

/// <summary>一份存档备份（<c>OMCL/backup/saves/&lt;实例&gt;/&lt;存档&gt;/*.zip</c>）。</summary>
public class WorldBackupInfo
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string WorldName { get; set; } = "";

    /// <summary>备份文件的修改时间。</summary>
    public DateTime CreatedAt { get; set; }

    public long SizeBytes { get; set; }

    public string SizeDisplay => FormatSize(SizeBytes);

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };
}

/// <summary>存档备份 / 还原 / 导入 / 导出的统一结果。</summary>
public class WorldBackupResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>涉及的存档名（导入时为最终落盘的存档名）。</summary>
    public string? WorldName { get; set; }

    /// <summary>备份操作生成的那份备份；其它操作通常为空。</summary>
    public WorldBackupInfo? Backup { get; set; }
}
