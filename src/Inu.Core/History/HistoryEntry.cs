using Inu.Core.Http;

namespace Inu.Core.History;

/// <summary>Everything saved about one send, read back from the store.</summary>
public sealed record HistoryEntry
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
}

/// <summary>A request as stored. A sensitive header's value comes back from the secret store, or is withheld.</summary>
public sealed record StoredRequest(string Method, string Url, IReadOnlyList<StoredHeader> Headers, StoredBody Body)
{
    /// <summary>True when every header value and the whole body came back, so the request can be sent again as it was.</summary>
    public bool IsComplete => !Headers.Any(h => h.Withheld) && Body.IsComplete;

    /// <summary>The request to send again, or <c>null</c> when <see cref="IsComplete"/> is false.</summary>
    public RequestSpec? ToRequestSpec() =>
        IsComplete ? new RequestSpec(Method, Url, [.. Headers.Select(h => h.Header)], Body.Bytes) : null;
}

/// <summary>
/// A header line as stored. When <see cref="Withheld"/> is true its value was a secret the secret store
/// didn't keep (decision 51), and <see cref="HttpHeader.Value"/> is empty: the user has to supply it again.
/// </summary>
public readonly record struct StoredHeader(HttpHeader Header, bool Withheld);

/// <summary>A body as stored: whole, cut at the truncation limit, or gone because its file went missing.</summary>
/// <param name="Bytes">What was kept.</param>
/// <param name="OriginalSizeBytes">The body's size when it was sent or received.</param>
/// <param name="Truncated">Only the first part was kept (PLAN §4.4's 8 MB rule).</param>
/// <param name="Missing">The body file beside the database was deleted or unreadable, so <see cref="Bytes"/> is empty.</param>
public sealed record StoredBody(ReadOnlyMemory<byte> Bytes, long OriginalSizeBytes, bool Truncated, bool Missing)
{
    public static StoredBody Empty { get; } = new(ReadOnlyMemory<byte>.Empty, 0, Truncated: false, Missing: false);

    public bool IsComplete => !Truncated && !Missing;
}

/// <summary>One hop as stored. The exact request-head bytes aren't kept: they hold secrets, and the request rebuilds them.</summary>
public sealed record StoredExchange(StoredRequest Request, StoredResponse? Response, PhaseTimings Timings, string? RemoteAddress);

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
