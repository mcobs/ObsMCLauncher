using System.Text;

namespace ObsMCLauncher.Core.Services.Launch;

/// <summary>
/// 结构化启动计划：桌面端序列化为命令行字符串交给 Process.Start，
/// Android 端把参数数组交给 <c>GameActivity</c>（JLI_Launch 的 argv，不含 shell 引号）。
/// </summary>
public sealed class GameLaunchPlan
{
    /// <summary>程序名（argv[0]），桌面为 java 可执行文件路径，Android 固定 "java"。</summary>
    public string ProgramName { get; set; } = "java";

    /// <summary>JVM 参数（不含 -cp 与主类，已去掉 shell 引号）。</summary>
    public List<string> JvmArgs { get; set; } = new();

    /// <summary>classpath 条目（绝对路径）。</summary>
    public List<string> Classpath { get; set; } = new();

    /// <summary>主类全限定名。</summary>
    public string MainClass { get; set; } = "";

    /// <summary>传给主类的游戏参数（已去掉 shell 引号）。</summary>
    public List<string> GameArgs { get; set; } = new();

    /// <summary>工作目录（版本隔离时的版本目录）。</summary>
    public string WorkingDirectory { get; set; } = "";

    /// <summary>基础游戏目录（.minecraft）。</summary>
    public string GameDirectory { get; set; } = "";

    /// <summary>JVM 启动时附带的环境变量。</summary>
    public Dictionary<string, string> Environment { get; set; } = new();

    public GameLaunchPlan Clone() => new()
    {
        ProgramName = ProgramName,
        JvmArgs = new List<string>(JvmArgs),
        Classpath = new List<string>(Classpath),
        MainClass = MainClass,
        GameArgs = new List<string>(GameArgs),
        WorkingDirectory = WorkingDirectory,
        GameDirectory = GameDirectory,
        Environment = new Dictionary<string, string>(Environment)
    };

    /// <summary>生成 JLI_Launch 需要的 argv（含 argv[0] 程序名）。</summary>
    public List<string> ToArgv()
    {
        var argv = new List<string>(2 + JvmArgs.Count + Classpath.Count + GameArgs.Count)
        {
            string.IsNullOrEmpty(ProgramName) ? "java" : ProgramName
        };
        argv.AddRange(JvmArgs);
        argv.Add("-cp");
        argv.Add(string.Join(':', Classpath));
        argv.Add(MainClass);
        argv.AddRange(GameArgs);
        return argv;
    }

    /// <summary>
    /// 把桌面命令行风格的参数字符串（GameLauncher.BuildLaunchArguments 的输出）解析为结构化计划。
    /// 仅做分词与拆分，不解释参数语义；引号规则与 QuoteArgument（Windows CRT）一致。
    /// </summary>
    public static GameLaunchPlan ParseCommandLine(string commandLine, string workingDirectory = "", string gameDirectory = "")
    {
        var tokens = CommandLineTokenizer.Split(commandLine ?? "");
        var plan = new GameLaunchPlan
        {
            ProgramName = "java",
            WorkingDirectory = workingDirectory,
            GameDirectory = gameDirectory
        };
        if (tokens.Count == 0)
        {
            return plan;
        }

        int cpIndex = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "-cp" || tokens[i] == "--class-path")
            {
                cpIndex = i;
                break;
            }
        }

        if (cpIndex < 0)
        {
            // 没有 classpath：无法可靠区分 JVM/主类/游戏参数，全部按 JVM 参数收下
            plan.JvmArgs.AddRange(tokens);
            return plan;
        }

        for (int i = 0; i < cpIndex; i++)
        {
            plan.JvmArgs.Add(tokens[i]);
        }

        if (cpIndex + 1 < tokens.Count)
        {
            plan.Classpath.AddRange(tokens[cpIndex + 1]
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0));
        }
        if (cpIndex + 2 < tokens.Count)
        {
            plan.MainClass = tokens[cpIndex + 2];
            for (int i = cpIndex + 3; i < tokens.Count; i++)
            {
                plan.GameArgs.Add(tokens[i]);
            }
        }
        return plan;
    }
}

/// <summary>与 Windows CRT（CommandLineToArgvW）一致的命令行分词器。</summary>
public static class CommandLineTokenizer
{
    public static List<string> Split(string commandLine)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(commandLine))
        {
            return result;
        }

        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        int i = 0;

        while (i < commandLine.Length)
        {
            char c = commandLine[i];
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                i++;
                continue;
            }

            if (c == '\\')
            {
                int slashes = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    slashes++;
                    i++;
                }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    // 2n 个反斜杠 + 引号 -> n 个反斜杠 + 引号开关；2n+1 个 -> n 个反斜杠 + 字面引号
                    current.Append('\\', slashes / 2);
                    if (slashes % 2 == 1)
                    {
                        // 奇数个反斜杠：引号是字面量，不切换引号状态
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                    hasToken = true;
                    i++;
                }
                else
                {
                    current.Append('\\', slashes);
                    hasToken = true;
                }
                continue;
            }

            if (c == '"')
            {
                if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    // 引号内连续两个引号表示一个字面引号
                    current.Append('"');
                    i += 2;
                    hasToken = true;
                    continue;
                }
                inQuotes = !inQuotes;
                hasToken = true;
                i++;
                continue;
            }

            current.Append(c);
            hasToken = true;
            i++;
        }

        if (hasToken)
        {
            result.Add(current.ToString());
        }
        return result;
    }
}
