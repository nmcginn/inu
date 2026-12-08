using Inu.Core.Collections.Yaml;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// The hand-written YAML reader (decision 82): every construct Bruno's writer produces, the ones
/// people write by hand, and a located error, never an exception, for everything else.
/// </summary>
public sealed class YamlParserTests
{
    private static YamlNode Root(string text)
    {
        var result = YamlParser.Parse(text);
        Assert.True(result.Succeeded, $"expected to parse, got {result.Error}");
        return result.Document!.Root;
    }

    private static YamlError Fails(string text)
    {
        var result = YamlParser.Parse(text);
        Assert.False(result.Succeeded, "expected a located error");
        return result.Error!;
    }

    private static string Text(YamlNode? node) => Assert.IsType<YamlScalar>(node).Value;

    private static YamlMapping Map(YamlNode? node) => Assert.IsType<YamlMapping>(node);

    private static YamlSequence Seq(YamlNode? node) => Assert.IsType<YamlSequence>(node);

    [Fact]
    public void A_request_file_in_the_shape_Bruno_writes_reads_into_nested_mappings_and_sequences()
    {
        var root = Map(Root("""
            info:
              name: Create user
              type: http
              seq: 2

            http:
              method: POST
              url: "{{baseUrl}}/users"
              headers:
                - name: Content-Type
                  value: application/json
                - name: X-Trace
                  value: "1"
                  disabled: true
              body:
                type: json
                data: |-
                  {
                    "name": "Ada"
                  }

            settings:
              encodeUrl: true
            """));

        Assert.Equal(["info", "http", "settings"], root.Entries.Select(e => e.Key.Value));
        Assert.Equal("Create user", Text(Map(root["info"])["name"]));
        var http = Map(root["http"]);
        Assert.Equal("{{baseUrl}}/users", Text(http["url"]));
        var headers = Seq(http["headers"]);
        Assert.Equal(2, headers.Items.Count);
        Assert.Equal("X-Trace", Text(Map(headers.Items[1])["name"]));
        Assert.Equal(YamlScalarStyle.DoubleQuoted, Assert.IsType<YamlScalar>(Map(headers.Items[1])["value"]).Style);
        Assert.True(Assert.IsType<YamlScalar>(Map(headers.Items[1])["disabled"]).AsBoolean());
        Assert.Equal("{\n  \"name\": \"Ada\"\n}", Text(Map(http["body"])["data"]));
    }

    [Fact]
    public void A_sequence_may_sit_at_the_same_indentation_as_its_key()
    {
        var root = Map(Root("""
            headers:
            - name: a
              value: "1"
            - name: b
            after: x
            """));

        Assert.Equal(2, Seq(root["headers"]).Items.Count);
        Assert.Equal("x", Text(root["after"]));
    }

    [Theory]
    [InlineData("data: |\n  one\n  two\n", "one\ntwo\n")]
    [InlineData("data: |-\n  one\n  two\n", "one\ntwo")]
    [InlineData("data: |+\n  one\n\n\nnext: 1\n", "one\n\n\n")]
    [InlineData("data: |-\n    indented\n  less\n", null)]
    [InlineData("data: |2-\n    two extra\n  base\n", "  two extra\nbase")]
    [InlineData("data: |\n  a\n\n  b\n", "a\n\nb\n")]
    [InlineData("data: >\n  folded\n  lines\n\n  para\n", "folded lines\npara\n")]
    [InlineData("data: >-\n  a\n    more\n  b\n", "a\n  more\nb")]
    [InlineData("data: |-\n\nnext: 1\n", "")]
    [InlineData("data: |\n  trailing spaces kept   \n", "trailing spaces kept   \n")]
    public void Block_scalars_keep_their_lines_and_chomp_as_YAML_says(string yaml, string? expected)
    {
        var result = YamlParser.Parse(yaml);
        if (expected is null)
        {
            Assert.False(result.Succeeded);
            return;
        }

        Assert.True(result.Succeeded, result.Error?.ToString());
        Assert.Equal(expected, Text(Map(result.Document!.Root)["data"]));
    }

