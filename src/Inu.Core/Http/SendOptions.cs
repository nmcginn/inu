namespace Inu.Core.Http;

/// <summary>How the engine treats a send. The defaults are the safe ones the plan names (PLAN §4.2).</summary>
public sealed record SendOptions
{
    /// <summary>curl's <c>--max-redirs</c> default, so <c>-L</c> stops where curl's would.</summary>
    public const int DefaultMaxRedirects = 50;

    public static SendOptions Default { get; } = new();

    /// <summary>Off by default: a 3xx is a response like any other unless the user asks to follow it.</summary>
    public bool FollowRedirects { get; init; }

    /// <summary>
    /// curl's rule for a method the user named with <c>-X</c>: every redirect hop keeps that method,
    /// and the body is dropped exactly where curl's <c>-L</c> would switch to GET (a 301 or 302 after
    /// a request with a body, and any 303). Off, a redirect rewrites the method by decision 29
    /// (decision 39).
    /// </summary>
    public bool KeepMethodOnRedirect { get; init; }

    /// <summary>
    /// The names of headers the front end added on the user's behalf, as curl adds its own (the CLI's
    /// <c>Content-Length</c> and form <c>Content-Type</c>, for instance), compared ignoring case. When a
    /// redirect drops the body, these body headers go with it, while body headers the user gave
    /// themselves stay, as curl keeps every <c>-H</c> header (decision 46). Empty means every
    /// header came from the user.
    /// </summary>
    public IReadOnlySet<string> DefaultHeaderNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The most redirects followed before the send stops with <see cref="SendOutcome.RedirectStopped"/>.</summary>
    public int MaxRedirects { get; init; } = DefaultMaxRedirects;

    /// <summary>
    /// The whole send, redirects included, like curl's <c>-m</c>. <c>null</c> waits until the server
    /// answers or the caller cancels.
    /// </summary>
    public int? TimeoutMs { get; init; }

    /// <summary>Accept a TLS certificate that fails validation. An explicit opt-in (curl's <c>-k</c>).</summary>
    public bool AllowInvalidCertificates { get; init; }

    /// <summary>
    /// Decode gzip, deflate, and br bodies. When off, the body is exactly the bytes after
    /// de-chunking, as curl prints without <c>--compressed</c>.
    /// </summary>
    public bool DecodeContent { get; init; } = true;

    /// <summary>
    /// The proxies to send through, chosen per hop (decision 56). <c>null</c>, the default, connects
    /// every hop directly and does no proxy work at all.
    /// </summary>
    public ProxySettings? Proxy { get; init; }
}
