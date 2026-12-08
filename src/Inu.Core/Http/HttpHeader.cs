namespace Inu.Core.Http;

/// <summary>
/// One header line, exactly as specified or received. Names keep their case, and a list of these
/// keeps order and duplicates, which a dictionary-shaped header collection cannot (decision 27).
/// </summary>
public readonly record struct HttpHeader(string Name, string Value)
{
    /// <summary>The usual <c>": "</c> between a name and its value.</summary>
    public const string DefaultSeparator = ": ";

    private readonly string? _separator;

    /// <summary>
    /// What goes on the wire between the name and the value: a colon followed only by spaces or
    /// tabs. Usually <c>": "</c>; a request header typed as <c>X:1</c> keeps <c>":"</c> so it is sent
    /// as typed, as curl sends it (decision 38). The engine refuses anything else.
    /// </summary>
    public string Separator
    {
        get => _separator ?? DefaultSeparator;
        // Stored as null when it is the default, so two headers that write the same bytes are equal.
        init => _separator = value == DefaultSeparator ? null : value;
    }

    /// <summary>The line as it goes on the wire, without its CRLF.</summary>
    public override string ToString() => $"{Name}{Separator}{Value}";
}
