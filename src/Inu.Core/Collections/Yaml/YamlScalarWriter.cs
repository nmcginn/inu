using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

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
/// <c>fixtures/bruno-written/scalars.json</c> holds what the library itself wrote for several
/// hundred awkward strings, and the tests hold this to it.
/// </remarks>
public static partial class YamlScalarWriter
{
    /// <summary><c>doubleQuotedMinMultiLineLength</c>'s default: shorter JSON keeps <c>\n</c> as an escape.</summary>
    private const int DoubleQuotedMinMultiLineLength = 40;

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
        if (NotPlain().IsMatch(value))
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
    private static bool ResolvesToNonString(string value) =>
        CoreNull().IsMatch(value) || CoreBool().IsMatch(value) || CoreIntOct().IsMatch(value) || CoreInt().IsMatch(value)
        || CoreIntHex().IsMatch(value) || CoreFloatNaN().IsMatch(value) || CoreFloatExp().IsMatch(value) || CoreFloat().IsMatch(value);

    private static string Quoted(string value, string indent)
    {
        // singleQuote is unset: single quotes only for text with double quotes and no single ones.
        var hasDouble = value.Contains('"', StringComparison.Ordinal);
        var hasSingle = value.Contains('\'', StringComparison.Ordinal);
        return hasDouble && !hasSingle ? SingleQuoted(value, indent) : DoubleQuoted(value, indent);
    }

    private static string SingleQuoted(string value, string indent)
    {
        if (SpaceAroundNewline().IsMatch(value))
        {
            return DoubleQuoted(value, indent);
        }

        var escaped = value.Replace("'", "''", StringComparison.Ordinal);
        return "'" + Newlines().Replace(escaped, m => m.Value + "\n" + indent) + "'";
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
        if (TrailingBlankLine().IsMatch(value))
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

            end = BlockEndNewlines().Replace(end, m => m.Value + indent);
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
            start = Newlines().Replace(start, m => m.Value + indent);
        }

        var header = (startsWithSpace ? "2" : "") + chomp;
        value = Newlines().Replace(value, m => m.Value + indent);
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

    // JavaScript's $ without the m flag is the end of the text, which .NET writes \z.
    [GeneratedRegex("^[\n\t ,\\[\\]{}#&*!|>'\"%@`]|^[?-]\\z|^[?-][ \t]|[\n:][ \t]|[ \t]\n|[\n\t ]#|[\n\t :]\\z")]
    private static partial Regex NotPlain();

    [GeneratedRegex("[ \t]\n|\n[ \t]")]
    private static partial Regex SpaceAroundNewline();

    [GeneratedRegex("\n+")]
    private static partial Regex Newlines();

    [GeneratedRegex("\n[\t ]+\\z")]
    private static partial Regex TrailingBlankLine();

    [GeneratedRegex("(^|(?<!\n))\n+(?!\n|\\z)")]
    private static partial Regex BlockEndNewlines();

    [GeneratedRegex("^(?:~|[Nn]ull|NULL)?\\z")]
    private static partial Regex CoreNull();

    [GeneratedRegex("^(?:[Tt]rue|TRUE|[Ff]alse|FALSE)\\z")]
    private static partial Regex CoreBool();

    [GeneratedRegex("^0o[0-7]+\\z")]
    private static partial Regex CoreIntOct();

    [GeneratedRegex("^[-+]?[0-9]+\\z")]
    private static partial Regex CoreInt();

    [GeneratedRegex("^0x[0-9a-fA-F]+\\z")]
    private static partial Regex CoreIntHex();

    [GeneratedRegex("^(?:[-+]?\\.(?:inf|Inf|INF)|\\.nan|\\.NaN|\\.NAN)\\z")]
    private static partial Regex CoreFloatNaN();

    [GeneratedRegex("^[-+]?(?:\\.[0-9]+|[0-9]+(?:\\.[0-9]*)?)[eE][-+]?[0-9]+\\z")]
    private static partial Regex CoreFloatExp();

    [GeneratedRegex("^[-+]?(?:\\.[0-9]+|[0-9]+\\.[0-9]*)\\z")]
    private static partial Regex CoreFloat();
}
