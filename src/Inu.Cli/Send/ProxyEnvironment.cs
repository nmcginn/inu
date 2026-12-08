using Inu.Core.Http;

namespace Inu.Cli.Send;

/// <summary>
/// Which proxy <c>inu send</c> uses, decided as curl decides it (lib/url.c, decision 56):
/// <list type="bullet">
/// <item><c>-x</c> sets the proxy for every URL and overrides the environment; <c>-x ""</c> turns
/// proxies off.</item>
/// <item>Otherwise, per scheme: <c>http_proxy</c> (lowercase only: a CGI request's <c>Proxy:</c>
/// header arrives as <c>HTTP_PROXY</c>) for <c>http://</c>, <c>https_proxy</c> then
/// <c>HTTPS_PROXY</c> for <c>https://</c>, then <c>all_proxy</c> then <c>ALL_PROXY</c> for
/// either. The first one set wins, even when it is empty, and empty means no proxy.</item>
/// <item><c>--noproxy</c> replaces <c>no_proxy</c> (then <c>NO_PROXY</c>), and the list applies
/// to <c>-x</c> too; <c>--noproxy ""</c> clears an inherited list.</item>
/// <item><c>-U</c> gives credentials to whichever proxy is used, unless its address has its own.</item>
/// </list>
/// </summary>
internal static class ProxyEnvironment
{
    /// <summary>The settings, or <c>null</c> when no URL could go through a proxy, so the engine does no proxy work.</summary>
    public static ProxySettings? Build(SendArguments args, Func<string, string?> environment)
    {
        ConfiguredProxy? http;
        ConfiguredProxy? https;
        if (args.Proxy is { } explicitProxy)
        {
            http = https = explicitProxy.Length == 0 ? null : new ConfiguredProxy(explicitProxy, args.ProxySpelling ?? "-x");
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

        var noProxy = args.NoProxy ?? environment("no_proxy") ?? environment("NO_PROXY") ?? "";
        return new ProxySettings
        {
            Http = http,
            Https = https,
            NoProxy = NoProxyList.Parse(noProxy),
            UserPassword = args.ProxyUser,
        };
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
