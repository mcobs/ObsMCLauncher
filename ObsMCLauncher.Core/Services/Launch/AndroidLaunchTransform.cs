namespace ObsMCLauncher.Core.Services.Launch;

public sealed class AndroidLaunchTransformOptions
{
    /// <summary>APK 的 native 库目录（java.library.path 目标，通常为 nativeLibraryDir）。</summary>
    public string NativesDirectory { get; set; } = "";

    /// <summary>要追加到 classpath 的 Android 运行时 jar（定制 LWJGL / LWJGLX 等），按顺序追加并去重。</summary>
    public List<string> ExtraClasspath { get; set; } = new();

    /// <summary>要追加的 JVM 参数（Android 运行时属性、-javaagent 等）。</summary>
    public List<string> ExtraJvmArgs { get; set; } = new();

    /// <summary>要追加的游戏参数。</summary>
    public List<string> ExtraGameArgs { get; set; } = new();

    /// <summary>要合入的环境变量。</summary>
    public Dictionary<string, string> ExtraEnvironment { get; set; } = new();
}

/// <summary>
/// 把桌面风格的启动计划转换成 Android 可用的计划：
/// 去掉桌面 LWJGL/本地库参数与桌面 LWJGL jar，补上 Android 运行时 classpath、natives 目录与额外 JVM 参数。
/// </summary>
public static class AndroidLaunchTransform
{
    private static readonly string[] DesktopJvmArgPrefixes =
    {
        "-Djava.library.path=",
        "-Dorg.lwjgl.librarypath=",
        "-Dorg.lwjgl.openal.libname=",
        "-Dorg.lwjgl.opengl.libname=",
        "-Dorg.lwjgl.freetype.libname=",
        "-Dorg.lwjgl.system.allocator=",
        // 桌面 natives / JNA 临时目录指向外部 FUSE 目录时 dlopen 会被 Android linker namespace 拒绝；
        // 剔除后由 GameActivity 统一注入内部 cache 目录。
        "-Djna.tmpdir=",
        "-Dorg.lwjgl.system.SharedLibraryExtractPath=",
        "-Dio.netty.native.workdir=",
    };

    /// <summary>桌面 LWJGL / JInput 的 jar/本地库（Android 侧由定制运行时替代）。</summary>
    public static bool IsDesktopLwjglJar(string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }
        return name.StartsWith("lwjgl", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("jinput", StringComparison.OrdinalIgnoreCase);
    }

    public static GameLaunchPlan Transform(GameLaunchPlan plan, AndroidLaunchTransformOptions options)
    {
        var result = plan.Clone();
        result.ProgramName = "java";

        var jvmArgs = new List<string>();
        foreach (var arg in result.JvmArgs)
        {
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }
            if (DesktopJvmArgPrefixes.Any(prefix => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            // Fabric 官方 profile 的 "-DFabricMcEmu= net.minecraft.client.main.Main " 值两侧带空格，
            // 去掉首尾空白，避免 Fabric 读取主类名时带上空格。
            var normalized = arg;
            if (normalized.StartsWith("-DFabricMcEmu=", StringComparison.OrdinalIgnoreCase))
            {
                normalized = "-DFabricMcEmu=" + normalized.Substring("-DFabricMcEmu=".Length).Trim();
            }
            jvmArgs.Add(normalized);
        }
        jvmArgs.AddRange(options.ExtraJvmArgs.Where(a => !string.IsNullOrWhiteSpace(a)));
        if (!string.IsNullOrEmpty(options.NativesDirectory))
        {
            jvmArgs.Add($"-Djava.library.path={options.NativesDirectory}");
        }
        result.JvmArgs = jvmArgs;

        result.Classpath.RemoveAll(IsDesktopLwjglJar);
        var seen = new HashSet<string>(result.Classpath, StringComparer.Ordinal);
        foreach (var entry in options.ExtraClasspath)
        {
            if (!string.IsNullOrEmpty(entry) && seen.Add(entry))
            {
                result.Classpath.Add(entry);
            }
        }

        result.GameArgs.AddRange(options.ExtraGameArgs.Where(a => a != null));
        foreach (var pair in options.ExtraEnvironment)
        {
            result.Environment[pair.Key] = pair.Value;
        }
        return result;
    }

    /// <summary>从 JVM 参数里找到某个 -D 属性的值（调试/测试用）。</summary>
    public static string? FindSystemProperty(GameLaunchPlan plan, string key)
    {
        var prefix = "-D" + key + "=";
        for (int i = plan.JvmArgs.Count - 1; i >= 0; i--)
        {
            if (plan.JvmArgs[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                return plan.JvmArgs[i].Substring(prefix.Length);
            }
        }
        return null;
    }
}
