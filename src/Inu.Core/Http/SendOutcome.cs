namespace Inu.Core.Http;

/// <summary>
/// How a send ended. Every expected failure is one of these values, never an exception
/// (docs/ARCHITECTURE.md, Errors).
/// </summary>
public enum SendOutcome
{
    /// <summary>A complete response arrived. Its status may still be 4xx or 5xx.</summary>
    Completed,

    /// <summary>The request can't be sent as specified (a bad URL, method, header, or body framing). Nothing was sent.</summary>
    InvalidRequest,

    /// <summary>The host name didn't resolve.</summary>
    DnsFailed,

    /// <summary>No address for the host accepted a TCP connection.</summary>
    ConnectFailed,

    /// <summary>The TLS handshake failed, or the server's certificate was rejected.</summary>
    TlsFailed,

    /// <summary><see cref="SendOptions.TimeoutMs"/> passed before the response was complete.</summary>
    TimedOut,

    /// <summary>The caller cancelled.</summary>
    Cancelled,

    /// <summary>The connection closed or reset before the response was complete.</summary>
    ConnectionLost,

    /// <summary>The server's bytes aren't a well-formed HTTP/1.x response.</summary>
    ProtocolError,

    /// <summary>
    /// Following redirects stopped before a final response: the cap in <see cref="SendOptions.MaxRedirects"/>
    /// was reached, or a Location pointed somewhere INU can't follow. The last redirect is the response.
    /// </summary>
    RedirectStopped,

    /// <summary>
    /// A proxy answered the <c>CONNECT</c> for an <c>https://</c> hop with something other than 2xx
    /// (a 407 asking for credentials, a 403, a 502), so nothing reached the server. The proxy's
    /// answer is in <see cref="Exchange.Tunnel"/>; the hop has no <see cref="Exchange.Response"/>.
    /// </summary>
    TunnelFailed,

    /// <summary>
    /// The response arrived, but a body over the spill threshold couldn't be written to its temporary
    /// file: the disk is full, or the temporary directory can't be written (decision 70). The
    /// message names the directory; nothing of the body is kept.
    /// </summary>
    TempFileFailed,
}
