namespace Inu.Core.History;

/// <summary>What a history id looks like: the store draws 8 lowercase hex digits (decision 49).</summary>
public static class HistoryIds
{
    /// <summary>The longest id anything accepts. The store's are 8; the slack lets that grow without a protocol change.</summary>
    public const int MaxLength = 32;

    /// <summary>
    /// True for 1 to <see cref="MaxLength"/> characters of <c>0-9</c> and <c>a-f</c>. Anything that
    /// takes an id from outside (the command line, the <c>inu open</c> pipe) checks this first, so
    /// nothing else reaches a query or a message.
    /// </summary>
    public static bool IsWellFormed(string? id) =>
        id is { Length: > 0 and <= MaxLength } && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}
