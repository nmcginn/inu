using System.Globalization;
using System.Text;
using Inu.Core.Http;

namespace Inu.Core.Bodies;

/// <summary>How a body is shown: not at all, as text, or as a hex dump.</summary>
public enum BodyShape
{
    /// <summary>A 0-byte body (a 204, a 304, or an empty 200).</summary>
    None,

    Text,

    /// <summary>A binary body: never decoded as text (PLAN §4.5).</summary>
    Hex,
}

/// <summary>What the user asked to see.</summary>
public sealed record BodyViewOptions
{
    public static BodyViewOptions Default { get; } = new();

    /// <summary>Pretty-print a JSON body. Off shows the text exactly as received ("Raw").</summary>
    public bool Format { get; init; } = true;

    /// <summary>Show all of a body over <see cref="BodyPresenter.PreviewLimitBytes"/>, not a preview ("Load full").</summary>
    public bool Full { get; init; }
}

/// <summary>A body ready to put in an editor, and what to tell the user about it.</summary>
public sealed record BodyView
{
    public required BodyShape Shape { get; init; }

    /// <summary>The text to show; empty when <see cref="Shape"/> is <see cref="BodyShape.None"/>.</summary>
    public string Text { get; init; } = "";

    /// <summary>Sentences saying why the text isn't the whole body exactly as received, in the order they apply.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Highlight <see cref="Text"/> as JSON.</summary>
    public bool HighlightJson { get; init; }

    /// <summary>A JSON media type in UTF-8: the Pretty/Raw choice applies to this body.</summary>
    public bool CanFormat { get; init; }

    /// <summary><see cref="Text"/> is the pretty-printed form.</summary>
    public bool IsFormatted { get; init; }

    /// <summary><see cref="Text"/> is a preview, and asking for <see cref="BodyViewOptions.Full"/> shows the rest.</summary>
    public bool CanShowMore { get; init; }

    /// <summary>The encoding the text was decoded with, for a text body.</summary>
    public string? Charset { get; init; }
}

/// <summary>
/// Turns a body into what the response pane shows (PLAN §4.5): decoded in its charset, pretty-printed
/// when it is JSON, cut to a preview above 2 MB, lines too long to lay out cut short, and a binary body
/// as hex. Pure and synchronous, for a front end to run off its UI thread; the GUI and the benchmarks
/// both call it.
/// </summary>
public static class BodyPresenter
{
    /// <summary>PLAN §4.5: above 2 MB the editor shows a preview, with a "load full" action.</summary>
    public const int PreviewLimitBytes = 2 * 1024 * 1024;

    /// <summary>
    /// The most of any one line shown, with a marker for the rest (decisions 61 and 68). AvaloniaEdit
    /// lays out every visible line whole, at about half a microsecond a character: a screen of
    /// 60 lines cut at 4,000 characters took over 100 ms, and at 1,000 about 40 ms. Pretty-printed
    /// JSON with long string values puts a long line on every row, so the cut is per screen, not per
    /// body. A body with a line cut isn't highlighted.
    /// </summary>
    public const int LongLineLimitChars = 1_000;

    /// <summary>
    /// The most lines put in the editor, preview or full (decision 68). AvaloniaEdit keeps two tree
    /// nodes per line, about 120 bytes, and the UI thread takes them in at about 3 µs a line. At
    /// 500,000 lines the collections that promote those nodes held the UI thread for 60 to 130 ms;
    /// at 200,000 the 20 MB stall test stays under 50 ms. All 2.9 million lines of a 20 MB body
    /// pretty-printed would hold over 350 MB.
    /// </summary>
    public const int MaxLines = 200_000;

    /// <summary>PLAN §4.5: syntax highlighting is off above 5 MB.</summary>
    public const int HighlightLimitChars = 5 * 1024 * 1024;

    /// <summary>How much of a binary body the hex view shows; saving to a file gets the rest.</summary>
    public const int HexPreviewBytes = 64 * 1024;

    /// <summary>
    /// The most of a body (or of its pretty-printed form) "Load full" shows: 8 MB, the spill
    /// threshold, so showing a body that arrived in a temporary file never reads more of it into
    /// memory than the engine held (decision 71). Beyond it the note says to save it to a file.
    /// </summary>
    public const int FullLimitBytes = SpillSettings.DefaultThresholdBytes;

