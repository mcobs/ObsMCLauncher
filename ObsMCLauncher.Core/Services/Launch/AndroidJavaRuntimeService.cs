using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ObsMCLauncher.Core.Services.Launch;

/// <summary>一个可下载/安装的 Android 版 Java 运行库（对应 angelauramc-openjdk-build 的一个 tar.xz 资源）。</summary>
public sealed class AndroidJavaRuntimeInfo
{
    [JsonPropertyName("major")] public int Major { get; init; }
    [JsonPropertyName("arch")] public string Arch { get; init; } = "";
    [JsonPropertyName("file")] public string FileName { get; init; } = "";
    [JsonPropertyName("size")] public long Size { get; init; }
    [JsonPropertyName("sha256")] public string Sha256 { get; init; } = "";
    [JsonPropertyName("url")] public string Url { get; init; } = "";

    [JsonIgnore] public string Id => $"jre{Major}-{Arch}";
}

public sealed class AndroidJavaRuntimeInstall
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("major")] public int Major { get; set; }
    [JsonPropertyName("arch")] public string Arch { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("home")] public string Home { get; set; } = "";
    [JsonPropertyName("installedAt")] public DateTime InstalledAt { get; set; }
    [JsonPropertyName("sizeBytes")] public long SizeBytes { get; set; }
}

public enum JavaRuntimeStage
{
    Checking,
    Downloading,
    Verifying,
    Extracting,
    Done
}

public sealed class JavaRuntimeProgress
{
    public JavaRuntimeStage Stage { get; init; }
    public long BytesDone { get; init; }
    public long BytesTotal { get; init; }
    public int FilesDone { get; init; }
    public int FilesTotal { get; init; }
    public string? Message { get; init; }
    public double Percent => BytesTotal > 0 ? Math.Clamp(BytesDone * 100.0 / BytesTotal, 0, 100) : 0;
}

public sealed class AndroidJavaRuntimeException : Exception
{
    public AndroidJavaRuntimeException(string message) : base(message) { }
    public AndroidJavaRuntimeException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Android 版 Java 运行库管理：按版本（8/17/21/25）× 架构（arm64 / x86_64）下载、SHA-256 校验、
/// 解压 tar.xz 到应用内部私有目录，并记录安装清单。
/// 解压目标必须在应用内部目录（Context.FilesDir 下），外部存储（Android/data）经 FUSE 挂载，
/// dlopen 加载 libjvm.so 不可靠。
/// </summary>
public sealed class AndroidJavaRuntimeService
{
    public const string ArchArm64 = "arm64";
    public const string ArchX64 = "x86_64";

