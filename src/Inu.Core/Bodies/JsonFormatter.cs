using System.Buffers;
using System.Text.Json;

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
public sealed record JsonFormatResult(bool Valid, ReadOnlyMemory<byte> Output, long TotalBytes, long TotalLines, bool Cut);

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
        var sink = new Sink(json.Length, JsonFormatLimits.None);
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
        var sink = new Sink(json.Length, limits);
        return Run(json, colors: null, sink, cancellationToken)
            ? new JsonFormatResult(true, sink.Output.WrittenMemory, sink.TotalBytes, sink.TotalLines, sink.Cut)
            : new JsonFormatResult(false, ReadOnlyMemory<byte>.Empty, 0, 0, false);
    }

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
            var reader = new Utf8JsonReader(json, ReaderOptions);
            var depth = 0;
            var justOpened = false;
            var afterPropertyName = false;
            var tokens = 0;

            while (reader.Read())
            {
                if (++tokens % TokensPerCancellationCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var token = reader.TokenType;
                if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    depth--;
                    if (!justOpened)
                    {
                        sink.NewLine(depth);
                    }

                    sink.Write(token == JsonTokenType.EndObject ? "}"u8 : "]"u8);
                    justOpened = false;
                    continue;
                }

                if (afterPropertyName)
                {
                    afterPropertyName = false;
                }
                else if (depth > 0)
                {
                    if (!justOpened)
                    {
                        sink.Write(","u8);
                    }

                    sink.NewLine(depth);
                }

                justOpened = false;
                switch (token)
                {
                    case JsonTokenType.StartObject:
                        sink.Write("{"u8);
                        depth++;
                        justOpened = true;
                        break;
                    case JsonTokenType.StartArray:
                        sink.Write("["u8);
                        depth++;
                        justOpened = true;
                        break;
                    case JsonTokenType.PropertyName:
                        // ValueSpan is the token as it appeared between the quotes, escapes included.
                        sink.Token(colors?.Key, colors?.Reset, "\""u8, reader.ValueSpan, "\""u8);
                        sink.Write(": "u8);
                        afterPropertyName = true;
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

            if (tokens == 0)
            {
                return false;
            }

            sink.NewLine(0);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The output, and the size of the whole, with writing stopped at the limits.</summary>
    private sealed class Sink(int inputBytes, JsonFormatLimits limits)
    {
        public ArrayBufferWriter<byte> Output { get; } =
            new((int)Math.Clamp(Math.Min((inputBytes * 2L) + 16, limits.MaxBytes + 16), 16, MaxInitialBufferBytes));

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
