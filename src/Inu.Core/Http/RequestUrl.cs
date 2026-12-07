using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;

namespace Inu.Core.Http;

/// <summary>
/// An absolute http(s) URL split into what goes on the wire. Parsed by hand rather than with
/// <see cref="Uri"/>, which canonicalises paths and escapes, so that the request target is the
/// path and query as typed (decision 28). The only change is the one the wire forces: characters
/// that can't appear in a request line (non-ASCII and spaces) are percent-encoded as UTF-8.
/// </summary>
public sealed record RequestUrl
{
    private RequestUrl()
    {
    }

    /// <summary><c>http</c> or <c>https</c>, lower case.</summary>
    public required string Scheme { get; init; }

    public bool IsHttps => Scheme == "https";

    /// <summary>The host to resolve or connect to: ASCII (IDN-encoded if typed in Unicode), IPv6 without brackets.</summary>
    public required string Host { get; init; }

    /// <summary>The host is an IPv4 or IPv6 literal, so there is nothing to resolve.</summary>
    public required bool HostIsIpLiteral { get; init; }

    public required int Port { get; init; }

    /// <summary>
    /// <c>host[:port]</c> as typed (IDN-encoded, IPv6 bracketed), suitable for a <c>Host</c> header.
    /// An explicit default port is kept because the user typed it.
    /// </summary>
    public required string Authority { get; init; }

    /// <summary>The path and query for the request line; <c>/</c> when the URL has no path. Never includes a fragment.</summary>
    public required string RequestTarget { get; init; }

    /// <summary>The scheme, authority, and request target: the URL as it reaches the server, without any fragment.</summary>
    public string WireUrl => $"{Scheme}://{Authority}{RequestTarget}";

