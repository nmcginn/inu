using System.Diagnostics.CodeAnalysis;

namespace Inu.Core.Http;

/// <summary>
/// A proxy address as the user gave it, and the setting it came from (<c>-x</c>, <c>https_proxy</c>),
/// which messages name. Parsed only when a hop needs it, so a broken variable for one scheme doesn't
/// stop a send that never uses it, as in curl.
/// </summary>
/// <remarks>The address may hold a password, so <see cref="ToString"/> gives only the setting's name.</remarks>
public sealed class ConfiguredProxy(string address, string settingName)
{
    public string Address { get; } = address ?? throw new ArgumentNullException(nameof(address));

    public string SettingName { get; } = settingName ?? throw new ArgumentNullException(nameof(settingName));

    public override string ToString() => SettingName;
}

/// <summary>
/// Which proxy each hop goes through (decision 56). The front end decides precedence (the CLI does
/// it as curl does, from <c>-x</c>, <c>--noproxy</c>, <c>-U</c>, and the environment); the engine asks
/// <see cref="TryChoose"/> once per hop, because a redirect can change the scheme or the host.
/// <c>null</c> in <see cref="SendOptions.Proxy"/> means every hop connects directly, with no work done.
/// </summary>
public sealed class ProxySettings
{
    /// <summary>The proxy for <c>http://</c> URLs; <c>null</c> to connect directly.</summary>
    public ConfiguredProxy? Http { get; init; }

    /// <summary>The proxy for <c>https://</c> URLs, reached through a <c>CONNECT</c> tunnel; <c>null</c> to connect directly.</summary>
    public ConfiguredProxy? Https { get; init; }

    /// <summary>Hosts that connect directly whatever <see cref="Http"/> and <see cref="Https"/> say.</summary>
    public NoProxyList NoProxy { get; init; } = NoProxyList.None;

    /// <summary>
    /// curl's <c>-U user:password</c>: credentials for whichever proxy is used, unless its address
    /// carries its own. A secret.
    /// </summary>
    public string? UserPassword { get; init; }

    /// <summary>
    /// The setting that turned proxies off for every URL, when one did: the GUI's proxy setting set
    /// to "never" (decision 100). History records it, so a direct send says why it was direct.
    /// </summary>
    public string? DirectBy { get; init; }

    /// <summary>True when no hop could ever use a proxy, so the front end can leave <see cref="SendOptions.Proxy"/> null.</summary>
    public bool IsEmpty => Http is null && Https is null;

    public override string ToString() => $"http: {Http?.SettingName ?? "direct"}, https: {Https?.SettingName ?? "direct"}";

    /// <summary>
    /// The proxy for <paramref name="url"/>, or <c>null</c> to connect directly. Fails, with a message
    /// naming the setting and never its password, when the proxy that applies can't be used.
    /// </summary>
    public bool TryChoose(RequestUrl url, out ProxyServer? proxy, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(url);
        proxy = null;
        error = null;

        var configured = url.IsHttps ? Https : Http;
        if (configured is null || NoProxy.Matches(url.Host))
        {
            return true;
        }

        return ProxyServer.TryParse(configured.Address, configured.SettingName, UserPassword, out proxy, out error);
    }
}