    private const string ReleaseRepo = "https://github.com/AngelAuraMC/angelauramc-openjdk-build/releases/download";
    private const string ManifestFileName = ".obs-runtime.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly AndroidJavaRuntimeInfo[] RuntimeTable =
    {
        new()
        {
            Major = 8, Arch = ArchArm64, FileName = "jre8-android-arm64.tar.xz", Size = 28026736,
            Sha256 = "9a59124d9791957d55c68be664ab76831f336cf2e1e1cd4414220c6fdbf0e06d",
            Url = $"{ReleaseRepo}/download_jre8/jre8-android-arm64.tar.xz"
        },
        new()
        {
            Major = 8, Arch = ArchX64, FileName = "jre8-android-x86_64.tar.xz", Size = 29132884,
            Sha256 = "b1fbcef4965c17925894febe8216d089c6dd47b37950b5f945a89616443c1d0e",
            Url = $"{ReleaseRepo}/download_jre8/jre8-android-x86_64.tar.xz"
        },
        new()
        {
            Major = 17, Arch = ArchArm64, FileName = "jre17-android-arm64.tar.xz", Size = 26900804,
            Sha256 = "e162c860fe05ee4a4e4af7606437419879f6c748386a7b09fa77d10db6a64091",
            Url = $"{ReleaseRepo}/download_jre17/jre17-android-arm64.tar.xz"
        },
        new()
        {
            Major = 17, Arch = ArchX64, FileName = "jre17-android-x86_64.tar.xz", Size = 27780012,
            Sha256 = "893e27d2aed8b40407f29fe939e2a0f193e5d55f72892a303db634b0808a2b61",
            Url = $"{ReleaseRepo}/download_jre17/jre17-android-x86_64.tar.xz"
        },
        new()
        {
            Major = 21, Arch = ArchArm64, FileName = "jre21-android-arm64.tar.xz", Size = 28675516,
            Sha256 = "8d41ec401ee59f7722df60ed991f81ad146e130452804bfdd8a05d3436f7bbfe",
            Url = $"{ReleaseRepo}/download_jre21/jre21-android-arm64.tar.xz"
        },
        new()
        {
            Major = 21, Arch = ArchX64, FileName = "jre21-android-x86_64.tar.xz", Size = 29662988,
            Sha256 = "cb88723961f5f9ad63afa1f212eb199816c27cabfd7dc66567bde1d8fb69713b",
            Url = $"{ReleaseRepo}/download_jre21/jre21-android-x86_64.tar.xz"
        },
        new()
        {
            Major = 25, Arch = ArchArm64, FileName = "jre25-android-arm64.tar.xz", Size = 38031580,
            Sha256 = "d3eb7afe2240c26728a1bb440502c5f18ac3883e932d202dd7f0c9bcbbce4c37",
            Url = $"{ReleaseRepo}/download_jre25/jre25-android-arm64.tar.xz"
        },
        new()
        {
            Major = 25, Arch = ArchX64, FileName = "jre25-android-x86_64.tar.xz", Size = 39061384,
            Sha256 = "7fca862ee1b2d5fe23cd9c9c3d9b7ad3c241947ad1a6cc9464ef2e674867105d",
            Url = $"{ReleaseRepo}/download_jre25/jre25-android-x86_64.tar.xz"
        },
    };

    private readonly string _runtimeRoot;
    private readonly HttpClient _http;
    private readonly string? _mirrorPrefix;
    private readonly Dictionary<string, AndroidJavaRuntimeInfo> _byId;

    /// <summary>
    /// <paramref name="mirrorPrefix"/> 为 GitHub 加速镜像前缀（如 <c>https://gh-proxy.com/</c>）；
    /// 传入时下载按「官方 URL 优先、失败自动换镜像」重试。默认 null 不启用（单测不打真实网络）。
    /// </summary>
    public AndroidJavaRuntimeService(string runtimeRoot, HttpClient? httpClient = null, string? mirrorPrefix = null)
    {
        _runtimeRoot = runtimeRoot ?? throw new ArgumentNullException(nameof(runtimeRoot));
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        _mirrorPrefix = string.IsNullOrWhiteSpace(mirrorPrefix) ? null : mirrorPrefix.TrimEnd('/');
        _byId = RuntimeTable.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
    }

    public string RuntimeRoot => _runtimeRoot;

    public static IReadOnlyList<AndroidJavaRuntimeInfo> SupportedRuntimes => RuntimeTable;

    /// <summary>当前进程架构对应的 JRE 命名（arm64 / x86_64）。32 位不再支持。</summary>
    public static string GetCurrentArch()
    {
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
        return arch switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => ArchArm64,
            System.Runtime.InteropServices.Architecture.X64 => ArchX64,
            _ => throw new AndroidJavaRuntimeException($"不支持的处理器架构: {arch}")
        };
    }

    /// <summary>把 Minecraft 版本 JSON 的 javaVersion.component / majorVersion 归一成需要的主版本。</summary>
    public static int ResolveRequiredJavaMajor(string? component, int? majorVersion)
    {
        if (majorVersion.HasValue && majorVersion.Value > 0)
        {
            return NormalizeMajor(majorVersion.Value);
        }
        if (!string.IsNullOrWhiteSpace(component))
        {
            var lower = component.ToLowerInvariant();
            if (lower.Contains("legacy") || lower.Contains("alpha")) return 8;
            if (lower.Contains("17")) return 17;
            if (lower.Contains("21")) return 21;
            if (lower.Contains("25")) return 25;
        }
        return 21;
    }

    /// <summary>游戏要求的主版本向上取到我们提供的运行库（16→17，其它保持不变）。</summary>
    public static int NormalizeMajor(int major)
    {
        if (major <= 8) return 8;
        if (major <= 17) return 17;
        if (major <= 21) return 21;
        return 25;
    }

