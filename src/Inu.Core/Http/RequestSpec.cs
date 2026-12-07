namespace Inu.Core.Http;

/// <summary>
/// A request exactly as the user specified it. The engine sends these headers, in this order,
/// with this case, and nothing else: there are no implicit defaults (see <see cref="RequestDefaults"/>
/// for the visible ones a front end may start from).
/// </summary>
/// <param name="Method">Any HTTP token, including custom verbs such as <c>PURGE</c>.</param>
/// <param name="Url">An absolute <c>http://</c> or <c>https://</c> URL, as typed. See <see cref="RequestUrl"/>.</param>
/// <param name="Headers">Header lines in wire order. Duplicates are sent as separate lines.</param>
/// <param name="Body">The body, sent as written whatever the method. Empty means no body.</param>
public sealed record RequestSpec(string Method, string Url, IReadOnlyList<HttpHeader> Headers, ReadOnlyMemory<byte> Body)
{
    public RequestSpec(string method, string url, IReadOnlyList<HttpHeader> headers)
        : this(method, url, headers, ReadOnlyMemory<byte>.Empty)
    {
    }
}
