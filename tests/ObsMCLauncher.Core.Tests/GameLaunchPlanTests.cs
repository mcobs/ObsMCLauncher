using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Launch;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// 阶段 2.1 启动计划相关测试：命令行分词（与 QuoteArgument 互逆）、结构化 LaunchPlan 拆分、
/// Android 库/参数转换、Android 游戏启动规格 JSON 序列化。
/// </summary>
public class GameLaunchPlanTests
{
    [Fact]
    public void Tokenizer_SplitsPlainArguments()
    {
        var tokens = CommandLineTokenizer.Split("-Xms512M -Dfoo=bar  --module-path /a/b ");
        Assert.Equal(new[] { "-Xms512M", "-Dfoo=bar", "--module-path", "/a/b" }, tokens);
    }

    [Fact]
    public void Tokenizer_KeepsQuotedArgumentsAsSingleToken()
    {
        var tokens = CommandLineTokenizer.Split("-cp \"/data/a b/x.jar:/data/y.jar\" net.minecraft.Main --name \"Hello World\"");
        Assert.Equal(new[] { "-cp", "/data/a b/x.jar:/data/y.jar", "net.minecraft.Main", "--name", "Hello World" }, tokens);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("with space")]
    [InlineData("C:\\Program Files\\Java\\bin\\javaw.exe")]
    [InlineData("value with \"quotes\" inside")]
    [InlineData("trailing backslash \\")]
    [InlineData("C:\\path with space\\")]
    [InlineData("")]
    public void Tokenizer_RoundTripsQuoteArgument(string value)
    {
        var quoted = GameLauncher.QuoteArgument(value);
        var tokens = CommandLineTokenizer.Split("-Dk=" + quoted);
        Assert.Single(tokens);
        var prefix = "-Dk=";
        var actual = tokens[0].Substring(prefix.Length);
        // QuoteArgument 对空值产出 ""，分词后得到空串
        Assert.Equal(value, actual);
    }

    [Fact]
    public void ParseCommandLine_SplitsJvmArgsClasspathMainAndGameArgs()
    {
        var cp = string.Join(Path.PathSeparator, new[] { "/libs/a.jar", "/libs/b.jar" });
        string line = "-Xms512M -Xmx2048M " +
                      "-Djava.library.path=\"/natives\" " +
                      "--module-path \"/libs/m1.jar:/libs/m2.jar\" " +
                      "-cp \"" + cp + "\" " +
                      "net.minecraft.client.main.Main " +
                      "--username \"Steve Jobs\" --version 1.20.1 --server example.com";
        var plan = GameLaunchPlan.ParseCommandLine(line, "/work", "/game");

        Assert.Equal("java", plan.ProgramName);
        Assert.Equal("/work", plan.WorkingDirectory);
        Assert.Equal("/game", plan.GameDirectory);
        Assert.Equal(new[] { "-Xms512M", "-Xmx2048M", "-Djava.library.path=/natives", "--module-path", "/libs/m1.jar:/libs/m2.jar" }, plan.JvmArgs);
        Assert.Equal(new[] { "/libs/a.jar", "/libs/b.jar" }, plan.Classpath);
        Assert.Equal("net.minecraft.client.main.Main", plan.MainClass);
        Assert.Equal(new[] { "--username", "Steve Jobs", "--version", "1.20.1", "--server", "example.com" }, plan.GameArgs);
    }

    [Fact]
    public void ParseCommandLine_WithoutClasspathTreatsEverythingAsJvmArgs()
    {
        var plan = GameLaunchPlan.ParseCommandLine("-Xmx1G -Dfoo=bar");
        Assert.Equal(new[] { "-Xmx1G", "-Dfoo=bar" }, plan.JvmArgs);
        Assert.Empty(plan.Classpath);
        Assert.Equal("", plan.MainClass);
        Assert.Empty(plan.GameArgs);
    }

    [Fact]
    public void ToArgv_BuildsJliCompatibleArgumentArray()
    {
        var plan = new GameLaunchPlan
        {
            JvmArgs = { "-Xmx1G", "-Dfoo=bar baz" },
            Classpath = { "/a.jar", "/b.jar" },
            MainClass = "Main",
            GameArgs = { "--arg", "x y" }
        };
        var argv = plan.ToArgv();
        Assert.Equal(new[]
        {
            "java", "-Xmx1G", "-Dfoo=bar baz", "-cp", "/a.jar:/b.jar", "Main", "--arg", "x y"
        }, argv);
    }

