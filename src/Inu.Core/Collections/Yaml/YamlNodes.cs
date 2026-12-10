namespace Inu.Core.Collections.Yaml;

/// <summary>A place in a YAML file: a character offset, and the 1-based line and column people see.</summary>
public readonly record struct YamlMark(int Offset, int Line, int Column);

/// <summary>
/// Why a YAML file can't be read, and where. <see cref="Line"/> and <see cref="Column"/> are
/// 1-based, as editors count them.
/// </summary>
public sealed record YamlError(int Line, int Column, string Message)
{
    public override string ToString() => $"line {Line}, column {Column}: {Message}";
}

/// <summary>How a scalar was written. Only a plain scalar can mean a number, a boolean, or null.</summary>
public enum YamlScalarStyle
{
    Plain,
    SingleQuoted,
    DoubleQuoted,
    Literal,
    Folded,
}

/// <summary>
/// One node of a YAML document, with where its text starts and ends in the source. The source is
/// kept (<see cref="YamlDocument.Source"/>), so any node's text can be taken back out as it was
/// written: that is how blocks INU doesn't understand stay in the model unchanged (decision 82).
/// </summary>
public abstract class YamlNode
{
    private protected YamlNode(YamlMark start, int endOffset)
    {
        Start = start;
        EndOffset = endOffset;
    }

    public YamlMark Start { get; }

    /// <summary>Where the node's text ends in the source, exclusive.</summary>
    public int EndOffset { get; internal set; }
}

/// <summary>A string, number, boolean, or null, with the text it decodes to.</summary>
public sealed class YamlScalar : YamlNode
{
    internal YamlScalar(YamlMark start, int endOffset, string value, YamlScalarStyle style)
        : base(start, endOffset)
    {
        Value = value;
        Style = style;
    }

    /// <summary>The decoded text: escapes, folding, and block indentation already applied.</summary>
    public string Value { get; }

    public YamlScalarStyle Style { get; }

    /// <summary>
    /// A plain scalar YAML 1.2's core schema reads as null: empty, <c>~</c>, or <c>null</c> in any of
    /// its three spellings. This is also what an entry with no value (<c>key:</c>) holds.
    /// </summary>
    public bool IsNull => Style == YamlScalarStyle.Plain && YamlCoreSchema.IsNull(Value);

    /// <summary>
    /// The string Bruno makes of this value: a plain number or boolean is first read as one, then
    /// turned back into text as JavaScript's <c>String()</c> would, so <c>value: 1.0</c> is
    /// <c>"1"</c> and <c>value: 0x1F</c> is <c>"31"</c>. Null is <c>null</c>; quoted and block
    /// scalars are their text exactly.
    /// </summary>
    public string? AsBrunoString() => Style == YamlScalarStyle.Plain ? YamlCoreSchema.ToJavaScriptString(Value) : Value;

    /// <summary>
    /// Whether JavaScript has this as a string once Bruno reads it: a quoted or block scalar, or a
    /// plain one that isn't null, a boolean, or a number.
    /// </summary>
    public bool IsString => Style != YamlScalarStyle.Plain || (!IsNull && AsBoolean() is null && AsNumber() is null);

    /// <summary>Whether this is a plain <c>true</c> or <c>false</c>, in any of the core schema's spellings.</summary>
    public bool? AsBoolean() => Style == YamlScalarStyle.Plain ? YamlCoreSchema.ToBoolean(Value) : null;

    /// <summary>A plain number, as a double (JavaScript's only number type, which Bruno reads it into).</summary>
    public double? AsNumber() => Style == YamlScalarStyle.Plain ? YamlCoreSchema.ToNumber(Value) : null;
}

/// <summary>One <c>key: value</c> of a mapping.</summary>
public sealed record YamlEntry(YamlScalar Key, YamlNode Value);

/// <summary>A mapping, block or flow, with its entries in the order written. Keys are unique.</summary>
public sealed class YamlMapping : YamlNode
{
    private readonly List<YamlEntry> _entries = [];

    internal YamlMapping(YamlMark start, int endOffset, bool isFlow)
        : base(start, endOffset)
    {
        IsFlow = isFlow;
    }

    public bool IsFlow { get; }

    public IReadOnlyList<YamlEntry> Entries => _entries;

    /// <summary>The value under <paramref name="key"/>, compared exactly; <c>null</c> when absent.</summary>
    public YamlNode? this[string key] => Find(key)?.Value;

    public YamlEntry? Find(string key)
    {
        foreach (var entry in _entries)
        {
            if (entry.Key.Value == key)
            {
                return entry;
            }
        }

        return null;
    }

    internal void Add(YamlEntry entry) => _entries.Add(entry);
}

/// <summary>A sequence, block or flow.</summary>
public sealed class YamlSequence : YamlNode
{
    private readonly List<YamlNode> _items = [];

    internal YamlSequence(YamlMark start, int endOffset, bool isFlow)
        : base(start, endOffset)
    {
        IsFlow = isFlow;
    }

    public bool IsFlow { get; }

    public IReadOnlyList<YamlNode> Items => _items;

    internal void Add(YamlNode item) => _items.Add(item);
}

/// <summary>A parsed file: its source text exactly as read, and its root node.</summary>
public sealed class YamlDocument
{
    internal YamlDocument(string source, YamlNode root)
    {
        Source = source;
        Root = root;
    }

    public string Source { get; }

    public YamlNode Root { get; }
}

/// <summary>A document, or where and why it couldn't be read. Never both.</summary>
public sealed record YamlParseResult(YamlDocument? Document, YamlError? Error)
{
    public bool Succeeded => Document is not null;
}
