using Inu.Core.Collections;
using Inu.Core.Collections.Bru;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// The <c>.bru</c> reader against the grammar of <c>@usebruno/lang</c> 0.42.0 (decision 118): what
/// Bruno accepts is read as Bruno reads it, quirks included, and what Bruno rejects is a located error.
/// </summary>
public sealed class BruParserTests
{
    private static BruDocument Parse(string text, BruGrammar grammar = BruGrammar.Request)
    {
        var (document, error) = BruParser.Parse(text, grammar);
        Assert.True(document is not null, error?.ToString());
        return document!;
    }

    private static BruParseError Fails(string text, BruGrammar grammar = BruGrammar.Request)
    {
        var (document, error) = BruParser.Parse(text, grammar);
        Assert.Null(document);
        return error!;
    }

    private static CollectionRequest Read(string text)
    {
        var (request, error) = BruReader.ReadRequest("/c/r.bru", text);
        Assert.True(request is not null, error?.ToString());
        return request!;
    }

    private static IReadOnlyList<(string Key, string Value)> Pairs(string block) =>
        [.. Parse(block).Blocks.Single().Pairs.Select(p => (p.Key, p.Text))];

    [Fact]
    public void A_name_stops_at_spaces_and_colons_and_its_value_runs_to_the_end_of_the_line_trimmed()
    {
        Assert.Equal(
            [("a", "1"), ("b", "two words"), ("c", "x: y: z"), ("d", ""), ("", "no name"), ("@local", "kept")],
            Pairs("headers {\n  a: 1\n  b:    two words   \n\tc:x: y: z\n  d:\n  : no name\n  @local: kept\n}"));
    }

    [Fact]
    public void A_quoted_name_unescapes_only_backslash_quote_and_a_tilde_before_it_disables_the_row()
    {
        Assert.Equal(
            [("a b: c", "1"), ("say \"hi\"", "2"), ("back\\slash", "3"), ("~off", "4")],
            Pairs("headers {\n  \"a b: c\": 1\n  \"say \\\"hi\\\"\": 2\n  \"back\\slash\": 3\n  ~\"off\": 4\n}"));
    }

    [Fact]
    public void A_triple_quoted_value_loses_four_characters_from_each_line_as_Brunos_slice_does()
    {
        Assert.Equal([("v", "first\n  indented\nlast")], Pairs("headers {\n  v: '''\n    first\n      indented\n    last\n  '''\n}"));

        // On one line, the text is shorter than four characters' slice, so Bruno reads nothing.
        Assert.Equal([("v", "")], Pairs("headers {\n  v: '''abc'''\n}"));

        // A multipart value keeps its content type after a space (and the closing line's newline), for the field to take off.
        Assert.Equal([("f", "line one\nline two\n @contentType(text/plain)")], Pairs("body:multipart-form {\n  f: '''\n    line one\n    line two\n  ''' @contentType(text/plain)\n}"));
    }

    [Fact]
    public void A_list_is_items_on_their_own_lines_and_an_empty_one_is_not_a_list_to_Bruno()
    {
        var pair = Parse("settings {\n  omitHeaders: [\n    User-Agent\n    x_trace\n  ]\n}").Blocks[0].Pairs[0];
        Assert.Equal(["User-Agent", "x_trace"], pair.List);
        Assert.Equal("User-Agent,x_trace", pair.Text);

        Assert.Equal([("tags", "[a, b]")], Pairs("meta {\n  tags: [a, b]\n}"));

        // The grammar's first nl+ takes every newline, leaving none for the one before ']'.
        Assert.Equal((3, 3), (Fails("meta {\n  tags: [\n  ]\n}").Line, Fails("meta {\n  tags: [\n  ]\n}").Column));
    }