    /// <param name="body">The bytes there are: all of the body, or what history kept of it.</param>
    /// <param name="sizeBytes">The body's size as received, which is larger than <paramref name="body"/> when history cut it.</param>
    /// <param name="contentType">The response's <c>Content-Type</c>, which names the charset and says whether it is JSON.</param>
    /// <param name="options">Pretty or raw, preview or full.</param>
    /// <param name="cancellationToken">Checked between steps and while formatting, so a superseded view stops early.</param>
    public static BodyView Present(ReadOnlyMemory<byte> body, long sizeBytes, string? contentType, BodyViewOptions options, CancellationToken cancellationToken) =>
        Present(MessageBody.FromBytes(body), sizeBytes, contentType, options, cancellationToken);

    /// <inheritdoc cref="Present(ReadOnlyMemory{byte}, long, string?, BodyViewOptions, CancellationToken)"/>
    /// <remarks>
    /// A body in a file is read a part at a time: the first 2 MB, the lines counted in chunks, and at
    /// most <see cref="FullLimitBytes"/> of it for "Load full" (decision 71).
    /// </remarks>
    public static BodyView Present(MessageBody body, long sizeBytes, string? contentType, BodyViewOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(options);
        if (body.IsEmpty)
        {
            return new BodyView { Shape = BodyShape.None, Notes = [sizeBytes > 0 ? "History kept none of this body." : "No body."] };
        }

        var head = body.ReadPrefix(PreviewLimitBytes);
        var charset = BodyCharset.Resolve(contentType, head.Span);

        // curl's binary test, as the CLI uses it, over what a preview would show. UTF-16 and UTF-32
        // text is full of NUL bytes, so a body that says it is one of those is text.
        if (!charset.IsWide && MediaTypes.IsBinary(head.Span))
        {
            return Hex(head.Span, body.Length, sizeBytes, contentType);
        }

        var notes = new List<string>();
        if (charset.Note is { } charsetNote)
        {
            notes.Add(charsetNote);
        }

        var canFormat = charset.IsUtf8 && MediaTypes.IsJson(contentType);
        var complete = body.Length >= sizeBytes;
        JsonFormatResult? formatted = null;
        if (options.Format && canFormat)
        {
            if (!complete)
            {
                notes.Add("It can't be pretty-printed because history kept only part of it, so it's shown as received.");
            }
            else
            {
                // Only what will be shown is written: the preview's 2 MB, or the lines an editor
                // takes. The rest is read, to validate it, and counted, for the notes.
                var limits = new JsonFormatLimits(options.Full ? FullLimitBytes : PreviewLimitBytes, MaxLines + 1L);
                var result = JsonFormatter.Format(body, limits, cancellationToken);
                if (result.Valid)
                {
                    formatted = result;
                }
                else if (result.ValueTooLarge)
                {
                    notes.Add($"It has a single value over {ByteSize.Format(JsonFormatter.MaxValueBytes)}, so it's shown as received.");
                }
                else
                {
                    notes.Add("It isn't valid JSON, so it's shown as received.");
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        ReadOnlyMemory<byte> shownMemory;
        bool preview;
        long? totalLines;
        bool flush;
        // "Load full" stopped at FullLimitBytes, short of the end.
        bool fullCut;
        long fullOf;
        if (formatted is { } pretty)
        {
            shownMemory = pretty.Output;
            preview = !options.Full && pretty.TotalBytes > PreviewLimitBytes;
            fullCut = options.Full && pretty.TotalBytes > FullLimitBytes;
            fullOf = pretty.TotalBytes;
            totalLines = pretty.TotalLines;
            // The output ends on a token boundary, so never inside a character.
            flush = true;
            if (preview)
            {
                notes.Add($"Showing the first {ByteSize.Format(PreviewLimitBytes)} of {ByteSize.Format(pretty.TotalBytes)} pretty-printed.");
            }
        }
        else
        {
            var start = charset.PreambleBytes;
            var sourceLength = body.Length - start;
            var limit = options.Full ? FullLimitBytes : PreviewLimitBytes;
            preview = !options.Full && sourceLength > PreviewLimitBytes;
            fullCut = options.Full && sourceLength > FullLimitBytes;
            fullOf = Math.Max(sizeBytes, body.Length);
            shownMemory = body.ReadRange(start, (int)Math.Min(sourceLength, limit));
            flush = sourceLength <= limit;
            totalLines = null;
            if (!charset.IsWide)
            {
                // A newline byte is a newline in every encoding but UTF-16 and UTF-32, so the line
                // cap can cut the bytes before they are decoded, rather than decoding them all.
                totalLines = CountByteLines(body, start, cancellationToken);
                if (EndOfByteLine(shownMemory.Span, MaxLines + 1) is { } end)
                {
                    shownMemory = shownMemory[..end];
                    flush = true;
                }
            }

            if (preview)
            {
                notes.Add($"Showing the first {ByteSize.Format(PreviewLimitBytes)} of {ByteSize.Format(Math.Max(sizeBytes, body.Length))}.");
            }
        }

        var shown = shownMemory.Span;
        if (charset.IsUtf8 && !charset.Declared && !System.Text.Unicode.Utf8.IsValid(flush ? shown : shown[..Utf8Text.CompleteLength(shown)]))
        {
            notes.Add("It isn't valid UTF-8 and its Content-Type names no charset, so bytes that don't decode show as �.");
        }

        // A preview never ends in half a character: the decoder keeps an unfinished sequence back.
        var text = Decode(charset.Encoding, shownMemory, flush);
        cancellationToken.ThrowIfCancellationRequested();

        var cut = LongestLine(text, LongLineLimitChars) > LongLineLimitChars;
        if (cut)
        {
            text = ShortenLongLines(text);
            notes.Add($"Lines over {LongLineLimitChars.ToString("N0", CultureInfo.CurrentCulture)} characters are cut short here, marked where they end; the body itself arrived whole.");
        }

        var lineCapped = false;
        if (EndOfLine(text, MaxLines) is { } capAt)
        {
            var total = totalLines ?? CountLines(text);
            text = text[..capAt];
            lineCapped = true;
            notes.Add($"Showing the first {MaxLines.ToString("N0", CultureInfo.CurrentCulture)} lines of {total.ToString("N0", CultureInfo.CurrentCulture)}; save it to a file for all of it.");
        }

        if (fullCut && !lineCapped)
        {
            notes.Add($"Showing the first {ByteSize.Format(FullLimitBytes)} of {ByteSize.Format(fullOf)}{(formatted is null ? "" : " pretty-printed")}; save it to a file for all of it.");
        }

        var highlight = canFormat && !cut;
        if (highlight && text.Length > HighlightLimitChars)
        {
            highlight = false;
            notes.Add($"It isn't highlighted, because it's over {ByteSize.Format(HighlightLimitChars)}.");
        }

        return new BodyView
        {
            Shape = BodyShape.Text,
            Text = text,
            Notes = notes,
            HighlightJson = highlight,
            CanFormat = canFormat,
            IsFormatted = formatted is not null,
            CanShowMore = preview && !lineCapped,
            Charset = charset.Name,
        };
    }

    private static BodyView Hex(ReadOnlySpan<byte> head, long length, long sizeBytes, string? contentType)
    {
        var size = ByteSize.Format(Math.Max(sizeBytes, length));
        var served = string.IsNullOrWhiteSpace(contentType) ? "" : $", served as {contentType.Split(';')[0].Trim()}";
        var shown = head[..Math.Min(head.Length, HexPreviewBytes)];
        var note = shown.Length < length || length < sizeBytes
            ? $"Binary body, {size}{served}. Showing the first {ByteSize.Format(shown.Length)} as hex; save it to a file for all of it."
            : $"Binary body, {size}{served}, shown as hex.";
        return new BodyView { Shape = BodyShape.Hex, Text = HexDump.Format(shown), Notes = [note] };
    }

    private static string Decode(Encoding encoding, ReadOnlyMemory<byte> bytes, bool flush)
    {
        if (flush)
        {
            return encoding.GetString(bytes.Span);
        }

        // Straight into the string, without a char array to copy from: for a large body each copy
        // is megabytes on the large object heap.
        var decoder = encoding.GetDecoder();
        var length = decoder.GetCharCount(bytes.Span, flush: false);
        decoder.Reset();
        return string.Create(length, (bytes, decoder), static (chars, state) => state.decoder.GetChars(state.bytes.Span, chars, flush: false));
    }

    /// <summary>The lines in the body from <paramref name="start"/>, counting newline bytes a chunk at a time.</summary>
    private static long CountByteLines(MessageBody body, long start, CancellationToken cancellationToken)
    {
        if (body.Length <= start)
        {
            return 0;
        }

        long newlines = 0;
        body.Scan(
            start,
            chunk =>
            {
                newlines += chunk.Count((byte)'\n');
                return true;
            },
            cancellationToken);
        Span<byte> last = stackalloc byte[1];
        body.Read(body.Length - 1, last);
        return newlines + (last[0] == (byte)'\n' ? 0 : 1);
    }

    /// <summary>Every line longer than <see cref="LongLineLimitChars"/> cut there, with a marker saying how much is hidden.</summary>
    private static string ShortenLongLines(string text)
    {
        var shown = new StringBuilder(Math.Min(text.Length, PreviewLimitBytes));
        var start = 0;
        while (start <= text.Length)
        {
            var next = text.IndexOf('\n', start);
            var end = next < 0 ? text.Length : next;
            var length = end - start;
            if (length > LongLineLimitChars)
            {
                // Never split a surrogate pair.
                var keep = char.IsHighSurrogate(text[start + LongLineLimitChars - 1]) ? LongLineLimitChars - 1 : LongLineLimitChars;
                shown.Append(text, start, keep)
                    .Append(CultureInfo.CurrentCulture, $" … [{length - keep:N0} more characters on this line]");
            }
            else
            {
                shown.Append(text, start, length);
            }

            if (next < 0)
            {
                break;
            }

            shown.Append('\n');
            start = next + 1;
        }

        return shown.ToString();
    }

    /// <summary>The end of line <paramref name="lines"/> (after its newline), or <c>null</c> when the text has no more lines than that.</summary>
    private static int? EndOfLine(string text, int lines)
    {
        var position = 0;
        for (var i = 0; i < lines; i++)
        {
            var newline = text.IndexOf('\n', position);
            if (newline < 0)
            {
                return null;
            }

            position = newline + 1;
        }

        return position < text.Length ? position : null;
    }

    /// <summary>Where the bytes after <paramref name="lines"/> newlines begin, or <c>null</c> when there are fewer.</summary>
    private static int? EndOfByteLine(ReadOnlySpan<byte> bytes, int lines)
    {
        var position = 0;
        for (var i = 0; i < lines; i++)
        {
            var newline = bytes[position..].IndexOf((byte)'\n');
            if (newline < 0)
            {
                return null;
            }

            position += newline + 1;
        }

        return position;
    }

    private static long CountLines(string text)
    {
        var count = text.AsSpan().Count('\n');
        return text.EndsWith('\n') ? count : count + 1;
    }

    /// <summary>Whether any line of <paramref name="text"/> is longer than <paramref name="limitChars"/>.</summary>
    public static bool HasLineLongerThan(string text, int limitChars)
    {
        ArgumentNullException.ThrowIfNull(text);
        return LongestLine(text, limitChars) > limitChars;
    }

    private static int LongestLine(string text, int stopAbove)
    {
        var longest = 0;
        var start = 0;
        while (start <= text.Length)
        {
            var next = text.IndexOf('\n', start);
            var end = next < 0 ? text.Length : next;
            longest = Math.Max(longest, end - start);
            if (next < 0 || longest > stopAbove)
            {
                break;
            }

            start = next + 1;
        }

        return longest;
    }
}

/// <summary>Sizes as people read them: <c>512 B</c>, <c>1.5 KB</c>, <c>20 MB</c>.</summary>
public static class ByteSize
{
    public static string Format(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.CurrentCulture) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.##", CultureInfo.CurrentCulture) + " GB",
    };
}
