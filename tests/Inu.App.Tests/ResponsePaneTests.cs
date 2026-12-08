using System.IO.Compression;
using System.Text;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.Http;

namespace Inu.App.Tests;

/// <summary>The awkward bodies CLAUDE.md lists, as the response pane presents them.</summary>
public sealed class ResponsePaneTests
{
    [Theory]
    [InlineData(200, "OK")]
    [InlineData(204, "No Content")]
    [InlineData(304, "Not Modified")]
    public void An_empty_body_says_so_and_is_not_an_error(int status, string reason)
    {
        var snapshot = Snapshot([], status: status, reason: reason);

        var (text, notice, _) = ResponseViewModel.Present(snapshot);

        Assert.Null(text);
        Assert.Equal("No body.", notice);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal($"HTTP/1.1 {status} {reason}", snapshot.StatusText);
    }

    [Fact]
    public void A_PNG_served_as_JSON_is_called_binary_and_never_decoded()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];

        var (text, notice, json) = ResponseViewModel.Present(Snapshot(png, "application/json"));

        Assert.Null(text);
        Assert.False(json);
        Assert.Equal("Binary body, 16 B. It isn't shown as text.", notice);
    }

    [Fact]
    public void Gzip_bytes_sent_without_Content_Encoding_and_labelled_as_text_are_called_binary()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write("{\"compressed\":true}"u8);
        }

        var (text, notice, _) = ResponseViewModel.Present(Snapshot(buffer.ToArray(), "text/plain"));

        Assert.Null(text);
        Assert.StartsWith("Binary body, ", notice, StringComparison.Ordinal);
    }

    [Fact]
    public void JSON_is_highlighted_and_shown_exactly_as_received()
    {
        const string body = "{\r\n  \"name\": \"柴犬 🐕\"\r\n}";

        var (text, notice, json) = ResponseViewModel.Present(Snapshot(Encoding.UTF8.GetBytes(body), "application/problem+json; charset=utf-8"));

        Assert.Equal(body, text);
        Assert.Null(notice);
        Assert.True(json);
    }

    [Fact]
    public void Latin1_text_is_shown_without_failing()
    {
        var (text, _, json) = ResponseViewModel.Present(Snapshot(Encoding.Latin1.GetBytes("café"), "text/plain; charset=iso-8859-1"));

        // Charsets other than UTF-8 are M5's; until then the bytes that aren't UTF-8 show as U+FFFD.
        Assert.Equal("caf�", text);
        Assert.False(json);
    }

    [Fact]
    public void A_body_over_2_MB_shows_a_preview_cut_on_a_character_boundary()
    {
        // Three-byte characters, so 2 MB falls inside one.
        var body = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("柴犬\n", 300_000)));

        var (text, notice, _) = ResponseViewModel.Present(Snapshot(body, "text/plain"));

        Assert.NotNull(text);
        Assert.DoesNotContain('�', text);
        Assert.True(Encoding.UTF8.GetByteCount(text) <= ResponseViewModel.PreviewLimitBytes);
        Assert.Equal($"Showing the first 2 MB of {ResponseViewModel.FormatBytes(body.Length)}.", notice);
    }

    [Fact]
    public void Lines_over_the_display_limit_are_cut_with_a_marker_and_short_lines_are_left_alone()
    {
        var longLine = "[" + new string('x', 320_000) + "]";
        var body = Encoding.UTF8.GetBytes("short line\r\n" + longLine + "\nlast");

        var (text, notice, json) = ResponseViewModel.Present(Snapshot(body, "application/json"));

        var lines = text!.Split('\n');
        Assert.Equal(["short line\r", "last"], [lines[0], lines[2]]);
        Assert.Equal(longLine[..ResponseViewModel.LongLineLimitChars] + $" … [{longLine.Length - ResponseViewModel.LongLineLimitChars:N0} more characters on this line]", lines[1]);
        Assert.False(json);
        Assert.Contains("cut short here", notice, StringComparison.Ordinal);
        Assert.Contains("the body itself arrived whole", notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Cutting_a_long_line_never_splits_a_surrogate_pair()
    {
        var line = new string('a', ResponseViewModel.LongLineLimitChars - 1) + "🐕" + new string('b', 10);

        var (text, _, _) = ResponseViewModel.Present(Snapshot(Encoding.UTF8.GetBytes(line), "text/plain"));

        Assert.StartsWith(new string('a', ResponseViewModel.LongLineLimitChars - 1) + " … [", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_decoded_body_reports_both_sizes()
    {
        var snapshot = Snapshot("hello"u8.ToArray(), "text/plain") with { };
        var decoded = ResponseSnapshot.From(new SendResult(
            SendOutcome.Completed,
            [new Exchange(new RequestSpec("GET", "http://x/", []), default, new ReceivedResponse
            {
                HttpVersion = "HTTP/1.1",
                StatusCode = 200,
                ReasonPhrase = "OK",
                Headers = [],
                Body = new byte[2048],
                EncodedSizeBytes = 40,
                Decoding = ContentDecoding.Decoded,
            }, new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(3)), null)],
            null));

        Assert.Equal("2 KB (40 B on the wire)", decoded.SizeText);
        Assert.Equal("5 B", snapshot.SizeText);
    }

    [AvaloniaFact]
    public async Task The_document_is_built_off_the_UI_thread_and_handed_to_it()
    {
        var response = await ResponseViewModel.CreateAsync(Snapshot("{\"a\":1}"u8.ToArray(), "application/json"), CancellationToken.None);

        // Throws if the document still belonged to the thread that built it.
        response.Body!.Insert(0, " ");
        Assert.Equal(" {\"a\":1}", response.Body.Text);
        Assert.Equal("Json", response.BodyHighlighting?.Name);
    }

    private static ResponseSnapshot Snapshot(byte[] body, string? contentType = null, int status = 200, string reason = "OK")
    {
        List<HttpHeader> headers = contentType is null ? [] : [new("Content-Type", contentType)];
        return ResponseSnapshot.From(new SendResult(
            SendOutcome.Completed,
            [new Exchange(new RequestSpec("GET", "http://x/", []), default, new ReceivedResponse
            {
                HttpVersion = "HTTP/1.1",
                StatusCode = status,
                ReasonPhrase = reason,
                Headers = headers,
                Body = body,
                EncodedSizeBytes = body.Length,
            }, new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(3)), null)],
            null));
    }
}
