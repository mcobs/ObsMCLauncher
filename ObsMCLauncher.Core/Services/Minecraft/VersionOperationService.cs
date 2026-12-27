using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Plugins.Events;
using ObsMCLauncher.Core.Utils;

namespace ObsMCLauncher.Core.Services.Minecraft;

/// <summary>
/// 实例（版本）克隆 / 重命名。
///
/// - 重命名：versions/&lt;旧名&gt; → versions/&lt;新名&gt;，同步改 &lt;旧名&gt;.json / &lt;旧名&gt;.jar 文件名与 JSON 内 id，
///   以及配置里的选中版本 / 分组映射 / 遗留隔离列表；失败回滚。
/// - 克隆：复制版本文件夹为新的实例名；默认只复制版本本体（不含 mods / saves / config 等运行数据），
///   若该版本开启了版本隔离且 includeRunData=true，则连同运行数据一起复制（跳过 session.lock）。
/// - 正在运行的版本禁止克隆 / 重命名；有别的版本 inheritsFrom 它时禁止重命名。
/// </summary>
public sealed class VersionOperationService
{
    private static readonly HashSet<string> RunDataEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "mods", "saves", "resourcepacks", "shaderpacks", "config",
        "logs", "crash-reports", "screenshots", "backups",
        "options.txt", "optionsof.txt", "servers.dat",
        "usercache.json", "usernamecache.json", "session.lock"
    };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private const int MaxNameLength = 80;

    /// <summary>当前正在运行的游戏版本（测试可替换）。</summary>
    internal static Func<string?> RunningVersionProvider { get; set; } = () => GameLauncher.GetRunningGame()?.VersionId;

    private readonly string _gameDirectory;
    private readonly Func<LauncherConfig> _loadConfig;
    private readonly Action<LauncherConfig> _saveConfig;

    public VersionOperationService(
        string? gameDirectory = null,
        Func<LauncherConfig>? loadConfig = null,
        Action<LauncherConfig>? saveConfig = null)
    {
        _loadConfig = loadConfig ?? LauncherConfig.Load;
        _saveConfig = saveConfig ?? (config => config.Save());
        _gameDirectory = string.IsNullOrWhiteSpace(gameDirectory)
            ? _loadConfig().GameDirectory
            : gameDirectory!;
    }

    public string GameDirectory => _gameDirectory;

    private string VersionsRoot => Path.Combine(_gameDirectory, "versions");

    // ==================== 校验 ====================

    /// <summary>只校验名称格式，不检查是否重名。</summary>
    public static string? ValidateNameFormat(string? name)
    {
        var text = (name ?? string.Empty).Trim();
        if (text.Length == 0) return "版本名称不能为空";
        if (text.Length > MaxNameLength) return $"版本名称不能超过 {MaxNameLength} 个字符";
        if (text is "." or "..") return "版本名称不能是 . 或 ..";
        if (text.EndsWith('.')) return "版本名称不能以点结尾";
        if (text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || text.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            return "版本名称不能包含 / \\ : * ? \" < > | 等字符";
        if (ReservedNames.Contains(text)) return "版本名称不能使用系统保留名";
        return null;
    }

    /// <summary>校验名称格式并检查当前游戏目录下是否已有同名版本。</summary>
    public string? ValidateNewName(string? name)
    {
        var error = ValidateNameFormat(name);
        if (error != null) return error;

        var text = name!.Trim();
        var target = Path.Combine(VersionsRoot, text);
        if (Directory.Exists(target) || File.Exists(target))
            return $"已存在名为“{text}”的版本";
        return null;
    }

    /// <summary>判断版本是否开启了版本隔离（版本级设置优先，其次全局默认）。</summary>
    public bool IsVersionIsolated(string versionId)
    {
        try
        {
            var versionDir = Path.Combine(VersionsRoot, versionId);
            var setting = VersionConfigService.GetVersionIsolation(versionDir);
            if (setting.HasValue) return setting.Value;
            return _loadConfig().GameDirectoryType == GameDirectoryType.VersionFolder;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsVersionRunning(string versionId)
    {
        var running = RunningVersionProvider();
        return !string.IsNullOrEmpty(running)
               && string.Equals(running, versionId, StringComparison.OrdinalIgnoreCase);
    }

    // ==================== 克隆 ====================

    public async Task<VersionOperationResult> CloneAsync(
        string sourceVersionId,
        string newName,
        bool includeRunData = false,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = await CloneInternalAsync(sourceVersionId, newName, includeRunData, progress, cancellationToken)
            .ConfigureAwait(false);
        FireVersionChangedEvent("Clone", result);
        return result;
    }

    private async Task<VersionOperationResult> CloneInternalAsync(
        string sourceVersionId,
        string? newName,
        bool includeRunData,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var result = new VersionOperationResult
        {
            SourceVersionId = (sourceVersionId ?? string.Empty).Trim(),
            NewVersionId = (newName ?? string.Empty).Trim()
        };

        var sourceId = result.SourceVersionId;
        var targetName = result.NewVersionId;
        string? targetDir = null;

        try
        {
            if (sourceId.Length == 0) return Fail(result, "缺少源版本名称");

            var sourceDir = Path.Combine(VersionsRoot, sourceId);
            if (!Directory.Exists(sourceDir) || !File.Exists(Path.Combine(sourceDir, $"{sourceId}.json")))
                return Fail(result, $"找不到版本“{sourceId}”");

            if (IsVersionRunning(sourceId))
                return Fail(result, "该版本正在运行，请先退出游戏再克隆");

            if (string.Equals(targetName, sourceId, StringComparison.OrdinalIgnoreCase))
                return Fail(result, "新名称不能与原名称相同");

            var nameError = ValidateNewName(targetName);
            if (nameError != null) return Fail(result, nameError);

            targetDir = Path.Combine(VersionsRoot, targetName);
            if (Directory.Exists(targetDir))
                return Fail(result, $"已存在名为“{targetName}”的版本");

            var copyRunData = includeRunData && IsVersionIsolated(sourceId);

            await CopyDirectoryAsync(sourceDir, targetDir, copyRunData, progress, cancellationToken)
                .ConfigureAwait(false);

            // 目标里的版本 JSON / JAR 改成新名字，并更新 JSON 里的 id
            RenameVersionFilesInside(targetDir, sourceId, targetName);

            result.Success = true;
            return result;
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(targetDir);
            return Fail(result, "已取消");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(targetDir);
            DebugLogger.Error("VersionOp", $"克隆版本失败: {ex.Message}");
            return Fail(result, $"克隆失败：{ex.Message}");
        }
    }

    // ==================== 重命名 ====================

    public async Task<VersionOperationResult> RenameAsync(
        string sourceVersionId,
        string newName,
        CancellationToken cancellationToken = default)
    {
        var result = await RenameInternalAsync(sourceVersionId, newName, cancellationToken).ConfigureAwait(false);
        FireVersionChangedEvent("Rename", result);
        return result;
    }

    private async Task<VersionOperationResult> RenameInternalAsync(
        string sourceVersionId,
        string? newName,
        CancellationToken cancellationToken)
    {
        var result = new VersionOperationResult
        {
            SourceVersionId = (sourceVersionId ?? string.Empty).Trim(),
            NewVersionId = (newName ?? string.Empty).Trim()
        };

        var sourceId = result.SourceVersionId;
        var targetName = result.NewVersionId;

        if (sourceId.Length == 0) return Fail(result, "缺少版本名称");

        var oldDir = Path.Combine(VersionsRoot, sourceId);
        var newDir = Path.Combine(VersionsRoot, targetName);
        var oldJsonPath = Path.Combine(oldDir, $"{sourceId}.json");

        if (!Directory.Exists(oldDir) || !File.Exists(oldJsonPath))
            return Fail(result, $"找不到版本“{sourceId}”");

        if (IsVersionRunning(sourceId))
            return Fail(result, "该版本正在运行，请先退出游戏再重命名");

        if (string.Equals(targetName, sourceId, StringComparison.OrdinalIgnoreCase))
            return Fail(result, "新名称与原名称相同");

        var nameError = ValidateNewName(targetName);
        if (nameError != null) return Fail(result, nameError);

        var dependents = FindDependentVersions(sourceId);
        if (dependents.Count > 0)
        {
            var sample = string.Join("、", dependents.Take(3)) + (dependents.Count > 3 ? " 等" : "");
            return Fail(result, $"有 {dependents.Count} 个版本继承自它（{sample}），重命名后这些版本将无法启动，请先处理");
        }

        string? originalJson = null;
        var jsonFileRenamed = false;
        var jarFileRenamed = false;
        var dirMoved = false;

        try
        {
            originalJson = File.ReadAllText(oldJsonPath);
            var updatedJson = UpdateVersionJsonId(originalJson, targetName);

            var newJsonPath = Path.Combine(oldDir, $"{targetName}.json");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(oldJsonPath, newJsonPath);
            jsonFileRenamed = true;
            File.WriteAllText(newJsonPath, updatedJson);

            var oldJarPath = Path.Combine(oldDir, $"{sourceId}.jar");
            var newJarPath = Path.Combine(oldDir, $"{targetName}.jar");
            if (File.Exists(oldJarPath))
            {
                File.Move(oldJarPath, newJarPath);
                jarFileRenamed = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() => Directory.Move(oldDir, newDir), cancellationToken).ConfigureAwait(false);
            dirMoved = true;

            // 同步启动器配置
            var config = _loadConfig();
            var selectedChanged = string.Equals(config.SelectedVersion, sourceId, StringComparison.OrdinalIgnoreCase);

            if (config.VersionGroupMappings != null && config.VersionGroupMappings.Count > 0)
            {
                var key = config.VersionGroupMappings.Keys
                    .FirstOrDefault(k => string.Equals(k, sourceId, StringComparison.OrdinalIgnoreCase));
                if (key != null)
                {
                    var groupId = config.VersionGroupMappings[key];
                    config.VersionGroupMappings.Remove(key);
                    config.VersionGroupMappings[targetName] = groupId;
                }
            }

            if (config.VersionIsolationSettings != null)
            {
                foreach (var setting in config.VersionIsolationSettings)
                {
                    if (string.Equals(setting.VersionId, sourceId, StringComparison.OrdinalIgnoreCase))
                        setting.VersionId = targetName;
                }
            }

            if (selectedChanged) config.SelectedVersion = targetName;
            _saveConfig(config);
            result.SelectedVersionChanged = selectedChanged;

            result.Success = true;
            if (selectedChanged)
            {
                PluginContext.TriggerGlobalEvent(IPluginContext.EventNames.VersionSelected,
                    new VersionSelectedEventArgs { VersionId = targetName, PreviousVersionId = sourceId });
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            TryRollbackRename(oldDir, newDir, sourceId, targetName, originalJson, jsonFileRenamed, jarFileRenamed, dirMoved);
            return Fail(result, "已取消");
        }
        catch (Exception ex)
        {
            DebugLogger.Error("VersionOp", $"重命名版本失败: {ex.Message}");
            TryRollbackRename(oldDir, newDir, sourceId, targetName, originalJson, jsonFileRenamed, jarFileRenamed, dirMoved);
            return Fail(result, $"重命名失败：{ex.Message}");
        }
    }

    // ==================== 内部工具 ====================

    private async Task CopyDirectoryAsync(
        string sourceDir,
        string targetDir,
        bool copyRunData,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var files = new List<(string Source, string Relative, long Length)>();

        foreach (var entry in Directory.EnumerateFileSystemEntries(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = Path.GetFileName(entry);
            if (!copyRunData && RunDataEntries.Contains(name)) continue;

            if (File.Exists(entry))
            {
                if (IsSessionLock(entry)) continue;
                files.Add((entry, name, new FileInfo(entry).Length));
            }
            else if (Directory.Exists(entry))
            {
                foreach (var file in Directory.EnumerateFiles(entry, "*", SearchOption.AllDirectories))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsSessionLock(file)) continue;
                    files.Add((file, Path.GetRelativePath(sourceDir, file), new FileInfo(file).Length));
                }
            }
        }

        var totalBytes = files.Sum(f => f.Length);
        long copiedBytes = 0;
        progress?.Report(0);

        Directory.CreateDirectory(targetDir);

        await Task.Run(async () =>
        {
            var buffer = new byte[81920];
            foreach (var (source, relative, _) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var destination = Path.Combine(targetDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                using var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, buffer.Length, useAsync: true);
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, buffer.Length, useAsync: true);

                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    copiedBytes += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Min(1.0, (double)copiedBytes / totalBytes));
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        progress?.Report(1);
    }

    private static bool IsSessionLock(string path) =>
        string.Equals(Path.GetFileName(path), "session.lock", StringComparison.OrdinalIgnoreCase);

    /// <summary>把版本目录里的 &lt;oldId&gt;.json / &lt;oldId&gt;.jar 改成新名字，并更新 JSON 的 id。</summary>
    private static void RenameVersionFilesInside(string versionDir, string oldId, string newId)
    {
        var oldJsonPath = Path.Combine(versionDir, $"{oldId}.json");
        var newJsonPath = Path.Combine(versionDir, $"{newId}.json");
        if (!File.Exists(oldJsonPath))
            throw new FileNotFoundException($"新版本目录中缺少 {oldId}.json");

        var originalJson = File.ReadAllText(oldJsonPath);
        var updatedJson = UpdateVersionJsonId(originalJson, newId);

        if (!string.Equals(oldJsonPath, newJsonPath, StringComparison.OrdinalIgnoreCase))
            File.Move(oldJsonPath, newJsonPath);
        File.WriteAllText(newJsonPath, updatedJson);

        var oldJarPath = Path.Combine(versionDir, $"{oldId}.jar");
        var newJarPath = Path.Combine(versionDir, $"{newId}.jar");
        if (File.Exists(oldJarPath) && !string.Equals(oldJarPath, newJarPath, StringComparison.OrdinalIgnoreCase))
            File.Move(oldJarPath, newJarPath);
    }

    /// <summary>把版本 JSON 顶层 id 改成新版本名；解析失败抛异常（由调用方回滚 / 清理）。</summary>
    private static string UpdateVersionJsonId(string json, string newId)
    {
        try
        {
            var options = new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            };
            var node = JsonNode.Parse(json, documentOptions: options);
            if (node is not JsonObject obj)
                throw new InvalidOperationException("版本 JSON 不是有效的对象");

            obj["id"] = newId;
            return obj.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"版本 JSON 解析失败：{ex.Message}");
        }
    }

    /// <summary>查找其他版本里 inheritsFrom 指向该版本的版本（重命名父版本会导致它们启动失败）。</summary>
    private List<string> FindDependentVersions(string sourceId)
    {
        var dependents = new List<string>();
        try
        {
            if (!Directory.Exists(VersionsRoot)) return dependents;

            foreach (var dir in Directory.GetDirectories(VersionsRoot))
            {
                var id = Path.GetFileName(dir);
                if (string.Equals(id, sourceId, StringComparison.OrdinalIgnoreCase)) continue;

                var jsonPath = Path.Combine(dir, $"{id}.json");
                if (!File.Exists(jsonPath)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath), new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Skip
                    });
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("inheritsFrom", out var inherits)
                        && inherits.ValueKind == JsonValueKind.String
                        && string.Equals(inherits.GetString(), sourceId, StringComparison.OrdinalIgnoreCase))
                    {
                        dependents.Add(id);
                    }
                }
                catch
                {
                    // 单个版本 JSON 读不了就跳过
                }
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("VersionOp", $"扫描继承关系失败: {ex.Message}");
        }

        return dependents;
    }

    private static void TryRollbackRename(
        string oldDir,
        string newDir,
        string sourceId,
        string targetName,
        string? originalJson,
        bool jsonFileRenamed,
        bool jarFileRenamed,
        bool dirMoved)
    {
        try
        {
            if (dirMoved && Directory.Exists(newDir) && !Directory.Exists(oldDir))
                Directory.Move(newDir, oldDir);

            var workDir = Directory.Exists(oldDir) ? oldDir : (Directory.Exists(newDir) ? newDir : null);
            if (workDir == null) return;

            if (jsonFileRenamed)
            {
                var newJson = Path.Combine(workDir, $"{targetName}.json");
                var oldJson = Path.Combine(workDir, $"{sourceId}.json");
                if (File.Exists(newJson) && !File.Exists(oldJson)) File.Move(newJson, oldJson);
                if (originalJson != null && File.Exists(oldJson)) File.WriteAllText(oldJson, originalJson);
            }

            if (jarFileRenamed)
            {
                var newJar = Path.Combine(workDir, $"{targetName}.jar");
                var oldJar = Path.Combine(workDir, $"{sourceId}.jar");
                if (File.Exists(newJar) && !File.Exists(oldJar)) File.Move(newJar, oldJar);
            }
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("VersionOp", $"回滚重命名失败: {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex)
        {
            DebugLogger.Warn("VersionOp", $"清理未完成的克隆目录失败: {ex.Message}");
        }
    }

    private static VersionOperationResult Fail(VersionOperationResult result, string message)
    {
        result.Success = false;
        result.ErrorMessage = message;
        return result;
    }

    private static void FireVersionChangedEvent(string operation, VersionOperationResult result)
    {
        var eventName = operation == "Clone"
            ? IPluginContext.EventNames.VersionCloned
            : IPluginContext.EventNames.VersionRenamed;

        PluginContext.TriggerGlobalEvent(eventName, new PluginVersionChangedEventArgs
        {
            Operation = operation,
            SourceVersionId = result.SourceVersionId,
            NewVersionId = result.NewVersionId,
            Success = result.Success,
            ErrorMessage = result.ErrorMessage
        });
    }
}