    [Theory]
    [InlineData("v: 'it''s'", "it's")]
    [InlineData("v: \"tab\\there \\u00e9 \\x41 \\U0001F415 \\\\ \\\"\"", "tab\there é A 🐕 \\ \"")]
    [InlineData("v: \"one\n  two\n\n  three\"", "one two\nthree")]
    [InlineData("v: \"joined\\\n  here\"", "joinedhere")]
    [InlineData("v: 'a: b # not a comment'", "a: b # not a comment")]
    [InlineData("v: plain value # a comment", "plain value")]
    [InlineData("v: a#b", "a#b")]
    [InlineData("v: http://host:8080/path?q=1", "http://host:8080/path?q=1")]
    [InlineData("v: folded\n  over lines\n\n  and a paragraph", "folded over lines\nand a paragraph")]
    [InlineData("v: \"*/*\"", "*/*")]
    [InlineData("v: ''", "")]
    public void Scalars_decode_quotes_escapes_and_folding(string yaml, string expected) =>
        Assert.Equal(expected, Text(Map(Root(yaml))["v"]));

    [Fact]
    public void Flow_collections_read_as_mappings_and_sequences_and_may_span_lines()
    {
        var root = Map(Root("""
            value: { type: number, data: '7' }
            tags: [smoke, "nightly run",
              last]
            empty: {}
            none: []
            json: {"a":1, "b": [1, 2]}
            """));

        Assert.Equal("7", Text(Map(root["value"])["data"]));
        Assert.Equal(["smoke", "nightly run", "last"], Seq(root["tags"]).Items.Select(Text));
        Assert.Empty(Map(root["empty"]).Entries);
        Assert.Empty(Seq(root["none"]).Items);
        Assert.Equal("1", Text(Map(root["json"])["a"]));
        Assert.Equal(2, Seq(Map(root["json"])["b"]).Items.Count);
    }

    [Fact]
    public void Comments_blank_lines_a_byte_order_mark_and_CRLF_line_endings_are_read_through()
    {
        var root = Map(Root("\uFEFF# top comment\r\n---\r\ninfo:   # trailing\r\n\r\n  name: crlf   \r\n  # inside\r\n  type: http\r\ndata: |-\r\n  one\r\n  two\r\n"));

        Assert.Equal("crlf", Text(Map(root["info"])["name"]));
        Assert.Equal("http", Text(Map(root["info"])["type"]));
        Assert.Equal("one\ntwo", Text(root["data"]));
    }

    [Fact]
    public void An_entry_with_no_value_holds_null()
    {
        var root = Map(Root("a:\nb: ~\nc: null\nd: ''\n"));

        Assert.True(Assert.IsType<YamlScalar>(root["a"]).IsNull);
        Assert.True(Assert.IsType<YamlScalar>(root["b"]).IsNull);
        Assert.True(Assert.IsType<YamlScalar>(root["c"]).IsNull);
        Assert.False(Assert.IsType<YamlScalar>(root["d"]).IsNull);
    }

    [Fact]
    public void Every_node_keeps_where_its_text_is_so_it_can_be_taken_back_out_as_written()
    {
        const string yaml = "info:\n  name: x\nx-team:\n  owner: \"payments\"   # who\n  tags: [a, b]\nlast: 1\n";
        var document = YamlParser.Parse(yaml).Document!;
        var entry = Map(document.Root).Find("x-team")!;

        Assert.Equal(3, entry.Key.Start.Line);
        Assert.Equal(1, entry.Key.Start.Column);
        Assert.Equal("x-team:\n  owner: \"payments\"   # who\n  tags: [a, b]", yaml[entry.Key.Start.Offset..entry.Value.EndOffset]);
    }

