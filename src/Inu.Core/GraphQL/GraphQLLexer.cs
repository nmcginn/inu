namespace Inu.Core.GraphQL;

/// <summary>What a <see cref="GraphQLToken"/> is: GraphQL's lexical tokens (spec §2.1), plus what an editor needs.</summary>
public enum GraphQLTokenKind
{
    /// <summary>The end of the text.</summary>
    End,

    Bang,
    Dollar,
    Amp,
    ParenLeft,
    ParenRight,

    /// <summary><c>...</c></summary>
    Spread,
    Colon,
    Equals,
    At,
    BracketLeft,
    BracketRight,
    BraceLeft,
    BraceRight,
    Pipe,
    Name,
    IntValue,
    FloatValue,
    StringValue,
    BlockStringValue,

    /// <summary><c># …</c> to the end of the line. Skipped by the parser, kept for colouring.</summary>
    Comment,

    /// <summary>
    /// A Bruno <c>{{variable}}</c>, filled in before the query is sent (decision 123). Never valid
    /// GraphQL as written (a selection set can't open with another), so reading one this way never
    /// misreads a query; it stands for a value wherever a value can go (decision 137).
    /// </summary>
    Placeholder,

    /// <summary>Something that isn't a GraphQL token: a stray character, a bad number, an unterminated string. <see cref="GraphQLToken.Error"/> says what.</summary>
    Invalid,
}

/// <summary>A token of a GraphQL document: its kind and where it is, in UTF-16 characters, as the editor counts them.</summary>
public readonly record struct GraphQLToken(GraphQLTokenKind Kind, int Start, int End, string? Error = null)
{
    public int Length => End - Start;
}

