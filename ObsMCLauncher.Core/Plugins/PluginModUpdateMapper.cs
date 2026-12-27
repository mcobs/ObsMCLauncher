using System.Collections.Generic;
using System.Linq;
using ObsMCLauncher.Core.Models;

namespace ObsMCLauncher.Core.Plugins;

/// <summary>
/// 内部 Mod 更新模型 → 面向插件的 DTO 映射。
/// 集中在一处：插件可见字段与内部模型解耦，且无需 UI 即可单测。
/// </summary>
public static class PluginModUpdateMapper
{
    public static string SourceToString(ModUpdateSource? source) => source switch
    {
        ModUpdateSource.Modrinth => "Modrinth",
        ModUpdateSource.CurseForge => "CurseForge",
        _ => ""
    };

    public static PluginModUpdateInfo ToPlugin(ModUpdateInfo info) => new()
    {
        FileName = info.FileName,
        ModId = info.ModId,
        Name = info.DisplayName,
        CurrentVersion = info.CurrentVersion,
        LatestVersion = info.LatestVersion ?? "",
        Source = SourceToString(info.Source),
        PageUrl = info.PageUrl ?? "",
        Changelog = info.Changelog ?? "",
        IsEnabled = info.IsEnabled
    };

    /// <summary>只把「有可更新版本」的条目映射给插件。</summary>
    public static List<PluginModUpdateInfo> ToPluginUpdates(IEnumerable<ModUpdateInfo> items) =>
        items.Where(i => i.HasUpdate).Select(ToPlugin).ToList();

    public static PluginModUpdatesCheckedEventArgs ToCheckedEvent(ModUpdateCheckResult result) => new()
    {
        VersionId = result.VersionId,
        IncludePrerelease = result.IncludePrerelease,
        TotalMods = result.TotalCount,
        UpdateCount = result.UpdateCount,
        UnrecognizedCount = result.UnrecognizedCount,
        FailedCount = result.FailedCount,
        Updates = ToPluginUpdates(result.Items)
    };

    public static PluginModUpdatedEventArgs ToUpdatedEvent(
        string versionId, ModUpdateInfo update, ModUpdateApplyResult applyResult) => new()
    {
        VersionId = versionId ?? "",
        FileName = update.FileName,
        ModId = update.ModId,
        ModName = update.DisplayName,
        OldVersion = update.CurrentVersion,
        NewVersion = update.LatestVersion ?? "",
        Source = SourceToString(update.Source),
        Success = applyResult.Success,
        ErrorMessage = applyResult.ErrorMessage
    };

    public static PluginModUpdateResult ToPluginResult(ModUpdateInfo update, ModUpdateApplyResult applyResult) => new()
    {
        Success = applyResult.Success,
        FileName = update.FileName,
        NewFileName = applyResult.NewFileName ?? "",
        OldVersion = update.CurrentVersion,
        NewVersion = update.LatestVersion ?? "",
        Source = SourceToString(update.Source),
        ErrorMessage = applyResult.ErrorMessage
    };
}