    [Theory]
    [InlineData("a: 1\n\tb: 2\n", 2, 1, "tab")]
    [InlineData("a:\n  b: \"never closed\n", 2, 6, "never closed")]
    [InlineData("a: 1\na: 2\n", 2, 1, "appears twice")]
    [InlineData("a: 1\n   b: 2\n", 2, 4, "indented more")]
    [InlineData("a: b: c\n", 1, 5, "second ': '")]
    [InlineData("a: &anchor 1\n", 1, 4, "anchors")]
    [InlineData("a: */*\n", 1, 4, "\"*/*\"")]
    [InlineData("a: !tag x\n", 1, 4, "tags")]
    [InlineData("a: 1\n---\nb: 2\n", 2, 1, "more than one YAML document")]
    [InlineData("a: [1, 2\n", 1, 4, "never closed")]
    [InlineData("a: {b: 1 c: 2}\n", 1, 11, "','")]
    [InlineData("? complex\n: key\n", 1, 1, "Complex keys")]
    [InlineData("a: \"\\q\"\n", 1, 5, "escape")]
    [InlineData("a: - b\n", 1, 4, "same line")]
    [InlineData("%YAML 1.2\n---\na: 1\n", 1, 1, "directives")]
    [InlineData("list:\n  - a\n  b: 1\n", 3, 3, "")]
    public void Malformed_YAML_gives_the_line_and_column_and_says_what_to_change(string yaml, int line, int column, string says)
    {
        var error = Fails(yaml);

        Assert.Equal((line, column), (error.Line, error.Column));
        Assert.Contains(says, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nesting_deeper_than_the_limit_is_an_error_not_a_stack_overflow()
    {
        var error = Fails("a: " + new string('[', 100_000));

        Assert.Contains("levels deep", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_file_is_a_null_document()
    {
        Assert.True(Assert.IsType<YamlScalar>(Root("")).IsNull);
        Assert.True(Assert.IsType<YamlScalar>(Root("# only a comment\n")).IsNull);
    }

    [Theory]
    [InlineData("1.0", "1")]
    [InlineData("0x1F", "31")]
    [InlineData("0o17", "15")]
    [InlineData("007", "7")]
    [InlineData("-0", "0")]
    [InlineData("1e21", "1e+21")]
    [InlineData("1e-7", "1e-7")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("123456789012345678901", "123456789012345680000")]
    [InlineData("1.5e3", "1500")]
    [InlineData(".5", "0.5")]
    [InlineData("+12", "12")]
    [InlineData(".inf", "Infinity")]
    [InlineData("-.Inf", "-Infinity")]
    [InlineData(".NaN", "NaN")]
    [InlineData("True", "true")]
    [InlineData("FALSE", "false")]
    [InlineData("yes", "yes")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("0x", "0x")]
    [InlineData("12abc", "12abc")]
    [InlineData("1_000", "1_000")]
    public void Plain_numbers_and_booleans_become_the_text_JavaScript_would_make_of_them(string plain, string expected) =>
        Assert.Equal(expected, YamlCoreSchema.ToJavaScriptString(plain));

    [Fact]
    public void Quoted_numbers_stay_exactly_as_written()
    {
        var root = Map(Root("a: \"1.0\"\nb: '0x1F'\nc: 1.0\n"));

        Assert.Equal("1.0", Assert.IsType<YamlScalar>(root["a"]).AsBrunoString());
        Assert.Equal("0x1F", Assert.IsType<YamlScalar>(root["b"]).AsBrunoString());
        Assert.Equal("1", Assert.IsType<YamlScalar>(root["c"]).AsBrunoString());
    }

    [Theory]
    [InlineData("k: |+\n  a\n", "a\n")]
    [InlineData("k: |+\n  a\n\n", "a\n\n")]
    [InlineData("k: |+\n  a\n  \n", "a\n\n")]
    [InlineData("k: |+\n  \n", "\n")]
    [InlineData("k: |\n  a\n", "a\n")]
    public void A_keeping_block_at_the_end_of_the_file_keeps_only_its_own_line_breaks(string yaml, string expected) =>
        Assert.Equal(expected, Text(Map(Root(yaml))["k"]));
}
