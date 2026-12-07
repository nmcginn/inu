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
}
