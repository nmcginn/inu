using System.Buffers;
using System.Text.Json;

namespace Inu.Cli.Send;

/// <summary>
/// Indents JSON for a terminal, copying every token's bytes exactly as they arrived: string
/// escapes, number spellings (<c>1.0</c>, <c>1e3</c>), and non-ASCII text are never re-encoded,
/// which <see cref="Utf8JsonWriter"/> would do. Only whitespace and, optionally, colour change.
/// </summary>
internal static class JsonPrettyPrinter
{
    // jq's defaults: bold blue keys, green strings, grey null.
    private static readonly byte[] KeyColor = "\e[34;1m"u8.ToArray();
    private static readonly byte[] StringColor = "\e[32m"u8.ToArray();
    private static readonly byte[] NullColor = "\e[90m"u8.ToArray();
    private static readonly byte[] Reset = "\e[0m"u8.ToArray();

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        // Nesting costs the reader nothing, so a deeply nested body is still formatted.
        MaxDepth = 4096,
    };

    public static bool IsValid(ReadOnlySpan<byte> json) => TryFormat(json, color: false, out _);

    /// <summary>
    /// The indented form, ending in a newline, or <c>false</c> (and nothing) if <paramref name="json"/>
    /// isn't exactly one well-formed JSON value. It is validated as it is formatted, so nothing
    /// half-formatted is ever returned.
    /// </summary>
    public static bool TryFormat(ReadOnlySpan<byte> json, bool color, out ArrayBufferWriter<byte> formatted)
    {
        formatted = new ArrayBufferWriter<byte>(json.Length + (json.Length / 4) + 16);
        if (json.StartsWith("\uFEFF"u8))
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
            var any = false;

            while (reader.Read())
            {
                any = true;
                var token = reader.TokenType;
                if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    depth--;
                    if (!justOpened)
                    {
                        NewLine(formatted, depth);
                    }

                    formatted.Write(token == JsonTokenType.EndObject ? "}"u8 : "]"u8);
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
                        formatted.Write(","u8);
                    }

                    NewLine(formatted, depth);
                }

                justOpened = false;
                switch (token)
                {
                    case JsonTokenType.StartObject:
                        formatted.Write("{"u8);
                        depth++;
                        justOpened = true;
                        break;
                    case JsonTokenType.StartArray:
                        formatted.Write("["u8);
                        depth++;
                        justOpened = true;
                        break;
                    case JsonTokenType.PropertyName:
                        WriteQuoted(formatted, reader.ValueSpan, color ? KeyColor : null);
                        formatted.Write(": "u8);
                        afterPropertyName = true;
                        break;
                    case JsonTokenType.String:
                        WriteQuoted(formatted, reader.ValueSpan, color ? StringColor : null);
                        break;
                    case JsonTokenType.Null:
                        WriteColored(formatted, reader.ValueSpan, color ? NullColor : null);
                        break;
                    default:
                        // Numbers, true, false: the bytes as sent.
                        formatted.Write(reader.ValueSpan);
                        break;
                }
            }

            if (!any)
            {
                return false;
            }

            formatted.Write("\n"u8);
            return true;
        }
        catch (JsonException)
        {
            formatted = new ArrayBufferWriter<byte>(1);
            return false;
        }
    }

    private static void NewLine(ArrayBufferWriter<byte> output, int depth)
    {
        output.Write("\n"u8);
        for (var i = 0; i < depth; i++)
        {
            output.Write("  "u8);
        }
    }

    private static void WriteQuoted(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> raw, byte[]? color)
    {
        if (color is not null)
        {
            output.Write(color);
        }

        // ValueSpan is the token as it appeared between the quotes, escapes included.
        output.Write("\""u8);
        output.Write(raw);
        output.Write("\""u8);
        if (color is not null)
        {
            output.Write(Reset);
        }
    }

    private static void WriteColored(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> raw, byte[]? color)
    {
        if (color is not null)
        {
            output.Write(color);
        }

        output.Write(raw);
        if (color is not null)
        {
            output.Write(Reset);
        }
    }
}
