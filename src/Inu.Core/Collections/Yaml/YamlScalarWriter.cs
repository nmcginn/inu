using System.Globalization;
using System.Text;

namespace Inu.Core.Collections.Yaml;

/// <summary>
/// A string as Bruno's writer puts it after <c>key: </c> in a block mapping (decision 91): the
/// <c>yaml</c> 2.9.1 library's <c>stringifyString</c> with the options <c>@usebruno/filestore</c>
/// 0.15.0 passes (<c>lineWidth: 0</c>, <c>indent: 2</c>, <c>defaultStringType: 'PLAIN'</c>, the
/// defaults otherwise), ported line for line so a file INU writes is the file Bruno would.
/// </summary>
/// <remarks>
/// Only the paths a block mapping's value can take are here: never a key, never inside a flow
/// collection, and never at the document's root, so the indentation is never empty. With
/// <c>lineWidth: 0</c> nothing is folded, and every block scalar is literal (<c>|</c>). What the
/// library's document-marker checks change applies only at the root, so they aren't needed.
/// The library's regular expressions are written out by hand here, because <c>inu</c> reaches this
/// code and doesn't otherwise carry .NET's regex engine (decision 91); the tests hold each one to
/// the expression it replaces.
/// </remarks>
public static class YamlScalarWriter
{
    /// <summary><c>doubleQuotedMinMultiLineLength</c>'s default: shorter JSON keeps <c>\n</c> as an escape.</summary>
    private const int DoubleQuotedMinMultiLineLength = 40;

    private static readonly System.Buffers.SearchValues<char> OctalDigits = System.Buffers.SearchValues.Create("01234567");

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>
    /// <paramref name="value"/> as YAML text for a mapping value whose key is at column
    /// <c>indent.Length - 2</c>: plain when it reads back as the same string, a <c>|</c> block when
    /// it has line breaks, otherwise quoted.
    /// </summary>
    /// <param name="indent">The value's indentation: two spaces more than its key's.</param>
    public static string Write(string value, string indent)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrEmpty(indent);

