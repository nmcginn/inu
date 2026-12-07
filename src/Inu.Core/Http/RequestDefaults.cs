namespace Inu.Core.Http;

/// <summary>
/// The headers curl would send unasked, as ordinary visible entries a front end puts in the
/// request so the user can see, edit, or remove each one. The engine itself never adds any
/// header (PLAN §4.2).
/// </summary>
public static class RequestDefaults
{
    /// <summary><c>inu/&lt;version&gt;</c>, in the shape of curl's <c>curl/8.x</c>.</summary>
    public static string UserAgent { get; } = "inu/" + ProductInfo.Version;

    /// <summary>
    /// <c>Host</c>, <c>User-Agent</c>, and <c>Accept: */*</c> for <paramref name="url"/>, in curl's order,
    /// plus <c>Content-Length</c> when there is a body. Returns <c>null</c> with an error when the URL
    /// doesn't parse.
    /// </summary>
    public static IReadOnlyList<HttpHeader>? For(string url, long bodySizeBytes, out string? error)
    {
        if (!RequestUrl.TryParse(url, out var parsed, out error))
        {
            return null;
        }

        List<HttpHeader> headers =
        [
            new("Host", parsed.Authority),
            new("User-Agent", UserAgent),
            new("Accept", "*/*"),
        ];
        if (bodySizeBytes > 0)
        {
            headers.Add(new("Content-Length", bodySizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        return headers;
    }
}
