using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Inu.Core.Http;

/// <summary>
/// An HTTP proxy to send through, parsed the way curl parses <c>-x</c> and the proxy environment
/// variables: <c>[http://][user:password@]host[:port][/]</c>, with port 1080 when none is given
/// (curl's default) and anything after the host and port ignored (decision 56).
/// </summary>
/// <remarks>
/// <see cref="Authorization"/> is a secret. <see cref="ToString"/> leaves it out, and so does every
/// message the engine writes; only <c>-v</c>, which prints outgoing headers, and history, which keeps
/// requests as sent (decision 51), ever show it.
/// </remarks>
public sealed class ProxyServer
{
    /// <summary>curl's <c>CURL_DEFAULT_PROXY_PORT</c>, used when the proxy's address has no port.</summary>
    public const int DefaultPort = 1080;

    private ProxyServer()
    {
    }

    /// <summary>The host to resolve and connect to: ASCII (IDN-encoded), IPv6 without brackets.</summary>
    public required string Host { get; init; }

    public required bool HostIsIpLiteral { get; init; }

    public required int Port { get; init; }

    /// <summary>True when the address had no port and <see cref="DefaultPort"/> was used, which messages point out.</summary>
    public required bool PortIsDefault { get; init; }

    /// <summary><c>host:port</c>, always with the port, IPv6 bracketed. Never holds credentials.</summary>
    public required string Authority { get; init; }

    /// <summary>
    /// Where the front end found this proxy, for messages: <c>-x</c>, <c>https_proxy</c>, a GUI setting.
    /// </summary>
    public required string SettingName { get; init; }

    /// <summary>
    /// The <c>Proxy-Authorization</c> value (<c>Basic …</c>) from the address's credentials, or from
    /// the separate user and password (curl's <c>-U</c>); <c>null</c> without credentials. A secret.
    /// </summary>
    public string? Authorization { get; init; }

    /// <summary>The authority only, so a proxy that holds credentials can't leak them into a log line.</summary>
    public override string ToString() => Authority;

    /// <summary>
    /// Parses a proxy address. <paramref name="userPassword"/> is curl's <c>-U user:password</c>,
    /// used when the address carries no credentials of its own (credentials in the address win, as in
    /// curl). Messages never repeat a password.
    /// </summary>
    public static bool TryParse(
        string address,
        string settingName,
        string? userPassword,
        [NotNullWhen(true)] out ProxyServer? proxy,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(settingName);
        proxy = null;

        if (string.IsNullOrWhiteSpace(address))
        {
            // An empty -x or variable means no proxy and never gets here; the GUI's "always use"
            // with no address does, and so would an -x or variable of only spaces.
            error = $"The proxy in {settingName} has no address. Give one, as http://host:port.";
            return false;
        }

        if (address.Any(char.IsControl))
        {
            error = $"The proxy in {settingName} contains a control character. Remove it.";
            return false;
        }

        var rest = address;
        var schemeEnd = address.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0)
        {
            var scheme = address[..schemeEnd].ToLowerInvariant();
            rest = address[(schemeEnd + 3)..];
            switch (scheme)
            {
                case "http":
                    break;
                case "https":
                    error = $"The proxy in {settingName} is an HTTPS proxy (https://), which INU doesn't support yet. "
                        + "Use the proxy's http:// address: requests to https:// URLs still go through it encrypted, in a CONNECT tunnel.";
                    return false;
                case "socks" or "socks4" or "socks4a" or "socks5" or "socks5h":
                    error = $"The proxy in {settingName} is a SOCKS proxy ({scheme}://), which INU doesn't support yet. Use an HTTP proxy (http://host:port).";
                    return false;
                default:
                    error = $"The proxy in {settingName} uses {scheme}://, but INU supports only http:// proxies. Write it as http://host:port.";
                    return false;
            }
        }

        // Anything after the authority (a trailing slash is common in proxy variables) is ignored, as in curl.
        var authorityEnd = rest.IndexOfAny(['/', '?', '#']);
        var authority = authorityEnd < 0 ? rest : rest[..authorityEnd];

        string? authorization = null;
        var at = authority.LastIndexOf('@');
        if (at >= 0)
        {
            var userInfo = authority[..at];
            authority = authority[(at + 1)..];
            var colon = userInfo.IndexOf(':', StringComparison.Ordinal);
            var user = Uri.UnescapeDataString(colon < 0 ? userInfo : userInfo[..colon]);
            var password = colon < 0 ? "" : Uri.UnescapeDataString(userInfo[(colon + 1)..]);
            authorization = Basic(user + ":" + password);
        }
        else if (userPassword is not null)
        {
            authorization = Basic(userPassword);
        }

        if (authority.Length == 0)
        {
            error = $"The proxy in {settingName} has no host. Write it as http://host:port.";
            return false;
        }

        // The host and port follow the same rules as a URL's: IPv6 in brackets, IDN, ports 1-65535.
        if (!RequestUrl.TryParse("http://" + authority + "/", out var parsed, out var urlError))
        {
            error = $"The proxy in {settingName} isn't a usable address: {urlError}";
            return false;
        }

        // A port was written when a colon follows the host (after any IPv6 brackets) with digits after it.
        var portColon = authority.LastIndexOf(':');
        var portIsDefault = portColon < authority.LastIndexOf(']') + 1 || portColon == authority.Length - 1;
        var port = portIsDefault ? DefaultPort : parsed.Port;
        var hostForAuthority = parsed.Host.Contains(':', StringComparison.Ordinal) ? $"[{parsed.Host}]" : parsed.Host;

        proxy = new ProxyServer
        {
            Host = parsed.Host,
            HostIsIpLiteral = parsed.HostIsIpLiteral,
            Port = port,
            PortIsDefault = portIsDefault,
            Authority = hostForAuthority + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SettingName = settingName,
            Authorization = authorization,
        };
        error = null;
        return true;
    }

    private static string Basic(string userAndPassword) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(userAndPassword));
}