        // Control characters and lone surrogates only survive in double quotes.
        return NeedsDoubleQuotes(value) ? DoubleQuoted(value, indent) : Plain(value, indent);
    }

    private static bool NeedsDoubleQuotes(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is <= '\x08' or (>= '\x0b' and <= '\x1f') or (>= '\x7f' and <= '\x9f'))
            {
                return true;
            }

            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return true;
            }
        }

        return false;
    }

    private static string Plain(string value, string indent)
    {
        if (NotPlain(value))
        {
            return value.Contains('\n', StringComparison.Ordinal) ? Block(value, indent) : Quoted(value, indent);
        }

        // A multi-line string with no explicit type prefers a block.
        if (value.Contains('\n', StringComparison.Ordinal))
        {
            return Block(value, indent);
        }

        // Plain text that YAML's core schema would read as null, a boolean, or a number is quoted.
        return ResolvesToNonString(value) ? Quoted(value, indent) : value;
    }

    /// <summary>The core schema's tag tests, as the library writes them (yaml/dist/schema/core).</summary>
    internal static bool ResolvesToNonString(string value) =>
        value is "" or "~" or "null" or "Null" or "NULL"
            or "true" or "True" or "TRUE" or "false" or "False" or "FALSE"
            or ".nan" or ".NaN" or ".NAN"
        || (value.StartsWith("0o", StringComparison.Ordinal) && value.Length > 2 && value.AsSpan(2).IndexOfAnyExcept(OctalDigits) < 0)
        || (value.StartsWith("0x", StringComparison.Ordinal) && value.Length > 2 && value.AsSpan(2).IndexOfAnyExcept(HexDigits) < 0)
        || IsCoreNumber(value);

    /// <summary>
    /// <c>^[-+]?[0-9]+$</c>, <c>^[-+]?\.(inf|Inf|INF)$</c>, <c>^[-+]?(\.[0-9]+|[0-9]+\.[0-9]*)$</c>, and
    /// <c>^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)[eE][-+]?[0-9]+$</c>: the core schema's integers and floats.
    /// </summary>
    private static bool IsCoreNumber(string value)
    {
        var rest = value.AsSpan();
        if (rest.Length > 0 && rest[0] is '-' or '+')
        {
            rest = rest[1..];
        }

        if (rest is ".inf" or ".Inf" or ".INF")
        {
            return true;
        }

        var whole = Digits(rest);
        rest = rest[whole..];
        var fraction = -1;
        if (rest.Length > 0 && rest[0] == '.')
        {
            fraction = Digits(rest[1..]);
            rest = rest[(1 + fraction)..];
        }

        // An integer, or digits with a point and digits on at least one side of it.
        if (whole == 0 && fraction <= 0)
        {
            return false;
        }

        if (rest.IsEmpty)
        {
            return true;
        }

        if (rest[0] is not ('e' or 'E'))
        {
            return false;
        }

        rest = rest[1..];
        if (rest.Length > 0 && rest[0] is '-' or '+')
        {
            rest = rest[1..];
        }

        return rest.Length > 0 && Digits(rest) == rest.Length;
    }

    private static int Digits(ReadOnlySpan<char> text)
    {
        var count = 0;
        while (count < text.Length && char.IsAsciiDigit(text[count]))
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// The library's test for text that can't be plain:
    /// <c>^[\n\t ,[\]{}#&amp;*!|&gt;'"%@`]|^[?-]$|^[?-][ \t]|[\n:][ \t]|[ \t]\n|[\n\t ]#|[\n\t :]$</c>.
    /// </summary>
    internal static bool NotPlain(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        if ("\n\t ,[]{}#&*!|>'\"%@`".Contains(value[0], StringComparison.Ordinal) || value is "?" or "-"
            || (value[0] is '?' or '-' && value.Length > 1 && value[1] is ' ' or '\t')
            || value[^1] is '\n' or '\t' or ' ' or ':')
        {
            return true;
        }

        for (var i = 0; i + 1 < value.Length; i++)
        {
            var (c, next) = (value[i], value[i + 1]);
            if ((c is '\n' or ':' && next is ' ' or '\t') || (c is ' ' or '\t' && next == '\n') || (c is '\n' or '\t' or ' ' && next == '#'))
            {
                return true;
            }
        }

        return false;
    }

    private static string Quoted(string value, string indent)
    {
        // singleQuote is unset: single quotes only for text with double quotes and no single ones.
        var hasDouble = value.Contains('"', StringComparison.Ordinal);
        var hasSingle = value.Contains('\'', StringComparison.Ordinal);
        return hasDouble && !hasSingle ? SingleQuoted(value, indent) : DoubleQuoted(value, indent);
    }

    private static string SingleQuoted(string value, string indent)
    {
        if (SpaceAroundNewline(value))
        {
            return DoubleQuoted(value, indent);
        }

        var escaped = value.Replace("'", "''", StringComparison.Ordinal);
        return "'" + AfterEachRunOfNewlines(escaped, "\n" + indent, includingLast: true) + "'";
    }

    private static string DoubleQuoted(string value, string indent)
    {
        var json = JsonStringify(value);
        var str = new StringBuilder();
        var start = 0;
        char At(int index) => index < json.Length ? json[index] : '\0';
        for (var i = 0; i < json.Length; i++)
        {
            var ch = json[i];
            if (ch == ' ' && At(i + 1) == '\\' && At(i + 2) == 'n')
            {
                // A space before a line break is escaped, or folding would eat it.
                str.Append(json, start, i - start).Append("\\ ");
                i += 1;
                start = i;
                ch = '\\';
            }

            if (ch != '\\')
            {
                continue;
            }

            switch (At(i + 1))
            {
                case 'u':
                    str.Append(json, start, i - start);
                    var code = json.Substring(i + 2, 4);
                    str.Append(code switch
                    {
                        "0000" => "\\0",
                        "0007" => "\\a",
                        "000b" => "\\v",
                        "001b" => "\\e",
                        "0085" => "\\N",
                        "00a0" => "\\_",
                        "2028" => "\\L",
                        "2029" => "\\P",
                        _ when code.StartsWith("00", StringComparison.Ordinal) => "\\x" + code[2..],
                        _ => json.Substring(i, 6),
                    });
                    i += 5;
                    start = i + 1;
                    break;
                case 'n':
                    if (At(i + 2) == '"' || json.Length < DoubleQuotedMinMultiLineLength)
                    {
                        i += 1;
                    }
                    else
                    {
                        // A real line break, which reads back as one: folding eats the first newline.
                        str.Append(json, start, i - start).Append("\n\n");
                        while (At(i + 2) == '\\' && At(i + 3) == 'n' && At(i + 4) != '"')
                        {
                            str.Append('\n');
                            i += 2;
                        }

                        str.Append(indent);
                        if (At(i + 2) == ' ')
                        {
                            // A space after a line break is escaped, or folding would eat it.
                            str.Append('\\');
                        }

                        i += 1;
                        start = i + 1;
                    }

                    break;
                default:
                    i += 1;
                    break;
            }
        }

        return start > 0 ? str.Append(json, start, json.Length - start).ToString() : json;
    }

    private static string Block(string value, string indent)
    {
        // A block can't end in whitespace after its last line break; text like that is quoted.
        if (EndsWithBlankLine(value))
        {
            return Quoted(value, indent);
        }

        // The chomping indicator, from the whitespace the text ends with.
        var endStart = value.Length;
        while (endStart > 0 && value[endStart - 1] is '\n' or '\t' or ' ')
        {
            endStart--;
        }

        var end = value[endStart..];
        var endNewline = end.IndexOf('\n', StringComparison.Ordinal);
        var chomp = endNewline == -1 ? "-" : value == end || endNewline != end.Length - 1 ? "+" : "";
        if (end.Length > 0)
        {
            value = value[..^end.Length];
            if (end[^1] == '\n')
            {
                end = end[..^1];
            }

            // (^|(?<!\n))\n+(?!\n|$): every whole run of line breaks but one that ends the text.
            end = AfterEachRunOfNewlines(end, indent, includingLast: false);
        }

        // The indentation indicator, when the first line starts with a space.
        var startsWithSpace = false;
        var lastLeadingNewline = -1;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == ' ')
            {
                startsWithSpace = true;
            }
            else if (value[i] == '\n')
            {
                lastLeadingNewline = i;
            }
            else
            {
                break;
            }
        }

        var start = value[..(lastLeadingNewline + 1)];
        if (start.Length > 0)
        {
            value = value[start.Length..];
            start = AfterEachRunOfNewlines(start, indent, includingLast: true);
        }

        var header = (startsWithSpace ? "2" : "") + chomp;
        value = AfterEachRunOfNewlines(value, indent, includingLast: true);
        return "|" + header + "\n" + indent + start + value + end;
    }

    /// <summary>JavaScript's <c>JSON.stringify</c> of a string: lowercase <c>\u</c> escapes, lone surrogates escaped.</summary>
    private static string JsonStringify(string value)
    {
        var json = new StringBuilder(value.Length + 2).Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"':
                    json.Append("\\\"");
                    break;
                case '\\':
                    json.Append("\\\\");
                    break;
                case '\b':
                    json.Append("\\b");
                    break;
                case '\f':
                    json.Append("\\f");
                    break;
                case '\n':
                    json.Append("\\n");
                    break;
                case '\r':
                    json.Append("\\r");
                    break;
                case '\t':
                    json.Append("\\t");
                    break;
                default:
                    if (c < ' ')
                    {
                        json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        json.Append(c).Append(value[++i]);
                    }
                    else if (char.IsSurrogate(c))
                    {
                        json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        json.Append(c);
                    }

                    break;
            }
        }

        return json.Append('"').ToString();
    }

    /// <summary><c>[ \t]\n|\n[ \t]</c>.</summary>
    internal static bool SpaceAroundNewline(string value)
    {
        for (var i = 0; i + 1 < value.Length; i++)
        {
            if ((value[i] is ' ' or '\t' && value[i + 1] == '\n') || (value[i] == '\n' && value[i + 1] is ' ' or '\t'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><c>\n[\t ]+$</c>: spaces or tabs after the last line break.</summary>
    internal static bool EndsWithBlankLine(string value)
    {
        var i = value.Length;
        while (i > 0 && value[i - 1] is ' ' or '\t')
        {
            i--;
        }

        return i < value.Length && i > 0 && value[i - 1] == '\n';
    }

    /// <summary>
    /// <c>text.replace(/\n+/g, `$&amp;${suffix}`)</c>: <paramref name="suffix"/> after each run of line
    /// breaks, or, without <paramref name="includingLast"/>, after each run but one that ends the text.
    /// </summary>
    internal static string AfterEachRunOfNewlines(string text, string suffix, bool includingLast)
    {
        if (!text.Contains('\n', StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length + suffix.Length);
        for (var i = 0; i < text.Length; i++)
        {
            result.Append(text[i]);
            if (text[i] == '\n' && (i + 1 == text.Length ? includingLast : text[i + 1] != '\n'))
            {
                result.Append(suffix);
            }
        }

        return result.ToString();
    }
}
