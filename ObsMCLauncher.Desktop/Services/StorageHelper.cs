using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Desktop.Services;

/// <summary>
/// 文件选择器适配。
/// 桌面端选择器返回真实本地路径；Android 端是 SAF 的 content:// 地址，只能用流读写。
/// 导入类统一先落到应用缓存目录拿本地路径，导出类用 <see cref="SaveTarget"/> 先写本地临时文件再回写。
/// </summary>
public static class StorageHelper
{
    public static string GetCacheDirectory(string sub)
    {
        var dir = Path.Combine(VersionInfo.GetAppBaseDirectory(), "OMCL", "cache", sub);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string SanitizeFileName(string? name, string fallback = "file")
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;

        var trimmed = Path.GetFileName(name.Trim());
        foreach (var c in Path.GetInvalidFileNameChars())
            trimmed = trimmed.Replace(c, '_');

        return string.IsNullOrWhiteSpace(trimmed) ? fallback : trimmed;
    }

    private static string BuildUniquePath(string dir, string fileName)
    {
        var safeName = SanitizeFileName(fileName);
        var path = Path.Combine(dir, safeName);
        if (!File.Exists(path)) return path;

        var stem = Path.GetFileNameWithoutExtension(safeName);
        var ext = Path.GetExtension(safeName);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    /// <summary>
    /// 把选择器返回的文件解析成本地可读路径。
    /// 桌面直接取本地路径；Android 复制到指定目录（默认导入缓存）后返回。
    /// </summary>
    public static async Task<string?> GetReadablePathAsync(IStorageFile file, string? androidCopyDirectory = null)
    {
        if (!OperatingSystem.IsAndroid())
        {
            var local = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local)) return local;
        }

        try
        {
            var dir = androidCopyDirectory ?? GetCacheDirectory("import");
            Directory.CreateDirectory(dir);
            var target = BuildUniquePath(dir, file.Name);

            await using var source = await file.OpenReadAsync();
            await using var destination = File.Create(target);
            await source.CopyToAsync(destination);
            return target;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> ReadAllTextAsync(IStorageFile file)
    {
        try
        {
            if (OperatingSystem.IsAndroid())
            {
                await using var stream = await file.OpenReadAsync();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return await reader.ReadToEndAsync();
            }

            var local = await GetReadablePathAsync(file);
            return local != null && File.Exists(local)
                ? await File.ReadAllTextAsync(local)
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<bool> WriteTextAsync(IStorageFile file, string text)
    {
        try
        {
            if (!OperatingSystem.IsAndroid())
            {
                var local = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(local))
                {
                    await File.WriteAllTextAsync(local, text);
                    return true;
                }
            }

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> CopyLocalFileToPickedAsync(string localPath, IStorageFile file)
    {
        try
        {
            await using var source = File.OpenRead(localPath);
            await using var destination = await file.OpenWriteAsync();
            await source.CopyToAsync(destination);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 导出/下载目标。桌面直接写用户选的路径；Android 先写临时文件，<see cref="CommitAsync"/> 时整体复制到选择位置。
    /// </summary>
    public sealed class SaveTarget
    {
        public string LocalPath { get; }
        public string DisplayName { get; }
        private readonly IStorageFile? _picked;
        private readonly bool _isTemp;

        internal SaveTarget(string localPath, string displayName, IStorageFile? picked, bool isTemp)
        {
            LocalPath = localPath;
            DisplayName = displayName;
            _picked = picked;
            _isTemp = isTemp;
        }

        public async Task<bool> CommitAsync()
        {
            if (_picked == null || !_isTemp)
            {
                if (_isTemp) Cleanup();
                return true;
            }

            var ok = await CopyLocalFileToPickedAsync(LocalPath, _picked);
            if (ok) Cleanup();
            return ok;
        }

        /// <summary>把临时目录里实际下载出的文件复制到用户选择的位置（文件名可能与建议名不同）。</summary>
        public async Task<bool> CommitFromLocalPathAsync(string localPath)
        {
            if (_picked == null) return true;

            var ok = await CopyLocalFileToPickedAsync(localPath, _picked);
            if (ok)
            {
                try { if (File.Exists(localPath)) File.Delete(localPath); } catch { }
            }
            Cleanup();
            return ok;
        }

        public void Cleanup()
        {
            if (!_isTemp) return;

            try { if (File.Exists(LocalPath)) File.Delete(LocalPath); } catch { }

            try
            {
                var dir = Path.GetDirectoryName(LocalPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) &&
                    !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
            catch
            {
            }
        }
    }

    /// <summary>弹出保存对话框并返回保存目标；Android 上本地路径指向缓存临时文件。</summary>
    public static async Task<SaveTarget?> PickSaveTargetAsync(
        string title,
        string suggestedName,
        string? defaultExtension = null,
        IReadOnlyList<FilePickerFileType>? fileTypes = null,
        string? defaultDir = null,
        string? localFileName = null)
    {
        var storage = AppHost.StorageProvider;
        if (storage == null) return null;

        var options = new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = defaultExtension,
            FileTypeChoices = fileTypes
        };

        if (!OperatingSystem.IsAndroid() && !string.IsNullOrWhiteSpace(defaultDir))
        {
            try
            {
                if (!Directory.Exists(defaultDir)) Directory.CreateDirectory(defaultDir);
                options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(defaultDir)));
            }
            catch
            {
            }
        }

        var picked = await storage.SaveFilePickerAsync(options);
        if (picked == null) return null;

        if (!OperatingSystem.IsAndroid())
        {
            var local = picked.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local))
                return new SaveTarget(local, picked.Name, picked, isTemp: false);
        }

        // 每次保存一个独立临时目录，避免下载服务按自己的命名落盘时误读其它文件
        var dir = Path.Combine(GetCacheDirectory("export"), Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var tempPath = BuildUniquePath(dir, localFileName ?? picked.Name);
        return new SaveTarget(tempPath, picked.Name, picked, isTemp: true);
    }
}
