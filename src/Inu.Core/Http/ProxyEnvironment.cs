namespace Inu.Core.Http;

/// <summary>How the GUI's proxy setting chooses a proxy (decision 100). <c>inu send</c> keeps curl's rules instead.</summary>
public enum ProxyMode
{
    /// <summary>The proxy variables decide, as they do for <c>inu send</c> without <c>-x</c> (decision 63). The default.</summary>
    Environment,

    /// <summary>Every URL goes through the setting's address, as with <c>-x</c>; <c>no_proxy</c> still applies.</summary>
    Always,

    /// <summary>Every URL connects directly, whatever the variables say.</summary>
    Never,
}

/// <summary>
/// What a front end says about the proxy on top of the environment: the CLI's <c>-x</c>,
/// <c>--noproxy</c>, and <c>-U</c>, or the GUI's proxy setting (decision 63).
/// </summary>
public sealed record ProxyOverrides
{
    public static ProxyOverrides None { get; } = new();

    /// <summary>
    /// A proxy for every URL, overriding the proxy variables; <c>""</c> turns proxies off (curl's
    /// <c>-x ""</c>); <c>null</c> leaves the choice to the environment.
    /// </summary>
    public string? Proxy { get; init; }

    /// <summary>Where <see cref="Proxy"/> came from, as messages name it: <c>-x</c>, <c>--proxy</c>, or the GUI's setting.</summary>
    public string ProxySettingName { get; init; } = "-x";

    /// <summary>Replaces <c>no_proxy</c> (curl's <c>--noproxy</c>); <c>""</c> clears an inherited list.</summary>
    public string? NoProxy { get; init; }

    /// <summary>curl's <c>-U user:password</c>, for whichever proxy is used. A secret.</summary>
    public string? UserPassword { get; init; }

    public override string ToString() => $"proxy: {(Proxy is null ? "environment" : ProxySettingName)}";
}

/// <summary>
/// Which proxy a send uses, decided as curl decides it (lib/url.c, decision 56), for both front
/// ends, so the same request goes the same way from either (decision 63):
/// <list type="bullet">
/// <item>An override (<c>-x</c>, or the GUI's proxy setting) sets the proxy for every URL and
/// overrides the environment; <c>-x ""</c> turns proxies off.</item>
/// <item>Otherwise, per scheme: <c>http_proxy</c> (lowercase only: a CGI request's <c>Proxy:</c>
/// header arrives as <c>HTTP_PROXY</c>) for <c>http://</c>, <c>https_proxy</c> then
/// <c>HTTPS_PROXY</c> for <c>https://</c>, then <c>all_proxy</c> then <c>ALL_PROXY</c> for
/// either. The first one set wins, even when it is empty, and empty means no proxy.</item>
/// <item><c>--noproxy</c> replaces <c>no_proxy</c> (then <c>NO_PROXY</c>), and the list applies
/// to an override too; <c>--noproxy ""</c> clears an inherited list.</item>
/// <item><c>-U</c> gives credentials to whichever proxy is used, unless its address has its own.</item>
/// </list>
/// </summary>
/// <remarks>The environment is a function, so Core never reads the process's own (CLAUDE.md).</remarks>
public static class ProxyEnvironment
{
    /// <summary>The settings, or <c>null</c> when no URL could go through a proxy, so the engine does no proxy work.</summary>
    public static ProxySettings? Resolve(ProxyOverrides overrides, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        ArgumentNullException.ThrowIfNull(environment);
        ConfiguredProxy? http;
        ConfiguredProxy? https;
        if (overrides.Proxy is { } explicitProxy)
        {
            http = https = explicitProxy.Length == 0 ? null : new ConfiguredProxy(explicitProxy, overrides.ProxySettingName);
        }
        else
        {
            http = FromEnvironment(environment, "http_proxy");
            https = FromEnvironment(environment, "https_proxy", "HTTPS_PROXY");
        }

        if (http is null && https is null)
        {
            return null;
        }

        var noProxy = overrides.NoProxy ?? environment("no_proxy") ?? environment("NO_PROXY") ?? "";
        return new ProxySettings
        {
            Http = http,
            Https = https,
            NoProxy = NoProxyList.Parse(noProxy),
            UserPassword = overrides.UserPassword,
        };
    }

    /// <summary>
    /// The proxy the GUI's setting chooses (decision 100): the variables, its address for every URL
    /// (with <c>no_proxy</c> applying, as it does to <c>-x</c>), or none. "Never" is settings that
    /// name <paramref name="settingName"/> as what turned proxies off, so history can say so; a blank
    /// address under "always" is a proxy a send fails on, saying it has no address, rather than a
    /// silent direct connection.
    /// </summary>
    public static ProxySettings? ForSetting(ProxyMode mode, string address, string settingName, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(settingName);
        ArgumentNullException.ThrowIfNull(environment);
        switch (mode)
        {
            case ProxyMode.Never:
                return new ProxySettings { DirectBy = settingName };
            case ProxyMode.Always when !string.IsNullOrWhiteSpace(address):
                return Resolve(new ProxyOverrides { Proxy = address.Trim(), ProxySettingName = settingName }, environment);
            case ProxyMode.Always:
                var none = new ConfiguredProxy("", settingName);
                return new ProxySettings
                {
                    Http = none,
                    Https = none,
                    NoProxy = NoProxyList.Parse(environment("no_proxy") ?? environment("NO_PROXY") ?? ""),
                };
            default:
                return Resolve(ProxyOverrides.None, environment);
        }
    }

    /// <summary>The scheme's own variables, then <c>all_proxy</c> and <c>ALL_PROXY</c>; the first that is set decides.</summary>
    private static ConfiguredProxy? FromEnvironment(Func<string, string?> environment, params string[] names)
    {
        foreach (var name in names.Concat(["all_proxy", "ALL_PROXY"]))
        {
            if (environment(name) is { } value)
            {
                return value.Length == 0 ? null : new ConfiguredProxy(value, name);
            }
        }

        return null;
    }
}