    [Fact]
    public void Transform_ReplacesDesktopLwjglAndNatives()
    {
        var original = new GameLaunchPlan
        {
            ProgramName = @"C:\Java\bin\javaw.exe",
            JvmArgs =
            {
                "-Xms512M",
                "-Djava.library.path=/desktop/natives",
                "-Dorg.lwjgl.opengl.libname=opengl32",
                "-Dorg.lwjgl.librarypath=/desktop",
                "-Dfml.ignoreInvalidMinecraftCertificates=true"
            },
            Classpath =
            {
                "/libs/lwjgl-3.3.3.jar",
                "/libs/lwjgl-glfw-3.3.3.jar",
                "/libs/lwjgl-3.3.3-natives-windows.jar",
                "/libs/jinput-2.0.5.jar",
                "/libs/asm-9.6.jar",
                "/libs/minecraft-1.20.1-client.jar"
            },
            MainClass = "net.minecraft.client.main.Main",
            GameArgs = { "--version", "1.20.1" }
        };

        var options = new AndroidLaunchTransformOptions
        {
            NativesDirectory = "/data/app/lib/x86_64",
            ExtraClasspath = { "/runtime/lwjgl-android-3.3.3.jar", "/libs/asm-9.6.jar" },
            ExtraJvmArgs = { "-XX:ActiveProcessorCount=8", "-Dorg.lwjgl.system.allocator=system" },
            ExtraEnvironment = { ["HOME"] = "/data/game" }
        };

        var plan = AndroidLaunchTransform.Transform(original, options);

        Assert.Equal("java", plan.ProgramName);
        Assert.Equal("/libs/asm-9.6.jar", plan.Classpath[0]);
        Assert.Equal("/libs/minecraft-1.20.1-client.jar", plan.Classpath[1]);
        Assert.Equal("/runtime/lwjgl-android-3.3.3.jar", plan.Classpath[2]);
        Assert.Equal(3, plan.Classpath.Count); // 追加项去重，不重复加 asm
        Assert.DoesNotContain(plan.Classpath, p => p.Contains("lwjgl-3.3.3.jar"));
        Assert.DoesNotContain(plan.Classpath, p => p.Contains("jinput"));

        Assert.Equal(new[] { "-Xms512M", "-Dfml.ignoreInvalidMinecraftCertificates=true", "-XX:ActiveProcessorCount=8", "-Dorg.lwjgl.system.allocator=system" }, plan.JvmArgs.Take(4));
        Assert.Equal("/data/app/lib/x86_64", AndroidLaunchTransform.FindSystemProperty(plan, "java.library.path"));
        Assert.Null(AndroidLaunchTransform.FindSystemProperty(plan, "org.lwjgl.opengl.libname"));
        Assert.Equal("/data/game", plan.Environment["HOME"]);
        Assert.Equal("net.minecraft.client.main.Main", plan.MainClass);
        Assert.Equal(new[] { "--version", "1.20.1" }, plan.GameArgs);

        // 原计划不被修改
        Assert.Equal(6, original.Classpath.Count);
        Assert.Contains(original.JvmArgs, a => a.StartsWith("-Dorg.lwjgl.opengl.libname="));
        Assert.Equal(@"C:\Java\bin\javaw.exe", original.ProgramName);
    }

    [Fact]
    public void AndroidGameSpec_FromPlan_ProducesExpectedJsonAndArgv()
    {
        var plan = new GameLaunchPlan
        {
            WorkingDirectory = "/game/versions/1.20.1",
            JvmArgs = { "-Xmx1G" },
            Classpath = { "/a.jar" },
            MainClass = "Main",
            GameArgs = { "--demo" },
            Environment = { ["FOO"] = "bar" }
        };

        var spec = AndroidGameSpec.FromPlan(plan, "/jre21", "/logs/game.log", "/logs/game.status.json", "1.20.1", "egl-test");
        Assert.Equal("egl-test", spec.Mode);
        Assert.Equal("/jre21", spec.JreHome);
        Assert.Equal("/game/versions/1.20.1", spec.WorkDir);
        Assert.Equal(new[] { "java", "-Xmx1G", "-cp", "/a.jar", "Main", "--demo" }, spec.Args);

        var root = Path.Combine(Path.GetTempPath(), "omcl_spec_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "spec.json");
            spec.WriteToFile(path);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var obj = doc.RootElement;
            Assert.Equal("egl-test", obj.GetProperty("mode").GetString());
            Assert.Equal("/jre21", obj.GetProperty("jreHome").GetString());
            Assert.Equal("/game/versions/1.20.1", obj.GetProperty("workDir").GetString());
            Assert.Equal("bar", obj.GetProperty("env").GetProperty("FOO").GetString());
            Assert.Equal(6, obj.GetProperty("args").GetArrayLength());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
