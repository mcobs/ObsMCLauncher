using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.WorldBackup;

/// <summary>
/// 存档备份与还原。
///
/// - 备份存到 <c>OMCL/backup/saves/&lt;实例名&gt;/&lt;存档名&gt;/&lt;时间戳&gt;.zip</c>，每个存档保留最近 5 份。
/// - 备份 zip 里就是存档文件夹的内容（跳过 <c>session.lock</c>），解压后需包含 <c>level.dat</c>。
/// - 还原前默认自动把当前存档再备份一份；游戏运行中拒绝还原。
/// - 所有解压都经 <see cref="SafeZipExtractor"/>，防止路径遍历。
/// </summary>
public sealed class WorldBackupService
{
    public const int KeepBackupCount = 5;
    private const string LevelDat = "level.dat";

    private readonly string _backupRoot;

    public WorldBackupService(string? backupRoot = null)
    {
        _backupRoot = string.IsNullOrWhiteSpace(backupRoot)
            ? Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "backup", "saves")
            : Path.GetFullPath(backupRoot!);
    }

    /// <summary>备份根目录：<c>OMCL/backup/saves</c>。</summary>
    public string BackupRoot => _backupRoot;

    // ==================== 列表 ====================

    public IReadOnlyList<WorldBackupInfo> GetBackups(string versionId, string worldName)
    {
        var dir = GetWorldBackupDirectory(versionId, worldName);
        if (!Directory.Exists(dir)) return Array.Empty<WorldBackupInfo>();

        var list = new List<WorldBackupInfo>();
        try
        {
            foreach (var file in Directory.GetFiles(dir, "*.zip"))
            {
                try
                {
                    var info = new FileInfo(file);
                    list.Add(new WorldBackupInfo
                    {
                        FilePath = file,
                        FileName = info.Name,
                        VersionId = versionId ?? "",
                        WorldName = worldName ?? "",
                        CreatedAt = info.LastWriteTime,
                        SizeBytes = info.Length
                    });
                }
                catch
                {
                    // 单个文件读取失败不影响列表
                }
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"读取存档备份列表失败: {ex.Message}");
        }

        return list
            .OrderByDescending(b => b.CreatedAt)
            .ThenByDescending(b => b.FileName, StringComparer.Ordinal)
            .ToList();
    }

    // ==================== 备份 ====================

    public async Task<WorldBackupResult> CreateBackupAsync(
        string versionId,
        string worldName,
        string worldDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(worldName)) return Fail("缺少存档名称");
        if (string.IsNullOrWhiteSpace(worldDirectory) || !Directory.Exists(worldDirectory))
            return Fail("存档文件夹不存在");
        if (!File.Exists(Path.Combine(worldDirectory, LevelDat)))
            return Fail("存档文件夹里没有 level.dat");

        var worldBackupDir = GetWorldBackupDirectory(versionId, worldName);
        var tempPath = Path.Combine(worldBackupDir, $".tmp-{Guid.NewGuid():N}.zip");

        try
        {
            Directory.CreateDirectory(worldBackupDir);
            await CreateZipFromDirectoryAsync(worldDirectory, tempPath, cancellationToken).ConfigureAwait(false);

            var finalName = MakeBackupFileName(worldBackupDir);
            var finalPath = Path.Combine(worldBackupDir, finalName);
            File.Move(tempPath, finalPath);

            var backup = new WorldBackupInfo
            {
                FilePath = finalPath,
                FileName = finalName,
                VersionId = versionId ?? "",
                WorldName = worldName,
                CreatedAt = DateTime.Now,
                SizeBytes = new FileInfo(finalPath).Length
            };

            PruneBackups(worldBackupDir, KeepBackupCount, finalPath);
            return new WorldBackupResult { Success = true, WorldName = worldName, Backup = backup };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"备份存档失败（{worldName}）: {ex.Message}");
            return Fail($"备份失败：{ex.Message}");
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    // ==================== 还原 ====================

    public async Task<WorldBackupResult> RestoreAsync(
        string versionId,
        string worldName,
        string savesDirectory,
        string backupPath,
        bool backupCurrent = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(worldName)) return Fail("缺少存档名称");
        if (string.IsNullOrWhiteSpace(savesDirectory)) return Fail("缺少存档目录");
        if (string.IsNullOrWhiteSpace(backupPath) || !IsUnderBackupRoot(backupPath) || !File.Exists(backupPath))
            return Fail("找不到要还原的备份文件");
        if (GameLauncher.GetRunningGame() != null)
            return Fail("游戏正在运行，请先退出游戏再还原存档");

        if (!IsReadableZip(backupPath))
            return Fail("备份文件已损坏或不是有效的 zip");

        var tempDir = Path.Combine(savesDirectory, $".omcl-restore-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(savesDirectory, worldName);
        string? oldDir = null;

        try
        {
            Directory.CreateDirectory(savesDirectory);

            var extractedRoot = await Task.Run(() => ExtractWorldZip(backupPath, tempDir), cancellationToken).ConfigureAwait(false);
            if (extractedRoot == null)
                return Fail("备份文件无效：压缩包里没有找到 level.dat");

            // 还原前先把当前存档备份一份，防止误操作
            if (backupCurrent && Directory.Exists(targetDir))
            {
                var current = await CreateBackupAsync(versionId, worldName, targetDir, cancellationToken).ConfigureAwait(false);
                if (!current.Success)
                    return Fail($"还原前备份当前存档失败：{current.ErrorMessage}");
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(targetDir))
            {
                oldDir = Path.Combine(savesDirectory, $".omcl-old-{Guid.NewGuid():N}");
                Directory.Move(targetDir, oldDir);
            }

            try
            {
                Directory.Move(extractedRoot, targetDir);
            }
            catch (Exception ex)
            {
                RestoreOldDirectory(oldDir, targetDir);
                oldDir = null;
                return Fail($"写入还原后的存档失败：{ex.Message}");
            }

            if (oldDir != null)
            {
                TryDeleteDirectory(oldDir);
                oldDir = null;
            }

            return new WorldBackupResult { Success = true, WorldName = worldName };
        }
        catch (OperationCanceledException)
        {
            RestoreOldDirectory(oldDir, targetDir);
            throw;
        }
        catch (Exception ex)
        {
            RestoreOldDirectory(oldDir, targetDir);
            DebugLogger.Warn("WorldBackup", $"还原存档失败（{worldName}）: {ex.Message}");
            return Fail($"还原失败：{ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    // ==================== 导入 / 导出 ====================

    public async Task<WorldBackupResult> ImportWorldAsync(
        string zipPath,
        string savesDirectory,
        string? desiredName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return Fail("找不到要导入的压缩包");
        if (string.IsNullOrWhiteSpace(savesDirectory))
            return Fail("缺少存档目录");
        if (!IsReadableZip(zipPath))
            return Fail("压缩包已损坏或不是有效的 zip");

        var tempDir = Path.Combine(savesDirectory, $".omcl-import-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(savesDirectory);
            var extractedRoot = await Task.Run(() => ExtractWorldZip(zipPath, tempDir), cancellationToken).ConfigureAwait(false);
            if (extractedRoot == null)
                return Fail("压缩包里没有找到 level.dat，无法作为存档导入");

            var baseName = SanitizeFileName(desiredName)
                           ?? SanitizeFileName(Path.GetFileNameWithoutExtension(zipPath))
                           ?? "导入的存档";

            var finalName = baseName;
            var suffix = 2;
            while (Directory.Exists(Path.Combine(savesDirectory, finalName)))
                finalName = $"{baseName}-{suffix++}";

            Directory.Move(extractedRoot, Path.Combine(savesDirectory, finalName));
            return new WorldBackupResult { Success = true, WorldName = finalName };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"导入存档失败: {ex.Message}");
            return Fail($"导入失败：{ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    public async Task<WorldBackupResult> ExportBackupAsync(
        string backupPath,
        string targetZipPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupPath) || !IsUnderBackupRoot(backupPath) || !File.Exists(backupPath))
            return Fail("找不到要导出的备份文件");
        if (string.IsNullOrWhiteSpace(targetZipPath))
            return Fail("缺少导出路径");

        try
        {
            var dir = Path.GetDirectoryName(targetZipPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await Task.Run(() => File.Copy(backupPath, targetZipPath, true), cancellationToken).ConfigureAwait(false);
            return new WorldBackupResult { Success = true };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"导出存档备份失败: {ex.Message}");
            return Fail($"导出失败：{ex.Message}");
        }
    }

    // ==================== 删除 ====================

    public WorldBackupResult DeleteBackup(string backupPath)
    {
        if (string.IsNullOrWhiteSpace(backupPath) || !IsUnderBackupRoot(backupPath))
            return Fail("备份路径无效");
        if (!File.Exists(backupPath))
            return Fail("备份文件不存在");

        try
        {
            File.Delete(backupPath);
            return new WorldBackupResult { Success = true };
        }
        catch (Exception ex)
        {
            return Fail($"删除失败：{ex.Message}");
        }
    }

    // ==================== 退出游戏后自动备份 ====================

    /// <summary>
    /// 扫描 saves 目录，把自 <paramref name="sessionStartUtc"/> 之后有改动的存档各备份一份。
    /// 没改动或不是存档（没有 level.dat）的文件夹会跳过。
    /// </summary>
    public async Task<List<WorldBackupResult>> BackupChangedWorldsAsync(
        string versionId,
        string savesDirectory,
        DateTime sessionStartUtc,
        CancellationToken cancellationToken = default)
    {
        var results = new List<WorldBackupResult>();
        if (string.IsNullOrWhiteSpace(savesDirectory) || !Directory.Exists(savesDirectory)) return results;

        foreach (var dir in Directory.GetDirectories(savesDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = Path.GetFileName(dir);
            if (name.StartsWith(".", StringComparison.Ordinal)) continue;
            if (!File.Exists(Path.Combine(dir, LevelDat))) continue;
            if (!WorldChangedSince(dir, sessionStartUtc, cancellationToken)) continue;

            var result = await CreateBackupAsync(versionId, name, dir, cancellationToken).ConfigureAwait(false);
            results.Add(result);
            if (!result.Success)
                DebugLogger.Warn("WorldBackup", $"自动备份存档失败（{name}）: {result.ErrorMessage}");
        }

        return results;
    }

    /// <summary>存档里是否有文件在 <paramref name="sinceUtc"/> 之后被写过（递归检查）。</summary>
    internal static bool WorldChangedSince(string worldDirectory, DateTime sinceUtc, CancellationToken cancellationToken = default)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(worldDirectory, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= sinceUtc) return true;
                }
                catch
                {
                    // 单个文件取不到时间就跳过
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 目录读不完整时按"未改动"处理
        }

        return false;
    }

    // ==================== 内部工具 ====================

    private string GetWorldBackupDirectory(string versionId, string worldName)
        => Path.Combine(_backupRoot, SanitizePathSegment(versionId, "default"), SanitizePathSegment(worldName, "world"));

    private static string SanitizePathSegment(string? value, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(value) ? fallback : value!.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
            text = text.Replace(invalid, '_');
        text = text.Replace('/', '_').Replace('\\', '_').Trim('.');
        return string.IsNullOrEmpty(text) ? fallback : text;
    }

    private static string? SanitizeFileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
            text = text.Replace(invalid, '_');
        text = text.Replace('/', '_').Replace('\\', '_').Trim(' ', '.');
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private bool IsUnderBackupRoot(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetFullPath(_backupRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsReadableZip(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.Entries.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>把 zip 解到 destinationDir，返回包含 level.dat 的文件夹；找不到返回 null。</summary>
    private static string? ExtractWorldZip(string zipPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            SafeZipExtractor.ExtractArchive(archive, destinationDir);
        }

        if (File.Exists(Path.Combine(destinationDir, LevelDat))) return destinationDir;

        var dirs = Directory.GetDirectories(destinationDir);
        if (dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], LevelDat))) return dirs[0];

        return null;
    }

    private static string MakeBackupFileName(string worldBackupDir)
    {
        var baseName = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var name = baseName + ".zip";
        var suffix = 2;
        while (File.Exists(Path.Combine(worldBackupDir, name)))
            name = $"{baseName}-{suffix++}.zip";
        return name;
    }

    private async Task CreateZipFromDirectoryAsync(string sourceDirectory, string zipPath, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(sourceDirectory);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFileName(f), "session.lock", StringComparison.OrdinalIgnoreCase))
            .ToList();

        await Task.Run(() =>
        {
            using var stream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                FileStream input;
                try
                {
                    input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
                catch (IOException)
                {
                    // 游戏正在写这个文件：跳过，不让整个备份失败
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                using (input)
                {
                    var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void PruneBackups(string worldBackupDir, int keep, string keepPath)
    {
        try
        {
            var fullKeep = Path.GetFullPath(keepPath);
            var files = Directory.GetFiles(worldBackupDir, "*.zip")
                .Select(f => new FileInfo(f))
                .OrderBy(i => i.LastWriteTimeUtc)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .ToList();

            var removeCount = files.Count - keep;
            if (removeCount <= 0) return;

            foreach (var file in files)
            {
                if (removeCount <= 0) break;
                if (string.Equals(Path.GetFullPath(file.FullName), fullKeep, StringComparison.OrdinalIgnoreCase))
                    continue;
                TryDeleteFile(file.FullName);
                removeCount--;
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"清理旧存档备份失败: {ex.Message}");
        }
    }

    private static void RestoreOldDirectory(string? oldDir, string targetDir)
    {
        if (oldDir == null) return;
        try
        {
            if (!Directory.Exists(oldDir)) return;
            if (Directory.Exists(targetDir)) TryDeleteDirectory(targetDir);
            Directory.Move(oldDir, targetDir);
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("WorldBackup", $"恢复旧存档目录失败: {ex.Message}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* 清理失败不影响主流程 */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch { /* 清理失败不影响主流程 */ }
    }

    private static WorldBackupResult Fail(string message) => new() { Success = false, ErrorMessage = message };
}
