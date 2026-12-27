using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services.Modpack;
using ObsMCLauncher.Core.Services.ModUpdate;
using ObsMCLauncher.Core.Services.Modrinth;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// ModUpdateService 的单元测试：版本选择、来源回退、发布类型过滤、下载替换、备份恢复与路径安全。
/// 全部使用临时目录与假查询/下载委托，不联网。
/// </summary>
public class ModUpdateServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _modsDir;
    private readonly string _iconDir;
    private readonly string _backupRoot;

    public ModUpdateServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "omcl_modupdate_tests_" + Guid.NewGuid().ToString("N"));
        _modsDir = Path.Combine(_root, "mods");
        _iconDir = Path.Combine(_root, "icons");
        _backupRoot = Path.Combine(_root, "backup");
        Directory.CreateDirectory(_modsDir);
        Directory.CreateDirectory(_iconDir);
        Directory.CreateDirectory(_backupRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果
        }
    }

    // ==================== 测试数据构造 ====================

    private string CreateFabricJar(string fileName, string modId, string version, string name = "")
    {
        var json = $$"""
{
  "schemaVersion": 1,
  "id": "{{modId}}",
  "version": "{{version}}",
  "name": "{{(string.IsNullOrEmpty(name) ? modId : name)}}"
}
""";
        var path = Path.Combine(_modsDir, fileName);
        using var fs = File.Create(path);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("fabric.mod.json");
        using var writer = new StreamWriter(entry.Open());
        writer.Write(json);
        return path;
    }

    private static ModUpdateCheckRequest Request(bool includePrerelease = false)
        => new()
        {
            VersionId = "test-1.21.1",
            ModsDirectory = "",
            MinecraftVersion = "1.21.1",
            LoaderType = "Fabric",
            IncludePrerelease = includePrerelease
        };

    private ModUpdateCheckRequest BuildRequest(bool includePrerelease = false)
    {
        var req = Request(includePrerelease);
        req.ModsDirectory = _modsDir;
        req.IconCacheDirectory = _iconDir;
        return req;
    }

    private static ModUpdateRemoteQueries EmptyQueries() => new()
    {
        LookupModrinthBySha1 = (_, _) => Task.FromResult<Dictionary<string, ModrinthVersion>?>(new Dictionary<string, ModrinthVersion>()),
        LookupCurseForgeByFingerprint = _ => Task.FromResult<Dictionary<uint, CurseForgeFingerprintMatch>?>(
            new Dictionary<uint, CurseForgeFingerprintMatch>()),
        GetModrinthVersions = (_, _, _, _) => Task.FromResult<List<ModrinthVersion>?>(new List<ModrinthVersion>()),
        GetCurseForgeFiles = (_, _, _) => Task.FromResult<List<CurseForgeFile>?>(new List<CurseForgeFile>()),
        GetCurseForgeFileInfo = (_, _) => Task.FromResult<CurseForgeFile?>(null),
        GetCurseForgeProjects = _ => Task.FromResult<Dictionary<int, CurseForgeMod>?>(null)
    };

    private static ModrinthVersionFile JarFile(string url, string fileName, string sha1 = "", bool primary = true) => new()
    {
        Url = url,
        Filename = fileName,
        Size = 1024,
        Primary = primary,
        Hashes = string.IsNullOrEmpty(sha1) ? null : new Dictionary<string, string> { ["sha1"] = sha1 }
    };

    private static ModUpdateInfo MakeUpdate(
        string oldFileName,
        string oldFilePath,
        string remoteFileName = "mod-new.jar",
        string? downloadUrl = "https://cdn.modrinth.com/data/x/versions/y/mod-new.jar",
        string? sha1 = null)
        => new()
        {
            FilePath = oldFilePath,
            FileName = oldFileName,
            DisplayName = "Test Mod",
            ModId = "testmod",
            CurrentVersion = "1.0.0",
            IsEnabled = !oldFileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase),
            Status = ModUpdateStatus.UpdateAvailable,
            Source = ModUpdateSource.Modrinth,
            LatestVersion = "2.0.0",
            LatestFileName = remoteFileName,
            DownloadUrl = downloadUrl,
            DownloadSha1 = sha1
        };

    private static ModUpdateRemoteQueries QueriesWithDownload(byte[] payload, Action<string>? onDownload = null) => new()
    {
        DownloadToFileAsync = (url, savePath, taskId, ct) =>
        {
            onDownload?.Invoke(url);
            Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
            File.WriteAllBytes(savePath, payload);
            return Task.CompletedTask;
        }
    };

    private static string Sha1Of(byte[] data) => Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant();

    // ==================== 检查更新 ====================

    [Fact]
    public async Task Check_Modrinth_PicksNewestCompatibleRelease_AndSkipsPrerelease()
    {
        var jarPath = CreateFabricJar("sodium-fabric-0.6.5.jar", "sodium", "0.6.5", "Sodium");
        CreateFabricJar("mystery-1.0.jar", "mystery", "1.0", "Mystery");
        var sha1 = ModpackFileHasher.ComputeForLookup(jarPath).Sha1;

        var queries = EmptyQueries();
        queries.LookupModrinthBySha1 = (hashes, _) =>
        {
            var dict = new Dictionary<string, ModrinthVersion>(StringComparer.OrdinalIgnoreCase);
            if (hashes.Contains(sha1, StringComparer.OrdinalIgnoreCase))
            {
                dict[sha1] = new ModrinthVersion
                {
                    Id = "ver-current",
                    ProjectId = "proj-sodium",
                    VersionNumber = "0.6.5",
                    VersionType = "release",
                    DatePublished = new DateTime(2026, 1, 1),
                    GameVersions = new List<string> { "1.21.1" },
                    Loaders = new List<string> { "fabric" }
                };
            }
            return Task.FromResult<Dictionary<string, ModrinthVersion>?>(dict);
        };
        queries.GetModrinthVersions = (projectId, mc, loader, _) =>
        {
            var list = new List<ModrinthVersion>
            {
                new()
                {
                    Id = "ver-current", ProjectId = projectId, VersionNumber = "0.6.5", VersionType = "release",
                    DatePublished = new DateTime(2026, 1, 1),
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" }
                },
                new()
                {
                    Id = "ver-old", ProjectId = projectId, VersionNumber = "0.6.4", VersionType = "release",
                    DatePublished = new DateTime(2025, 10, 1),
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" }
                },
                new()
                {
                    Id = "ver-new", ProjectId = projectId, VersionNumber = "0.6.6", VersionType = "release",
                    DatePublished = new DateTime(2026, 6, 1), Changelog = "## Changes\n- Faster rendering",
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" },
                    Files = new List<ModrinthVersionFile>
                    {
                        JarFile("https://cdn.modrinth.com/data/proj/versions/ver-new/sodium-fabric-0.6.6.jar",
                            "sodium-fabric-0.6.6.jar", "AABBCC")
                    }
                },
                new()
                {
                    Id = "ver-beta", ProjectId = projectId, VersionNumber = "0.6.7-beta", VersionType = "beta",
                    DatePublished = new DateTime(2026, 7, 1),
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" },
                    Files = new List<ModrinthVersionFile>
                    {
                        JarFile("https://cdn.modrinth.com/data/proj/versions/ver-beta/sodium-beta.jar", "sodium-beta.jar")
                    }
                },
                new()
                {
                    Id = "ver-wrong-mc", ProjectId = projectId, VersionNumber = "0.9.0", VersionType = "release",
                    DatePublished = new DateTime(2026, 8, 1),
                    GameVersions = new List<string> { "1.20.1" }, Loaders = new List<string> { "fabric" },
                    Files = new List<ModrinthVersionFile>
                    {
                        JarFile("https://cdn.modrinth.com/data/proj/versions/wrong-mc/x.jar", "x.jar")
                    }
                },
                new()
                {
                    Id = "ver-wrong-loader", ProjectId = projectId, VersionNumber = "0.9.1", VersionType = "release",
                    DatePublished = new DateTime(2026, 8, 2),
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "forge" },
                    Files = new List<ModrinthVersionFile>
                    {
                        JarFile("https://cdn.modrinth.com/data/proj/versions/wrong-loader/x.jar", "x.jar")
                    }
                }
            };
            return Task.FromResult<List<ModrinthVersion>?>(list);
        };

        var service = new ModUpdateService(_backupRoot, queries);
        var result = await service.CheckUpdatesAsync(BuildRequest(includePrerelease: false));

        Assert.Equal(2, result.TotalCount);

        var sodium = result.Items.Single(i => i.FileName == "sodium-fabric-0.6.5.jar");
        Assert.Equal(ModUpdateStatus.UpdateAvailable, sodium.Status);
        Assert.Equal(ModUpdateSource.Modrinth, sodium.Source);
        Assert.Equal("0.6.6", sodium.LatestVersion);
        Assert.Equal("sodium-fabric-0.6.6.jar", sodium.LatestFileName);
        Assert.Equal("AABBCC", sodium.DownloadSha1);
        Assert.Equal("https://cdn.modrinth.com/data/proj/versions/ver-new/sodium-fabric-0.6.6.jar", sodium.DownloadUrl);
        Assert.Equal("https://modrinth.com/mod/proj-sodium", sodium.PageUrl);
        Assert.Contains("Faster rendering", sodium.Changelog);
        Assert.Equal("Sodium", sodium.DisplayName);
        Assert.Equal("0.6.5", sodium.CurrentVersion);

        var mystery = result.Items.Single(i => i.FileName == "mystery-1.0.jar");
        Assert.Equal(ModUpdateStatus.Unrecognized, mystery.Status);

        Assert.Equal(1, result.UpdateCount);
        Assert.Equal(1, result.UnrecognizedCount);

        // 勾选包含测试版后，应选到 beta
        var prereleaseResult = await service.CheckUpdatesAsync(BuildRequest(includePrerelease: true));
        var sodiumPre = prereleaseResult.Items.Single(i => i.FileName == "sodium-fabric-0.6.5.jar");
        Assert.Equal("0.6.7-beta", sodiumPre.LatestVersion);
        Assert.Equal("sodium-beta.jar", sodiumPre.LatestFileName);
    }

    [Fact]
    public async Task Check_UpToDate_WhenOnlyOlderOrSameVersionExists()
    {
        var jarPath = CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5", "Sodium");
        var sha1 = ModpackFileHasher.ComputeForLookup(jarPath).Sha1;

        var queries = EmptyQueries();
        queries.LookupModrinthBySha1 = (_, _) =>
            Task.FromResult<Dictionary<string, ModrinthVersion>?>(new Dictionary<string, ModrinthVersion>
            {
                [sha1] = new()
                {
                    Id = "ver-current", ProjectId = "proj-sodium", VersionNumber = "0.6.5", VersionType = "beta",
                    DatePublished = new DateTime(2026, 5, 1),
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" }
                }
            });
        queries.GetModrinthVersions = (_, _, _, _) =>
            Task.FromResult<List<ModrinthVersion>?>(new List<ModrinthVersion>
            {
                new()
                {
                    Id = "ver-release", ProjectId = "proj-sodium", VersionNumber = "0.6.4", VersionType = "release",
                    DatePublished = new DateTime(2026, 1, 1),
                    GameVersions = new List<string> { "1.21.1" }, Loaders = new List<string> { "fabric" },
                    Files = new List<ModrinthVersionFile> { JarFile("https://example.com/a.jar", "a.jar") }
                }
            });

        var service = new ModUpdateService(_backupRoot, queries);
        var result = await service.CheckUpdatesAsync(BuildRequest());

        var item = Assert.Single(result.Items);
        Assert.Equal(ModUpdateStatus.UpToDate, item.Status);
        Assert.Equal(0, result.UpdateCount);
    }

    [Fact]
    public async Task Check_BothLookupsFail_ReportsCheckFailed()
    {
        CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5");

        var queries = EmptyQueries();
        queries.LookupModrinthBySha1 = (_, _) => Task.FromResult<Dictionary<string, ModrinthVersion>?>(null);
        queries.LookupCurseForgeByFingerprint = _ => Task.FromResult<Dictionary<uint, CurseForgeFingerprintMatch>?>(null);

        var service = new ModUpdateService(_backupRoot, queries);
        var result = await service.CheckUpdatesAsync(BuildRequest());

        var item = Assert.Single(result.Items);
        Assert.Equal(ModUpdateStatus.CheckFailed, item.Status);
        Assert.Contains("网络", item.ErrorMessage);
        Assert.Equal(1, result.FailedCount);
    }

    [Fact]
    public async Task Check_CurseForgeFallback_ParsesNewRelease_AndRespectsReleaseType()
    {
        var jarPath = CreateFabricJar("jei-15.0.0.jar", "jei", "15.0.0", "JEI");
        var fingerprint = ModpackFileHasher.ComputeForLookup(jarPath).CurseForgeFingerprint;

        var queries = EmptyQueries();
        queries.LookupCurseForgeByFingerprint = fps =>
        {
            var dict = new Dictionary<uint, CurseForgeFingerprintMatch>();
            if (fps.Contains(fingerprint))
            {
                dict[fingerprint] = new CurseForgeFingerprintMatch
                {
                    Id = 100,
                    File = new CurseForgeFingerprintFile
                    {
                        Id = 100,
                        ModId = 238222,
                        FileName = "jei-15.0.0.jar",
                        DownloadUrl = "https://edge.forgecdn.net/files/100/jei.jar"
                    }
                };
            }
            return Task.FromResult<Dictionary<uint, CurseForgeFingerprintMatch>?>(dict);
        };
        queries.GetCurseForgeFiles = (modId, gameVersion, loaderType) =>
        {
            Assert.Equal(238222, modId);
            var files = new List<CurseForgeFile>
            {
                new()
                {
                    Id = 100, ModId = modId, DisplayName = "15.0.0", FileName = "jei-15.0.0.jar",
                    ReleaseType = 1, FileDate = new DateTime(2026, 1, 1),
                    GameVersions = new List<string> { "1.21.1", "Fabric" },
                    DownloadUrl = "https://edge.forgecdn.net/files/100/jei.jar"
                },
                new()
                {
                    Id = 101, ModId = modId, DisplayName = "15.2.0", FileName = "jei-15.2.0.jar",
                    ReleaseType = 1, FileDate = new DateTime(2026, 6, 1),
                    GameVersions = new List<string> { "1.21.1", "Fabric" },
                    DownloadUrl = "https://edge.forgecdn.net/files/101/jei-15.2.0.jar",
                    Hashes = new List<CurseForgeFileHash> { new() { Algo = 1, Value = "CFSHA1" } }
                },
                new()
                {
                    Id = 102, ModId = modId, DisplayName = "16.0.0-beta", FileName = "jei-16.0.0-beta.jar",
                    ReleaseType = 2, FileDate = new DateTime(2026, 7, 1),
                    GameVersions = new List<string> { "1.21.1", "Fabric" },
                    DownloadUrl = "https://edge.forgecdn.net/files/102/jei-beta.jar"
                }
            };
            return Task.FromResult<List<CurseForgeFile>?>(files);
        };
        queries.GetCurseForgeProjects = _ =>
            Task.FromResult<Dictionary<int, CurseForgeMod>?>(new Dictionary<int, CurseForgeMod>
            {
                [238222] = new()
                {
                    Id = 238222,
                    Slug = "jei",
                    Links = new CurseForgeLinks { WebsiteUrl = "https://www.curseforge.com/minecraft/mc-mods/jei" }
                }
            });

        var service = new ModUpdateService(_backupRoot, queries);
        var result = await service.CheckUpdatesAsync(BuildRequest(includePrerelease: false));

        var item = Assert.Single(result.Items);
        Assert.Equal(ModUpdateStatus.UpdateAvailable, item.Status);
        Assert.Equal(ModUpdateSource.CurseForge, item.Source);
        Assert.Equal("15.2.0", item.LatestVersion);
        Assert.Equal("jei-15.2.0.jar", item.LatestFileName);
        Assert.Equal("CFSHA1", item.DownloadSha1);
        Assert.Equal("https://www.curseforge.com/minecraft/mc-mods/jei", item.PageUrl);

        var pre = await service.CheckUpdatesAsync(BuildRequest(includePrerelease: true));
        Assert.Equal("16.0.0-beta", Assert.Single(pre.Items).LatestVersion);
    }

    [Fact]
    public async Task Check_CurseForge_WithoutDownloadUrl_MarksManualOnly()
    {
        var jarPath = CreateFabricJar("jei-15.0.0.jar", "jei", "15.0.0");
        var fingerprint = ModpackFileHasher.ComputeForLookup(jarPath).CurseForgeFingerprint;

        var queries = EmptyQueries();
        queries.LookupCurseForgeByFingerprint = _ =>
            Task.FromResult<Dictionary<uint, CurseForgeFingerprintMatch>?>(new Dictionary<uint, CurseForgeFingerprintMatch>
            {
                [fingerprint] = new()
                {
                    Id = 100,
                    File = new CurseForgeFingerprintFile { Id = 100, ModId = 238222, FileName = "jei-15.0.0.jar" }
                }
            });
        queries.GetCurseForgeFiles = (modId, _, _) =>
            Task.FromResult<List<CurseForgeFile>?>(new List<CurseForgeFile>
            {
                new()
                {
                    Id = 100, ModId = modId, DisplayName = "15.0.0", FileName = "jei-15.0.0.jar",
                    ReleaseType = 1, FileDate = new DateTime(2026, 1, 1),
                    GameVersions = new List<string> { "1.21.1" }
                },
                new()
                {
                    Id = 103, ModId = modId, DisplayName = "16.0.0", FileName = "jei-16.0.0.jar",
                    ReleaseType = 1, FileDate = new DateTime(2026, 9, 1),
                    GameVersions = new List<string> { "1.21.1" },
                    DownloadUrl = null
                }
            });

        var service = new ModUpdateService(_backupRoot, queries);
        var result = await service.CheckUpdatesAsync(BuildRequest());

        var item = Assert.Single(result.Items);
        Assert.Equal(ModUpdateStatus.ManualOnly, item.Status);
        Assert.False(item.HasUpdate);
        Assert.Equal("16.0.0", item.LatestVersion);
        Assert.Equal(1, result.ManualCount);
    }

    // ==================== 执行更新 ====================

    [Fact]
    public async Task Apply_ReplacesFile_BacksUpOld_AndVerifiesSha1()
    {
        var oldPath = CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5");
        var newBytes = Encoding.UTF8.GetBytes("NEW-SODIUM-JAR-CONTENT");
        var update = MakeUpdate("sodium-0.6.5.jar", oldPath, "sodium-fabric-0.6.6.jar",
            sha1: Sha1Of(newBytes));

        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(newBytes));
        var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("sodium-fabric-0.6.6.jar", result.NewFileName);
        Assert.NotNull(result.NewFilePath);
        Assert.True(File.Exists(result.NewFilePath));
        Assert.Equal(newBytes, File.ReadAllBytes(result.NewFilePath!));

        Assert.False(File.Exists(oldPath));
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.EndsWith("sodium-0.6.5.jar", result.BackupPath);
        Assert.Contains(Path.Combine("backup", "Fabric 1.21.1"), result.BackupPath);

        // mods 目录里不应残留临时文件
        Assert.DoesNotContain(Directory.GetFiles(_modsDir), f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Apply_DisabledMod_StaysDisabled_AfterUpdate()
    {
        var oldPath = CreateFabricJar("journeymap-1.0.jar.disabled", "journeymap", "1.0");
        var newBytes = Encoding.UTF8.GetBytes("NEW-JM");
        var update = MakeUpdate("journeymap-1.0.jar.disabled", oldPath, "journeymap-2.0.jar", sha1: null);

        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(newBytes));
        var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("journeymap-2.0.jar.disabled", result.NewFileName);
        Assert.True(File.Exists(Path.Combine(_modsDir, "journeymap-2.0.jar.disabled")));
        Assert.False(File.Exists(oldPath));
    }

    [Fact]
    public async Task Apply_Sha1Mismatch_FailsAndLeavesOldFileUntouched()
    {
        var oldPath = CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5");
        var newBytes = Encoding.UTF8.GetBytes("TAMPERED");
        var update = MakeUpdate("sodium-0.6.5.jar", oldPath, "sodium-0.6.6.jar", sha1: "0000000000000000000000000000000000000000");

        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(newBytes));
        var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);

        Assert.False(result.Success);
        Assert.Contains("校验", result.ErrorMessage);
        Assert.True(File.Exists(oldPath));
        Assert.DoesNotContain(Directory.GetFiles(_modsDir), f => f.Contains(".omcl-update-"));
        
        // 校验失败发生在备份前：不应生成时间戳备份目录
        var instanceBackup = Path.Combine(_backupRoot, "Fabric 1.21.1");
        Assert.False(Directory.Exists(instanceBackup) && Directory.GetDirectories(instanceBackup).Length > 0);
    }

    [Fact]
    public async Task Apply_WhenTargetCannotBeWritten_RestoresOldFile()
    {
        var oldPath = CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5");
        // 目标文件名被一个同名文件夹占住 → 最后一步 File.Move 会失败，触发恢复
        Directory.CreateDirectory(Path.Combine(_modsDir, "sodium-0.6.6.jar"));
        var newBytes = Encoding.UTF8.GetBytes("NEW");
        var update = MakeUpdate("sodium-0.6.5.jar", oldPath, "sodium-0.6.6.jar");

        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(newBytes));
        var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);

        Assert.False(result.Success);
        Assert.True(File.Exists(oldPath));
        Assert.DoesNotContain(Directory.GetFiles(_modsDir), f => f.Contains(".omcl-update-"));
    }

    [Fact]
    public async Task Apply_RejectsNonHttpDownloadUrl()
    {
        var oldPath = CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5");
        var update = MakeUpdate("sodium-0.6.5.jar", oldPath, "sodium-0.6.6.jar", downloadUrl: "file:///C:/Windows/win.ini");

        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(Array.Empty<byte>()));
        var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);

        Assert.False(result.Success);
        Assert.Contains("下载地址无效", result.ErrorMessage);
        Assert.True(File.Exists(oldPath));
    }

    [Fact]
    public async Task Apply_RemoteFileNameWithPathTraversal_StaysInsideModsDirectory()
    {
        var oldPath = CreateFabricJar("sodium-0.6.5.jar", "sodium", "0.6.5");
        var newBytes = Encoding.UTF8.GetBytes("NEW");
        var update = MakeUpdate("sodium-0.6.5.jar", oldPath, "../../evil-0.6.6.jar");

        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(newBytes));
        var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("evil-0.6.6.jar", result.NewFileName);
        Assert.Equal(Path.GetFullPath(_modsDir), Path.GetFullPath(Path.GetDirectoryName(result.NewFilePath!)!));
        Assert.False(File.Exists(Path.Combine(_root, "evil-0.6.6.jar")));
    }

    [Fact]
    public async Task Apply_KeepsOnlyFiveMostRecentBackups()
    {
        var newBytes = Encoding.UTF8.GetBytes("NEW");
        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(newBytes));

        for (var i = 0; i < 7; i++)
        {
            var oldName = $"loop-{i}.jar";
            var oldPath = CreateFabricJar(oldName, "loopmod", i.ToString());
            var update = MakeUpdate(oldName, oldPath, $"loop-{i + 1}.jar");
            var result = await service.ApplyUpdateAsync("Fabric 1.21.1", _modsDir, update);
            Assert.True(result.Success, result.ErrorMessage);
            await Task.Delay(2);
        }

        var instanceBackup = Path.Combine(_backupRoot, "Fabric 1.21.1");
        var dirs = Directory.GetDirectories(instanceBackup);
        Assert.Equal(5, dirs.Length);
    }

    [Fact]
    public async Task Apply_RejectsMissingUpdateOrMissingOldFile()
    {
        var service = new ModUpdateService(_backupRoot, QueriesWithDownload(Encoding.UTF8.GetBytes("x")));

        var noUpdate = MakeUpdate("a.jar", Path.Combine(_modsDir, "a.jar"));
        noUpdate.Status = ModUpdateStatus.UpToDate;
        var r1 = await service.ApplyUpdateAsync("v", _modsDir, noUpdate);
        Assert.False(r1.Success);
        Assert.Contains("没有可下载的更新", r1.ErrorMessage);

        var missing = MakeUpdate("missing.jar", Path.Combine(_modsDir, "missing.jar"));
        var r2 = await service.ApplyUpdateAsync("v", _modsDir, missing);
        Assert.False(r2.Success);
        Assert.Contains("找不到要更新的旧文件", r2.ErrorMessage);
    }
}
