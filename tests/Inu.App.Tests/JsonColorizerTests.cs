using Inu.App.Views;

namespace Inu.App.Tests;

/// <summary>JSON is coloured a line at a time, so a line never depends on the lines before it (decision 67).</summary>
public sealed class JsonColorizerTests
{
    private static List<(string Text, JsonToken Kind)> Tokens(string line) =>
        [.. JsonColorizer.Tokens(line).Select(t => (line.Substring(t.Start, t.Length), t.Kind))];

    [Fact]
    public void A_pretty_printed_line_colours_its_name_and_value()
    {
        Assert.Equal([("\"name\"", JsonToken.PropertyName), ("\"shiba \\\"inu\\\"\"", JsonToken.String)], Tokens("    \"name\": \"shiba \\\"inu\\\"\","));
        Assert.Equal([("\"n\"", JsonToken.PropertyName), ("-1.5e+3", JsonToken.Number)], Tokens("  \"n\" : -1.5e+3"));
        Assert.Equal([("true", JsonToken.Boolean), ("false", JsonToken.Boolean), ("null", JsonToken.Null)], Tokens("[true, false, null]"));
    }

    [Fact]
    public void Minified_JSON_on_one_line_is_coloured_token_by_token()
    {
        Assert.Equal(
            [("\"a\"", JsonToken.PropertyName), ("1", JsonToken.Number), ("\"b\"", JsonToken.PropertyName), ("\"x:y\"", JsonToken.String)],
            Tokens("{\"a\":1,\"b\":\"x:y\"}"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   }")]
    [InlineData("nullable truex falsey")]
    [InlineData("<html>")]
    public void Lines_with_nothing_to_colour_colour_nothing(string line)
    {
        Assert.Empty(Tokens(line));
    }

    [Fact]
    public void An_unterminated_string_runs_to_the_end_of_the_line_without_failing()
    {
        Assert.Equal([("\"never closed \\", JsonToken.String)], Tokens("\"never closed \\"));
    }
}
