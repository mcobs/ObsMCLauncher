using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services.WorldBackup;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// WorldBackupService 单元测试：备份内容、保留份数、还原与自动备份、导入导出、路径安全。
/// 全部使用临时目录，不联网。
/// </summary>
public class WorldBackupServiceTests : IDisposable
{
    private const string VersionId = "test-1.21.1";

    private readonly string _root;
    private readonly string _savesDir;
    private readonly string _backupRoot;
    private readonly WorldBackupService _service;

    public WorldBackupServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "omcl_worldbackup_tests_" + Guid.NewGuid().ToString("N"));
        _savesDir = Path.Combine(_root, "saves");
        _backupRoot = Path.Combine(_root, "backup");
        Directory.CreateDirectory(_savesDir);
        Directory.CreateDirectory(_backupRoot);
        _service = new WorldBackupService(_backupRoot);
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

    private string CreateWorld(string worldName, string levelContent = "LEVEL-DATA", string? extraFile = null)
    {
        var dir = Path.Combine(_savesDir, worldName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "level.dat"), levelContent);

        var regionDir = Path.Combine(dir, "region");
        Directory.CreateDirectory(regionDir);
        File.WriteAllBytes(Path.Combine(regionDir, "r.0.0.mca"), new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllText(Path.Combine(dir, "session.lock"), "locked");

        if (!string.IsNullOrEmpty(extraFile))
            File.WriteAllText(Path.Combine(dir, extraFile), "extra");

        return dir;
    }

    private static void WriteZip(string zipPath, params (string Name, string Content)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using var stream = File.Create(zipPath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }

    private static string[] ReadZipEntryNames(string zipPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        return archive.Entries.Select(e => e.FullName.Replace('\\', '/')).ToArray();
    }

    // ==================== 备份 ====================

    [Fact]
    public async Task CreateBackup_ZipsWorldContent_AndSkipsSessionLock()
    {
        var worldDir = CreateWorld("MyWorld");

        var result = await _service.CreateBackupAsync(VersionId, "MyWorld", worldDir);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.Backup);
        Assert.Equal("MyWorld", result.WorldName);
        Assert.Equal(VersionId, result.Backup!.VersionId);
        Assert.Equal("MyWorld", result.Backup.WorldName);
        Assert.True(File.Exists(result.Backup.FilePath));
        Assert.True(result.Backup.SizeBytes > 0);

        var entries = ReadZipEntryNames(result.Backup.FilePath);
        Assert.Contains("level.dat", entries);
        Assert.Contains("region/r.0.0.mca", entries);
        Assert.DoesNotContain(entries, e => e.EndsWith("session.lock", StringComparison.OrdinalIgnoreCase));

        var backups = _service.GetBackups(VersionId, "MyWorld");
        Assert.Single(backups);
        Assert.Equal(result.Backup.FileName, backups[0].FileName);
        Assert.Equal(result.Backup.FilePath, backups[0].FilePath);
    }

    [Fact]
    public async Task CreateBackup_KeepsOnlyLatestFive()
    {
        var worldDir = CreateWorld("MyWorld");

        for (var i = 0; i < 7; i++)
        {
            var result = await _service.CreateBackupAsync(VersionId, "MyWorld", worldDir);
            Assert.True(result.Success, result.ErrorMessage);
            await Task.Delay(15);
        }

        var backups = _service.GetBackups(VersionId, "MyWorld");
        Assert.Equal(WorldBackupService.KeepBackupCount, backups.Count);
        Assert.Equal(WorldBackupService.KeepBackupCount, Directory.GetFiles(
            Path.Combine(_backupRoot, VersionId, "MyWorld"), "*.zip").Length);
    }

    [Fact]
    public async Task CreateBackup_MissingLevelDat_Fails()
    {
        var dir = Path.Combine(_savesDir, "broken");
        Directory.CreateDirectory(dir);

        var result = await _service.CreateBackupAsync(VersionId, "broken", dir);

        Assert.False(result.Success);
        Assert.Contains("level.dat", result.ErrorMessage);
        Assert.Empty(_service.GetBackups(VersionId, "broken"));
    }

    // ==================== 还原 ====================

    [Fact]
    public async Task Restore_ReplacesWorld_AndBacksUpCurrentState()
    {
        var worldDir = CreateWorld("MyWorld", "OLD-LEVEL", "old-only.txt");
        var backup = await _service.CreateBackupAsync(VersionId, "MyWorld", worldDir);
        Assert.True(backup.Success);

        // 改动当前存档
        File.WriteAllText(Path.Combine(worldDir, "level.dat"), "NEW-LEVEL");
        File.Delete(Path.Combine(worldDir, "old-only.txt"));
        File.WriteAllText(Path.Combine(worldDir, "new-only.txt"), "new");

        var result = await _service.RestoreAsync(VersionId, "MyWorld", _savesDir, backup.Backup!.FilePath);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("OLD-LEVEL", File.ReadAllText(Path.Combine(worldDir, "level.dat")));
        Assert.True(File.Exists(Path.Combine(worldDir, "old-only.txt")));
        Assert.False(File.Exists(Path.Combine(worldDir, "new-only.txt")));

        // 还原前自动备份了当前存档 → 备份数应为 2
        Assert.Equal(2, _service.GetBackups(VersionId, "MyWorld").Count);
    }

    [Fact]
    public async Task Restore_WithBackupCurrentDisabled_DoesNotCreateExtraBackup()
    {
        var worldDir = CreateWorld("MyWorld", "OLD-LEVEL");
        var backup = await _service.CreateBackupAsync(VersionId, "MyWorld", worldDir);
        File.WriteAllText(Path.Combine(worldDir, "level.dat"), "NEW-LEVEL");

        var result = await _service.RestoreAsync(
            VersionId, "MyWorld", _savesDir, backup.Backup!.FilePath, backupCurrent: false);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("OLD-LEVEL", File.ReadAllText(Path.Combine(worldDir, "level.dat")));
        Assert.Single(_service.GetBackups(VersionId, "MyWorld"));
    }

    [Fact]
    public async Task Restore_ZipWithoutLevelDat_FailsAndKeepsCurrentWorld()
    {
        var worldDir = CreateWorld("MyWorld", "CURRENT");
        var badBackup = Path.Combine(_backupRoot, VersionId, "MyWorld", "bad.zip");
        WriteZip(badBackup, ("notes.txt", "no world here"));

        var result = await _service.RestoreAsync(VersionId, "MyWorld", _savesDir, badBackup);

        Assert.False(result.Success);
        Assert.Contains("level.dat", result.ErrorMessage);
        Assert.Equal("CURRENT", File.ReadAllText(Path.Combine(worldDir, "level.dat")));
        Assert.False(Directory.Exists(Path.Combine(_savesDir, ".omcl-restore")));
        Assert.DoesNotContain(Directory.GetDirectories(_savesDir), d => Path.GetFileName(d).StartsWith(".omcl-"));
    }

    [Fact]
    public async Task Restore_CorruptZip_Fails()
    {
        CreateWorld("MyWorld", "CURRENT");
        var badBackup = Path.Combine(_backupRoot, VersionId, "MyWorld", "broken.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(badBackup)!);
        File.WriteAllText(badBackup, "this is not a zip");

        var result = await _service.RestoreAsync(VersionId, "MyWorld", _savesDir, badBackup);

        Assert.False(result.Success);
        Assert.Contains("损坏", result.ErrorMessage);
    }

    [Fact]
    public async Task Restore_BackupOutsideRoot_IsRejected()
    {
        CreateWorld("MyWorld", "CURRENT");
        var outside = Path.Combine(_root, "outside.zip");
        WriteZip(outside, ("level.dat", "HACKED"));

        var result = await _service.RestoreAsync(VersionId, "MyWorld", _savesDir, outside);

        Assert.False(result.Success);
        Assert.Equal("CURRENT", File.ReadAllText(Path.Combine(_savesDir, "MyWorld", "level.dat")));
    }

    // ==================== 导入 / 导出 / 删除 ====================

    [Fact]
    public async Task ImportWorld_AcceptsRootAndNestedZip_AndRenamesOnCollision()
    {
        var zipRoot = Path.Combine(_root, "exports", "MyWorld.zip");
        WriteZip(zipRoot,
            ("level.dat", "ROOT-LEVEL"),
            ("region/r.0.0.mca", "r"));

        var first = await _service.ImportWorldAsync(zipRoot, _savesDir);
        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal("MyWorld", first.WorldName);
        Assert.Equal("ROOT-LEVEL", File.ReadAllText(Path.Combine(_savesDir, "MyWorld", "level.dat")));
        Assert.True(File.Exists(Path.Combine(_savesDir, "MyWorld", "region", "r.0.0.mca")));

        // 同名再导入 → 自动改名为 MyWorld-2，不覆盖已有存档
        var second = await _service.ImportWorldAsync(zipRoot, _savesDir);
        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal("MyWorld-2", second.WorldName);
        Assert.Equal("ROOT-LEVEL", File.ReadAllText(Path.Combine(_savesDir, "MyWorld", "level.dat")));

        // 套了一层文件夹的 zip + 指定名称
        var zipNested = Path.Combine(_root, "exports", "nested.zip");
        WriteZip(zipNested,
            ("InnerFolder/level.dat", "NESTED-LEVEL"),
            ("InnerFolder/region/r.0.0.mca", "r"));

        var third = await _service.ImportWorldAsync(zipNested, _savesDir, desiredName: "NestedWorld");
        Assert.True(third.Success, third.ErrorMessage);
        Assert.Equal("NestedWorld", third.WorldName);
        Assert.Equal("NESTED-LEVEL", File.ReadAllText(Path.Combine(_savesDir, "NestedWorld", "level.dat")));
        Assert.False(Directory.Exists(Path.Combine(_savesDir, "NestedWorld", "InnerFolder")));
    }

    [Fact]
    public async Task ImportWorld_InvalidZip_OrMissingLevelDat_Fails()
    {
        var notZip = Path.Combine(_root, "exports", "bad.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(notZip)!);
        File.WriteAllText(notZip, "not a zip");
        var r1 = await _service.ImportWorldAsync(notZip, _savesDir);
        Assert.False(r1.Success);
        Assert.Contains("损坏", r1.ErrorMessage);

        var noLevel = Path.Combine(_root, "exports", "nolevel.zip");
        WriteZip(noLevel, ("readme.txt", "hi"));
        var r2 = await _service.ImportWorldAsync(noLevel, _savesDir);
        Assert.False(r2.Success);
        Assert.Contains("level.dat", r2.ErrorMessage);
    }

    [Fact]
    public async Task ImportWorld_PathTraversalZip_IsBlocked()
    {
        var zip = Path.Combine(_root, "exports", "evil.zip");
        WriteZip(zip, ("../evil.txt", "x"), ("level.dat", "fine"));

        var result = await _service.ImportWorldAsync(zip, _savesDir);

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_savesDir, "evil.txt")));
    }

    [Fact]
    public async Task ExportBackup_CopiesZip()
    {
        var worldDir = CreateWorld("MyWorld");
        var backup = await _service.CreateBackupAsync(VersionId, "MyWorld", worldDir);
        var target = Path.Combine(_root, "exports", "copy.zip");

        var result = await _service.ExportBackupAsync(backup.Backup!.FilePath, target);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(target));
        Assert.Equal(File.ReadAllBytes(backup.Backup.FilePath), File.ReadAllBytes(target));
    }

    [Fact]
    public async Task DeleteBackup_RejectsOutsidePath_AndDeletesValidBackup()
    {
        var worldDir = CreateWorld("MyWorld");
        var backup = await _service.CreateBackupAsync(VersionId, "MyWorld", worldDir);
        var outside = Path.Combine(_root, "outside.zip");
        WriteZip(outside, ("level.dat", "x"));

        var bad = _service.DeleteBackup(outside);
        Assert.False(bad.Success);
        Assert.True(File.Exists(outside));

        var ok = _service.DeleteBackup(backup.Backup!.FilePath);
        Assert.True(ok.Success, ok.ErrorMessage);
        Assert.False(File.Exists(backup.Backup.FilePath));
        Assert.Empty(_service.GetBackups(VersionId, "MyWorld"));
    }

    // ==================== 退出游戏后自动备份 ====================

    [Fact]
    public async Task BackupChangedWorlds_OnlyBacksUpWorldsModifiedSinceSessionStart()
    {
        var oldWorld = CreateWorld("OldWorld", "OLD");
        var newWorld = CreateWorld("NewWorld", "NEW");
        var nonWorld = Path.Combine(_savesDir, "NotAWorld");
        Directory.CreateDirectory(nonWorld);
        File.WriteAllText(Path.Combine(nonWorld, "notes.txt"), "hi");
        var hidden = Path.Combine(_savesDir, ".hidden");
        Directory.CreateDirectory(hidden);
        File.WriteAllText(Path.Combine(hidden, "level.dat"), "hidden");

        // 把 OldWorld 与 NotAWorld 的所有文件时间改成 2 天前
        var oldTime = DateTime.UtcNow.AddDays(-2);
        foreach (var dir in new[] { oldWorld, nonWorld })
        {
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                File.SetLastWriteTimeUtc(file, oldTime);
        }

        var sessionStart = DateTime.UtcNow.AddMinutes(-5);
        var results = await _service.BackupChangedWorldsAsync(VersionId, _savesDir, sessionStart);

        var result = Assert.Single(results);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("NewWorld", result.WorldName);
        Assert.Single(_service.GetBackups(VersionId, "NewWorld"));
        Assert.Empty(_service.GetBackups(VersionId, "OldWorld"));
        Assert.Empty(_service.GetBackups(VersionId, "NotAWorld"));
        Assert.Empty(_service.GetBackups(VersionId, ".hidden"));
    }
}
