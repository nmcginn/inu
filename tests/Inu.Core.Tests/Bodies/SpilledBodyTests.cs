using System.Text;
using Inu.Core.Bodies;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Bodies;

/// <summary>
/// A body the engine spilled to a temporary file (decision 69) looks exactly as it would from
/// memory, though it is read a chunk at a time (decision 71): every awkward case that can fall on a
/// chunk boundary is here, and "Load full" shows at most 8 MB of it.
/// </summary>
public sealed class SpilledBodyTests : IDisposable
{
    private readonly string _directory = Path.Join(Path.GetTempPath(), "inu-spilled-body-tests", Guid.NewGuid().ToString("N"));
    private readonly List<MessageBody> _bodies = [];

    public void Dispose()
    {
        foreach (var body in _bodies)
        {
            body.Dispose();
        }

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    public static TheoryData<string> Bodies => [.. Samples.Keys];

    /// <summary>The cases, each built so something awkward lands on or across a 256 KB chunk boundary.</summary>
    private static readonly Dictionary<string, (string? ContentType, Func<byte[]> Make)> Samples = new()
    {
        ["20 MB single-line JSON"] = ("application/json", () => BodyPresenterTests.LargeJson(20 * 1024 * 1024)),
        ["JSON whose three-byte characters straddle chunk boundaries"] = ("application/json", () => Utf8("[" + string.Join(",", Enumerable.Repeat("\"柴犬は良い犬\"", 120_000)) + "]")),
        ["JSON with a four-byte character on a boundary"] = ("application/json", () => Utf8("[\"" + new string('a', (256 * 1024) - 3) + "🐕" + new string('b', 300_000) + "\"]")),
        ["JSON with numbers across boundaries"] = ("application/json", () => Utf8("[" + string.Join(",", Enumerable.Range(0, 200_000).Select(i => (1_000_003L * i).ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]")),
        ["JSON with one string longer than a chunk"] = ("application/json", () => Utf8("{\"blob\":\"" + new string('x', 700_000) + "\",\"after\":true}")),
        ["JSON with a byte order mark"] = ("application/json", () => [.. "﻿"u8.ToArray(), .. Utf8("{\"a\":" + string.Join(",", Enumerable.Repeat("[1,2,3]", 1)) + "}")]),
        ["JSON with invalid UTF-8 past the first chunk"] = ("application/json", () => [.. Utf8("[\"" + new string('a', 400_000)), 0xC3, 0x28, .. Utf8("\"]")]),
        ["JSON with a stray comma past the first chunk"] = ("application/json", () => Utf8("[" + string.Join(",", Enumerable.Repeat("1", 300_000)) + ",]")),
        ["JSON followed by a second value"] = ("application/json", () => Utf8("{\"a\":\"" + new string('a', 600_000) + "\"} {}")),
        ["JSON cut off mid-string"] = ("application/json", () => Utf8("{\"a\":\"" + new string('a', 600_000))),
        ["Three-byte text over 2 MB"] = ("text/plain", () => Utf8(string.Concat(Enumerable.Repeat("柴犬柴犬柴犬柴犬柴犬\n", 100_000)))),
        ["Shift_JIS text over 2 MB"] = ("text/plain; charset=shift_jis", () => CodePagesEncodingProvider.Instance.GetEncoding("shift_jis")!.GetBytes("a" + string.Concat(Enumerable.Repeat(new string('犬', 99) + "\n", 12_000)))),
        ["More short lines than an editor takes"] = ("text/plain", () => Utf8(string.Concat(Enumerable.Repeat("1\n", 300_000)))),
        ["A 3 MB single line"] = ("text/plain", () => Utf8(new string('z', 3 * 1024 * 1024))),
        ["Latin-1 text"] = ("text/plain; charset=iso-8859-1", () => Encoding.Latin1.GetBytes(string.Concat(Enumerable.Repeat("café crème brûlée\n", 50_000)))),
        ["Binary with its first NUL past 1 MB"] = ("application/octet-stream", () => [.. new byte[1024 * 1024].Select(_ => (byte)'a'), 0, 1, 2]),
        ["UTF-16 text with a byte order mark"] = ("text/plain; charset=utf-16", () => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(string.Concat(Enumerable.Repeat("犬 dog\n", 200_000)))]),
    };

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task A_body_in_a_file_is_presented_exactly_as_from_memory(string name)
    {
        var (contentType, make) = Samples[name];
        var bytes = make();
        var file = await InFileAsync(bytes);

        foreach (var options in new[]
        {
            BodyViewOptions.Default,
            BodyViewOptions.Default with { Full = true },
            BodyViewOptions.Default with { Format = false },
            BodyViewOptions.Default with { Format = false, Full = true },
        })
        {
            var fromMemory = BodyPresenter.Present(bytes, bytes.Length, contentType, options, CancellationToken.None);
            var fromFile = BodyPresenter.Present(file, bytes.Length, contentType, options, CancellationToken.None);

            Assert.Equal(fromMemory.Shape, fromFile.Shape);
            Assert.Equal(fromMemory.Notes, fromFile.Notes);
            Assert.Equal(fromMemory.IsFormatted, fromFile.IsFormatted);
            Assert.Equal(fromMemory.HighlightJson, fromFile.HighlightJson);
            Assert.Equal(fromMemory.CanShowMore, fromFile.CanShowMore);
            Assert.Equal(fromMemory.Charset, fromFile.Charset);
            Assert.True(fromMemory.Text == fromFile.Text, $"{name}, {options}: the text differs");
        }
    }

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task A_body_in_a_file_formats_as_JSON_exactly_as_from_memory_or_not_at_all(string name)
    {
        var bytes = Samples[name].Make();
        var file = await InFileAsync(bytes);
        var colors = new JsonColors("<k>"u8.ToArray(), "<s>"u8.ToArray(), "<n>"u8.ToArray(), "</>"u8.ToArray());

        var valid = JsonFormatter.TryFormat(bytes, colors, out var expected, TestContext.Current.CancellationToken);
        using var written = new MemoryStream();
        var wrote = JsonFormatter.TryWrite(file, colors, written, TestContext.Current.CancellationToken);
        var formatted = JsonFormatter.Format(file, JsonFormatLimits.None, CancellationToken.None);

        Assert.Equal(valid, wrote);
        Assert.Equal(valid, formatted.Valid);
        if (valid)
        {
            Assert.True(expected.WrittenSpan.SequenceEqual(written.ToArray()), $"{name}: the written form differs");
            Assert.True(JsonFormatter.Format(bytes, JsonFormatLimits.None, CancellationToken.None).Output.Span.SequenceEqual(formatted.Output.Span));
        }
        else
        {
            Assert.Equal(0, written.Length);
        }
    }

    [Fact]
    public async Task Load_full_on_a_body_in_a_file_shows_at_most_its_first_8_MB_and_says_to_save_the_rest()
    {
        // 30 MB of lines under the 1,000-character cut and fewer than the line cap.
        var line = new string('w', 199) + "\n";
        var bytes = Utf8(string.Concat(Enumerable.Repeat(line, 150_000)));
        var file = await InFileAsync(bytes);

        var full = BodyPresenter.Present(file, bytes.Length, "text/plain", BodyViewOptions.Default with { Full = true }, CancellationToken.None);

        Assert.Equal(BodyPresenter.FullLimitBytes, full.Text.Length);
        Assert.False(full.CanShowMore);
        Assert.Equal($"Showing the first 8 MB of {ByteSize.Format(bytes.Length)}; save it to a file for all of it.", full.Notes[^1]);
    }

    [Fact]
    public async Task Load_full_on_pretty_printed_JSON_in_a_file_stops_at_8_MB_of_the_pretty_form()
    {
        var bytes = Utf8("[" + string.Join(",", Enumerable.Repeat("\"" + new string('j', 300) + "\"", 40_000)) + "]");
        var file = await InFileAsync(bytes);

        var full = BodyPresenter.Present(file, bytes.Length, "application/json", BodyViewOptions.Default with { Full = true }, CancellationToken.None);

        Assert.True(full.IsFormatted);
        Assert.True(Encoding.UTF8.GetByteCount(full.Text) <= BodyPresenter.FullLimitBytes);
        var note = Assert.Single(full.Notes, n => n.StartsWith("Showing the first 8 MB of ", StringComparison.Ordinal));
        Assert.EndsWith(" pretty-printed; save it to a file for all of it.", note, StringComparison.Ordinal);
        Assert.Equal("It isn't highlighted, because it's over 5 MB.", full.Notes[^1]);
    }

    [Fact]
    public async Task A_JSON_value_over_8_MB_in_a_file_is_shown_as_received_and_says_why()
    {
        var bytes = Utf8("{\"huge\":\"" + new string('h', (9 * 1024 * 1024)) + "\"}");
        var file = await InFileAsync(bytes);

        var view = BodyPresenter.Present(file, bytes.Length, "application/json", BodyViewOptions.Default, CancellationToken.None);
        using var written = new MemoryStream();

        Assert.False(view.IsFormatted);
        Assert.Contains("It has a single value over 8 MB, so it's shown as received.", view.Notes);
        Assert.StartsWith("{\"huge\":\"hhh", view.Text, StringComparison.Ordinal);
        Assert.False(JsonFormatter.TryWrite(file, colors: null, written, TestContext.Current.CancellationToken));
        Assert.Equal(0, written.Length);
    }

    [Fact]
    public async Task The_binary_test_reads_a_body_in_a_file_until_it_finds_a_NUL()
    {
        var text = await InFileAsync(Utf8(new string('t', 3 * 1024 * 1024)));
        var nulAtTheEnd = await InFileAsync([.. Utf8(new string('t', 3 * 1024 * 1024)), 0]);

        Assert.False(MediaTypes.IsBinary(text, CancellationToken.None));
        Assert.True(MediaTypes.IsBinary(nulAtTheEnd, CancellationToken.None));
    }

    [Fact]
    public async Task Formatting_a_body_in_a_file_stops_when_cancelled()
    {
        var bytes = BodyPresenterTests.LargeJson(5 * 1024 * 1024);
        var file = await InFileAsync(bytes);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        Assert.ThrowsAny<OperationCanceledException>(() => BodyPresenter.Present(file, bytes.Length, "application/json", BodyViewOptions.Default, cancel.Token));
    }

    private async ValueTask<MessageBody> InFileAsync(byte[] bytes)
    {
        var body = await SpilledBody.OfAsync(bytes, _directory);
        _bodies.Add(body);
        return body;
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
