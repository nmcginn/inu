namespace Inu.Core.Collections;

/// <summary>
/// A URL as shown beyond the user's own send: the value of a query parameter that carries a secret
/// (an API key's, or an OAuth 2.0 token's, decisions 131 and 133) replaced, so it isn't printed.
/// </summary>
public static class QueryRedaction
{
    /// <summary>What goes in place of a secret query parameter's value.</summary>
    public const string RedactedValue = "<redacted>";

    /// <summary>The URL with the value of each query parameter named in <paramref name="names"/> (compared decoded) replaced.</summary>
    public static string Redact(string url, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(names);
        var question = url.IndexOf('?', StringComparison.Ordinal);
        if (names.Count == 0 || question < 0)
        {
            return url;
        }

        var fragment = url.IndexOf('#', question);
        var end = fragment < 0 ? url.Length : fragment;
        var segments = url[(question + 1)..end].Split('&');
        for (var i = 0; i < segments.Length; i++)
        {
            var equals = segments[i].IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? segments[i] : segments[i][..equals];
            if (names.Contains(FormUrlEncoding.Decode(name)))
            {
                segments[i] = name + "=" + RedactedValue;
            }
        }

        return url[..(question + 1)] + string.Join('&', segments) + url[end..];
    }
}
