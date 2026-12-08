using System.Text;
using Inu.Core.Bodies;

namespace Inu.Core.Tests.Bodies;

/// <summary>Pretty-printing changes whitespace and nothing else: every token's bytes are copied as they arrived.</summary>
public sealed class JsonFormatterTests
{
    private static string Format(string json)
    {
        Assert.True(JsonFormatter.TryFormat(Encoding.UTF8.GetBytes(json), colors: null, out var formatted, TestContext.Current.CancellationToken), $"Expected {json} to format.");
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
        Assert.True(JsonFormatter.TryFormat([0xEF, 0xBB, 0xBF, .. "{}"u8], colors: null, out var formatted, TestContext.Current.CancellationToken));
        Assert.Equal("{}\n", Encoding.UTF8.GetString(formatted.WrittenSpan));
    }

    [Fact]
    public void Very_deep_nesting_still_formats()
    {
        var deep = new string('[', 1000) + new string(']', 1000);

        Assert.True(JsonFormatter.TryFormat(Encoding.UTF8.GetBytes(deep), colors: null, out _, TestContext.Current.CancellationToken));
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
        Assert.False(JsonFormatter.TryFormat(Encoding.UTF8.GetBytes(text), colors: null, out var formatted, TestContext.Current.CancellationToken));
        Assert.Equal(0, formatted.WrittenCount);
    }

    [Fact]
    public void Invalid_utf8_inside_a_string_is_refused()
    {
        byte[] latin1 = [(byte)'"', (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'"'];

        Assert.False(JsonFormatter.TryFormat(latin1, colors: null, out _, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Colours_wrap_keys_strings_and_null_and_nothing_else()
    {
        var colors = new JsonColors("<k>"u8.ToArray(), "<s>"u8.ToArray(), "<n>"u8.ToArray(), "</>"u8.ToArray());

        Assert.True(JsonFormatter.TryFormat("{\"a\":[\"x\",null,1,true]}"u8, colors, out var formatted, TestContext.Current.CancellationToken));

        Assert.Equal(
            "{\n  <k>\"a\"</>: [\n    <s>\"x\"</>,\n    <n>null</>,\n    1,\n    true\n  ]\n}\n",
            Encoding.UTF8.GetString(formatted.WrittenSpan));
    }

    [Fact]
    public void Formatting_a_large_body_stops_when_cancelled()
    {
        var large = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat("1", 200_000)) + "]");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => JsonFormatter.TryFormat(large, colors: null, out _, cancelled.Token));
    }

    [Fact]
    public void A_byte_limit_writes_whole_tokens_up_to_it_and_still_counts_the_whole()
    {
        var json = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Range(0, 1_000).Select(i => $"{{\"dog\":\"柴犬 {i}\"}}")) + "]");
        Assert.True(JsonFormatter.TryFormat(json, colors: null, out var whole, TestContext.Current.CancellationToken));

        var limited = JsonFormatter.Format(json, new JsonFormatLimits(MaxBytes: 1_000), TestContext.Current.CancellationToken);

        Assert.True(limited.Valid);
        Assert.True(limited.Cut);
        Assert.InRange(limited.Output.Length, 900, 1_000);
        Assert.Equal(whole.WrittenSpan[..limited.Output.Length].ToArray(), limited.Output.ToArray());
        Assert.True(System.Text.Unicode.Utf8.IsValid(limited.Output.Span));
        Assert.Equal(whole.WrittenCount, limited.TotalBytes);
        Assert.Equal(whole.WrittenSpan.Count((byte)'\n'), limited.TotalLines);
    }

    [Fact]
    public void A_line_limit_stops_writing_at_that_many_lines()
    {
        var json = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Range(0, 100)) + "]");

        var limited = JsonFormatter.Format(json, new JsonFormatLimits(MaxLines: 10), TestContext.Current.CancellationToken);

        // Ten newlines written; the eleventh, and everything after it, is not.
        Assert.Equal("[" + string.Concat(Enumerable.Range(0, 10).Select(n => $"\n  {n},")), Encoding.UTF8.GetString(limited.Output.Span));
        Assert.Equal(102, limited.TotalLines);
        Assert.True(limited.Cut);
    }

    [Fact]
    public void Within_its_limits_the_output_is_the_whole_indented_form()
    {
        var limited = JsonFormatter.Format("{\"a\":[1,2]}"u8, new JsonFormatLimits(MaxBytes: 1_000, MaxLines: 100), TestContext.Current.CancellationToken);

        Assert.False(limited.Cut);
        Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ]\n}\n", Encoding.UTF8.GetString(limited.Output.Span));
        Assert.Equal(6, limited.TotalLines);
    }

    [Fact]
    public void Limits_on_something_that_isnt_JSON_give_nothing()
    {
        var result = JsonFormatter.Format("{\"a\":"u8, new JsonFormatLimits(MaxBytes: 2), TestContext.Current.CancellationToken);

        Assert.False(result.Valid);
        Assert.True(result.Output.IsEmpty);
    }
}