    public static AndroidJavaRuntimeInfo GetRuntimeInfo(int major, string arch)
    {
        var normalized = NormalizeMajor(major);
        var key = $"jre{normalized}-{arch}";
        if (RuntimeTable.FirstOrDefault(r => r.Id.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } info)
        {
            throw new AndroidJavaRuntimeException($"没有适用于 Java {normalized} / {arch} 的运行库");
        }
        return info;
    }

    public string GetInstallDirectory(int major, string arch) => Path.Combine(_runtimeRoot, GetRuntimeInfo(major, arch).Id);

    /// <summary>读取已安装运行库；未安装返回 null。</summary>
    public AndroidJavaRuntimeInstall? GetInstalled(int major, string arch)
    {
        var dir = GetInstallDirectory(major, arch);
        var manifestPath = Path.Combine(dir, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return null;
        }
        try
        {
            var install = JsonSerializer.Deserialize<AndroidJavaRuntimeInstall>(File.ReadAllText(manifestPath), JsonOptions);
            if (install == null || string.IsNullOrEmpty(install.Home))
            {
                return null;
            }
            var home = Path.GetFullPath(Path.IsPathRooted(install.Home)
                ? install.Home
                : Path.Combine(dir, install.Home));
            // 清单存在但文件被手动删掉的场景：确认关键文件仍在
            if (!Directory.Exists(home) || !FindArchLibDir(home, out _))
            {
                return null;
            }
            install.Home = home;
            return install;
        }
        catch
        {
            return null;
        }
    }

    public bool IsInstalled(int major, string arch) => GetInstalled(major, arch) != null;

    /// <summary>确保运行库可用：已安装直接返回 JRE 根目录，否则下载 + 校验 + 解压。</summary>
    public async Task<string> EnsureRuntimeAsync(
        int major,
        string arch,
        IProgress<JavaRuntimeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installed = GetInstalled(major, arch);
        if (installed != null)
        {
            progress?.Report(new JavaRuntimeProgress { Stage = JavaRuntimeStage.Done, Message = "已安装" });
            return installed.Home;
        }

        var info = GetRuntimeInfo(major, arch);
        Directory.CreateDirectory(_runtimeRoot);
        var archivePath = Path.Combine(_runtimeRoot, info.Id + ".tar.xz.part");

        try
        {
            progress?.Report(new JavaRuntimeProgress { Stage = JavaRuntimeStage.Checking, Message = "准备下载运行库" });
            await DownloadAsync(info, archivePath, progress, cancellationToken).ConfigureAwait(false);

            progress?.Report(new JavaRuntimeProgress { Stage = JavaRuntimeStage.Verifying, Message = "校验运行库" });
            await VerifySha256Async(archivePath, info.Sha256, cancellationToken).ConfigureAwait(false);

            var home = await InstallFromArchiveFileAsync(info, archivePath, progress, cancellationToken).ConfigureAwait(false);
            progress?.Report(new JavaRuntimeProgress { Stage = JavaRuntimeStage.Done, Message = "运行库安装完成" });
            return home;
        }
        finally
        {
            TryDelete(archivePath);
        }
    }

    /// <summary>从本地 tar.xz 文件安装（手动导入/测试用）。文件不存在或校验失败抛异常。</summary>
    public async Task<string> InstallFromArchiveFileAsync(
        int major,
        string arch,
        string archivePath,
        IProgress<JavaRuntimeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = GetRuntimeInfo(major, arch);
        if (!File.Exists(archivePath))
        {
            throw new AndroidJavaRuntimeException($"运行库压缩包不存在: {archivePath}");
        }
        progress?.Report(new JavaRuntimeProgress { Stage = JavaRuntimeStage.Verifying, Message = "校验运行库" });
        await VerifySha256Async(archivePath, info.Sha256, cancellationToken).ConfigureAwait(false);
        return await InstallFromArchiveFileAsync(info, archivePath, progress, cancellationToken).ConfigureAwait(false);
    }

