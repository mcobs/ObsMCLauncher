using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services.Download;
using ObsMCLauncher.Core.Services.Mirror;
using ObsMCLauncher.Core.Services.Modpack;
using ObsMCLauncher.Core.Services.Modrinth;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.ModUpdate;

/// <summary>
/// 联网查询与下载的可替换实现。默认实现调用 Modrinth / CurseForge 真实接口；
/// 单元测试可以换掉其中任意一项，避免联网。
/// </summary>
public sealed class ModUpdateRemoteQueries
{
    /// <summary>按 SHA-1 批量反查 Modrinth 当前版本；失败返回 null。</summary>
    public Func<IReadOnlyCollection<string>, CancellationToken, Task<Dictionary<string, ModrinthVersion>?>> LookupModrinthBySha1 { get; set; } =
        (hashes, ct) => new ModrinthService().GetVersionsByHashesAsync(hashes, ct);

    /// <summary>按 CurseForge 指纹批量反查当前文件；失败返回 null。</summary>
    public Func<IReadOnlyCollection<uint>, Task<Dictionary<uint, CurseForgeFingerprintMatch>?>> LookupCurseForgeByFingerprint { get; set; } =
        fingerprints => CurseForgeService.GetFilesByFingerprintsAsync(fingerprints);

    /// <summary>获取项目适配指定游戏版本与加载器的全部版本；失败返回 null。</summary>
    public Func<string, string?, string?, CancellationToken, Task<List<ModrinthVersion>?>> GetModrinthVersions { get; set; } =
        (projectId, gameVersion, loader, ct) => new ModrinthService().GetProjectVersionsAsync(projectId, gameVersion, loader, ct);

    /// <summary>获取 CurseForge 项目适配指定游戏版本与加载器的文件列表；失败返回 null。</summary>
    public Func<int, string?, int?, Task<List<CurseForgeFile>?>> GetCurseForgeFiles { get; set; } =
        async (modId, gameVersion, modLoaderType) =>
        {
            var response = await CurseForgeService.GetModFilesAsync(modId, gameVersion, modLoaderType).ConfigureAwait(false);
            return response?.Data;
        };

    /// <summary>获取 CurseForge 单个文件信息（用于确定当前文件发布时间）；失败返回 null。</summary>
    public Func<int, int, Task<CurseForgeFile?>> GetCurseForgeFileInfo { get; set; } =
        (modId, fileId) => CurseForgeService.GetModFileInfoAsync(modId, fileId);

    /// <summary>批量获取 CurseForge 项目信息（名称 / 页面地址）；失败返回 null。</summary>
    public Func<IEnumerable<int>, Task<Dictionary<int, CurseForgeMod>?>> GetCurseForgeProjects { get; set; } =
        ids => CurseForgeService.GetModsAsync(ids);

    /// <summary>把 URL 下载到指定路径（taskId 用于下载任务进度上报）。</summary>
    public Func<string, string, string, CancellationToken, Task> DownloadToFileAsync { get; set; } =
        DownloadWithMirrorAsync;

    /// <summary>
    /// 优先走社区镜像，失败或镜像不可用时回退官方源。
    /// 取消会以 <see cref="OperationCanceledException"/> 抛出，由调用方处理。
    /// </summary>
    public static async Task DownloadWithMirrorAsync(string url, string savePath, string taskId, CancellationToken cancellationToken)
    {
        var config = LauncherConfig.Load();
        var mirrorUrl = MirrorUrlHelper.RewriteUrl(url);

        if (!string.Equals(mirrorUrl, url, StringComparison.OrdinalIgnoreCase)
            && config.MirrorSourceMode == MirrorSourceMode.PreferMirror)
        {
            var platform = MirrorUrlHelper.GetPlatform(url);
            if (platform == MirrorPlatform.Modrinth)
                await MirrorHealthChecker.EnsureModrinthCheckedAsync().ConfigureAwait(false);
            else if (platform == MirrorPlatform.CurseForge)
                await MirrorHealthChecker.EnsureCurseForgeCheckedAsync().ConfigureAwait(false);

            var available = platform switch
            {
                MirrorPlatform.Modrinth => MirrorHealthChecker.IsModrinthMirrorAvailable,
                MirrorPlatform.CurseForge => MirrorHealthChecker.IsCurseForgeMirrorAvailable,
                _ => MirrorHealthChecker.IsMirrorAvailable
            };

            if (available)
            {
                try
                {
                    await HttpDownloadService.DownloadFileToPathAsync(mirrorUrl, savePath, taskId, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    DebugLogger.Warn("ModUpdate", $"镜像下载失败，回退官方源: {ex.Message}");
                    MirrorHealthChecker.MarkUnavailableFor(mirrorUrl);
                    TryDelete(savePath);
                }
            }
        }

        await HttpDownloadService.DownloadFileToPathAsync(url, savePath, taskId, cancellationToken).ConfigureAwait(false);
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理临时文件失败不影响主流程
        }
    }
}

