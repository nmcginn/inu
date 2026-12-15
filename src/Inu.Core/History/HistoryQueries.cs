using Inu.Core.Http;

namespace Inu.Core.History;

/// <summary>One line of history: enough to list and filter, without bodies or headers.</summary>
/// <param name="Id">Eight lowercase hex digits, unique in the store.</param>
/// <param name="Host">The URL's host (IDN ASCII, lower case, no port), or empty if the URL didn't parse.</param>
/// <param name="StatusCode">The final response's status, or <c>null</c> when none arrived.</param>
/// <param name="Total">All hops together.</param>
/// <param name="ResponseBodySizeBytes">The final response body's size as received (after decoding), or <c>null</c> with no response.</param>
public sealed record HistorySummary(
    string Id,
    DateTimeOffset StartedAt,
    HistorySource Source,
    string Method,
    string Url,
    string Host,
    SendOutcome Outcome,
    int? StatusCode,
    TimeSpan Total,
    long? ResponseBodySizeBytes)
{
    /// <summary>
    /// Where the request's body is kept, when <see cref="HistoryFilter.WithRequestBody"/> asked and
    /// it had one: for a front end that tells one kind of body from another without opening the
    /// entry (M31), through <see cref="HistoryStore.ReadBodiesAsync"/>.
    /// </summary>
    public HistoryBodyReference? RequestBody { get; init; }
}

/// <summary>
/// A stored body, by the hash it is kept under (bodies are shared between entries, so the same
/// bytes always have the same hash), its size when sent, and whether only its start was kept.
/// </summary>
public sealed record HistoryBodyReference(string Hash, long OriginalSizeBytes, bool Truncated);

/// <summary>The bodies <see cref="HistoryStore.ReadBodiesAsync"/> read, by hash, or why they couldn't be read.</summary>
public sealed record HistoryBodiesResult(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Bodies, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>Whether a body that starts with <paramref name="start"/> is worth reading whole.</summary>
public delegate bool BodyStartTest(ReadOnlySpan<byte> start);

/// <summary>Which entries <see cref="HistoryStore.ListAsync"/> returns. Every condition given must hold.</summary>
public sealed record HistoryFilter
{
    /// <summary>The entry with exactly this id, for checking one exists without reading its bodies (<c>inu open</c>).</summary>
    public string? Id { get; init; }

    /// <summary>The host, matched exactly and ignoring case (a Unicode host matches its IDN form).</summary>
    public string? Host { get; init; }

    /// <summary>The final status, inclusive at both ends: <c>404..404</c>, or <c>400..499</c> for <c>4xx</c>. Entries without a response never match.</summary>
    public (int Min, int Max)? Status { get; init; }

    /// <summary>Started at or after this instant.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Started before this instant.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>The most recent this many matches; <c>null</c> for all of them.</summary>
    public int? Limit { get; init; }

    /// <summary>Fill in each entry's <see cref="HistorySummary.RequestBody"/>, which reads its record; off for <c>inu history</c>.</summary>
    public bool WithRequestBody { get; init; }
}

/// <summary>Matching entries, oldest first, or why they couldn't be read.</summary>
public sealed record HistoryListResult(IReadOnlyList<HistorySummary> Entries, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>One entry, or <c>null</c> when no entry has that id, or why it couldn't be read.</summary>
public sealed record HistoryGetResult(HistoryEntry? Entry, string? Error)
{
    public bool Succeeded => Error is null;
}
