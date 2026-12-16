using System.IO.Compression;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Bodies;
using Inu.Core.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// The awkward bodies CLAUDE.md lists, sent over loopback and shown in the response pane (M5).
/// Core's BodyPresenterTests cover every rule; these check the pane applies them, and its actions.
/// </summary>
public sealed class ResponsePaneTests(ServerFixture fixture)
{
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
    ];

    [Theory]
    [InlineData(200, "OK")]
    [InlineData(204, "No Content")]
    [InlineData(304, "Not Modified")]
    public void An_empty_body_says_so_and_is_not_an_error(int status, string reason)
    {
        var snapshot = Snapshot([], status: status, reason: reason);

        var view = ResponseViewModel.Present(snapshot);

        Assert.Equal(BodyShape.None, view.Shape);
        Assert.Equal(["No body."], view.Notes);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal($"HTTP/1.1 {status} {reason}", snapshot.StatusText);
    }

    [AvaloniaTheory]
    [InlineData(200)]
    [InlineData(204)]
    [InlineData(304)]
    public async Task A_0_byte_body_a_204_and_a_304_each_render_without_error(int status)
    {
        var path = $"/pane-empty-{status}";
        fixture.Server.Route(path, context =>
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        });
        var (window, tab) = await SendInWindowAsync(path);

        Assert.NotEqual(StatusKind.Failed, tab.Response!.Kind);
        Assert.False(tab.Response.HasError);
        Assert.False(tab.Response.HasBody);
        Assert.Equal("No body.", tab.Response.BodyNotice);
        Assert.False(tab.Response.CanSave);
        Assert.Equal("No body.", window.Named<TextBlock>("BodyNotice").Text);
        Assert.False(window.Named<TextEditor>("ResponseBody").IsVisible);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_PNG_served_as_JSON_shows_as_hex_and_saves_byte_for_byte()
    {
        fixture.Server.RouteBytes("/pane-png", Png, ("Content-Type", "application/json"));
        var saved = Path.Combine(NewDirectory(), "picked.png");
        var picker = new FakeSaveFilePicker(saved);
        var (window, tab) = await SendInWindowAsync("/pane-png", picker);
        var response = tab.Response!;

        Assert.StartsWith("00000000  89 50 4e 47 0d 0a 1a 0a  00 00 00 0d 49 48 44 52  |.PNG........IHDR|\n", response.Body!.Text, StringComparison.Ordinal);
        Assert.Equal("Binary body, 32 B, served as application/json, shown as hex.", response.BodyNotice);
        Assert.False(response.HighlightJson);
        Assert.False(response.CanFormat);
        Assert.False(window.Named<Button>("PrettyButton").IsEffectivelyVisible);

        await response.SaveBodyCommand.ExecuteAsync(null);

        Assert.Equal("pane-png.json", picker.Suggested);
        Assert.Equal(Png, await File.ReadAllBytesAsync(saved, Token));
        Assert.Equal("Saved 32 B to picked.png.", response.SaveMessage);
        Frames.Keep(window.CaptureRenderedFrame(), "response-hex");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Gzip_sent_without_Content_Encoding_and_labelled_as_text_shows_as_hex()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write("{\"compressed\":true}"u8);
        }

        fixture.Server.RouteBytes("/pane-gzip", buffer.ToArray(), ("Content-Type", "text/plain; charset=utf-8"));
        var (window, tab) = await SendInWindowAsync("/pane-gzip");

        Assert.StartsWith("00000000  1f 8b 08 00", tab.Response!.Body!.Text, StringComparison.Ordinal);
        Assert.StartsWith("Binary body, ", tab.Response.BodyNotice, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task JSON_is_pretty_printed_and_highlighted_and_Raw_shows_it_exactly_as_received()
    {
        const string body = "{\"name\":\"柴犬 🐕\",\"n\":1.0}";
        fixture.Server.RouteBytes("/pane-json", Encoding.UTF8.GetBytes(body), ("Content-Type", "application/json"));
        var (window, tab) = await SendInWindowAsync("/pane-json");
        var response = tab.Response!;

        Assert.Equal("{\n  \"name\": \"柴犬 🐕\",\n  \"n\": 1.0\n}\n", response.Body!.Text);
        Assert.True(response.HighlightJson);
        Assert.True(response.IsPretty);
        Assert.Contains("selected", window.Named<Button>("PrettyButton").Classes);
        Assert.Equal("utf-8", response.Charset);

        await response.ShowRawCommand.ExecuteAsync(null);
        window.UpdateLayout();

        Assert.Equal(body, response.Body!.Text);
        Assert.True(response.IsRaw);
        Assert.Contains("selected", window.Named<Button>("RawButton").Classes);
        Assert.DoesNotContain("selected", window.Named<Button>("PrettyButton").Classes);
        Assert.Same(response.Body, window.Named<TextEditor>("ResponseBody").Document);

        await response.ShowPrettyCommand.ExecuteAsync(null);
        Assert.StartsWith("{\n  \"name\"", response.Body!.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_tab_keeps_showing_raw_for_its_next_response()
    {
        fixture.Server.RouteBytes("/pane-raw-again", "{\"a\":1}"u8.ToArray(), ("Content-Type", "application/json"));
        var (window, tab) = await SendInWindowAsync("/pane-raw-again");
        await tab.Response!.ShowRawCommand.ExecuteAsync(null);

        await tab.SendAsync();

        Assert.True(tab.Response!.IsRaw);
        Assert.Equal("{\"a\":1}", tab.Response.Body!.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_large_body_shows_a_preview_and_Load_full_shows_all_of_it()
    {
        var body = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("柴犬 line, long enough to pass 2 MB\n", 150_000)));
        fixture.Server.RouteBytes("/pane-large", body, ("Content-Type", "text/plain; charset=utf-8"));
        var (window, tab) = await SendInWindowAsync("/pane-large");
        var response = tab.Response!;

        Assert.True(response.CanShowMore);
        Assert.True(window.Named<Button>("LoadFullButton").IsEffectivelyVisible);
        Assert.StartsWith("Showing the first 2 MB of", response.BodyNotice, StringComparison.Ordinal);
        Assert.True(response.Body!.TextLength < body.Length);

        await response.LoadFullCommand.ExecuteAsync(null);
        Assert.True(response.IsLoadingRest, "the first lines are on screen while the rest is still going in");
        await response.LoadingRest;
        window.UpdateLayout();

        Assert.False(response.CanShowMore);
        Assert.False(response.IsLoadingRest);
        Assert.False(response.IsWorking);
        Assert.False(window.Named<Button>("LoadFullButton").IsEffectivelyVisible);
        Assert.Null(response.BodyNotice);
        Assert.Equal(150_000 + 1, response.Body!.LineCount);
        Assert.Equal(Encoding.UTF8.GetString(body), response.Body.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_a_tab_stops_loading_the_rest_of_its_body()
    {
        var body = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("柴犬 line, long enough to pass 2 MB\n", 150_000)));
        fixture.Server.RouteBytes("/pane-close-while-loading", body, ("Content-Type", "text/plain; charset=utf-8"));
        var (window, tab) = await SendInWindowAsync("/pane-close-while-loading");
        var response = tab.Response!;
        await response.LoadFullCommand.ExecuteAsync(null);
        Assert.True(response.IsLoadingRest);
        var linesWhenClosed = response.Body!.LineCount;

        ((MainWindowViewModel)window.DataContext!).CloseTabCommand.Execute(tab);
        await response.LoadingRest.WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.True(response.Body.LineCount < 150_000, $"it went on to {response.Body.LineCount} lines after closing at {linesWhenClosed}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("text/plain; charset=iso-8859-1", "windows-1252")]
    [InlineData("text/html; charset=Shift_JIS", "shift_jis")]
    public async Task Text_in_another_charset_is_decoded_with_it(string contentType, string charset)
    {
        var encoding = BodyCharset.Resolve(contentType, []).Encoding;
        var text = charset == "shift_jis" ? "柴犬はかわいい" : "café “quoted” €5";
        var path = "/pane-charset-" + charset;
        fixture.Server.RouteBytes(path, encoding.GetBytes(text), ("Content-Type", contentType));
        var (window, tab) = await SendInWindowAsync(path);

        Assert.Equal(text, tab.Response!.Body!.Text);
        Assert.Equal(charset, tab.Response.Charset);
        Assert.Equal(charset, window.Named<TextBlock>("BodyCharset").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Cancelling_the_save_dialog_saves_nothing_and_says_nothing()
    {
        fixture.Server.RouteBytes("/pane-cancel-save", "hello"u8.ToArray(), ("Content-Type", "text/plain"));
        var picker = new FakeSaveFilePicker(null);
        var (window, tab) = await SendInWindowAsync("/pane-cancel-save", picker);

        await tab.Response!.SaveBodyCommand.ExecuteAsync(null);

        Assert.Equal("pane-cancel-save.txt", picker.Suggested);
        Assert.Null(tab.Response.SaveMessage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_save_that_fails_says_why_and_what_to_do()
    {
        fixture.Server.RouteBytes("/pane-bad-save", "hello"u8.ToArray(), ("Content-Type", "text/plain"));
        var picker = new FakeSaveFilePicker(Path.Combine(NewDirectory(), "file.txt"), failWrite: true);
        var (window, tab) = await SendInWindowAsync("/pane-bad-save", picker);

        await tab.Response!.SaveBodyCommand.ExecuteAsync(null);

        Assert.Equal("Couldn't save the body to file.txt: The disk is full. Check there's space and you can write there, then try again.", tab.Response.SaveMessage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_saved_body_is_the_decoded_body_exactly_even_when_shown_pretty_printed()
    {
        var json = "{\"z\":  [1,2],\r\n\"a\":\"\\u00e9\"}"u8.ToArray();
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            await gzip.WriteAsync(json, Token);
        }

        fixture.Server.RouteBytes("/pane-save-json", compressed.ToArray(), ("Content-Type", "application/json"), ("Content-Encoding", "gzip"), ("Content-Disposition", "attachment; filename=\"data.json\""));
        var saved = Path.Combine(NewDirectory(), "data.json");
        var picker = new FakeSaveFilePicker(saved);
        var (window, tab) = await SendInWindowAsync("/pane-save-json", picker);
        Assert.True(tab.Response!.IsPretty);

        await tab.Response.SaveBodyCommand.ExecuteAsync(null);

        Assert.Equal("data.json", picker.Suggested);
        Assert.Equal(json, await File.ReadAllBytesAsync(saved, Token));
        window.Close();
    }

    [Fact]
    public void A_decoded_body_reports_both_sizes()
    {
        var snapshot = Snapshot("hello"u8.ToArray(), "text/plain");
        var decoded = ResponseSnapshot.From(new SendResult(
            SendOutcome.Completed,
            [new Exchange(new RequestSpec("GET", "http://x/", []), default, new ReceivedResponse
            {
                HttpVersion = "HTTP/1.1",
                StatusCode = 200,
                ReasonPhrase = "OK",
                Headers = [],
                Body = MessageBody.FromBytes(new byte[2048]),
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
        Assert.Equal(" {\n  \"a\": 1\n}\n", response.Body.Text);
        Assert.True(response.HighlightJson);
    }

    [AvaloniaFact]
    public async Task Choosing_raw_then_pretty_quickly_ends_on_pretty()
    {
        var body = BodyPresenterLargeJson(6 * 1024 * 1024);
        var response = await ResponseViewModel.CreateAsync(Snapshot(body, "application/json"), CancellationToken.None);

        var raw = response.ShowRawCommand.ExecuteAsync(null);
        var pretty = response.ShowPrettyCommand.ExecuteAsync(null);
        await Task.WhenAll(raw, pretty);
        await response.LoadingRest;

        Assert.True(response.IsPretty);
        Assert.False(response.IsWorking);
        Assert.StartsWith("[\n  {", response.Body!.Text, StringComparison.Ordinal);
    }

    /// <summary>A window showing the response to a GET of <paramref name="path"/> on the loopback server.</summary>
    private async Task<(Window Window, RequestTabViewModel Tab)> SendInWindowAsync(string path, ISaveFilePicker? picker = null)
    {
        var services = Services() with { SaveFiles = picker };
        var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 800 };
        window.Show();
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url(path);
        await tab.SendAsync();
        window.UpdateLayout();
        window.Closed += (_, _) => UiWork.Start(() => vm.DisposeAsync().AsTask());
        return (window, tab);
    }

    internal static byte[] BodyPresenterLargeJson(int bytes)
    {
        var json = new StringBuilder(bytes + 200).Append('[');
        for (var i = 0; json.Length < bytes; i++)
        {
            json.Append(i > 0 ? "," : "").Append("{\"id\":").Append(i).Append(",\"name\":\"shiba ").Append(i).Append("\",\"tags\":[\"good\",\"dog\"]}");
        }

        return Encoding.UTF8.GetBytes(json.Append(']').ToString());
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
                Body = MessageBody.FromBytes(body),
                EncodedSizeBytes = body.Length,
            }, new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(3)), null)],
            null));
    }
}

/// <summary>Answers the save dialog with a file (or "cancelled", for <c>null</c>), and remembers the name it suggested.</summary>
internal sealed class FakeSaveFilePicker(string? path, bool failWrite = false) : ISaveFilePicker
{
    public string? Suggested { get; private set; }

    public Task<SaveTarget?> PickAsync(string suggestedName)
    {
        Suggested = suggestedName;
        if (path is null)
        {
            return Task.FromResult<SaveTarget?>(null);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Stream stream = failWrite ? new FullDiskStream() : File.Create(path);
        return Task.FromResult<SaveTarget?>(new SaveTarget(stream, Path.GetFileName(path)));
    }

    private sealed class FullDiskStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("The disk is full."));
    }
}
