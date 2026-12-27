namespace ObsMCLauncher.Core.Models;

/// <summary>实例克隆 / 重命名操作的结果。</summary>
public class VersionOperationResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>操作前的版本名（文件夹名）。</summary>
    public string SourceVersionId { get; set; } = "";

    /// <summary>操作后的版本名；失败时为请求的新名称。</summary>
    public string NewVersionId { get; set; } = "";

    /// <summary>重命名时是否同步改了当前选中的版本。</summary>
    public bool SelectedVersionChanged { get; set; }
}
