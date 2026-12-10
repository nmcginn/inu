using System.Text;
using System.Text.RegularExpressions;
using Inu.Core.Collections;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// The regular expressions written out by hand so <c>inu</c> needn't carry .NET's regex engine
/// (decisions 91, 92), each held to the expression it replaces: over every UTF-16 code unit where
/// it tests one character, and over thousands of strings built from the pieces that matter.
/// </summary>
public sealed class HandWrittenPatternTests
{
    private static IEnumerable<string> Strings(int seed, string[] pieces, int count = 5000)
    {
        var random = new Random(seed);
        for (var n = 0; n < count; n++)
        {
            var text = new StringBuilder();
            for (var p = random.Next(10); p > 0; p--)
            {
                text.Append(pieces[random.Next(pieces.Length)]);
            }

            yield return text.ToString();
        }
    }

    private static readonly string[] YamlPieces =
    [
        "", " ", "\t", "\n", "\n\n", "\r", ":", "#", "-", "?", ",", "[", "]", "{", "}", "&", "*", "!", "|", ">", "'", "\"", "%", "@", "`",
        "a", "1", "0", ".", "e", "E", "+", "x", "o", "7", "f", "inf", "Inf", "nan", "NaN", "true", "null", "~", "é", "\u2028",
    ];

    private static readonly string[] Numbers =
    [
        "", "~", "null", "Null", "NULL", "nULL", "true", "True", "TRUE", "tRUE", "false", "FALSE", "0", "-0", "+1", "01", "1.", ".1", ".", "-.",
        "1e3", "1E-3", "1e", "e3", ".e3", "1.e3", ".5e+7", "0o", "0o7", "0o8", "0O7", "0x", "0xF", "0xg", "0XF", "-0x1", ".inf", "-.inf",
        "+.Inf", ".INF", ".iNF", ".nan", ".NaN", ".NAN", "-.nan", "1_0", "1:0", "١٢", " 1", "1 ", "1\n",
    ];

    [Fact]
    public void The_core_schema_tests_match_the_yaml_library_s_expressions()
    {
        Regex[] tags =
        [
            new("^(?:~|[Nn]ull|NULL)?$", RegexOptions.ECMAScript),
            new("^(?:[Tt]rue|TRUE|[Ff]alse|FALSE)$", RegexOptions.ECMAScript),
            new("^0o[0-7]+$", RegexOptions.ECMAScript),
            new("^[-+]?[0-9]+$", RegexOptions.ECMAScript),
            new("^0x[0-9a-fA-F]+$", RegexOptions.ECMAScript),
            new(@"^(?:[-+]?\.(?:inf|Inf|INF)|\.nan|\.NaN|\.NAN)$", RegexOptions.ECMAScript),
            new(@"^[-+]?(?:\.[0-9]+|[0-9]+(?:\.[0-9]*)?)[eE][-+]?[0-9]+$", RegexOptions.ECMAScript),
            new(@"^[-+]?(?:\.[0-9]+|[0-9]+\.[0-9]*)$", RegexOptions.ECMAScript),
        ];
        bool Expected(string value) => !value.Contains('\n', StringComparison.Ordinal) && tags.Any(t => t.IsMatch(value));

        foreach (var value in Numbers.Concat(Strings(1, ["0", "1", "9", ".", "e", "E", "-", "+", "o", "x", "a", "F", "inf", "nan", "NaN"])).Concat(Strings(2, YamlPieces)))
        {
            Assert.True(Expected(value) == YamlScalarWriter.ResolvesToNonString(value), $"'{value}'");
        }
    }

    [Fact]
    public void The_writer_s_text_tests_match_the_yaml_library_s_expressions()
    {
        // JavaScript's $ without the m flag is the end of the text, which .NET writes \z.
        var notPlain = new Regex("^[\n\t ,\\[\\]{}#&*!|>'\"%@`]|^[?-]\\z|^[?-][ \t]|[\n:][ \t]|[ \t]\n|[\n\t ]#|[\n\t :]\\z");
        var spaceAroundNewline = new Regex("[ \t]\n|\n[ \t]");
        var endsWithBlankLine = new Regex("\n[\t ]+\\z");
        var blockEndNewlines = new Regex("(^|(?<!\n))\n+(?!\n|\\z)");
        var newlines = new Regex("\n+");

        foreach (var value in OpenCollectionWriterTests.Corpus().Concat(Strings(3, YamlPieces)))
        {
            Assert.True(notPlain.IsMatch(value) == YamlScalarWriter.NotPlain(value), $"not plain: {value}");
            Assert.True(spaceAroundNewline.IsMatch(value) == YamlScalarWriter.SpaceAroundNewline(value), $"space around a newline: {value}");
            Assert.True(endsWithBlankLine.IsMatch(value) == YamlScalarWriter.EndsWithBlankLine(value), $"ends with a blank line: {value}");
            Assert.Equal(blockEndNewlines.Replace(value, m => m.Value + "~~"), YamlScalarWriter.AfterEachRunOfNewlines(value, "~~", includingLast: false));
            Assert.Equal(newlines.Replace(value, m => m.Value + "~~"), YamlScalarWriter.AfterEachRunOfNewlines(value, "~~", includingLast: true));
        }
    }

    [Fact]
    public void Word_characters_are_exactly_NET_s_backslash_w()
    {
        var word = new Regex(@"^\w$");
        for (var c = 0; c <= char.MaxValue; c++)
        {
            var ch = (char)c;
            Assert.True(word.IsMatch(ch.ToString()) == CollectionRequestPreparer.IsWordCharacter(ch), $"U+{c:X4}");
        }
    }

    private static readonly string[] UrlPieces = ["{", "}", "{{", "}}", "a", "Z", "9", "_", ".", "-", "(", ")", ":", "'", "\"", " ", "\n", "é", "日", "/", "id", "ユ", "́", "‍"];

    [Fact]
    public void Variable_references_are_the_matches_of_Bruno_s_expression()
    {
        // @usebruno/common's interpolate: /\{\{([^}]+)\}\}/g, which .NET reads the same way.
        var variable = new Regex(@"\{\{([^}]+)\}\}");
        foreach (var text in Strings(4, UrlPieces).Append("{{{a}}}").Append("{{a}}{{b}}").Append("{{}}").Append("{{a}").Append("{{a{b}}").Append("{{ a }}"))
        {
            Assert.Equal(variable.Matches(text).Select(m => m.Value), References(text));
        }

        static IEnumerable<string> References(string text)
        {
            for (var (start, end) = VariableResolver.NextReference(text, 0); start >= 0; (start, end) = VariableResolver.NextReference(text, end))
            {
                yield return text[start..end];
            }
        }
    }

    [Fact]
    public void OData_segments_and_their_parameters_match_the_expressions_they_replaced()
    {
        var segment = new Regex(@"^[A-Za-z0-9_.-]+\([^)]*\)$");
        var parameter = new Regex(@":([a-zA-Z_]\w*)");
        string? Replace(string name) => name.Length % 2 == 0 ? $"<{name}>" : null;

        foreach (var text in Strings(5, UrlPieces).Concat(["Users(:id)", "Users(:id)\n", "Users(:id)\n\n", "Users(:id))", "(x)", "Users()", "a.b-c_d(:x,:y)", "Users(:id"]))
        {
            Assert.True(segment.IsMatch(text) == CollectionRequestPreparer.IsODataSegment(text), $"segment: {text}");
            Assert.Equal(
                parameter.Replace(text, m => Replace(m.Groups[1].Value) ?? m.Value),
                CollectionRequestPreparer.ReplaceODataParameters(text, Replace));
        }
    }
}
