using ObsMCLauncher.Core.Models;

namespace ObsMCLauncher.Core.Plugins;

/// <summary>
/// 内部存档备份模型 → 面向插件的 DTO 映射（可无 UI 单测）。
/// </summary>
public static class PluginWorldBackupMapper
{
    public static PluginWorldBackupInfo ToPlugin(WorldBackupInfo info) => new()
    {
        FileName = info.FileName,
        FilePath = info.FilePath,
        VersionId = info.VersionId,
        WorldName = info.WorldName,
        CreatedAt = info.CreatedAt,
        SizeBytes = info.SizeBytes
    };

    public static PluginWorldBackupResult ToResult(WorldBackupResult result) => new()
    {
        Success = result.Success,
        ErrorMessage = result.ErrorMessage,
        WorldName = result.WorldName ?? "",
        Backup = result.Backup == null ? null : ToPlugin(result.Backup)
    };

    public static PluginWorldBackupCreatedEventArgs ToCreatedEvent(
        string versionId, string worldName, WorldBackupResult result) => new()
    {
        VersionId = versionId ?? "",
        WorldName = worldName ?? result.WorldName ?? "",
        BackupFileName = result.Backup?.FileName ?? "",
        BackupPath = result.Backup?.FilePath ?? "",
        SizeBytes = result.Backup?.SizeBytes ?? 0,
        CreatedAt = result.Backup?.CreatedAt ?? default,
        Success = result.Success,
        ErrorMessage = result.ErrorMessage
    };

    public static PluginWorldBackupRestoredEventArgs ToRestoredEvent(
        string versionId, string worldName, string backupFileName, WorldBackupResult result) => new()
    {
        VersionId = versionId ?? "",
        WorldName = worldName ?? result.WorldName ?? "",
        BackupFileName = backupFileName ?? "",
        Success = result.Success,
        ErrorMessage = result.ErrorMessage
    };
}
