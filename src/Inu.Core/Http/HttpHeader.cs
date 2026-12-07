namespace Inu.Core.Http;

/// <summary>
/// One header line, exactly as specified or received. Names keep their case, and a list of these
/// keeps order and duplicates, which a dictionary-shaped header collection cannot (decision 27).
/// </summary>
public readonly record struct HttpHeader(string Name, string Value)
{
    public override string ToString() => $"{Name}: {Value}";
}
