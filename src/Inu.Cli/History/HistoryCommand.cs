using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Inu.Cli.Send;
using Inu.Core.History;

namespace Inu.Cli.History;

/// <summary>
/// <c>inu history</c>: list saved sends, newest last, filtered by host, status, and time (PLAN
/// §4.3, decision 53). On a terminal it prints an aligned table; to a pipe, tab-separated lines
/// with no heading, for <c>cut</c> and <c>awk</c>; with <c>--json</c>, one array.
/// </summary>
internal static class HistoryCommand
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken)
    {
        if (!HistoryArguments.TryParse(args, host.Time.GetUtcNow(), host.Time.LocalTimeZone, out var parsed, out var usageError))
        {
            Text.Error(host, usageError);
            return ExitCodes.UsageError;
        }

        if (parsed.Help)
        {
            Text.Write(host.Stdout, Help);
            return ExitCodes.Success;
        }

        if (CliHistory.Open(host) is not { } store)
        {
            Text.Error(host, CliHistory.NoDirectory);
            return ExitCodes.UsageError;
        }

        var filter = new HistoryFilter
        {
            Host = parsed.Host,
            Status = parsed.Status,
            Since = parsed.Since,
            Until = parsed.Until,
            Limit = parsed.Limit,
        };
        var listed = await store.ListAsync(filter, cancellationToken).ConfigureAwait(false);
        if (!listed.Succeeded)
        {
            Text.Error(host, listed.Error!);
            return ExitCodes.UsageError;
        }

        try
        {
            if (parsed.Json)
            {
                var json = Json(listed.Entries);
                var color = host.StdoutSupportsColor && string.IsNullOrEmpty(host.GetEnvironmentVariable("NO_COLOR")) && host.GetEnvironmentVariable("TERM") != "dumb";
                // Not cancellable: the list is already read, and a Ctrl+C here has nowhere to land
                // (only a send turns it into exit 130), so it ends the write as it always has.
                if (host.StdoutIsTerminal && JsonPrettyPrinter.TryFormat(json, color, out var pretty))
                {
                    await host.Stdout.WriteAsync(pretty.WrittenMemory, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    await host.Stdout.WriteAsync(json, CancellationToken.None).ConfigureAwait(false);
                }

                await host.Stdout.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else if (host.StdoutIsTerminal)
            {
                if (listed.Entries.Count == 0)
                {
                    Text.Write(host.Stderr, "No history entries match.\n");
                }
                else
                {
                    Text.Write(host.Stdout, Table(listed.Entries, host.Time.LocalTimeZone));
                }
            }
            else
            {
                Text.Write(host.Stdout, TabSeparated(listed.Entries));
            }
        }
        catch (IOException e)
        {
            Text.Error(host, $"couldn't write the output ({e.Message}).");
            return ExitCodes.UsageError;
        }

        return ExitCodes.Success;
    }

    /// <summary>The status code, or for a send that got no response, how it ended (<c>timedOut</c>, <c>dnsFailed</c>, ...).</summary>
    private static string Status(HistorySummary entry) =>
        entry.StatusCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : ResultJson.OutcomeName(entry.Outcome);

    private static string Table(IReadOnlyList<HistorySummary> entries, TimeZoneInfo zone)
    {
        string[] heading = ["ID", "STARTED", "METHOD", "STATUS", "TIME", "SIZE", "URL"];
        var rows = entries.Select(e => new[]
        {
            e.Id,
            TimeZoneInfo.ConvertTime(e.StartedAt, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Printable(e.Method),
            Status(e),
            Milliseconds(e.Total) + " ms",
            e.ResponseBodySizeBytes is { } size ? Size(size) : "-",
            Printable(e.Url),
        }).Prepend(heading).ToList();

        var widths = Enumerable.Range(0, heading.Length - 1).Select(c => rows.Max(r => r[c].Length)).ToArray();
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            for (var c = 0; c < widths.Length; c++)
            {
                // Numbers line up on the right, words on the left.
                var cell = c is 4 or 5 ? row[c].PadLeft(widths[c]) : row[c].PadRight(widths[c]);
                text.Append(cell).Append("  ");
            }

            text.Append(row[^1]).Append('\n');
        }

        return text.ToString();
    }

    private static string TabSeparated(IReadOnlyList<HistorySummary> entries)
    {
        var text = new StringBuilder();
        foreach (var e in entries)
        {
            text.Append(e.Id).Append('\t')
                .Append(e.StartedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)).Append('\t')
                .Append(Printable(e.Method)).Append('\t')
                .Append(Status(e)).Append('\t')
                .Append(Milliseconds(e.Total)).Append('\t')
                .Append(e.ResponseBodySizeBytes?.ToString(CultureInfo.InvariantCulture) ?? "").Append('\t')
                .Append(Printable(e.Url)).Append('\n');
        }

        return text.ToString();
    }

    private static byte[] Json(IReadOnlyList<HistorySummary> entries)
    {
        var buffer = new ArrayBufferWriter<byte>(256 + (entries.Count * 256));
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            json.WriteStartArray();
            foreach (var e in entries)
            {
                json.WriteStartObject();
                json.WriteString("id", e.Id);
                json.WriteString("startedAt", e.StartedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                json.WriteString("source", e.Source == HistorySource.Gui ? "gui" : "cli");
                json.WriteString("method", e.Method);
                json.WriteString("url", e.Url);
                json.WriteString("host", e.Host);
                json.WriteString("outcome", ResultJson.OutcomeName(e.Outcome));
                if (e.StatusCode is { } code)
                {
                    json.WriteNumber("statusCode", code);
                }
                else
                {
                    json.WriteNull("statusCode");
                }

                json.WriteNumber("totalMs", Math.Round(e.Total.TotalMilliseconds, 3));
                if (e.ResponseBodySizeBytes is { } size)
                {
                    json.WriteNumber("responseBodySizeBytes", size);
                }
                else
                {
                    json.WriteNull("responseBodySizeBytes");
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    private static string Milliseconds(TimeSpan total) =>
        Math.Round(total.TotalMilliseconds, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes.ToString(CultureInfo.InvariantCulture)} B",
        < 1024 * 1024 => $"{(bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)} KB",
        _ => $"{(bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} MB",
    };

    /// <summary>
    /// A saved URL or method can hold anything the user typed, including a refused request's tabs,
    /// newlines, or terminal escape sequences. Percent-encode control characters so a line stays one
    /// line and nothing reaches the terminal as a command.
    /// </summary>
    private static string Printable(string text)
    {
        if (!text.Any(char.IsControl))
        {
            return text;
        }

        var escaped = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (char.IsControl(c))
            {
                foreach (var b in Encoding.UTF8.GetBytes(c.ToString()))
                {
                    escaped.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            else
            {
                escaped.Append(c);
            }
        }

        return escaped.ToString();
    }

    public static readonly string Help =
        $"""
        Usage: inu history [options]

        Lists the requests inu has saved, oldest first, ending with the most recent.
        On a terminal it prints a table; piped, it prints one tab-separated line per
        entry (id, start time in UTC, method, status, time in ms, body size in bytes,
        URL) with no heading.

        Options:
              --host <host>            Only requests to this host (exact, ignoring case).
              --status <code>          Only this final status: 404, or a class such as 5xx.
                                       A request that got no response shows how it ended
                                       (timedOut, connectFailed, ...) and never matches.
              --since <time>           Only requests started at or after this time.
              --until <time>           Only requests started before this time.
                                       A time is relative (30m, 2h, 7d, 1w ago), a date
                                       (2026-12-08, local time), a local date and time
                                       (2026-12-08T14:30), or ISO 8601 with Z or an offset.
                                       --until with a date includes that whole day.
          -n, --limit <count>          The most recent <count> matches. {HistoryArguments.DefaultLimit} by default.
              --all                    Every match.
              --json                   Print one JSON array of entries instead.
          -h, --help                   Print this help.

        History is kept in one database shared with the INU app: under %LOCALAPPDATA%\INU
        on Windows, ~/Library/Application Support/INU on macOS. It keeps requests as sent,
        Authorization headers included. 'inu send --no-save' or INU_NO_HISTORY=1 keeps a
        request out of it. INU's setting 'Keep history bodies over 8 MB whole' keeps larger
        bodies whole for every send; INU_HISTORY_FULL_BODIES=1 or =0 decides for one run.

        """;
}