    public void RemoveRuntime(int major, string arch)
    {
        var dir = GetInstallDirectory(major, arch);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private async Task DownloadAsync(
        AndroidJavaRuntimeInfo info,
        string destination,
        IProgress<JavaRuntimeProgress>? progress,
        CancellationToken cancellationToken)
    {
        // 官方 GitHub 直连在国内经常 Connection reset：带镜像前缀时自动按
        // 「直连优先、失败换镜像」重试（镜像下载同样有 SHA-256 校验兜底）。
        var urls = new List<string> { info.Url };
        if (_mirrorPrefix != null)
        {
            urls.Add($"{_mirrorPrefix}/{info.Url}");
        }

        Exception? lastError = null;
        foreach (var url in urls)
        {
            try
            {
                await DownloadSingleAsync(info, url, destination, progress, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new AndroidJavaRuntimeException(
            $"下载运行库失败: {lastError?.Message ?? "未知错误"}", lastError ?? new AndroidJavaRuntimeException("下载运行库失败"));
    }

    private async Task DownloadSingleAsync(
        AndroidJavaRuntimeInfo info,
        string url,
        string destination,
        IProgress<JavaRuntimeProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new AndroidJavaRuntimeException($"下载运行库失败: HTTP {(int)response.StatusCode} ({url})");
        }

        var total = response.Content.Headers.ContentLength ?? info.Size;
        await using var network = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 128 * 1024, useAsync: true);

        var buffer = new byte[128 * 1024];
        long done = 0;
        int read;
        while ((read = await network.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            done += read;
            progress?.Report(new JavaRuntimeProgress
            {
                Stage = JavaRuntimeStage.Downloading,
                BytesDone = done,
                BytesTotal = total,
                Message = $"正在下载运行库 {info.Major} / {info.Arch}"
            });
        }
        if (done == 0)
        {
            throw new AndroidJavaRuntimeException("下载运行库失败: 未收到数据");
        }
    }

    private static async Task VerifySha256Async(string filePath, string expectedSha256, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 128 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new AndroidJavaRuntimeException($"运行库校验失败: 期望 {expectedSha256}，实际 {actual}");
        }
    }

    private async Task<string> InstallFromArchiveFileAsync(
        AndroidJavaRuntimeInfo info,
        string archivePath,
        IProgress<JavaRuntimeProgress>? progress,
        CancellationToken cancellationToken)
    {
        var installDir = GetInstallDirectory(info.Major, info.Arch);
        var stagingDir = Path.Combine(_runtimeRoot, info.Id + ".staging");
        if (Directory.Exists(stagingDir))
        {
            Directory.Delete(stagingDir, recursive: true);
        }
        Directory.CreateDirectory(stagingDir);

        try
        {
            progress?.Report(new JavaRuntimeProgress { Stage = JavaRuntimeStage.Extracting, Message = "正在解压运行库" });
            await Task.Run(() => ExtractTarXz(archivePath, stagingDir, progress, cancellationToken), cancellationToken)
                .ConfigureAwait(false);

            var homeInStaging = FindJreHome(stagingDir);
            if (homeInStaging == null)
            {
                throw new AndroidJavaRuntimeException("运行库压缩包结构异常：未找到 lib 目录");
            }

            // 原子替换：先删旧目录再移动 staging
            if (Directory.Exists(installDir))
            {
                Directory.Delete(installDir, recursive: true);
            }
            Directory.Move(stagingDir, installDir);

            var relativeHome = Path.GetRelativePath(stagingDir, homeInStaging);
            var home = relativeHome == "." ? installDir : Path.Combine(installDir, relativeHome);

            var version = ReadReleaseVersion(home);
            var install = new AndroidJavaRuntimeInstall
            {
                Id = info.Id,
                Major = info.Major,
                Arch = info.Arch,
                Version = version,
                Sha256 = info.Sha256,
                Home = relativeHome == "." ? "." : relativeHome.Replace('\\', '/'),
                InstalledAt = DateTime.UtcNow,
                SizeBytes = TryGetDirectorySize(installDir)
            };
            await File.WriteAllTextAsync(Path.Combine(installDir, ManifestFileName),
                JsonSerializer.Serialize(install, JsonOptions), cancellationToken).ConfigureAwait(false);
            return home;
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    internal static string? FindJreHome(string extractRoot)
    {
        if (Directory.Exists(Path.Combine(extractRoot, "lib")))
        {
            return extractRoot;
        }
        var dirs = Directory.GetDirectories(extractRoot);
        if (dirs.Length == 1 && Directory.Exists(Path.Combine(dirs[0], "lib")))
        {
            return dirs[0];
        }
        return null;
    }

    /// <summary>
    /// 在 JRE 根目录下找到含 server/client/libjvm.so 的架构库目录（等价于 C 侧 find_arch_lib_dir）。
    /// 兼容两种布局：扁平 lib/server/libjvm.so（本项目使用的 8/17/21/25 构建）与
    /// lib/&lt;arch&gt;/server/libjvm.so（部分旧构建）。
    /// </summary>
    public static bool FindArchLibDir(string jreHome, out string archLibDir)
    {
        archLibDir = "";
        var libRoot = Path.Combine(jreHome, "lib");
        if (!Directory.Exists(libRoot))
        {
            return false;
        }
        if (HasJvm(libRoot))
        {
            archLibDir = libRoot;
            return true;
        }
        foreach (var candidate in Directory.GetDirectories(libRoot))
        {
            if (HasJvm(candidate))
            {
                archLibDir = candidate;
                return true;
            }
        }
        return false;
    }

    private static bool HasJvm(string libDir) =>
        File.Exists(Path.Combine(libDir, "server", "libjvm.so")) ||
        File.Exists(Path.Combine(libDir, "client", "libjvm.so"));

    public static string ReadReleaseVersion(string jreHome)
    {
        var release = Path.Combine(jreHome, "release");
        if (!File.Exists(release))
        {
            return "";
        }
        try
        {
            foreach (var raw in File.ReadLines(release))
            {
                var line = raw.Trim();
                if (line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                {
                    return line.Substring("JAVA_VERSION=".Length).Trim().Trim('"');
                }
            }
        }
        catch
        {
            // 忽略损坏的 release 文件
        }
        return "";
    }

    internal static void ExtractTarXz(
        string archivePath,
        string destination,
        IProgress<JavaRuntimeProgress>? progress,
        CancellationToken cancellationToken)
    {
        var destFull = Path.GetFullPath(destination);
        using var file = File.OpenRead(archivePath);
        using var xz = new SharpCompress.Compressors.Xz.XZStream(file);
        using var reader = new System.Formats.Tar.TarReader(xz, leaveOpen: true);

        int filesDone = 0;
        long bytesDone = 0;
        TarEntry? entry;
        while ((entry = reader.GetNextEntry(copyData: false)) != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.Name.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            if (entry.EntryType == System.Formats.Tar.TarEntryType.Directory)
            {
                // 目录项单独创建，避免空目录（conf、lib 等）缺失
                Directory.CreateDirectory(SafeJoin(destFull, name));
                continue;
            }

            // 链接类条目跳过：Android 包内不需要，且避免逃逸风险
            if (entry.EntryType != System.Formats.Tar.TarEntryType.RegularFile &&
                entry.EntryType != System.Formats.Tar.TarEntryType.V7RegularFile &&
                entry.EntryType != System.Formats.Tar.TarEntryType.ContiguousFile)
            {
                continue;
            }

            var targetPath = SafeJoin(destFull, name);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None,
                       bufferSize: 128 * 1024))
            {
                if (entry.DataStream != null)
                {
                    entry.DataStream.CopyTo(output, 128 * 1024);
                }
            }
            filesDone++;
            bytesDone += entry.Length;
            if (filesDone % 16 == 0)
            {
                progress?.Report(new JavaRuntimeProgress
                {
                    Stage = JavaRuntimeStage.Extracting,
                    FilesDone = filesDone,
                    BytesDone = bytesDone,
                    Message = $"正在解压运行库 ({filesDone} 个文件)"
                });
            }
        }
        progress?.Report(new JavaRuntimeProgress
        {
            Stage = JavaRuntimeStage.Extracting,
            FilesDone = filesDone,
            BytesDone = bytesDone,
            Message = $"解压完成 ({filesDone} 个文件)"
        });
    }

    private static string SafeJoin(string rootFull, string relative)
    {
        var combined = Path.GetFullPath(Path.Combine(rootFull, relative));
        if (!combined.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new AndroidJavaRuntimeException($"运行库压缩包包含非法路径: {relative}");
        }
        return combined;
    }

    private static long TryGetDirectorySize(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 忽略清理失败
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 忽略清理失败
        }
    }
}