    /// <summary>Scheme, host (ignoring case), and port: the origin, for deciding what a redirect may carry.</summary>
    public bool IsSameOrigin(RequestUrl other) =>
        Scheme == other.Scheme && Port == other.Port && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase);

    public static bool TryParse(string url, [NotNullWhen(true)] out RequestUrl? parsed, [NotNullWhen(false)] out string? error)
    {
        parsed = null;

        if (string.IsNullOrEmpty(url))
        {
            error = "The URL is empty. Give an absolute URL such as http://localhost:8080/health.";
            return false;
        }

        foreach (var c in url)
        {
            if (char.IsControl(c))
            {
                error = $"The URL contains a control character (U+{(int)c:X4}). Remove it; a line break in a URL could split the request.";
                return false;
            }
        }

        if (!IsWellFormedUtf16(url))
        {
            error = "The URL contains a broken Unicode character (an unpaired surrogate). Retype or re-paste it.";
            return false;
        }

        if (url[0] == ' ' || url[^1] == ' ')
        {
            error = "The URL starts or ends with a space. Remove it.";
            return false;
        }

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0)
        {
            error = $"'{url}' has no scheme. Start it with http:// or https://.";
            return false;
        }

        var scheme = url[..schemeEnd].ToLowerInvariant();
        if (scheme is not ("http" or "https"))
        {
            error = $"INU sends http:// and https:// URLs only, not {scheme}://.";
            return false;
        }

        var rest = url[(schemeEnd + 3)..];
        var authorityEnd = rest.IndexOfAny(['/', '?', '#']);
        var authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
        var pathAndMore = authorityEnd < 0 ? "" : rest[authorityEnd..];

        if (authority.Contains('@', StringComparison.Ordinal))
        {
            // Sending userinfo as Basic auth would add a header nobody wrote, and dropping it
            // would send a request without the credentials the user typed. Neither is "as specified".
            error = "The URL contains a user name or password (user@host). Send credentials in an Authorization header instead.";
            return false;
        }

        if (!TrySplitAuthority(authority, scheme, out var host, out var port, out var isIpLiteral, out var hostForHeader, out error))
        {
            return false;
        }

        var fragment = pathAndMore.IndexOf('#', StringComparison.Ordinal);
        var target = fragment < 0 ? pathAndMore : pathAndMore[..fragment];
        if (target.Length == 0 || target[0] == '?')
        {
            target = "/" + target;
        }

        var portSuffix = authority.Length > 0 && authority.LastIndexOf(':') > authority.LastIndexOf(']')
            ? authority[authority.LastIndexOf(':')..]
            : "";

        parsed = new RequestUrl
        {
            Scheme = scheme,
            Host = host,
            HostIsIpLiteral = isIpLiteral,
            Port = port,
            Authority = hostForHeader + portSuffix,
            RequestTarget = EncodeForRequestLine(target),
        };
        error = null;
        return true;
    }

    private static bool TrySplitAuthority(
        string authority,
        string scheme,
        out string host,
        out int port,
        out bool isIpLiteral,
        out string hostForHeader,
        [NotNullWhen(false)] out string? error)
    {
        host = "";
        hostForHeader = "";
        isIpLiteral = false;
        port = scheme == "https" ? 443 : 80;

        string rawHost;
        string? rawPort;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                error = $"The IPv6 address in '{authority}' has no closing ']'.";
                return false;
            }

            rawHost = authority[1..close];
            var after = authority[(close + 1)..];
            if (after.Length > 0 && after[0] != ':')
            {
                error = $"Unexpected '{after}' after the IPv6 address in '{authority}'.";
                return false;
            }

            rawPort = after.Length > 0 ? after[1..] : null;
            if (rawHost.Contains('%', StringComparison.Ordinal))
            {
                // A zone id (fe80::1%eth0) names an interface on this machine; it can't go in a Host header.
                error = $"'[{rawHost}]' has an IPv6 zone id, which INU doesn't support. Use a global or loopback address, or a host name.";
                return false;
            }

            if (!IPAddress.TryParse(rawHost, out var v6) || v6.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                error = $"'[{rawHost}]' isn't a valid IPv6 address.";
                return false;
            }

            host = rawHost;
            hostForHeader = "[" + rawHost + "]";
            isIpLiteral = true;
        }
        else
        {
            var colon = authority.LastIndexOf(':');
            rawHost = colon < 0 ? authority : authority[..colon];
            rawPort = colon < 0 ? null : authority[(colon + 1)..];
            if (rawHost.Contains(':', StringComparison.Ordinal))
            {
                error = $"'{authority}' looks like an IPv6 address. Put it in brackets: http://[{authority}]/.";
                return false;
            }
        }

        if (rawHost.Length == 0)
        {
            error = "The URL has no host. Give one such as http://localhost:8080/.";
            return false;
        }

        if (rawPort is { Length: > 0 })
        {
            if (!rawPort.All(char.IsAsciiDigit)
                || !int.TryParse(rawPort, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || port is < 1 or > 65535)
            {
                error = $"'{rawPort}' isn't a port. Use a number from 1 to 65535.";
                return false;
            }
        }

        if (isIpLiteral)
        {
            error = null;
            return true;
        }

        if (rawHost.Any(c => !char.IsAscii(c)))
        {
            try
            {
                rawHost = new IdnMapping().GetAscii(rawHost);
            }
            catch (ArgumentException)
            {
                error = $"'{rawHost}' isn't a valid international host name.";
                return false;
            }
        }

        if (rawHost.Any(c => c is ' ' or '\\' or '%' or '<' or '>' or '"' or '{' or '}' or '|' or '^' or '`'))
        {
            error = $"'{rawHost}' isn't a valid host name.";
            return false;
        }

        host = rawHost;
        hostForHeader = rawHost;
        isIpLiteral = IPAddress.TryParse(rawHost, out var v4) && v4.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && rawHost.Count(c => c == '.') == 3;
        error = null;
        return true;
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length;)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(i), out _, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                return false;
            }

            i += consumed;
        }

        return true;
    }

    /// <summary>
    /// Percent-encodes, as UTF-8, only what a request line can't carry: non-ASCII and spaces.
    /// Everything else, including existing escapes such as <c>%2F</c> and a lone <c>%</c>, is left as typed.
    /// </summary>
    private static string EncodeForRequestLine(string target)
    {
        if (target.All(c => c is > ' ' and < (char)0x7F))
        {
            return target;
        }

        var builder = new StringBuilder(target.Length + 16);
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < target.Length; i++)
        {
            var c = target[i];
            if (c is > ' ' and < (char)0x7F)
            {
                builder.Append(c);
                continue;
            }

            var rune = Rune.DecodeFromUtf16(target.AsSpan(i), out var value, out var consumed) == System.Buffers.OperationStatus.Done
                ? value
                : Rune.ReplacementChar;
            var length = rune.EncodeToUtf8(utf8);
            for (var b = 0; b < length; b++)
            {
                builder.Append('%').Append(utf8[b].ToString("X2", CultureInfo.InvariantCulture));
            }

            i += consumed - 1;
        }

        return builder.ToString();
    }
}
