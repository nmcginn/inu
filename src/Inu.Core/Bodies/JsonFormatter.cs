using System.Buffers;
using System.Text.Json;
using Inu.Core.Http;

namespace Inu.Core.Bodies;

/// <summary>
/// Bytes written around a token to colour it, for a front end that colours with bytes (the CLI's
/// ANSI escapes). <c>null</c> colours leave the token plain.
/// </summary>
public sealed record JsonColors(byte[]? Key, byte[]? Text, byte[]? Null, byte[] Reset);

/// <summary>
/// How much of the indented form to write. The whole body is still read and validated, and the
/// totals counted, but writing stops at the first token that would pass either limit, so a 2 MB
/// preview of a 20 MB body never allocates the rest (decision 68).
/// </summary>
public sealed record JsonFormatLimits(long MaxBytes = long.MaxValue, long MaxLines = long.MaxValue)
{
    public static JsonFormatLimits None { get; } = new();
}

/// <summary>What <see cref="JsonFormatter.Format"/> made of a body.</summary>
/// <param name="Valid">Exactly one well-formed JSON value in UTF-8; when false, <see cref="Output"/> is empty.</param>
/// <param name="Output">The indented form, up to the limits.</param>
/// <param name="TotalBytes">The length of the whole indented form, its final newline included.</param>
/// <param name="TotalLines">The lines in the whole indented form.</param>
/// <param name="Cut">A limit stopped the writing: <see cref="Output"/> ends on a token boundary, short of the whole.</param>
/// <param name="ValueTooLarge">Not formatted because one string or number in a body read from a file is
/// over <see cref="JsonFormatter.MaxValueBytes"/>, so <see cref="Valid"/> is false without the body being invalid.</param>
public sealed record JsonFormatResult(bool Valid, ReadOnlyMemory<byte> Output, long TotalBytes, long TotalLines, bool Cut, bool ValueTooLarge = false);

