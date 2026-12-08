using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Inu.Core.Http;

/// <summary>
/// The hosts that bypass the proxy: curl's <c>no_proxy</c> and <c>--noproxy</c>, matched as curl's
/// <c>Curl_check_noproxy</c> matches them (decision 56). Entries are separated by commas or blanks.
/// The whole list being <c>*</c> matches every host. A name entry matches that host or any host
/// under it (<c>example.com</c> and <c>.example.com</c> both match <c>example.com</c> and
/// <c>api.example.com</c>, never <c>notexample.com</c>), ignoring case and one trailing dot. An IP
/// entry matches only an IP literal host, exactly or by CIDR prefix (<c>10.0.0.0/8</c>,
/// <c>fd00::/8</c>); a host name never matches an IP entry, since nothing is resolved to decide.
/// The URL's port plays no part, so <c>example.com</c> matches <c>example.com:8443</c>, and an entry
/// written with a port (<c>example.com:8443</c>) matches nothing, as in curl.
/// </summary>
public sealed class NoProxyList
{
    private readonly string[] _entries;
    private readonly bool _all;

    private NoProxyList(string text)
    {
        Text = text;
        _all = text == "*";
        _entries = text.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>An empty list: every host goes through the proxy.</summary>
    public static NoProxyList None { get; } = new("");

    /// <summary>The list as given.</summary>
    public string Text { get; }

    public static NoProxyList Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == 0 ? None : new NoProxyList(text);
    }

    /// <summary>True when <paramref name="host"/> (a URL's host, ASCII, IPv6 with or without brackets) bypasses the proxy.</summary>
    public bool Matches(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_all)
        {
            return true;
        }

        if (host.Length == 0 || _entries.Length == 0)
        {
            return false;
        }

        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        var address = ParseIp(host);
        if (address is null && host.EndsWith('.'))
        {
            host = host[..^1];
        }

        foreach (var entry in _entries)
        {
            if (address is null ? MatchesName(host, entry) : MatchesAddress(address, entry))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesName(string host, string entry)
    {
        var token = entry;
        if (token.EndsWith('.'))
        {
            token = token[..^1];
        }

        if (token.StartsWith('.'))
        {
            token = token[1..];
        }

        if (token.Length == 0)
        {
            return false;
        }

        if (token.Any(c => !char.IsAscii(c)))
        {
            // The URL's host is already in its IDN form, so a Unicode entry is compared in that form too.
            try
            {
                token = new IdnMapping().GetAscii(token);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        if (token.Length == host.Length)
        {
            return string.Equals(token, host, StringComparison.OrdinalIgnoreCase);
        }

        return token.Length < host.Length
            && host[host.Length - token.Length - 1] == '.'
            && host.EndsWith(token, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesAddress(IPAddress address, string entry)
    {
        var token = entry;
        var bits = 0;
        var slash = token.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0)
        {
            // curl reads the prefix length with atoi: leading digits, and 0 (an exact match) when there are none.
            var digits = token.AsSpan(slash + 1);
            var length = 0;
            while (length < digits.Length && char.IsAsciiDigit(digits[length]))
            {
                length++;
            }

            if (length > 0 && !int.TryParse(digits[..length], NumberStyles.None, CultureInfo.InvariantCulture, out bits))
            {
                return false;
            }

            token = token[..slash];
        }

        if (ParseIp(token) is not { } network || network.AddressFamily != address.AddressFamily)
        {
            return false;
        }

        var size = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (bits == 0)
        {
            bits = size;
        }

        if (bits > size)
        {
            return false;
        }

        Span<byte> a = stackalloc byte[16];
        Span<byte> n = stackalloc byte[16];
        address.TryWriteBytes(a, out _);
        network.TryWriteBytes(n, out _);
        var whole = bits / 8;
        if (!a[..whole].SequenceEqual(n[..whole]))
        {
            return false;
        }

        var rest = bits % 8;
        return rest == 0 || ((a[whole] ^ n[whole]) & (0xFF << (8 - rest)) & 0xFF) == 0;
    }

    /// <summary>
    /// An IPv4 literal in dotted-quad form (as <c>inet_pton</c> takes it, so <c>10.1</c> is a name)
    /// or an IPv6 literal without brackets or a zone; otherwise <c>null</c>.
    /// </summary>
    private static IPAddress? ParseIp(string text)
    {
        if (text.Contains(':', StringComparison.Ordinal))
        {
            return !text.Contains('%', StringComparison.Ordinal)
                && IPAddress.TryParse(text, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6
                ? v6
                : null;
        }

        return text.Count(c => c == '.') == 3 && text.All(c => c == '.' || char.IsAsciiDigit(c))
            && IPAddress.TryParse(text, out var v4) && v4.AddressFamily == AddressFamily.InterNetwork
            ? v4
            : null;
    }
}