/// <summary>
/// 检查已安装 Mod 的更新并执行更新（下载、校验、备份旧文件、替换；失败自动恢复）。
///
/// 匹配思路：对每个 jar 算 SHA-1 与 CurseForge 指纹，先用哈希反查当前命中的项目
/// （Modrinth 优先，CurseForge 兜底），再查项目在「当前游戏版本 + 加载器」下的版本列表，
/// 按发布时间取比当前更新的最新一个。
/// </summary>
public sealed class ModUpdateService
{
    private const int ModrinthBatchSize = 500;
    private const int CurseForgeBatchSize = 200;
    private const int MaxLookupConcurrency = 4;
    private const int KeepBackupCount = 5;

    private readonly string _backupRoot;
    private readonly ModUpdateRemoteQueries _remote;

    public ModUpdateService(string? backupRoot = null, ModUpdateRemoteQueries? remote = null)
    {
        _backupRoot = string.IsNullOrWhiteSpace(backupRoot)
            ? Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "backup", "mods")
            : backupRoot!;
        _remote = remote ?? new ModUpdateRemoteQueries();
    }

    /// <summary>更新前旧文件备份的根目录：<c>OMCL/backup/mods</c>。</summary>
    public string BackupRoot => _backupRoot;

    // ==================== 检查更新 ====================

    public async Task<ModUpdateCheckResult> CheckUpdatesAsync(
        ModUpdateCheckRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = new ModUpdateCheckResult
        {
            VersionId = request.VersionId ?? "",
            ModsDirectory = request.ModsDirectory ?? "",
            IncludePrerelease = request.IncludePrerelease
        };

        if (string.IsNullOrWhiteSpace(request.ModsDirectory) || !Directory.Exists(request.ModsDirectory))
            return result;

        var iconCacheDir = string.IsNullOrWhiteSpace(request.IconCacheDirectory)
            ? Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", "mod_icons")
            : request.IconCacheDirectory!;

        cancellationToken.ThrowIfCancellationRequested();
        var scanned = LocalModScanner.Scan(request.ModsDirectory, iconCacheDir);
        if (scanned.Count == 0) return result;

        // 1. 算哈希（大 jar 读取较慢，放到后台线程）
        var hashes = new ModpackFileHashes?[scanned.Count];
        var hashErrors = new string?[scanned.Count];
        await Task.Run(() =>
        {
            for (var i = 0; i < scanned.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    hashes[i] = ModpackFileHasher.ComputeForLookup(scanned[i].FilePath, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    hashErrors[i] = ex.Message;
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        // 2. 批量反查来源
        var modrinthLookup = new Dictionary<string, ModrinthVersion>(StringComparer.OrdinalIgnoreCase);
        var curseForgeLookup = new Dictionary<uint, CurseForgeFingerprintMatch>();
        var modrinthFailed = false;
        var curseForgeFailed = false;

        var sha1s = hashes.Where(h => h.HasValue).Select(h => h!.Value.Sha1)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var batch in Chunk(sha1s, ModrinthBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var matched = await _remote.LookupModrinthBySha1(batch, cancellationToken).ConfigureAwait(false);
                if (matched == null)
                {
                    modrinthFailed = true;
                }
                else
                {
                    foreach (var pair in matched) modrinthLookup[pair.Key] = pair.Value;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                modrinthFailed = true;
                DebugLogger.Warn("ModUpdate", $"Modrinth 哈希反查失败: {ex.Message}");
            }
        }

        var fingerprints = hashes.Where(h => h.HasValue).Select(h => h!.Value.CurseForgeFingerprint).Distinct().ToList();
        foreach (var batch in Chunk(fingerprints, CurseForgeBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var matched = await _remote.LookupCurseForgeByFingerprint(batch).ConfigureAwait(false);
                if (matched == null)
                {
                    curseForgeFailed = true;
                }
                else
                {
                    foreach (var pair in matched) curseForgeLookup[pair.Key] = pair.Value;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                curseForgeFailed = true;
                DebugLogger.Warn("ModUpdate", $"CurseForge 指纹反查失败: {ex.Message}");
            }
        }

        var allLookupsFailed = modrinthFailed && curseForgeFailed;

        // 3. 为每个文件确定来源与项目
        var pending = new List<PendingItem>();
        for (var i = 0; i < scanned.Count; i++)
        {
            var file = scanned[i];
            var meta = file.Metadata;
            var fallbackName = file.IsEnabled ? Path.GetFileNameWithoutExtension(file.FileName) : file.FileName;

            var item = new ModUpdateInfo
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                DisplayName = string.IsNullOrWhiteSpace(meta?.Name) ? fallbackName : meta!.Name,
                ModId = meta?.ModId ?? "",
                CurrentVersion = meta?.Version ?? "",
                IsEnabled = file.IsEnabled
            };
            result.Items.Add(item);

            if (hashErrors[i] != null)
            {
                item.Status = ModUpdateStatus.CheckFailed;
                item.ErrorMessage = $"计算文件哈希失败：{hashErrors[i]}";
                continue;
            }

            var h = hashes[i]!.Value;

            if (modrinthLookup.TryGetValue(h.Sha1, out var currentModrinth)
                && !string.IsNullOrWhiteSpace(currentModrinth.ProjectId))
            {
                pending.Add(new PendingItem
                {
                    Info = item,
                    Source = ModUpdateSource.Modrinth,
                    ProjectId = currentModrinth.ProjectId,
                    CurrentModrinth = currentModrinth
                });
                continue;
            }

            if (curseForgeLookup.TryGetValue(h.CurseForgeFingerprint, out var cfMatch)
                && cfMatch.File != null
                && cfMatch.File.ModId > 0)
            {
                pending.Add(new PendingItem
                {
                    Info = item,
                    Source = ModUpdateSource.CurseForge,
                    ProjectId = cfMatch.File.ModId.ToString(),
                    CfModId = cfMatch.File.ModId,
                    CfFileId = cfMatch.File.Id > 0 ? cfMatch.File.Id : cfMatch.Id
                });
                continue;
            }

            if (allLookupsFailed)
            {
                item.Status = ModUpdateStatus.CheckFailed;
                item.ErrorMessage = "网络查询失败，请稍后重试";
            }
            else
            {
                item.Status = ModUpdateStatus.Unrecognized;
            }
        }

        if (pending.Count == 0) return result;

        var mcVersion = request.MinecraftVersion?.Trim() ?? "";
        var modrinthLoader = MapModrinthLoader(request.LoaderType);
        var curseForgeLoader = MapCurseForgeLoader(request.LoaderType);

        // 4. Modrinth：每个项目查一次版本列表
        var modrinthProjectIds = pending.Where(p => p.Source == ModUpdateSource.Modrinth)
            .Select(p => p.ProjectId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var modrinthVersions = new ConcurrentDictionary<string, (List<ModrinthVersion>? List, string? Error)>(
            StringComparer.OrdinalIgnoreCase);

        await RunLimitedAsync(modrinthProjectIds, MaxLookupConcurrency, async projectId =>
        {
            try
            {
                var list = await _remote.GetModrinthVersions(projectId, mcVersion, modrinthLoader, cancellationToken)
                    .ConfigureAwait(false);
                modrinthVersions[projectId] = (list, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                modrinthVersions[projectId] = (null, ex.Message);
            }
        }).ConfigureAwait(false);

        // 5. CurseForge：每个项目查一次文件列表，并算出当前文件发布时间
        var cfModIds = pending.Where(p => p.Source == ModUpdateSource.CurseForge)
            .Select(p => p.CfModId).Distinct().ToList();
        var cfFiles = new ConcurrentDictionary<int, (List<CurseForgeFile>? List, string? Error)>();

        await RunLimitedAsync(cfModIds, MaxLookupConcurrency, async modId =>
        {
            try
            {
                var list = await _remote.GetCurseForgeFiles(modId, mcVersion, curseForgeLoader).ConfigureAwait(false);
                cfFiles[modId] = (list, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                cfFiles[modId] = (null, ex.Message);
            }
        }).ConfigureAwait(false);

        var cfFileDates = new ConcurrentDictionary<(int ModId, int FileId), DateTime?>();
        var missingCurrent = new List<(int ModId, int FileId)>();
        foreach (var p in pending.Where(p => p.Source == ModUpdateSource.CurseForge))
        {
            var key = (p.CfModId, p.CfFileId);
            if (cfFileDates.ContainsKey(key) || missingCurrent.Contains(key)) continue;

            if (cfFiles.TryGetValue(p.CfModId, out var files)
                && files.List != null
                && files.List.FirstOrDefault(f => f.Id == p.CfFileId) is { } currentFile)
            {
                cfFileDates[key] = currentFile.FileDate;
            }
            else
            {
                missingCurrent.Add(key);
            }
        }

        await RunLimitedAsync(missingCurrent, MaxLookupConcurrency, async key =>
        {
            try
            {
                var info = await _remote.GetCurseForgeFileInfo(key.ModId, key.FileId).ConfigureAwait(false);
                cfFileDates[key] = info?.FileDate;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                cfFileDates[key] = null;
            }
        }).ConfigureAwait(false);

        Dictionary<int, CurseForgeMod>? cfProjects = null;
        if (cfModIds.Count > 0)
        {
            try
            {
                cfProjects = await _remote.GetCurseForgeProjects(cfModIds).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DebugLogger.Warn("ModUpdate", $"获取 CurseForge 项目信息失败: {ex.Message}");
            }
        }

        // 6. 逐项选出最新兼容版本
        foreach (var p in pending)
        {
            if (p.Source == ModUpdateSource.Modrinth)
                ResolveModrinthItem(p, modrinthVersions, request.IncludePrerelease, mcVersion, modrinthLoader);
            else
                ResolveCurseForgeItem(p, cfFiles, cfFileDates, cfProjects, request.IncludePrerelease, mcVersion);
        }

        return result;
    }

    private static void ResolveModrinthItem(
        PendingItem p,
        ConcurrentDictionary<string, (List<ModrinthVersion>? List, string? Error)> versionsByProject,
        bool includePrerelease,
        string mcVersion,
        string? loader)
    {
        var item = p.Info;
        item.Source = ModUpdateSource.Modrinth;
        item.ProjectId = p.ProjectId;
        item.PageUrl = $"https://modrinth.com/mod/{p.ProjectId}";

        if (!versionsByProject.TryGetValue(p.ProjectId, out var entry) || entry.List == null)
        {
            item.Status = ModUpdateStatus.CheckFailed;
            item.ErrorMessage = string.IsNullOrEmpty(entry.Error) ? "查询项目版本失败" : entry.Error;
            return;
        }

        var current = p.CurrentModrinth!;
        var best = entry.List
            .Where(v => IsModrinthCompatible(v, mcVersion, loader))
            .Where(v => PassesModrinthRelease(v, includePrerelease))
            .OrderByDescending(v => v.DatePublished)
            .FirstOrDefault();

        if (best == null || best.Id == current.Id || best.DatePublished <= current.DatePublished)
        {
            item.Status = ModUpdateStatus.UpToDate;
            item.LatestVersion = best?.VersionNumber ?? current.VersionNumber;
            return;
        }

        item.LatestVersion = string.IsNullOrWhiteSpace(best.VersionNumber) ? best.Name : best.VersionNumber;
        item.PublishedAt = best.DatePublished;
        item.Changelog = best.Changelog;

        var file = PickModrinthFile(best);
        if (file == null)
        {
            item.Status = ModUpdateStatus.ManualOnly;
            item.ErrorMessage = "该版本没有可下载的文件";
            return;
        }

        item.Status = ModUpdateStatus.UpdateAvailable;
        item.LatestFileName = file.Filename;
        item.DownloadUrl = file.Url;
        item.DownloadSha1 = file.Hashes != null && file.Hashes.TryGetValue("sha1", out var sha1) ? sha1 : null;
        item.DownloadSize = file.Size;
    }

    private static void ResolveCurseForgeItem(
        PendingItem p,
        ConcurrentDictionary<int, (List<CurseForgeFile>? List, string? Error)> filesByMod,
        ConcurrentDictionary<(int ModId, int FileId), DateTime?> fileDates,
        Dictionary<int, CurseForgeMod>? projects,
        bool includePrerelease,
        string mcVersion)
    {
        var item = p.Info;
        item.Source = ModUpdateSource.CurseForge;
        item.ProjectId = p.CfModId.ToString();
        if (projects != null && projects.TryGetValue(p.CfModId, out var project)
            && !string.IsNullOrWhiteSpace(project.Links?.WebsiteUrl))
        {
            item.PageUrl = project.Links!.WebsiteUrl;
        }

        if (!filesByMod.TryGetValue(p.CfModId, out var entry) || entry.List == null)
        {
            item.Status = ModUpdateStatus.CheckFailed;
            item.ErrorMessage = string.IsNullOrEmpty(entry.Error) ? "查询项目文件失败" : entry.Error;
            return;
        }

        var best = entry.List
            .Where(f => IsCurseForgeCompatible(f, mcVersion))
            .Where(f => includePrerelease || f.ReleaseType == 1)
            .OrderByDescending(f => f.FileDate)
            .FirstOrDefault();

        if (best == null || best.Id == p.CfFileId)
        {
            item.Status = ModUpdateStatus.UpToDate;
            item.LatestVersion = best?.DisplayName;
            return;
        }

        fileDates.TryGetValue((p.CfModId, p.CfFileId), out var currentDate);
        if (currentDate.HasValue && best.FileDate <= currentDate.Value)
        {
            item.Status = ModUpdateStatus.UpToDate;
            item.LatestVersion = best.DisplayName;
            return;
        }

        item.LatestVersion = string.IsNullOrWhiteSpace(best.DisplayName) ? best.FileName : best.DisplayName;
        item.LatestFileName = best.FileName;
        item.PublishedAt = best.FileDate;
        item.DownloadSize = best.FileLength;
        item.DownloadSha1 = best.Hashes?.FirstOrDefault(h => h.Algo == 1)?.Value;

        if (string.IsNullOrWhiteSpace(best.DownloadUrl))
        {
            item.Status = ModUpdateStatus.ManualOnly;
            item.ErrorMessage = "作者不允许第三方下载，请到 CurseForge 页面手动更新";
            return;
        }

        item.Status = ModUpdateStatus.UpdateAvailable;
        item.DownloadUrl = best.DownloadUrl;
    }

    private static bool IsModrinthCompatible(ModrinthVersion version, string mcVersion, string? loader)
    {
        if (version.Files == null || version.Files.Count == 0) return false;

        if (!string.IsNullOrEmpty(mcVersion)
            && !version.GameVersions.Any(v => v.Equals(mcVersion, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (!string.IsNullOrEmpty(loader)
            && !version.Loaders.Any(l => l.Equals(loader, StringComparison.OrdinalIgnoreCase)))
            return false;

        return true;
    }

    private static bool PassesModrinthRelease(ModrinthVersion version, bool includePrerelease) =>
        includePrerelease
        || string.IsNullOrEmpty(version.VersionType)
        || string.Equals(version.VersionType, "release", StringComparison.OrdinalIgnoreCase);

    private static bool IsCurseForgeCompatible(CurseForgeFile file, string mcVersion)
    {
        if (string.IsNullOrEmpty(mcVersion)) return true;
        return file.GameVersions.Any(v => v.Equals(mcVersion, StringComparison.OrdinalIgnoreCase));
    }

    private static ModrinthVersionFile? PickModrinthFile(ModrinthVersion version)
    {
        if (version.Files == null || version.Files.Count == 0) return null;
        var primary = version.Files.FirstOrDefault(f => f.Primary && !string.IsNullOrWhiteSpace(f.Url));
        if (primary != null) return primary;
        return version.Files.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.Url));
    }

    /// <summary>实例加载器 → Modrinth loaders 取值；未知 / 原版返回 null（不做加载器过滤）。</summary>
    internal static string? MapModrinthLoader(string? loaderType) => loaderType?.Trim().ToLowerInvariant() switch
    {
        "fabric" => "fabric",
        "quilt" => "quilt",
        "forge" => "forge",
        "neoforge" => "neoforge",
        _ => null
    };

    /// <summary>实例加载器 → CurseForge modLoaderType；未知 / 原版返回 null。</summary>
    internal static int? MapCurseForgeLoader(string? loaderType) => loaderType?.Trim().ToLowerInvariant() switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => null
    };

    // ==================== 执行更新 ====================

    /// <summary>
    /// 下载并替换一个 Mod。旧文件先移到 <c>OMCL/backup/mods/&lt;实例名&gt;/&lt;时间戳&gt;/</c>；
    /// 下载、校验或替换任一步失败都会恢复旧文件。
    /// </summary>
    public async Task<ModUpdateApplyResult> ApplyUpdateAsync(
        string versionId,
        string modsDirectory,
        ModUpdateInfo update,
        CancellationToken cancellationToken = default)
    {
        var fail = new ModUpdateApplyResult { FileName = update.FileName };

        if (update.Status != ModUpdateStatus.UpdateAvailable || string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            fail.ErrorMessage = "没有可下载的更新";
            return fail;
        }

        if (!Uri.TryCreate(update.DownloadUrl, UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            fail.ErrorMessage = "下载地址无效";
            return fail;
        }

        if (string.IsNullOrWhiteSpace(modsDirectory) || !Directory.Exists(modsDirectory))
        {
            fail.ErrorMessage = "mods 文件夹不存在";
            return fail;
        }

        var oldFileName = string.IsNullOrWhiteSpace(update.FileName) ? Path.GetFileName(update.FilePath) : update.FileName;
        if (string.IsNullOrWhiteSpace(oldFileName))
        {
            fail.ErrorMessage = "缺少本地文件名";
            return fail;
        }

        var oldPath = update.FilePath;
        if (string.IsNullOrWhiteSpace(oldPath) || !File.Exists(oldPath))
            oldPath = Path.Combine(modsDirectory, oldFileName);

        if (!File.Exists(oldPath))
        {
            fail.ErrorMessage = "找不到要更新的旧文件";
            return fail;
        }

        // 只允许操作 mods 目录内的文件
        var modsRoot = Path.GetFullPath(modsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        var fullOldPath = Path.GetFullPath(oldPath);
        if (!fullOldPath.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase))
        {
            fail.ErrorMessage = "文件路径不在 mods 目录内";
            return fail;
        }

        oldFileName = Path.GetFileName(fullOldPath);
        fail.FileName = oldFileName;

        var wasDisabled = oldFileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        var oldBaseName = wasDisabled ? oldFileName[..^".disabled".Length] : oldFileName;
        var remoteJar = NormalizeRemoteJarName(update.LatestFileName);
        var targetBase = remoteJar
                         ?? (oldBaseName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? oldBaseName : "mod-update.jar");
        var targetFileName = wasDisabled ? targetBase + ".disabled" : targetBase;
        var targetPath = Path.Combine(modsDirectory, targetFileName);

        if (File.Exists(targetPath) && !string.Equals(Path.GetFullPath(targetPath), fullOldPath, StringComparison.OrdinalIgnoreCase))
        {
            fail.ErrorMessage = $"目标文件已存在：{targetFileName}";
            return fail;
        }

        var tempPath = Path.Combine(modsDirectory, $".omcl-update-{Guid.NewGuid():N}.tmp");
        var displayName = string.IsNullOrWhiteSpace(update.DisplayName) ? oldFileName : update.DisplayName;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            // 1. 下载
            var task = DownloadTaskManager.Instance.AddTask($"更新 Mod: {displayName}", DownloadTaskType.Mod, linkedCts, canPause: true);
            try
            {
                await _remote.DownloadToFileAsync(update.DownloadUrl!, tempPath, task.Id, linkedCts.Token).ConfigureAwait(false);
                DownloadTaskManager.Instance.CompleteTask(task.Id);
            }
            catch (OperationCanceledException)
            {
                DownloadTaskManager.Instance.CancelTask(task.Id);
                throw;
            }
            catch (Exception ex)
            {
                DownloadTaskManager.Instance.FailTask(task.Id, ex.Message);
                fail.ErrorMessage = $"下载失败：{ex.Message}";
                return fail;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 2. 校验哈希（远端提供时）
            if (!string.IsNullOrWhiteSpace(update.DownloadSha1))
            {
                string actualSha1;
                try
                {
                    actualSha1 = await Task.Run(() => ModpackFileHasher.ComputeForLookup(tempPath, cancellationToken).Sha1,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    fail.ErrorMessage = $"校验下载文件失败：{ex.Message}";
                    return fail;
                }

                if (!actualSha1.Equals(update.DownloadSha1.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    fail.ErrorMessage = "文件校验失败（SHA-1 不一致）";
                    return fail;
                }
            }

            // 3. 备份旧文件
            var instanceBackupRoot = Path.Combine(_backupRoot, SanitizePathSegment(versionId));
            var backupDir = Path.Combine(instanceBackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            if (Directory.Exists(backupDir))
                backupDir += "-" + Guid.NewGuid().ToString("N")[..4];

            string backupPath;
            try
            {
                Directory.CreateDirectory(backupDir);
                backupPath = Path.Combine(backupDir, oldFileName);
                File.Move(fullOldPath, backupPath);
            }
            catch (Exception ex)
            {
                fail.ErrorMessage = $"备份旧文件失败：{ex.Message}";
                return fail;
            }

            // 4. 放入新文件；失败则恢复旧文件
            try
            {
                File.Move(tempPath, targetPath);
            }
            catch (Exception ex)
            {
                TryRestore(backupPath, fullOldPath);
                fail.ErrorMessage = $"写入新文件失败：{ex.Message}";
                return fail;
            }

            PruneOldBackups(instanceBackupRoot, KeepBackupCount);

            return new ModUpdateApplyResult
            {
                Success = true,
                FileName = oldFileName,
                NewFileName = targetFileName,
                NewFilePath = targetPath,
                BackupPath = backupPath
            };
        }
        finally
        {
            ModUpdateRemoteQueries.TryDelete(tempPath);
        }
    }

    private static string? NormalizeRemoteJarName(string? remoteName)
    {
        if (string.IsNullOrWhiteSpace(remoteName)) return null;

        var name = Path.GetFileName(remoteName.Replace('\\', '/')).Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');

        if (name.Length == 0 || name == "." || name == "..") return null;
        if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return null;
        return name;
    }

    private static string SanitizePathSegment(string? value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "default" : value!.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
            text = text.Replace(invalid, '_');
        // 版本名里的路径分隔符（如整合包名带 /）也必须消掉
        text = text.Replace('/', '_').Replace('\\', '_').Trim('.');
        return string.IsNullOrEmpty(text) ? "default" : text;
    }

    private static void TryRestore(string backupPath, string oldPath)
    {
        try
        {
            if (File.Exists(backupPath) && !File.Exists(oldPath))
                File.Move(backupPath, oldPath);
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("ModUpdate", $"恢复旧文件失败: {ex.Message}");
        }
    }

    private static void PruneOldBackups(string instanceBackupRoot, int keep)
    {
        try
        {
            if (!Directory.Exists(instanceBackupRoot)) return;
            var stale = Directory.GetDirectories(instanceBackupRoot)
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .Skip(keep)
                .ToList();
            foreach (var dir in stale)
            {
                try { Directory.Delete(dir, true); }
                catch { /* 单个备份删不掉不影响结果 */ }
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("ModUpdate", $"清理旧备份失败: {ex.Message}");
        }
    }

    // ==================== 小工具 ====================

    private static async Task RunLimitedAsync<T>(IEnumerable<T> items, int maxConcurrency, Func<T, Task> action)
    {
        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = items.Select(async item =>
        {
            await semaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                await action(item).ConfigureAwait(false);
            }
            finally
            {
                semaphore.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static List<List<T>> Chunk<T>(List<T> source, int size)
    {
        var batches = new List<List<T>>();
        for (var i = 0; i < source.Count; i += size)
        {
            var count = Math.Min(size, source.Count - i);
            batches.Add(source.GetRange(i, count));
        }
        return batches;
    }

    private sealed class PendingItem
    {
        public ModUpdateInfo Info { get; init; } = null!;
        public ModUpdateSource Source { get; init; }
        public string ProjectId { get; init; } = "";
        public ModrinthVersion? CurrentModrinth { get; init; }
        public int CfModId { get; init; }
        public int CfFileId { get; init; }
    }
}
