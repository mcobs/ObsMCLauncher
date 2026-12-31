using System;
using System.IO;
using System.Text.Json;
using ObsMCLauncher.Core.Services.Launch;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// Android Java 运行库管理的纯逻辑测试：版本映射、运行库表、安装检测、tar.xz 解压与路径安全。
/// 解压使用 Fixtures/AndroidRuntime 下的小夹具，不依赖网络与真实 JRE。
/// </summary>
public class AndroidJavaRuntimeServiceTests : IDisposable
{
    private readonly string _root;

    public AndroidJavaRuntimeServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "omcl_android_rt_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch
        {
            // 清理失败不影响测试
        }
    }

    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "AndroidRuntime", name);

    [Theory]
    [InlineData(8, 8)]
    [InlineData(11, 17)]
    [InlineData(16, 17)]
    [InlineData(17, 17)]
    [InlineData(21, 21)]
    [InlineData(25, 25)]
    [InlineData(28, 25)]
    public void NormalizeMajor_MapsToProvidedRuntimes(int input, int expected)
    {
        Assert.Equal(expected, AndroidJavaRuntimeService.NormalizeMajor(input));
    }

    [Theory]
    [InlineData("jre-legacy", null, 8)]
    [InlineData(null, 17, 17)]
    [InlineData("java-runtime-gamma", 17, 17)]
    [InlineData(null, 21, 21)]
    [InlineData(null, 25, 25)]
    [InlineData("unknown", null, 21)]
    [InlineData(null, null, 21)]
    public void ResolveRequiredJavaMajor_UsesMajorOrComponent(string? component, int? major, int expected)
    {
        Assert.Equal(expected, AndroidJavaRuntimeService.ResolveRequiredJavaMajor(component, major));
    }

    [Fact]
    public void SupportedRuntimes_CoverAllMajorsAndBothArches()
    {
        foreach (var major in new[] { 8, 17, 21, 25 })
        {
            foreach (var arch in new[] { AndroidJavaRuntimeService.ArchArm64, AndroidJavaRuntimeService.ArchX64 })
            {
                var info = AndroidJavaRuntimeService.GetRuntimeInfo(major, arch);
                Assert.Equal($"jre{major}-{arch}", info.Id);
                Assert.StartsWith("https://github.com/", info.Url);
                Assert.Equal(64, info.Sha256.Length);
                Assert.True(info.Size > 0);
                Assert.True(info.Url.EndsWith($"/jre{major}-android-{arch}.tar.xz", StringComparison.Ordinal));
            }
        }
        // 32 位 ARM 不再提供
        Assert.Throws<AndroidJavaRuntimeException>(() => AndroidJavaRuntimeService.GetRuntimeInfo(21, "arm"));
    }

    [Fact]
    public void GetRuntimeInfo_NormalizesJava16To17()
    {
        var info = AndroidJavaRuntimeService.GetRuntimeInfo(16, AndroidJavaRuntimeService.ArchArm64);
        Assert.Equal("jre17-arm64", info.Id);
        Assert.Equal(26900804, info.Size);
        Assert.Equal("e162c860fe05ee4a4e4af7606437419879f6c748386a7b09fa77d10db6a64091", info.Sha256);
    }

    [Fact]
    public void GetInstalled_RequiresManifestAndJvmLibrary()
    {
        var service = new AndroidJavaRuntimeService(_root);
        Assert.Null(service.GetInstalled(21, AndroidJavaRuntimeService.ArchX64));

        var dir = service.GetInstallDirectory(21, AndroidJavaRuntimeService.ArchX64);
        Directory.CreateDirectory(Path.Combine(dir, "lib", "server"));
        File.WriteAllBytes(Path.Combine(dir, "lib", "server", "libjvm.so"), new byte[] { 1, 2, 3 });
        File.WriteAllText(Path.Combine(dir, ".obs-runtime.json"), JsonSerializer.Serialize(new AndroidJavaRuntimeInstall
        {
            Id = "jre21-x86_64",
            Major = 21,
            Arch = AndroidJavaRuntimeService.ArchX64,
            Version = "21.0.1",
            Home = ".",
            Sha256 = new string('a', 64)
        }));

        var installed = service.GetInstalled(21, AndroidJavaRuntimeService.ArchX64);
        Assert.NotNull(installed);
        Assert.Equal("21.0.1", installed!.Version);
        Assert.Equal(dir, installed.Home);
        Assert.True(service.IsInstalled(21, AndroidJavaRuntimeService.ArchX64));
        // 16 会归一成 17，不能命中已安装的 21
        Assert.False(service.IsInstalled(16, AndroidJavaRuntimeService.ArchX64));

        // 关键库被删掉后视为未安装
        File.Delete(Path.Combine(dir, "lib", "server", "libjvm.so"));
        Assert.Null(service.GetInstalled(21, AndroidJavaRuntimeService.ArchX64));
    }

    [Fact]
    public void ExtractTarXz_FlatJreLayout()
    {
        var dest = Path.Combine(_root, "flat");
        Directory.CreateDirectory(dest);
        AndroidJavaRuntimeService.ExtractTarXz(Fixture("sample-jre-flat.tar.xz"), dest, null, default);

        Assert.True(File.Exists(Path.Combine(dest, "release")));
        Assert.True(File.Exists(Path.Combine(dest, "lib", "server", "libjvm.so")));
        Assert.True(File.Exists(Path.Combine(dest, "lib", "libjli.so")));
        Assert.True(File.Exists(Path.Combine(dest, "conf", "security", "java.security")));

        var home = AndroidJavaRuntimeService.FindJreHome(dest);
        Assert.Equal(dest, home);
        Assert.Equal("17.0.99", AndroidJavaRuntimeService.ReadReleaseVersion(home!));
        Assert.True(AndroidJavaRuntimeService.FindArchLibDir(home!, out var archLibDir));
        Assert.Equal(Path.Combine(dest, "lib"), archLibDir);
    }

    [Fact]
    public void ExtractTarXz_NestedJreLayout()
    {
        var dest = Path.Combine(_root, "nested");
        Directory.CreateDirectory(dest);
        AndroidJavaRuntimeService.ExtractTarXz(Fixture("sample-jre-nested.tar.xz"), dest, null, default);

        var home = AndroidJavaRuntimeService.FindJreHome(dest);
        Assert.Equal(Path.Combine(dest, "jre-src"), home);
        Assert.Equal("21.0.1", AndroidJavaRuntimeService.ReadReleaseVersion(home!));
        Assert.True(AndroidJavaRuntimeService.FindArchLibDir(home!, out var archLibDir));
        Assert.Equal(Path.Combine(home!, "lib"), archLibDir);
    }

    [Fact]
    public void ExtractTarXz_RejectsPathTraversal()
    {
        var dest = Path.Combine(_root, "evil");
        Directory.CreateDirectory(dest);
        var evilTarget = Path.Combine(_root, "evil.txt");

        Assert.Throws<AndroidJavaRuntimeException>(() =>
            AndroidJavaRuntimeService.ExtractTarXz(Fixture("evil-path.tar.xz"), dest, null, default));
        Assert.False(File.Exists(evilTarget));
    }

    [Fact]
    public void RemoveRuntime_DeletesInstallDirectory()
    {
        var service = new AndroidJavaRuntimeService(_root);
        var dir = service.GetInstallDirectory(17, AndroidJavaRuntimeService.ArchArm64);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "x"), "1");

        service.RemoveRuntime(17, AndroidJavaRuntimeService.ArchArm64);

        Assert.False(Directory.Exists(dir));
    }
}