/// <summary>
/// Indents JSON, copying every token's bytes exactly as they arrived: string escapes, number
/// spellings (<c>1.0</c>, <c>1e3</c>), and non-ASCII text are never re-encoded, which
/// <see cref="Utf8JsonWriter"/> would do. Only whitespace and, optionally, colour change. Both front
/// ends use it, so a body pretty-printed in the terminal and in INU reads the same.
/// </summary>
public static class JsonFormatter
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        // Nesting costs the reader nothing, so a deeply nested body is still formatted.
        MaxDepth = 4096,
    };

    /// <summary>How many tokens go by between looks at the cancellation token: about a millisecond's work.</summary>
    private const int TokensPerCancellationCheck = 16 * 1024;

    /// <summary>
    /// The most an output buffer starts at; one that needs more grows. Indenting minified JSON about
    /// doubles it, and a first guess of twice a 20 MB body would be 40 MB on the large object heap
    /// for a preview that keeps 2 MB of it.
    /// </summary>
    private const int MaxInitialBufferBytes = 4 * 1024 * 1024;

    /// <summary>
    /// The longest single token read from a body in a file: 8 MB, the spill threshold, so formatting
    /// a body in a file never holds more of it than that (decision 71). A longer string is shown as received.
    /// </summary>
    public const int MaxValueBytes = SpillSettings.DefaultThresholdBytes;

    /// <summary>How much of a body in a file is read at a time; the buffer grows only for a token longer than this.</summary>
    private const int ChunkBytes = 256 * 1024;

    /// <summary>How much of the indented form collects before it goes to the destination stream.</summary>
    private const int FlushBytes = 64 * 1024;

    public static bool IsValid(ReadOnlySpan<byte> json) => TryFormat(json, colors: null, out _);

    /// <summary>
    /// The indented form, ending in a newline, or <c>false</c> (and nothing) if <paramref name="json"/>
    /// isn't exactly one well-formed JSON value in UTF-8. It is validated as it is formatted, so
    /// nothing half-formatted is ever returned. A leading byte order mark is dropped.
    /// </summary>
    public static bool TryFormat(ReadOnlySpan<byte> json, JsonColors? colors, out ArrayBufferWriter<byte> formatted) =>
        TryFormat(json, colors, out formatted, CancellationToken.None);

    /// <inheritdoc cref="TryFormat(ReadOnlySpan{byte}, JsonColors?, out ArrayBufferWriter{byte})"/>
    /// <remarks>Throws <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is cancelled part way.</remarks>
    public static bool TryFormat(ReadOnlySpan<byte> json, JsonColors? colors, out ArrayBufferWriter<byte> formatted, CancellationToken cancellationToken)
    {
        var sink = new Sink(InitialBufferBytes(json.Length, JsonFormatLimits.None), JsonFormatLimits.None);
        var valid = Run(json, colors, sink, cancellationToken);
        formatted = valid ? sink.Output : new ArrayBufferWriter<byte>(1);
        return valid;
    }

    /// <summary>
    /// The indented form up to <paramref name="limits"/>, uncoloured, with the size of the whole.
    /// Throws <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is cancelled part way.
    /// </summary>
    public static JsonFormatResult Format(ReadOnlySpan<byte> json, JsonFormatLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var sink = new Sink(InitialBufferBytes(json.Length, limits), limits);
        return Run(json, colors: null, sink, cancellationToken)
            ? new JsonFormatResult(true, sink.Output.WrittenMemory, sink.TotalBytes, sink.TotalLines, sink.Cut)
            : new JsonFormatResult(false, ReadOnlyMemory<byte>.Empty, 0, 0, false);
    }

    /// <summary>
    /// <see cref="Format(ReadOnlySpan{byte}, JsonFormatLimits, CancellationToken)"/> for a body that may
    /// be in a file, which is read a part at a time: no more than the output and one token's worth of
    /// it is ever held (decision 71).
    /// </summary>
    public static JsonFormatResult Format(MessageBody body, JsonFormatLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(limits);
        if (body.TryGetMemory(out var bytes))
        {
            return Format(bytes.Span, limits, cancellationToken);
        }

        var sink = new Sink(InitialBufferBytes(body.Length, limits), limits);
        try
        {
            return Run(body, colors: null, sink, cancellationToken)
                ? new JsonFormatResult(true, sink.Output.WrittenMemory, sink.TotalBytes, sink.TotalLines, sink.Cut)
                : new JsonFormatResult(false, ReadOnlyMemory<byte>.Empty, 0, 0, false);
        }
        catch (ValueTooLargeException)
        {
            return new JsonFormatResult(false, ReadOnlyMemory<byte>.Empty, 0, 0, false, ValueTooLarge: true);
        }
    }

    /// <summary>
    /// Writes the indented form of <paramref name="body"/> to <paramref name="destination"/> a part at
    /// a time, coloured when asked, or returns false having written nothing if it isn't one
    /// well-formed JSON value (or has a value over <see cref="MaxValueBytes"/>). A body in a file is read
    /// twice: once to check it all, so nothing half-formatted is ever written, then to write it.
    /// </summary>
    public static bool TryWrite(MessageBody body, JsonColors? colors, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(destination);
        if (body.TryGetMemory(out var bytes))
        {
            if (!TryFormat(bytes.Span, colors, out var formatted, cancellationToken))
            {
                return false;
            }

            destination.Write(formatted.WrittenSpan);
            return true;
        }

        try
        {
            if (!Run(body, colors: null, new Sink(16, new JsonFormatLimits(0, 0)), cancellationToken))
            {
                return false;
            }
        }
        catch (ValueTooLargeException)
        {
            return false;
        }

        var sink = new Sink(FlushBytes * 2, JsonFormatLimits.None, destination);
        Run(body, colors, sink, cancellationToken);
        sink.Drain();
        return true;
    }

    private static int InitialBufferBytes(long inputBytes, JsonFormatLimits limits) =>
        (int)Math.Clamp(Math.Min((inputBytes * 2L) + 16, limits.MaxBytes + 16), 16, MaxInitialBufferBytes);

    private static bool Run(ReadOnlySpan<byte> json, JsonColors? colors, Sink sink, CancellationToken cancellationToken)
    {
        if (json.StartsWith("﻿"u8))
        {
            json = json[3..];
        }

        // Utf8JsonReader doesn't check the bytes inside strings, and JSON is UTF-8 by definition,
        // so a body in any other encoding is shown as received.
        if (!System.Text.Unicode.Utf8.IsValid(json))
        {
            return false;
        }

        try
        {
            var indenter = new Indenter(colors, sink);
            var reader = new Utf8JsonReader(json, isFinalBlock: true, new JsonReaderState(ReaderOptions));
            indenter.Consume(ref reader, cancellationToken);
            return indenter.Finish();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The same as the span form, over a body in a file read a chunk at a time: each chunk is checked
    /// as UTF-8 up to its last whole character, and the reader carries its state across chunks.
    /// </summary>
    private static bool Run(MessageBody body, JsonColors? colors, Sink sink, CancellationToken cancellationToken)
    {
        var buffer = new byte[(int)Math.Min(ChunkBytes, Math.Max(body.Length, 16))];
        long offset = body.ReadPrefix(3).Span.SequenceEqual("﻿"u8) ? 3 : 0;
        var filled = 0;
        var held = 0;
        var final = offset >= body.Length;
        var state = new JsonReaderState(ReaderOptions);
        var indenter = new Indenter(colors, sink);
        try
        {
            while (true)
            {
                if (!final)
                {
                    if (filled + held == buffer.Length)
                    {
                        // One token fills the buffer: grow it, up to the most of a body this reads at once.
                        if (buffer.Length >= MaxValueBytes)
                        {
                            throw new ValueTooLargeException();
                        }

                        Array.Resize(ref buffer, Math.Min(buffer.Length * 2, MaxValueBytes));
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var read = body.Read(offset, buffer.AsSpan(filled + held));
                    offset += read;
                    final = read == 0 || offset >= body.Length;
                    var end = filled + held + read;

                    // Whole characters go to the reader; an unfinished one at the end waits for the next chunk.
                    var complete = final ? end : filled + Utf8Text.CompleteLength(buffer.AsSpan(filled, end - filled));
                    if (!System.Text.Unicode.Utf8.IsValid(buffer.AsSpan(filled, complete - filled)))
                    {
                        return false;
                    }

                    held = end - complete;
                    filled = complete;
                }

                var reader = new Utf8JsonReader(buffer.AsSpan(0, filled), final, state);
                indenter.Consume(ref reader, cancellationToken);
                if (final)
                {
                    return indenter.Finish();
                }

                state = reader.CurrentState;
                var consumed = (int)reader.BytesConsumed;
                buffer.AsSpan(consumed, filled + held - consumed).CopyTo(buffer);
                filled -= consumed;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>One token of a body in a file is longer than <see cref="MaxValueBytes"/>.</summary>
    private sealed class ValueTooLargeException : Exception;

    /// <summary>The indenting state, carried across the chunks of a body read from a file.</summary>
    private sealed class Indenter(JsonColors? colors, Sink sink)
    {
        private int _depth;
        private bool _justOpened;
        private bool _afterPropertyName;
        private long _tokens;

        /// <summary>Writes every token the reader can read; returns when it needs more bytes or the value ends.</summary>
        public void Consume(ref Utf8JsonReader reader, CancellationToken cancellationToken)
        {
            while (reader.Read())
            {
                if (++_tokens % TokensPerCancellationCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var token = reader.TokenType;
                if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    _depth--;
                    if (!_justOpened)
                    {
                        sink.NewLine(_depth);
                    }

                    sink.Write(token == JsonTokenType.EndObject ? "}"u8 : "]"u8);
                    _justOpened = false;
                    continue;
                }

                if (_afterPropertyName)
                {
                    _afterPropertyName = false;
                }
                else if (_depth > 0)
                {
                    if (!_justOpened)
                    {
                        sink.Write(","u8);
                    }

                    sink.NewLine(_depth);
                }

                _justOpened = false;
                switch (token)
                {
                    case JsonTokenType.StartObject:
                        sink.Write("{"u8);
                        _depth++;
                        _justOpened = true;
                        break;
                    case JsonTokenType.StartArray:
                        sink.Write("["u8);
                        _depth++;
                        _justOpened = true;
                        break;
                    case JsonTokenType.PropertyName:
                        // ValueSpan is the token as it appeared between the quotes, escapes included.
                        sink.Token(colors?.Key, colors?.Reset, "\""u8, reader.ValueSpan, "\""u8);
                        sink.Write(": "u8);
                        _afterPropertyName = true;
                        break;
                    case JsonTokenType.String:
                        sink.Token(colors?.Text, colors?.Reset, "\""u8, reader.ValueSpan, "\""u8);
                        break;
                    case JsonTokenType.Null:
                        sink.Token(colors?.Null, colors?.Reset, default, reader.ValueSpan, default);
                        break;
                    default:
                        // Numbers, true, false: the bytes as sent.
                        sink.Write(reader.ValueSpan);
                        break;
                }
            }
        }

        /// <summary>The closing newline; false when there was no value at all.</summary>
        public bool Finish()
        {
            if (_tokens == 0)
            {
                return false;
            }

            sink.NewLine(0);
            return true;
        }
    }

    /// <summary>The output, and the size of the whole, with writing stopped at the limits.</summary>
    /// <param name="initialBytes">The output buffer's first size.</param>
    /// <param name="limits">Where writing stops.</param>
    /// <param name="flushTo">Where the output goes as it collects, for a body written a part at a time; <c>null</c> keeps it all in <see cref="Output"/>.</param>
    private sealed class Sink(int initialBytes, JsonFormatLimits limits, Stream? flushTo = null)
    {
        public ArrayBufferWriter<byte> Output { get; } = new(initialBytes);

        public long TotalBytes { get; private set; }

        /// <summary>Newlines so far; the output always ends in one, so this is its line count.</summary>
        public long TotalLines { get; private set; }

        public bool Cut { get; private set; }

        public void Write(ReadOnlySpan<byte> bytes)
        {
            if (Fits(bytes.Length, newline: false))
            {
                Output.Write(bytes);
            }
        }

        /// <summary>Sends what has collected to the destination stream, if there is one.</summary>
        public void Drain()
        {
            if (flushTo is not null && Output.WrittenCount > 0)
            {
                flushTo.Write(Output.WrittenSpan);
                Output.ResetWrittenCount();
            }
        }

        /// <summary>A key, string, or null, coloured when asked; written whole or not at all. Colour bytes don't count toward the limits.</summary>
        public void Token(byte[]? color, byte[]? reset, ReadOnlySpan<byte> open, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> close)
        {
            if (!Fits(open.Length + raw.Length + close.Length, newline: false))
            {
                return;
            }

            if (color is not null)
            {
                Output.Write(color);
            }

            Output.Write(open);
            Output.Write(raw);
            Output.Write(close);
            if (color is not null)
            {
                Output.Write(reset!);
            }
        }

        /// <summary>A newline and the indent of the next line, in one write rather than one per level.</summary>
        public void NewLine(int depth)
        {
            var length = 1 + (2 * depth);
            if (Fits(length, newline: true))
            {
                var span = Output.GetSpan(length);
                span[0] = (byte)'\n';
                span.Slice(1, length - 1).Fill((byte)' ');
                Output.Advance(length);
                if (flushTo is not null && Output.WrittenCount >= FlushBytes)
                {
                    Drain();
                }
            }
        }

        /// <summary>Counts what would be written, and says whether it still goes in.</summary>
        private bool Fits(int length, bool newline)
        {
            TotalBytes += length;
            if (newline)
            {
                TotalLines++;
            }

            // Once cut, nothing more is written, so the output always ends on a token boundary.
            Cut |= TotalBytes > limits.MaxBytes || TotalLines > limits.MaxLines;
            return !Cut;
        }
    }
}
