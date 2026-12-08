namespace Inu.Core.Http;

/// <summary>A response exactly as it came back: status line, header lines in order with their case, and the body.</summary>
public sealed record ReceivedResponse
{
    /// <summary>The version from the status line, e.g. <c>HTTP/1.1</c>.</summary>
    public required string HttpVersion { get; init; }

    public required int StatusCode { get; init; }

    /// <summary>The reason phrase as sent, which may be empty or non-standard.</summary>
    public required string ReasonPhrase { get; init; }

    /// <summary>Header lines in the order received, names in the case received, duplicates kept.</summary>
    public required IReadOnlyList<HttpHeader> Headers { get; init; }

    /// <summary>Trailer lines after a chunked body, in order. Usually empty.</summary>
    public IReadOnlyList<HttpHeader> Trailers { get; init; } = [];

    /// <summary>Informational (1xx) responses that came before this one, such as <c>100 Continue</c>.</summary>
    public IReadOnlyList<InterimResponse> Interim { get; init; } = [];

    /// <summary>
    /// The body: decoded when <see cref="Decoding"/> is <see cref="ContentDecoding.Decoded"/>,
    /// otherwise the bytes as received (after de-chunking). In memory up to the spill threshold, in a
    /// temporary file above it (decision 69); the <see cref="SendResult"/> it came in owns it.
    /// </summary>
    public required MessageBody Body { get; init; }

    /// <summary>The body's size as it came over the wire, after de-chunking and before content decoding.</summary>
    public required long EncodedSizeBytes { get; init; }

    /// <summary>The size of <see cref="Body"/>. Equal to <see cref="EncodedSizeBytes"/> unless the body was decoded.</summary>
    public long DecodedSizeBytes => Body.Length;

    public ContentDecoding Decoding { get; init; } = ContentDecoding.NotEncoded;

    /// <summary>Why the body wasn't decoded, when <see cref="Decoding"/> is Unsupported or Failed.</summary>
    public string? DecodingNote { get; init; }

    /// <summary>The values of every header with this name, ignoring case, in order.</summary>
    public IEnumerable<string> HeaderValues(string name) =>
        Headers.Where(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value);
}

/// <summary>A 1xx response received before the final one.</summary>
public sealed record InterimResponse(int StatusCode, string ReasonPhrase, IReadOnlyList<HttpHeader> Headers);

/// <summary>What happened to the body's <c>Content-Encoding</c>.</summary>
public enum ContentDecoding
{
    /// <summary>No <c>Content-Encoding</c> (or only <c>identity</c>); the body is as received.</summary>
    NotEncoded,

    /// <summary>Every coding was gzip, deflate, or br, and the body was decoded.</summary>
    Decoded,

    /// <summary>Decoding was turned off in <see cref="SendOptions.DecodeContent"/>; the body is as received.</summary>
    Skipped,

    /// <summary>A coding INU can't decode (e.g. zstd); the body is as received.</summary>
    Unsupported,

    /// <summary>The body claimed an encoding but didn't decode; the body is as received.</summary>
    Failed,
}
