using System.IO.Compression;
using System.Text;
using Inu.Core.Bodies;

namespace Inu.Core.Tests.Bodies;

/// <summary>The awkward bodies CLAUDE.md lists, as INU's response pane is given them to show (PLAN §4.5).</summary>
public sealed class BodyPresenterTests
{
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89,
    ];

    private static BodyView Present(byte[] body, string? contentType, BodyViewOptions? options = null, long? sizeBytes = null) =>
        BodyPresenter.Present(body, sizeBytes ?? body.Length, contentType, options ?? BodyViewOptions.Default, CancellationToken.None);

    [Fact]
    public void An_empty_body_has_nothing_to_show_and_says_so()
    {
        var view = Present([], "application/json");

        Assert.Equal(BodyShape.None, view.Shape);
        Assert.Equal("", view.Text);
        Assert.Equal(["No body."], view.Notes);
    }

    [Fact]
    public void A_PNG_served_as_JSON_is_shown_as_hex_and_never_decoded()
    {
        var view = Present(Png, "application/json; charset=utf-8");

        Assert.Equal(BodyShape.Hex, view.Shape);
        Assert.False(view.HighlightJson);
        Assert.Equal(
            "00000000  89 50 4e 47 0d 0a 1a 0a  00 00 00 0d 49 48 44 52  |.PNG........IHDR|\n"
            + "00000010  00 00 00 01 00 00 00 01  08 06 00 00 00 1f 15 c4  |................|\n"
            + "00000020  89                                                |.|\n",
            view.Text);
        Assert.Equal(["Binary body, 33 B, served as application/json, shown as hex."], view.Notes);
    }

    [Fact]
    public void Gzip_sent_without_Content_Encoding_and_labelled_as_text_is_shown_as_hex()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write("{\"compressed\":true}"u8);
        }

        var view = Present(buffer.ToArray(), "text/plain; charset=utf-8");

        Assert.Equal(BodyShape.Hex, view.Shape);
        Assert.StartsWith("00000000  1f 8b 08 00", view.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_large_binary_body_shows_the_first_64_KB_as_hex_and_points_to_saving_it()
    {
        var body = new byte[1024 * 1024];
        body[100] = 1;

        var view = Present(body, "application/octet-stream");

        Assert.Equal(BodyPresenter.HexPreviewBytes / HexDump.BytesPerLine, view.Text.Count(c => c == '\n'));
        Assert.Equal(["Binary body, 1 MB, served as application/octet-stream. Showing the first 64 KB as hex; save it to a file for all of it."], view.Notes);
        Assert.False(view.CanShowMore);
    }

    [Theory]
    [InlineData("text/plain; charset=iso-8859-1")]
    [InlineData("text/plain; charset=\"ISO-8859-1\"")]
    [InlineData("text/plain; charset=latin1")]
    [InlineData("text/plain;charset=windows-1252")]
    public void Latin_1_text_decodes_and_its_label_is_read_as_windows_1252_as_browsers_do(string contentType)
    {
        byte[] body = [.. "caf"u8, 0xE9, (byte)' ', 0x80, (byte)' ', 0x93, (byte)'q', 0x94];

        var view = Present(body, contentType);

        Assert.Equal("café € “q”", view.Text);
        Assert.Empty(view.Notes);
        Assert.Equal("windows-1252", view.Charset);
    }

    [Fact]
    public void Shift_JIS_text_decodes()
    {
        var shiftJis = CodePagesEncodingProvider.Instance.GetEncoding("shift_jis")!;

        var view = Present(shiftJis.GetBytes("柴犬はかわいい"), "text/html; charset=Shift_JIS");

        Assert.Equal("柴犬はかわいい", view.Text);
        Assert.Equal("shift_jis", view.Charset);
        Assert.Empty(view.Notes);
    }

    [Fact]
    public void UTF_16_text_is_text_even_though_it_is_full_of_NUL_bytes()
    {
        var view = Present(Encoding.Unicode.GetBytes("{\"dog\":\"shiba\"}"), "application/json; charset=utf-16le");

        Assert.Equal(BodyShape.Text, view.Shape);
        Assert.Equal("{\"dog\":\"shiba\"}", view.Text);
        Assert.False(view.CanFormat, "JSON outside UTF-8 is shown as received, as the CLI does");
    }

    [Fact]
    public void A_byte_order_mark_picks_the_encoding_and_is_not_shown()
    {
        byte[] utf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("ok ✓")];
        byte[] utf8 = [0xEF, 0xBB, 0xBF, .. "ok ✓"u8];

        Assert.Equal("ok ✓", Present(utf16, "text/plain").Text);
        Assert.Equal("ok ✓", Present(utf8, "text/plain; charset=iso-8859-1").Text);
    }

    [Fact]
    public void An_unknown_charset_is_named_and_the_body_shown_as_UTF_8()
    {
        var view = Present("柴犬"u8.ToArray(), "text/plain; charset=x-made-up");

        Assert.Equal("柴犬", view.Text);
        Assert.Equal(["INU doesn't know the charset \"x-made-up\", so the body is shown as UTF-8."], view.Notes);
    }

    [Fact]
    public void Text_that_isnt_UTF_8_and_names_no_charset_says_why_characters_are_missing()
    {
        var view = Present([.. "caf"u8, 0xE9], "text/plain");

        Assert.Equal("caf�", view.Text);
        Assert.Equal(["It isn't valid UTF-8 and its Content-Type names no charset, so bytes that don't decode show as �."], view.Notes);
    }

    [Fact]
    public void JSON_is_pretty_printed_by_default_and_highlighted()
    {
        var view = Present("{\"name\":\"柴犬 🐕\",\"n\":1.0}"u8.ToArray(), "application/problem+json; charset=utf-8");

        Assert.Equal("{\n  \"name\": \"柴犬 🐕\",\n  \"n\": 1.0\n}\n", view.Text);
        Assert.True(view.IsFormatted);
        Assert.True(view.CanFormat);
        Assert.True(view.HighlightJson);
        Assert.Empty(view.Notes);
    }

    [Fact]
    public void Raw_shows_JSON_exactly_as_received()
    {
        const string body = "{\r\n\"name\" :\"柴犬 🐕\"   }";

        var view = Present(Encoding.UTF8.GetBytes(body), "application/json", new BodyViewOptions { Format = false });

        Assert.Equal(body, view.Text);
        Assert.False(view.IsFormatted);
        Assert.True(view.CanFormat);
        Assert.True(view.HighlightJson);
    }

    [Fact]
    public void JSON_that_doesnt_parse_is_shown_as_received_with_a_note()
    {
        var view = Present("{\"a\":1,}"u8.ToArray(), "application/json");

        Assert.Equal("{\"a\":1,}", view.Text);
        Assert.False(view.IsFormatted);
        Assert.Equal(["It isn't valid JSON, so it's shown as received."], view.Notes);
    }

    [Fact]
    public void JSON_that_history_cut_short_isnt_pretty_printed_and_says_why()
    {
        var view = Present("[1,2,3"u8.ToArray(), "application/json", sizeBytes: 10_000_000);

        Assert.Equal("[1,2,3", view.Text);
        Assert.Equal(["It can't be pretty-printed because history kept only part of it, so it's shown as received."], view.Notes);
    }

    [Fact]
    public void A_text_body_over_2_MB_shows_a_preview_cut_on_a_character_boundary_and_can_show_all_of_it()
    {
        // Three-byte characters, so 2 MB falls inside one; under the line cap.
        var text = string.Concat(Enumerable.Repeat("柴犬柴犬柴犬柴犬柴犬\n", 100_000));
        var body = Encoding.UTF8.GetBytes(text);

        var preview = Present(body, "text/plain");
        var full = Present(body, "text/plain", new BodyViewOptions { Full = true });

        Assert.DoesNotContain('�', preview.Text);
        Assert.True(Encoding.UTF8.GetByteCount(preview.Text) <= BodyPresenter.PreviewLimitBytes);
        Assert.True(Encoding.UTF8.GetByteCount(preview.Text) > BodyPresenter.PreviewLimitBytes - 3);
        Assert.True(preview.CanShowMore);
        Assert.Equal([$"Showing the first 2 MB of {ByteSize.Format(body.Length)}."], preview.Notes);
        Assert.Equal(text, full.Text);
        Assert.False(full.CanShowMore);
        Assert.Empty(full.Notes);
    }

    [Fact]
    public void A_Shift_JIS_preview_never_ends_in_half_a_character()
    {
        var shiftJis = CodePagesEncodingProvider.Instance.GetEncoding("shift_jis")!;
        // One single-byte character first, so the 2 MB cut lands between the two bytes of a character.
        var body = shiftJis.GetBytes("a" + string.Concat(Enumerable.Repeat(new string('犬', 99) + "\n", 12_000)));

        var view = Present(body, "text/plain; charset=shift_jis");

        Assert.True(view.CanShowMore);
        Assert.DoesNotContain('�', view.Text);
        Assert.Equal(BodyPresenter.PreviewLimitBytes - 1, shiftJis.GetByteCount(view.Text));
    }

    [Fact]
    public void A_20_MB_single_line_JSON_body_previews_pretty_printed_with_short_lines_and_highlighting()
    {
        var body = LargeJson(20 * 1024 * 1024);

        var preview = Present(body, "application/json");

        Assert.True(preview.IsFormatted);
        Assert.True(preview.CanShowMore);
        Assert.True(preview.HighlightJson);
        Assert.True(Encoding.UTF8.GetByteCount(preview.Text) <= BodyPresenter.PreviewLimitBytes);
        Assert.StartsWith("[\n  {\n    \"id\": 0,\n", preview.Text, StringComparison.Ordinal);
        Assert.True(preview.Text.Split('\n').Max(l => l.Length) < 200);
        Assert.Single(preview.Notes);
        Assert.StartsWith("Showing the first 2 MB of ", preview.Notes[0], StringComparison.Ordinal);
        Assert.EndsWith(" pretty-printed.", preview.Notes[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Load_full_on_a_20_MB_JSON_body_shows_its_first_200000_lines_pretty_printed_without_highlighting()
    {
        var body = LargeJson(20 * 1024 * 1024);

        var full = Present(body, "application/json", new BodyViewOptions { Full = true });

        Assert.True(full.IsFormatted);
        Assert.False(full.CanShowMore);
        Assert.True(full.HighlightJson, "200,000 short lines are under PLAN's 5 MB highlighting limit");
        Assert.Equal(BodyPresenter.MaxLines, full.Text.Count(c => c == '\n'));
        Assert.Matches(@"^Showing the first 200.000 lines of 2.\d{3}.\d{3}; save it to a file for all of it\.$", Assert.Single(full.Notes));
    }

    [Fact]
    public void A_body_of_more_short_lines_than_an_editor_should_hold_shows_the_first_200000()
    {
        var body = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("1\n", 300_000)));

        var preview = Present(body, "text/plain");
        var full = Present(body, "text/plain", new BodyViewOptions { Full = true });

        Assert.Equal(BodyPresenter.MaxLines, preview.Text.Count(c => c == '\n'));
        Assert.False(preview.CanShowMore, "loading more would only be cut at the same line");
        Assert.Contains("Showing the first 200", preview.Notes[^1], StringComparison.Ordinal);
        Assert.Equal(preview.Text, full.Text);
    }

    [Fact]
    public void A_body_with_exactly_the_most_lines_an_editor_takes_is_shown_whole()
    {
        var body = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("1\n", BodyPresenter.MaxLines)));

        var view = Present(body, "text/plain");

        Assert.Equal(body.Length, view.Text.Length);
        Assert.Empty(view.Notes);
    }

    [Fact]
    public void A_body_over_5_MB_shown_whole_is_not_highlighted()
    {
        // Long lines of short JSON values: over 5 MB in under 200,000 lines.
        var line = "[" + string.Join(",", Enumerable.Repeat("1", 150)) + "]";
        var body = Encoding.UTF8.GetBytes("[" + string.Join(",\n", Enumerable.Repeat(line, 20_000)) + "]");

        var full = Present(body, "application/json", new BodyViewOptions { Format = false, Full = true });

        Assert.True(full.Text.Length > BodyPresenter.HighlightLimitChars);
        Assert.False(full.HighlightJson);
        Assert.Equal(["It isn't highlighted, because it's over 5 MB."], full.Notes);
    }

    [Fact]
    public void Lines_over_the_display_limit_are_cut_with_a_marker_and_short_lines_are_left_alone()
    {
        var longLine = "[" + new string('x', 320_000) + "]";
        var body = Encoding.UTF8.GetBytes("short line\r\n" + longLine + "\nlast");

        var view = Present(body, "text/plain");

        var lines = view.Text.Split('\n');
        Assert.Equal(["short line\r", "last"], [lines[0], lines[2]]);
        Assert.Equal(longLine[..BodyPresenter.LongLineLimitChars] + $" … [{longLine.Length - BodyPresenter.LongLineLimitChars:N0} more characters on this line]", lines[1]);
        Assert.Contains("cut short here", view.Notes[0], StringComparison.Ordinal);
        Assert.Contains("the body itself arrived whole", view.Notes[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_string_in_pretty_printed_JSON_is_cut_and_the_body_is_not_highlighted()
    {
        var body = Encoding.UTF8.GetBytes("{\"blob\":\"" + new string('A', 50_000) + "\"}");

        var view = Present(body, "application/json");

        Assert.True(view.IsFormatted);
        Assert.False(view.HighlightJson);
        Assert.StartsWith("{\n  \"blob\": \"AAAA", view.Text, StringComparison.Ordinal);
        Assert.Contains("more characters on this line]", view.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Cutting_a_long_line_never_splits_a_surrogate_pair()
    {
        var line = new string('a', BodyPresenter.LongLineLimitChars - 1) + "🐕" + new string('b', 10);

        var view = Present(Encoding.UTF8.GetBytes(line), "text/plain");

        Assert.StartsWith(new string('a', BodyPresenter.LongLineLimitChars - 1) + " … [", view.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_superseded_view_stops_when_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            BodyPresenter.Present(LargeJson(4 * 1024 * 1024), 4 * 1024 * 1024, "application/json", BodyViewOptions.Default, cancelled.Token));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(20 * 1024 * 1024, "20 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3 GB")]
    public void Sizes_read_as_people_say_them(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSize.Format(bytes).Replace(',', '.'));
    }

    /// <summary>Minified JSON on one line, about <paramref name="bytes"/> long: an array of small objects.</summary>
    internal static byte[] LargeJson(int bytes)
    {
        var json = new StringBuilder(bytes + 200).Append('[');
        for (var i = 0; json.Length < bytes; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            json.Append("{\"id\":").Append(i).Append(",\"name\":\"shiba ").Append(i).Append("\",\"tags\":[\"good\",\"dog\"],\"weight\":10.5,\"adopted\":null}");
        }

        return Encoding.UTF8.GetBytes(json.Append(']').ToString());
    }
}
