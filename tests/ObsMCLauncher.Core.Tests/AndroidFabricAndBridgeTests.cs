using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Services;
using ObsMCLauncher.Core.Services.Launch;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// Android 渲染桥接与 Fabric（inheritsFrom 版本）启动兼容回归测试。
/// </summary>
public class AndroidFabricAndBridgeTests : IDisposable
{
    private readonly string _gameDir;

    public AndroidFabricAndBridgeTests()
    {
        _gameDir = Path.Combine(Path.GetTempPath(), "omcl-android-fabric-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_gameDir, "versions"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_gameDir)) Directory.Delete(_gameDir, true);
        }
        catch
        {
            // ignore cleanup failure
        }
    }

    private void WriteFile(string relative, string content)
    {
        var full = Path.Combine(_gameDir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void WriteVanilla1204()
    {
        WriteFile("versions/1.20.4/1.20.4.json", """
        {
          "id": "1.20.4",
          "mainClass": "net.minecraft.client.main.Main",
          "javaVersion": { "component": "java-runtime-gamma", "majorVersion": 17 },
          "assetIndex": { "id": "12" },
          "assets": "12",
          "libraries": [
            { "name": "org.lwjgl:lwjgl:3.3.3" },
            { "name": "com.mojang:brigadier:1.0.18" }
          ],
          "arguments": {
            "game": [ "--username", "${auth_player_name}" ],
            "jvm": [ "-Djava.library.path=${natives_directory}" ]
          }
        }
        """);
        WriteFile("versions/1.20.4/1.20.4.jar", "dummy client jar");
        WriteFile("libraries/com/mojang/brigadier/1.0.18/brigadier-1.0.18.jar", "dummy brigadier jar");
        // LWJGL 桌面 jar 故意不落盘：Android 由运行时注入定制 LWJGL
    }

    private string WriteFabricChild()
    {
        const string id = "fabric-loader-0.20.1-1.20.4";
        WriteFile($"versions/{id}/{id}.json", """
        {
          "id": "fabric-loader-0.20.1-1.20.4",
          "inheritsFrom": "1.20.4",
          "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient",
          "libraries": [
            { "name": "net.fabricmc:fabric-loader:0.20.1", "url": "https://maven.fabricmc.net/" }
          ],
          "arguments": {
            "jvm": [ "-XX:+UnlockDiagnosticVMOptions", "-DFabricMcEmu= net.minecraft.client.main.Main " ]
          }
        }
        """);
        return id;
    }

    private static GameLauncher.VersionInfo Merge(string gameDir, string childId, string childJson)
    {
        var child = JsonSerializer.Deserialize<GameLauncher.VersionInfo>(
            childJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var m = typeof(GameLauncher).GetMethod(
            "MergeInheritedVersion", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        return (GameLauncher.VersionInfo)m.Invoke(null, new object[] { gameDir, childId, child })!;
    }

    [Fact]
    public void FabricInheritsFrom_ClientJarJavaVersionAndSpacedJvmArg_SurviveAndroidTransform()
    {
        WriteVanilla1204();
        var fabricId = WriteFabricChild();
        var fabricJsonPath = Path.Combine(_gameDir, "versions", fabricId, fabricId + ".json");
        var merged = Merge(_gameDir, fabricId, File.ReadAllText(fabricJsonPath));

        Assert.NotNull(merged.JavaVersion);
        Assert.Equal(17, merged.JavaVersion!.MajorVersion);
        Assert.Equal(17, AndroidJavaRuntimeService.ResolveRequiredJavaMajor(
            merged.JavaVersion.Component, merged.JavaVersion.MajorVersion));

        var config = new LauncherConfig
        {
            GameDirectoryLocation = DirectoryLocation.Custom,
            CustomGameDirectory = _gameDir
        };
        var account = new GameAccount { Username = "Dev", Type = AccountType.Offline };
        var raw = GameLauncher.BuildLaunchArguments(fabricId, account, config, merged);

        var plan = GameLaunchPlan.ParseCommandLine(raw, config.GetRunDirectory(fabricId), _gameDir);

        // 子版本目录没有自己的 jar 时，必须回退到父版本 1.20.4.jar
        Assert.Contains(plan.Classpath, p => p.EndsWith("1.20.4.jar", StringComparison.Ordinal));

        // FabricMcEmu 带空格的整段必须保持单个 token，且不能被拆成独立主类名
        Assert.Contains("-DFabricMcEmu= net.minecraft.client.main.Main ", plan.JvmArgs);
        Assert.DoesNotContain(plan.JvmArgs, a => a == "net.minecraft.client.main.Main");

        // Fabric 主类仍是 KnotClient
        Assert.Equal("net.fabricmc.loader.impl.launch.knot.KnotClient", plan.MainClass);

        var android = AndroidLaunchTransform.Transform(plan, new AndroidLaunchTransformOptions
        {
            NativesDirectory = "/data/app/native",
            ExtraJvmArgs = { $"-Dorg.lwjgl.opengl.libname={AndroidGameLauncher.OpenGlBridgeLibraryName}" }
        });

        Assert.Contains("-DFabricMcEmu=net.minecraft.client.main.Main", android.JvmArgs);
        Assert.Contains($"-Dorg.lwjgl.opengl.libname={AndroidGameLauncher.OpenGlBridgeLibraryName}", android.JvmArgs);
        Assert.Equal("libobs_gl_bridge.so", AndroidGameLauncher.OpenGlBridgeLibraryName);
        Assert.Equal("libmobileglues.so", AndroidGameLauncher.MobileGluesLibraryName);
        Assert.Contains(android.Classpath, p => p.EndsWith("brigadier-1.0.18.jar", StringComparison.Ordinal));
    }

    [Fact]
    public void FabricLibraryWithoutJarFileStillResolvesPath_ForDownloaderLookup()
    {
        WriteVanilla1204();
        var fabricId = WriteFabricChild();
        var merged = Merge(_gameDir, fabricId, File.ReadAllText(
            Path.Combine(_gameDir, "versions", fabricId, fabricId + ".json")));

        // 未下载的 fabric-loader 会被识别为缺失必需库，交给 LibraryDownloader 走 url+Maven 坐标下载
        var (missingRequired, _) = GameLauncher.GetMissingLibraries(_gameDir, merged);
        Assert.Contains("net.fabricmc:fabric-loader:0.20.1", missingRequired);
    }

    [Fact]
    public void AndroidTransform_StripsExternalJnaAndSharedLibraryExtractPaths()
    {
        var plan = new GameLaunchPlan
        {
            MainClass = "net.minecraft.client.main.Main",
            JvmArgs = new List<string>
            {
                "-Xmx2G",
                "-Djna.tmpdir=/storage/emulated/0/Android/data/pkg/files/.minecraft/natives",
                "-Dorg.lwjgl.system.SharedLibraryExtractPath=/storage/emulated/0/Android/data/pkg/files/.minecraft/natives",
                "-Dio.netty.native.workdir=/storage/emulated/0/Android/data/pkg/files/.minecraft/natives",
            }
        };

        var result = AndroidLaunchTransform.Transform(plan, new AndroidLaunchTransformOptions
        {
            NativesDirectory = "/data/app/native"
        });

        Assert.DoesNotContain(result.JvmArgs, a => a.StartsWith("-Djna.tmpdir=", StringComparison.Ordinal));
        Assert.DoesNotContain(result.JvmArgs, a => a.StartsWith("-Dorg.lwjgl.system.SharedLibraryExtractPath=", StringComparison.Ordinal));
        Assert.DoesNotContain(result.JvmArgs, a => a.StartsWith("-Dio.netty.native.workdir=", StringComparison.Ordinal));
        Assert.Contains("-Xmx2G", result.JvmArgs);
    }
}
