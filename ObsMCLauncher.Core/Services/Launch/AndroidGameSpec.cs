using System.Text.Json;
using System.Text.Json.Serialization;

namespace ObsMCLauncher.Core.Services.Launch;

/// <summary>
/// 传给 Android <c>GameActivity</c> 的启动规格（通过 spec JSON 文件传递，避免令牌进 Intent 日志）。
/// 字段名与 <c>GameActivity.java</c> 的读取保持一致。
/// </summary>
public sealed class AndroidGameSpec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [JsonPropertyName("displayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("mode")] public string? Mode { get; set; }
    [JsonPropertyName("jreHome")] public string JreHome { get; set; } = "";
    [JsonPropertyName("workDir")] public string WorkDir { get; set; } = "";
    [JsonPropertyName("logFile")] public string LogFile { get; set; } = "";
    [JsonPropertyName("statusFile")] public string StatusFile { get; set; } = "";
    [JsonPropertyName("args")] public List<string> Args { get; set; } = new();
    [JsonPropertyName("env")] public Dictionary<string, string>? Env { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>原子写出规格文件（先写 .tmp 再替换），并返回写入路径。</summary>
    public string WriteToFile(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson(), new System.Text.UTF8Encoding(false));
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        File.Move(tmp, path);
        return path;
    }

    /// <summary>从启动计划与运行库信息生成规格（mode 为空表示正常启动 JVM）。</summary>
    public static AndroidGameSpec FromPlan(
        GameLaunchPlan plan,
        string jreHome,
        string logFile,
        string statusFile,
        string displayName,
        string? mode = null)
    {
        return new AndroidGameSpec
        {
            DisplayName = displayName,
            Mode = string.IsNullOrEmpty(mode) ? null : mode,
            JreHome = jreHome,
            WorkDir = plan.WorkingDirectory,
            LogFile = logFile,
            StatusFile = statusFile,
            Args = plan.ToArgv(),
            Env = plan.Environment.Count > 0 ? new Dictionary<string, string>(plan.Environment) : null
        };
    }
}
