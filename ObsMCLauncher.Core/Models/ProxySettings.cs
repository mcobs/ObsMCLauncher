namespace ObsMCLauncher.Core.Models;

/// <summary>启动器自身网络请求的代理模式。</summary>
public enum ProxyMode
{
    /// <summary>跟随系统代理（默认）。</summary>
    System,

    /// <summary>不使用代理，所有请求直连。</summary>
    Direct,

    /// <summary>使用下面配置的自定义代理。</summary>
    Custom
}

/// <summary>自定义代理的协议类型。</summary>
public enum ProxyType
{
    Http,
    Socks5
}
