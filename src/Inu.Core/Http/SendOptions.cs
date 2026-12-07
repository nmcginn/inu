namespace Inu.Core.Http;

/// <summary>How the engine treats a send. The defaults are the safe ones the plan names (PLAN §4.2).</summary>
public sealed record SendOptions
{
    /// <summary>curl's <c>--max-redirs</c> default, so <c>-L</c> stops where curl's would.</summary>
    public const int DefaultMaxRedirects = 50;

    public static SendOptions Default { get; } = new();

    /// <summary>Off by default: a 3xx is a response like any other unless the user asks to follow it.</summary>
    public bool FollowRedirects { get; init; }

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
}
