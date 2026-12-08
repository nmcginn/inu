using Inu.Core.Http;

namespace Inu.Core.History;

/// <summary>Everything saved about one send, read back from the store.</summary>
/// <remarks>
/// A body over 8 MB, which only <c>KeepFullBodies</c> keeps whole, is read from its file as it is
/// needed rather than loaded (decision 69). The entry holds those files open until it is disposed;
/// another process may prune them meanwhile without harm.
/// </remarks>
public sealed record HistoryEntry : IDisposable
{
    public required string Id { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required HistorySource Source { get; init; }

    public required SendOutcome Outcome { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>The request as the user specified it.</summary>
    public required StoredRequest Request { get; init; }

    public required SendOptions Options { get; init; }

    /// <summary>One per hop, as in <see cref="SendResult.Exchanges"/>.</summary>
    public required IReadOnlyList<StoredExchange> Exchanges { get; init; }

    /// <summary>The bodies read from files, which this entry closes.</summary>
    internal IReadOnlyList<MessageBody> OpenBodies { get; init; } = [];

    /// <summary>Closes the body files this entry holds open.</summary>
    public void Dispose()
    {
        foreach (var body in OpenBodies)
        {
            body.Dispose();
        }
    }
}

/// <summary>A request as stored: every header exactly as sent, sensitive ones included (decision 51).</summary>
public sealed record StoredRequest(string Method, string Url, IReadOnlyList<HttpHeader> Headers, StoredBody Body)
{
    /// <summary>True when the whole body came back, so the request can be sent again as it was.</summary>
    public bool IsComplete => Body.IsComplete;

    /// <summary>The request to send again, or <c>null</c> when <see cref="IsComplete"/> is false.</summary>
    public RequestSpec? ToRequestSpec() => IsComplete ? new RequestSpec(Method, Url, Headers, Body.Content.ReadAll()) : null;
}

/// <summary>A body as stored: whole, cut at the truncation limit, or gone because its file went missing.</summary>
/// <param name="Content">What was kept: in memory, or read from its file beside the database when it is over 8 MB.</param>
/// <param name="OriginalSizeBytes">The body's size when it was sent or received.</param>
/// <param name="Truncated">Only the first part was kept (PLAN §4.4's 8 MB rule).</param>
/// <param name="Missing">The body file beside the database was deleted or unreadable, so <see cref="Content"/> is empty.</param>
public sealed record StoredBody(MessageBody Content, long OriginalSizeBytes, bool Truncated, bool Missing)
{
    public static StoredBody Empty { get; } = new(MessageBody.Empty, 0, Truncated: false, Missing: false);

    public bool IsComplete => !Truncated && !Missing;
}

/// <summary>One hop as stored. The exact request-head bytes aren't kept: the request's headers rebuild them.</summary>
public sealed record StoredExchange(StoredRequest Request, StoredResponse? Response, PhaseTimings Timings, string? RemoteAddress)
{
    /// <summary>The proxy the hop went through, or <c>null</c> when it connected directly (decision 56).</summary>
    public StoredProxy? Proxy { get; init; }

    /// <summary>The <c>CONNECT</c> exchange for an <c>https://</c> hop through a proxy; otherwise <c>null</c>.</summary>
    public StoredTunnel? Tunnel { get; init; }
}

/// <summary>Which proxy a hop used: its <c>host:port</c> and the setting it came from. Its credentials are in the headers sent.</summary>
public sealed record StoredProxy(string Authority, string SettingName);

/// <summary>A <c>CONNECT</c> as stored: its target and headers as sent, and the proxy's answer.</summary>
public sealed record StoredTunnel(string Target, IReadOnlyList<HttpHeader> Headers, StoredResponse? Response);

/// <summary>A response as stored: status, header lines exactly as received, and the body (decoded when it was decoded).</summary>
public sealed record StoredResponse
{
    public required string HttpVersion { get; init; }

    public required int StatusCode { get; init; }

    public required string ReasonPhrase { get; init; }

    public required IReadOnlyList<HttpHeader> Headers { get; init; }

    public required IReadOnlyList<HttpHeader> Trailers { get; init; }

    public required IReadOnlyList<InterimResponse> Interim { get; init; }

    public required StoredBody Body { get; init; }

    public required long EncodedSizeBytes { get; init; }

    public required ContentDecoding Decoding { get; init; }

    public string? DecodingNote { get; init; }
}
