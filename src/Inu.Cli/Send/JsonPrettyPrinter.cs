using System.Buffers;
using Inu.Core.Bodies;

namespace Inu.Cli.Send;

/// <summary>Core's <see cref="JsonFormatter"/>, coloured for a terminal when asked: the same indentation INU shows.</summary>
internal static class JsonPrettyPrinter
{
    // jq's defaults: bold blue keys, green strings, grey null.
    private static readonly JsonColors Terminal = new(
        Key: "\e[34;1m"u8.ToArray(),
        Text: "\e[32m"u8.ToArray(),
        Null: "\e[90m"u8.ToArray(),
        Reset: "\e[0m"u8.ToArray());

    public static bool IsValid(ReadOnlySpan<byte> json) => JsonFormatter.IsValid(json);

    /// <summary>The indented form, ending in a newline, or <c>false</c> if <paramref name="json"/> isn't exactly one JSON value.</summary>
    public static bool TryFormat(ReadOnlySpan<byte> json, bool color, out ArrayBufferWriter<byte> formatted) =>
        JsonFormatter.TryFormat(json, color ? Terminal : null, out formatted);
}
