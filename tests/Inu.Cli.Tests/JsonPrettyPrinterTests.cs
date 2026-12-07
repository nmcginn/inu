using System.Text;
using Inu.Cli.Send;

namespace Inu.Cli.Tests;

/// <summary>Pretty-printing changes whitespace and nothing else: every token's bytes are copied as they arrived.</summary>
public sealed class JsonPrettyPrinterTests
{
    private static string Format(string json)
    {
        Assert.True(JsonPrettyPrinter.TryFormat(Encoding.UTF8.GetBytes(json), color: false, out var formatted), $"Expected {json} to format.");
        return Encoding.UTF8.GetString(formatted.WrittenSpan);
    }

    [Fact]
    public void Nested_objects_and_arrays_are_indented_by_two_spaces()
    {
        Assert.Equal(
            "{\n  \"a\": [\n    1,\n    {\n      \"b\": null\n    }\n  ],\n  \"c\": true\n}\n",
            Format("{\"a\":[1,{\"b\":null}],\"c\":true}"));
    }

    [Fact]
    public void Empty_containers_stay_on_one_line()
    {
        Assert.Equal("{\n  \"o\": {},\n  \"a\": []\n}\n", Format("{ \"o\" : { } , \"a\" : [ ] }"));
    }

    [Theory]
    [InlineData("\"\\u00e9\\/\\n\\\"\"")]
    [InlineData("\"柴犬 🐕\"")]
    [InlineData("1.0")]
    [InlineData("1E+3")]
    [InlineData("-0")]
    [InlineData("123456789012345678901234567890")]
    public void Scalars_keep_their_exact_spelling(string scalar)
    {
        Assert.Equal($"[\n  {scalar}\n]\n", Format($"[{scalar}]"));
        Assert.Equal($"{scalar}\n", Format(scalar));
    }

    [Fact]
    public void A_byte_order_mark_is_dropped_from_the_display()
    {
        Assert.True(JsonPrettyPrinter.TryFormat([0xEF, 0xBB, 0xBF, .. "{}"u8], color: false, out var formatted));
        Assert.Equal("{}\n", Encoding.UTF8.GetString(formatted.WrittenSpan));
    }

    [Fact]
    public void Very_deep_nesting_still_formats()
    {
        var deep = new string('[', 1000) + new string(']', 1000);

        Assert.True(JsonPrettyPrinter.TryFormat(Encoding.UTF8.GetBytes(deep), color: false, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{\"a\":1} trailing")]
    [InlineData("{\"a\":1,}")]
    [InlineData("// comment\n{}")]
    [InlineData("{'a':1}")]
    [InlineData("{name:shiba}")]
    [InlineData("[1, 2")]
    public void Anything_that_isnt_exactly_one_json_value_is_refused_whole(string text)
    {
        Assert.False(JsonPrettyPrinter.TryFormat(Encoding.UTF8.GetBytes(text), color: false, out var formatted));
        Assert.Equal(0, formatted.WrittenCount);
    }

    [Fact]
    public void Invalid_utf8_inside_a_string_is_refused()
    {
        byte[] latin1 = [(byte)'"', (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'"'];

        Assert.False(JsonPrettyPrinter.TryFormat(latin1, color: false, out _));
    }
}
