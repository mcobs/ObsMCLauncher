using System;
using ObsMCLauncher.Core.Models;
using ObsMCLauncher.Core.Plugins;
using ObsMCLauncher.Core.Services.Proxy;
using Xunit;

namespace ObsMCLauncher.Core.Tests;

/// <summary>
/// ProxyManager 的纯逻辑测试：各代理模式下 GetProxy / IsBypassed 的结果、校验规则与地址构建，
/// 以及插件 API GetProxySettings 的只读快照。不联网。
/// </summary>
public class ProxyTests : IDisposable
{
    private static readonly Func<LauncherConfig> OriginalConfigProvider = PluginContext.ConfigProvider;
    private readonly ProxySnapshot _originalSnapshot = ProxyManager.Current;

    public void Dispose()
    {
        ProxyManager.ApplyConfig(_originalSnapshot);
        PluginContext.ConfigProvider = OriginalConfigProvider;
    }

    // ==================== 代理解析 ====================

    [Fact]
    public void Direct_ReturnsDestination_AndReportsBypassed()
    {
        ProxyManager.ApplyConfig(new ProxySnapshot(ProxyMode.Direct, ProxyType.Http, "", 0));
        var destination = new Uri("https://api.modrinth.com/v2/project/sodium");

        var proxy = ProxyManager.Instance.GetProxy(destination);

        Assert.Equal(destination, proxy);
        Assert.True(ProxyManager.Instance.IsBypassed(destination));
    }

    [Fact]
    public void CustomHttp_ReturnsConfiguredProxy_ForAnyDestination()
    {
        ProxyManager.ApplyConfig(new ProxySnapshot(ProxyMode.Custom, ProxyType.Http, "127.0.0.1", 7890));
        var destination = new Uri("https://api.modrinth.com/v2/project/sodium");

        var proxy = ProxyManager.Instance.GetProxy(destination);

        Assert.NotNull(proxy);
        Assert.Equal("http", proxy!.Scheme);
        Assert.Equal("127.0.0.1", proxy.Host);
        Assert.Equal(7890, proxy.Port);
        Assert.False(ProxyManager.Instance.IsBypassed(destination));
    }

    [Fact]
    public void CustomSocks5_ReturnsSocks5Proxy()
    {
        ProxyManager.ApplyConfig(new ProxySnapshot(ProxyMode.Custom, ProxyType.Socks5, "10.0.0.2", 1080));
        var destination = new Uri("https://cdn.modrinth.com/data/x/y.jar");

        var proxy = ProxyManager.Instance.GetProxy(destination);

        Assert.NotNull(proxy);
        Assert.Equal("socks5", proxy!.Scheme);
        Assert.Equal("10.0.0.2", proxy.Host);
        Assert.Equal(1080, proxy.Port);
        Assert.False(ProxyManager.Instance.IsBypassed(destination));
    }

    [Fact]
    public void CustomWithInvalidHost_FallsBackToDirect()
    {
        ProxyManager.ApplyConfig(new ProxySnapshot(ProxyMode.Custom, ProxyType.Http, "", 7890));
        var destination = new Uri("https://api.modrinth.com/");

        var proxy = ProxyManager.Instance.GetProxy(destination);

        Assert.Equal(destination, proxy);
        Assert.True(ProxyManager.Instance.IsBypassed(destination));
    }

    // ==================== 校验与地址 ====================

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("proxy.example.com", true)]
    [InlineData("::1", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("127.0.0.1:7890", false)]
    [InlineData("http://127.0.0.1", false)]
    [InlineData("127.0.0.1/path", false)]
    [InlineData("bad host", false)]
    public void ValidateHost_ChecksHostFormat(string host, bool expected)
    {
        var ok = ProxyManager.ValidateHost(host, out var error);

        Assert.Equal(expected, ok);
        if (!expected) Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("127.0.0.1", 7890, true)]
    [InlineData("127.0.0.1", 1, true)]
    [InlineData("127.0.0.1", 65535, true)]
    [InlineData("127.0.0.1", 0, false)]
    [InlineData("127.0.0.1", -1, false)]
    [InlineData("127.0.0.1", 65536, false)]
    [InlineData("", 7890, false)]
    public void Validate_ChecksHostAndPort(string host, int port, bool expected)
    {
        Assert.Equal(expected, ProxyManager.Validate(host, port, out _));
    }

    [Fact]
    public void BuildProxyUri_UsesSchemeByType_AndRejectsInvalid()
    {
        var http = ProxyManager.BuildProxyUri(ProxyType.Http, "127.0.0.1", 7890);
        Assert.NotNull(http);
        Assert.Equal(new Uri("http://127.0.0.1:7890/"), http);

        var socks = ProxyManager.BuildProxyUri(ProxyType.Socks5, "127.0.0.1", 1080);
        Assert.NotNull(socks);
        Assert.Equal(new Uri("socks5://127.0.0.1:1080/"), socks);

        Assert.Null(ProxyManager.BuildProxyUri(ProxyType.Http, "", 7890));
        Assert.Null(ProxyManager.BuildProxyUri(ProxyType.Http, "127.0.0.1", 0));
    }

    [Fact]
    public async Task TestConnectionAsync_InvalidCustomConfig_FailsWithoutNetwork()
    {
        var config = new LauncherConfig
        {
            ProxyMode = ProxyMode.Custom,
            ProxyType = ProxyType.Http,
            ProxyHost = "",
            ProxyPort = 0
        };

        var result = await ProxyManager.TestConnectionAsync(config);

        Assert.False(result.Success);
        Assert.Contains("主机", result.Message);
        Assert.Equal(0, result.ElapsedMs);
    }

    // ==================== 插件 API ====================

    [Fact]
    public void PluginGetProxySettings_ReturnsCurrentConfigSnapshot()
    {
        var config = new LauncherConfig
        {
            ProxyMode = ProxyMode.Custom,
            ProxyType = ProxyType.Socks5,
            ProxyHost = " 127.0.0.1 ",
            ProxyPort = 1080
        };
        PluginContext.ConfigProvider = () => config;

        var ctx = new PluginContext("proxy-test");
        var settings = ctx.GetProxySettings();

        Assert.Equal("Custom", settings.Mode);
        Assert.Equal("Socks5", settings.Type);
        Assert.Equal("127.0.0.1", settings.Host);
        Assert.Equal(1080, settings.Port);
    }

    [Fact]
    public void PluginGetProxySettings_DefaultsToSystemHttp()
    {
        var config = new LauncherConfig();
        PluginContext.ConfigProvider = () => config;

        var ctx = new PluginContext("proxy-test-default");
        var settings = ctx.GetProxySettings();

        Assert.Equal("System", settings.Mode);
        Assert.Equal("Http", settings.Type);
        Assert.Equal("", settings.Host);
        Assert.Equal(7890, settings.Port);
    }
}
