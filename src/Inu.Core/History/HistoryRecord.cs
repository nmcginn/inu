using Inu.Core.Http;

namespace Inu.Core.History;

/// <summary>Which front end sent a request.</summary>
public enum HistorySource
{
    Cli,
    Gui,
}

/// <summary>One send, as a front end hands it to <see cref="HistoryStore.SaveAsync"/>.</summary>
public sealed record HistoryRecord
{
    /// <summary>The request as the user specified it, before any redirect rewrote it.</summary>
    public required RequestSpec Request { get; init; }

    public required SendOptions Options { get; init; }

    public required SendResult Result { get; init; }

    /// <summary>When the send began, from the front end's <see cref="TimeProvider"/>.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    public required HistorySource Source { get; init; }
}

/// <summary>How a save went. A failure is a value: the request already happened, and the caller only warns (PLAN §4.4).</summary>
/// <param name="Id">The new entry's id, or <c>null</c> when nothing was saved.</param>
/// <param name="Error">Why nothing was saved: what failed, in a sentence that names the directory. Never contains a secret.</param>
/// <param name="WithheldHeaderNames">
/// Sensitive headers whose values weren't saved because the secret store didn't take them
/// (decision 51), each name once, in the order first sent.
/// </param>
public sealed record HistorySaveResult(string? Id, string? Error, IReadOnlyList<string> WithheldHeaderNames)
{
    public bool Saved => Id is not null;

    internal static HistorySaveResult Failed(string error) => new(null, error, []);
}