    [Fact]
    public void Annotation_lines_above_a_pair_are_stepped_over()
    {
        Assert.Equal(
            [("a", "1"), ("b", "2")],
            Pairs("headers {\n  @description('one')\n  a: 1\n  @description(\"it's \\\"two\\\"\")\n  @enabled\n  b: 2\n}"));
        Assert.Equal([("c", "3")], Pairs("headers {\n  @description('''\n    long\n  ''')\n  c: 3\n}"));
    }

    [Fact]
    public void A_text_block_runs_to_the_first_line_starting_with_a_brace_less_its_leading_newlines_and_two_spaces()
    {
        var block = Parse("body:json {\n\n\n  {\n    \"a\": 1\n  }\n   three spaces\n no two\n}").Blocks[0];
        Assert.Equal("{\n  \"a\": 1\n}\n three spaces\n no two", block.Text);

        var crlf = Parse("docs {\r\n  line one\r\n  line two\r\n}\r\n").Blocks[0];
        Assert.Equal("line one\nline two", crlf.Text);

        // A line starting with a brace ends the block, whatever follows it on that line, so the rest isn't a block.
        Assert.Contains("isn't a block", Fails("body:text {\n  a\n}b\n}").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_brace_must_follow_the_name_on_its_line_and_close_at_the_start_of_one()
    {
        Assert.Single(Parse("get{\n  url: http://x\n}").Blocks);
        Assert.Single(Parse("get \t {\n  url: http://x\n}").Blocks);
        Assert.Empty(Parse("headers {\n}").Blocks[0].Pairs);

        Assert.Equal((1, 4), (Fails("get\n{\n}").Line, Fails("get\n{\n}").Column));
        Assert.Equal((3, 3), (Fails("get {\n  url: x\n  }").Line, Fails("get {\n  url: x\n  }").Column));
        Assert.Contains("isn't closed", Fails("get {\n  url: x").Message, StringComparison.Ordinal);

        // Bruno's grammar can't read an empty block with a blank line in it, nor `{}` on one line.
        Assert.Equal((3, 1), (Fails("headers {\n\n}").Line, Fails("headers {\n\n}").Column));
        Assert.Contains("only blank lines", Fails("headers {\n\n}").Message, StringComparison.Ordinal);
        Assert.Equal(1, Fails("headers {}").Line);
    }

    [Fact]
    public void Collection_and_folder_files_use_the_stricter_grammar_with_fewer_blocks()
    {
        Assert.Single(Parse("meta {  \n  name: x\n}").Blocks);
        Assert.Equal((1, 7), (Fails("meta {  \n  name: x\n}", BruGrammar.Folder).Line, Fails("meta {  \n  name: x\n}", BruGrammar.Folder).Column));

        var settings = Fails("settings {\n  timeout: 1\n}", BruGrammar.Folder);
        Assert.Equal("'settings' isn't a block Bruno reads in a collection.bru or folder.bru, so Bruno can't open this file either.", settings.Message);

        Assert.Single(Parse("auth {\n  mode: bearer\n}", BruGrammar.Folder).Blocks);
        Assert.Contains("isn't a block", Fails("auth {\n  mode: bearer\n}").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_assert_name_may_have_spaces_and_its_brace_no_trailing_space()
    {
        Assert.Equal([("res.status", "eq 200"), ("res.body.items length", "gt 0")], Pairs("assert {\n  res.status: eq 200\n  res.body.items length : gt 0\n}"));
        Assert.Equal(1, Fails("assert {  \n  res.status: eq 200\n}").Line);
    }

    [Fact]
    public void Blocks_are_separated_by_any_control_or_space_characters_and_errors_name_the_line_and_column()
    {
        Assert.Equal(2, Parse("\n\t meta {\n  name: a\n}\f\n\nget {\n  url: x\n}\n\n").Blocks.Count);

        var error = Fails("meta {\n  name: a\n}\n\n  bogus {\n}");
        Assert.Equal((5, 3), (error.Line, error.Column));
        Assert.Equal("'bogus' isn't a block Bruno reads in a request file, so Bruno can't open this file either.", error.Message);
    }

    [Fact]
    public void A_body_mode_picks_the_block_Bruno_sends_and_an_unknown_one_is_an_error_at_its_value()
    {
        var text = "post {\n  url: http://x\n  body: text\n}\n\nbody:json {\n  {}\n}\n\nbody:text {\n  plain\n}";
        Assert.Equal((CollectionBodyKind.Text, "plain"), (Read(text).Body.Kind, Read(text).Body.Data));
        Assert.Equal(CollectionBodyKind.None, Read(text.Replace("body: text", "body: none", StringComparison.Ordinal)).Body.Kind);
        Assert.Equal(CollectionBodyKind.None, Read(text.Replace("  body: text\n", "", StringComparison.Ordinal)).Body.Kind);

        var (_, error) = BruReader.ReadRequest("/c/r.bru", text.Replace("body: text", "body: form", StringComparison.Ordinal));
        Assert.Equal((3, 9), (error!.Line, error.Column));
        Assert.Contains("'form' isn't a body type INU knows", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Multipart_and_file_bodies_take_off_content_types_and_read_file_references_as_Bruno_does()
    {
        var multipart = Read("post {\n  url: x\n  body: multipartForm\n}\n\nbody:multipart-form {\n  a: text @contentType(text/plain)\n  ~b: @file(x.png|y.png)\n}").Body;
        Assert.Equal([new CollectionFormField("a", "text", true), new CollectionFormField("b", "", false)], multipart.Fields);

        var file = Read("post {\n  url: x\n  body: file\n}\n\nbody:file {\n  file: @file(a.bin)   @contentType( image/png )\n  ~file: @file(b.bin)\n  file: not a reference\n}").Body;
        Assert.Equal([new CollectionBodyFile("a.bin", "image/png", true), new CollectionBodyFile("b.bin", "", false), new CollectionBodyFile("", "", false)], file.Files);
    }

    [Fact]
    public void Settings_blocks_read_as_Bruno_coerces_them_each_one_setting_its_own_timeout()
    {
        Assert.Equal(new CollectionRequestSettings(true, null, null), Read("get {\n  url: x\n}").Settings);
        Assert.Equal(new CollectionRequestSettings(false, 3, 12), Read("settings {\n  followRedirects: TRUE\n  maxRedirects: 3.9\n  timeout: 12ms\n}").Settings);
        Assert.Equal(new CollectionRequestSettings(true, null, null), Read("settings {\n  followRedirects: true\n  maxRedirects: -1\n  timeout: inherit\n}").Settings);

        // A later settings block without a timeout sets it back to 0, which is none; redirects stay.
        Assert.Equal(new CollectionRequestSettings(false, 2, null), Read("settings {\n  timeout: 500\n  followRedirects: false\n  maxRedirects: 2\n}\n\nsettings {\n  encodeUrl: true\n}").Settings);
    }

    [Theory]
    [InlineData("", 0d)]
    [InlineData("  7 ", 7d)]
    [InlineData("1e3", 1000d)]
    [InlineData(".5", 0.5d)]
    [InlineData("0x1F", 31d)]
    [InlineData("0b101", 5d)]
    [InlineData("-Infinity", double.NegativeInfinity)]
    [InlineData("12px", double.NaN)]
    [InlineData("0x", double.NaN)]
    [InlineData("-0x10", double.NaN)]
    [InlineData("١٢", double.NaN)]
    public void Numbers_read_as_JavaScripts_Number_reads_them(string text, double expected)
    {
        Assert.Equal(expected, JsText.Number(text));
    }

    [Fact]
    public void Trimming_is_JavaScripts_which_takes_off_a_byte_order_mark_and_leaves_a_next_line_character()
    {
        Assert.Equal("a", JsText.Trim("\uFEFF\u00A0 a\u3000\n"));
        Assert.Equal("\u0085a\u0085", JsText.Trim("\u0085a\u0085"));
    }
}