/// <summary>
/// GraphQL's lexical grammar (spec §2.1, October 2021), written for an editor: it never throws,
/// reads any text to its end, and turns what isn't a token into an <see cref="GraphQLTokenKind.Invalid"/>
/// token and carries on, so the same pass serves colouring, completion as it's typed, and validation.
/// </summary>
public static class GraphQLLexer
{
    /// <summary>Every token in <paramref name="text"/>, comments included, ending with <see cref="GraphQLTokenKind.End"/>.</summary>
    public static List<GraphQLToken> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<GraphQLToken>();
        var at = 0;
        while (true)
        {
            var token = Next(text, ref at);
            tokens.Add(token);
            if (token.Kind == GraphQLTokenKind.End)
            {
                return tokens;
            }
        }
    }

    /// <summary>The next token from <paramref name="at"/>, which moves past it; ignored characters (spaces, line ends, commas, a BOM) are skipped.</summary>
    public static GraphQLToken Next(string text, ref int at)
    {
        ArgumentNullException.ThrowIfNull(text);
        while (at < text.Length && text[at] is ' ' or '\t' or '\n' or '\r' or ',' or '﻿')
        {
            at++;
        }

        if (at >= text.Length)
        {
            return new GraphQLToken(GraphQLTokenKind.End, text.Length, text.Length);
        }

        var start = at;
        var c = text[at];
        GraphQLTokenKind? single = c switch
        {
            '!' => GraphQLTokenKind.Bang,
            '$' => GraphQLTokenKind.Dollar,
            '&' => GraphQLTokenKind.Amp,
            '(' => GraphQLTokenKind.ParenLeft,
            ')' => GraphQLTokenKind.ParenRight,
            ':' => GraphQLTokenKind.Colon,
            '=' => GraphQLTokenKind.Equals,
            '@' => GraphQLTokenKind.At,
            '[' => GraphQLTokenKind.BracketLeft,
            ']' => GraphQLTokenKind.BracketRight,
            '}' => GraphQLTokenKind.BraceRight,
            '|' => GraphQLTokenKind.Pipe,
            _ => null,
        };
        if (single is { } kind)
        {
            at++;
            return new GraphQLToken(kind, start, at);
        }

        switch (c)
        {
            case '#':
                while (at < text.Length && text[at] is not ('\n' or '\r'))
                {
                    at++;
                }

                return new GraphQLToken(GraphQLTokenKind.Comment, start, at);
            case '{':
                if (Placeholder(text, ref at) is { } placeholder)
                {
                    return placeholder;
                }

                at++;
                return new GraphQLToken(GraphQLTokenKind.BraceLeft, start, at);
            case '.':
                if (string.CompareOrdinal(text, at, "...", 0, 3) == 0)
                {
                    at += 3;
                    return new GraphQLToken(GraphQLTokenKind.Spread, start, at);
                }

                while (at < text.Length && text[at] == '.')
                {
                    at++;
                }

                return new GraphQLToken(GraphQLTokenKind.Invalid, start, at, "Unexpected '.': did you mean '...'?");
            case '"':
                return string.CompareOrdinal(text, at, "\"\"\"", 0, 3) == 0 ? BlockString(text, ref at) : String(text, ref at);
            default:
                break;
        }

        if (IsNameStart(c))
        {
            at++;
            while (at < text.Length && IsNameContinue(text[at]))
            {
                at++;
            }

            return new GraphQLToken(GraphQLTokenKind.Name, start, at);
        }

        if (c == '-' || char.IsAsciiDigit(c))
        {
            return Number(text, ref at);
        }

        at += char.IsSurrogatePair(text, at) ? 2 : 1;
        var shown = text[start..at];
        return new GraphQLToken(GraphQLTokenKind.Invalid, start, at, $"Unexpected character '{shown}'.");
    }

    public static bool IsNameStart(char c) => c == '_' || char.IsAsciiLetter(c);

    public static bool IsNameContinue(char c) => c == '_' || char.IsAsciiLetterOrDigit(c);

    /// <summary><c>{{name}}</c> on one line, with something between the braces and no brace inside.</summary>
    private static GraphQLToken? Placeholder(string text, ref int at)
    {
        if (at + 1 >= text.Length || text[at + 1] != '{')
        {
            return null;
        }

        var end = at + 2;
        while (end < text.Length && text[end] is not ('{' or '}' or '\n' or '\r'))
        {
            end++;
        }

        if (end == at + 2 || end + 1 >= text.Length || text[end] != '}' || text[end + 1] != '}')
        {
            return null;
        }

        var start = at;
        at = end + 2;
        return new GraphQLToken(GraphQLTokenKind.Placeholder, start, at);
    }

    /// <summary>IntValue or FloatValue; a digit, '.', or name character straight after one is an error, as the spec's lookahead says.</summary>
    private static GraphQLToken Number(string text, ref int at)
    {
        var start = at;
        var isFloat = false;
        if (text[at] == '-')
        {
            at++;
        }

        if (at < text.Length && text[at] == '0')
        {
            at++;
            if (at < text.Length && char.IsAsciiDigit(text[at]))
            {
                return Bad(text, ref at, start, "a number can't start with 0 followed by another digit");
            }
        }
        else if (!Digits(text, ref at))
        {
            return Bad(text, ref at, start, "a '-' must be followed by a digit");
        }

        if (at < text.Length && text[at] == '.')
        {
            isFloat = true;
            at++;
            if (!Digits(text, ref at))
            {
                return Bad(text, ref at, start, "a '.' in a number must be followed by a digit");
            }
        }

        if (at < text.Length && text[at] is 'e' or 'E')
        {
            isFloat = true;
            at++;
            if (at < text.Length && text[at] is '+' or '-')
            {
                at++;
            }

            if (!Digits(text, ref at))
            {
                return Bad(text, ref at, start, "an exponent must be followed by a digit");
            }
        }

        if (at < text.Length && (text[at] == '.' || IsNameStart(text[at])))
        {
            return Bad(text, ref at, start, $"'{text[at]}' can't follow a number");
        }

        return new GraphQLToken(isFloat ? GraphQLTokenKind.FloatValue : GraphQLTokenKind.IntValue, start, at);
    }

    private static bool Digits(string text, ref int at)
    {
        var start = at;
        while (at < text.Length && char.IsAsciiDigit(text[at]))
        {
            at++;
        }

        return at > start;
    }

    /// <summary>The rest of a bad number, up to what can't be part of one, as one invalid token.</summary>
    private static GraphQLToken Bad(string text, ref int at, int start, string why)
    {
        while (at < text.Length && (IsNameContinue(text[at]) || text[at] is '.' or '-' or '+'))
        {
            at++;
        }

        return new GraphQLToken(GraphQLTokenKind.Invalid, start, Math.Max(at, start + 1), $"Invalid number: {why}.");
    }

    private static GraphQLToken String(string text, ref int at)
    {
        var start = at;
        at++;
        while (at < text.Length)
        {
            var c = text[at];
            if (c == '"')
            {
                at++;
                return new GraphQLToken(GraphQLTokenKind.StringValue, start, at);
            }

            if (c is '\n' or '\r')
            {
                break;
            }

            if (c == '\\')
            {
                var escape = at + 1 < text.Length ? text[at + 1] : '\0';
                if (escape == 'u')
                {
                    var digits = 0;
                    while (digits < 4 && at + 2 + digits < text.Length && char.IsAsciiHexDigit(text[at + 2 + digits]))
                    {
                        digits++;
                    }

                    if (digits < 4)
                    {
                        Skip(text, ref at);
                        return new GraphQLToken(GraphQLTokenKind.Invalid, start, at, "Invalid escape in a string: \\u takes four hexadecimal digits.");
                    }

                    at += 6;
                    continue;
                }

                if (escape is not ('"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't'))
                {
                    Skip(text, ref at);
                    return new GraphQLToken(GraphQLTokenKind.Invalid, start, at, $"Invalid escape in a string: '\\{escape}'.");
                }

                at += 2;
                continue;
            }

            at++;
        }

        return new GraphQLToken(GraphQLTokenKind.Invalid, start, at, "Unterminated string: close it with '\"' on the same line, or use a \"\"\"block string\"\"\".");
    }

    /// <summary>The rest of a string with a bad escape, to its closing quote or the line's end.</summary>
    private static void Skip(string text, ref int at)
    {
        at++;
        while (at < text.Length && text[at] is not ('"' or '\n' or '\r'))
        {
            at += text[at] == '\\' ? 2 : 1;
        }

        at = Math.Min(text.Length, at + (at < text.Length && text[at] == '"' ? 1 : 0));
    }

    private static GraphQLToken BlockString(string text, ref int at)
    {
        var start = at;
        at += 3;
        while (at < text.Length)
        {
            if (string.CompareOrdinal(text, at, "\\\"\"\"", 0, 4) == 0)
            {
                at += 4;
                continue;
            }

            if (string.CompareOrdinal(text, at, "\"\"\"", 0, 3) == 0)
            {
                at += 3;
                return new GraphQLToken(GraphQLTokenKind.BlockStringValue, start, at);
            }

            at++;
        }

        return new GraphQLToken(GraphQLTokenKind.Invalid, start, at, "Unterminated block string: close it with \"\"\".");
    }

    /// <summary>A string token's value: escapes applied, or a block string's common indentation taken out (spec §2.9.4).</summary>
    public static string StringValue(string text, GraphQLToken token)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (token.Kind == GraphQLTokenKind.BlockStringValue)
        {
            return BlockStringValue(text.Substring(token.Start + 3, token.Length - 6).Replace("\\\"\"\"", "\"\"\"", StringComparison.Ordinal));
        }

        var builder = new System.Text.StringBuilder(token.Length);
        for (var i = token.Start + 1; i < token.End - 1; i++)
        {
            var c = text[i];
            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            var e = text[++i];
            switch (e)
            {
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    builder.Append((char)Convert.ToInt32(text.Substring(i + 1, 4), 16));
                    i += 4;
                    break;
                default: builder.Append(e); break;
            }
        }

        return builder.ToString();
    }

    private static string BlockStringValue(string raw)
    {
        var lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        int? common = null;
        for (var i = 1; i < lines.Length; i++)
        {
            var indent = lines[i].Length - lines[i].TrimStart(' ', '\t').Length;
            if (indent < lines[i].Length && (common is null || indent < common))
            {
                common = indent;
            }
        }

        if (common is { } cut)
        {
            for (var i = 1; i < lines.Length; i++)
            {
                lines[i] = lines[i].Length >= cut ? lines[i][cut..] : "";
            }
        }

        var first = 0;
        var last = lines.Length - 1;
        while (first <= last && lines[first].Trim(' ', '\t').Length == 0)
        {
            first++;
        }

        while (last >= first && lines[last].Trim(' ', '\t').Length == 0)
        {
            last--;
        }

        return string.Join('\n', lines[first..(last + 1)]);
    }
}
