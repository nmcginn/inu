using System.Diagnostics.CodeAnalysis;
using System.Text;
using Inu.Core.History;

namespace Inu.Core.Handoff;

/// <summary>
/// The one message the CLI and the GUI exchange directly (PLAN's "`inu open` handoff", decision 80): <c>open &lt;id&gt;\n</c>
/// in ASCII, answered by <c>ok\n</c> once the GUI has accepted it. Anything else is not a message.
/// </summary>
public static class OpenMessage
{
    /// <summary>The longest well-formed message: <c>open </c>, the longest id, and the newline.</summary>
    public const int MaxBytes = 5 + HistoryIds.MaxLength + 1;

    private static ReadOnlySpan<byte> Verb => "open "u8;

    /// <summary>What the GUI writes back once it has taken the id.</summary>
    public static ReadOnlySpan<byte> Acknowledgement => "ok\n"u8;

    public static byte[] Encode(string id)
    {
        if (!HistoryIds.IsWellFormed(id))
        {
            throw new ArgumentException($"'{id}' isn't a history id.", nameof(id));
        }

        return Encoding.ASCII.GetBytes($"open {id}\n");
    }

    /// <summary>
    /// The id, when <paramref name="message"/> is exactly one well-formed message: the verb, a
    /// well-formed id, and one newline at the very end. No carriage return, no padding, nothing after it.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> message, [NotNullWhen(true)] out string? id)
    {
        id = null;
        if (message.Length > MaxBytes || !message.StartsWith(Verb) || message.Length < Verb.Length + 2 || message[^1] != (byte)'\n')
        {
            return false;
        }

        var idBytes = message[Verb.Length..^1];
        foreach (var b in idBytes)
        {
            // Checked as bytes first, so no byte outside ASCII is ever decoded.
            if (b is not ((>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f')))
            {
                return false;
            }
        }

        var text = Encoding.ASCII.GetString(idBytes);
        if (!HistoryIds.IsWellFormed(text))
        {
            return false;
        }

        id = text;
        return true;
    }
}
