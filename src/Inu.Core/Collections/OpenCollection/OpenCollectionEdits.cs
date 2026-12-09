using System.Globalization;
using System.Text;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Changes to a request file that already exists, made to its text rather than by writing the
/// file again, so everything else in it stays exactly as it was: comments, quoting, flow style, line
/// endings, and blocks INU doesn't understand (PLAN §4.7, decision 95). Only the value that changes
/// is written, as Bruno's writer would write it (<see cref="YamlScalarWriter"/>); a key the file
/// doesn't have is added where Bruno puts it.
/// </summary>
internal static class OpenCollectionEdits
{
    /// <summary>
    /// <paramref name="document"/>'s text with <c>info.name</c> and <c>info.seq</c> set, each only
    /// when given, or why the file's shape doesn't allow it.
    /// </summary>
    public static (string? Text, string? Error) SetInfo(YamlDocument document, string? name, int? seq)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Root is not YamlMapping root || root["info"] is not YamlMapping info)
        {
            return (null, "it has no info: block to change.");
        }

        var source = document.Source;
        var edits = new List<(int Offset, int Length, string Text)>();
        if (name is not null)
        {
            Set(source, info, "name", WriteString(name, info), insertAfter: null, edits);
        }

        if (seq is { } number)
        {
            Set(source, info, "seq", number.ToString(CultureInfo.InvariantCulture), insertAfter: info.Find("type") ?? info.Find("name"), edits);
        }

        var text = new StringBuilder(source);
        foreach (var (offset, length, replacement) in edits.OrderByDescending(e => e.Offset))
        {
            text.Remove(offset, length).Insert(offset, replacement);
        }

        return (text.ToString(), null);
    }

    /// <summary>A single-line string for a value of <paramref name="parent"/>, as Bruno writes it, safe in a flow mapping too.</summary>
    private static string WriteString(string value, YamlMapping parent)
    {
        var key = parent.Entries.Count > 0 ? parent.Entries[0].Key : null;
        var indent = new string(' ', (key?.Start.Column ?? 1) + 1);
        var written = YamlScalarWriter.Write(value, indent);
        if (!parent.IsFlow || written.StartsWith('"') || written.StartsWith('\'') || written.AsSpan().IndexOfAny(",[]{}") < 0)
        {
            return written;
        }

        // Plain text with a flow indicator would end the value early inside { }: quote it. A name
        // has no control characters (CollectionEditor refuses them), so only \ and " need escaping.
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static void Set(string source, YamlMapping mapping, string key, string value, YamlEntry? insertAfter, List<(int, int, string)> edits)
    {
        if (mapping.Find(key) is { } entry)
        {
            var start = entry.Value.Start.Offset;
            var end = entry.Value.EndOffset;

            // A block scalar's text runs to the end of its last line; that line break stays.
            while (end > start && source[end - 1] is '\n' or '\r')
            {
                end--;
            }

            // An empty value (key:) sits right after the colon.
            edits.Add(start == end && entry.Value is YamlScalar { IsNull: true } ? (start, 0, " " + value) : (start, end - start, value));
            return;
        }

        if (mapping.IsFlow)
        {
            // After the entry named, or before the first one: "type: http, seq: 2" or "{ name: x, type: …".
            edits.Add(insertAfter is not null
                ? (insertAfter.Value.EndOffset, 0, $", {key}: {value}")
                : (mapping.Entries[0].Key.Start.Offset, 0, $"{key}: {value}, "));
            return;
        }

        var first = mapping.Entries[0].Key;
        var indent = new string(' ', first.Start.Column - 1);
        if (insertAfter is null)
        {
            // A line of its own before the first key, in the file's own line endings.
            var lineStart = first.Start.Offset - (first.Start.Column - 1);
            edits.Add((lineStart, 0, $"{indent}{key}: {value}{LineEnding(source, lineStart)}"));
            return;
        }

        var after = Math.Max(insertAfter.Value.EndOffset, insertAfter.Key.EndOffset);
        var lineEnd = after > 0 && source[after - 1] == '\n' ? after - 1 : source.IndexOf('\n', after);
        if (lineEnd < 0)
        {
            // The last line of a file with no final line break.
            edits.Add((source.Length, 0, $"\n{indent}{key}: {value}"));
            return;
        }

        var ending = lineEnd > 0 && source[lineEnd - 1] == '\r' ? "\r\n" : "\n";
        edits.Add((lineEnd + 1, 0, $"{indent}{key}: {value}{ending}"));
    }

    private static string LineEnding(string source, int from)
    {
        var end = source.IndexOf('\n', from);
        return end > 0 && source[end - 1] == '\r' ? "\r\n" : "\n";
    }
}
