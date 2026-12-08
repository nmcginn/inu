using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Inu.Cli.History;

/// <summary><c>inu history</c>'s argv (decision 53). It has no curl counterpart, so its options are inu's own.</summary>
internal sealed class HistoryArguments
{
    /// <summary>How many entries are listed without <c>-n</c> or <c>--all</c>.</summary>
    public const int DefaultLimit = 20;

    private static readonly string[] Options = ["--host", "--status", "--since", "--until", "--limit", "--all", "--json", "--help"];

    public string? Host { get; private set; }

    public (int Min, int Max)? Status { get; private set; }

    public DateTimeOffset? Since { get; private set; }

    public DateTimeOffset? Until { get; private set; }

    /// <summary><c>null</c> for every match.</summary>
    public int? Limit { get; private set; } = DefaultLimit;

    public bool Json { get; private set; }

    public bool Help { get; private set; }

    /// <param name="now">The current time, for relative times such as <c>2h</c>.</param>
    /// <param name="zone">The user's time zone, for dates and times without an offset.</param>
    public static bool TryParse(
        IReadOnlyList<string> args,
        DateTimeOffset now,
        TimeZoneInfo zone,
        [NotNullWhen(true)] out HistoryArguments? parsed,
        [NotNullWhen(false)] out string? error)
    {
        var result = new HistoryArguments();
        parsed = null;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string? Value()
            {
                if (i + 1 < args.Count)
                {
                    return args[++i];
                }

                return null;
            }

            switch (arg)
            {
                case "-h" or "--help":
                    result.Help = true;
                    break;
                case "--json":
                    result.Json = true;
                    break;
                case "--all":
                    result.Limit = null;
                    break;
                case "--host":
                    if (Value() is not { Length: > 0 } host)
                    {
                        error = "--host needs a host name, such as --host api.example.com.";
                        return false;
                    }

                    result.Host = host;
                    break;
                case "--status":
                    if (!TryParseStatus(Value(), out var status))
                    {
                        error = "--status needs a status code such as 404, or a class such as 5xx.";
                        return false;
                    }

                    result.Status = status;
                    break;
                case "--since" or "--until":
                    var text = Value();
                    if (!TryParseTime(text, now, zone, endOfDay: arg == "--until", out var time))
                    {
                        error = $"{arg} needs a time such as 30m, 2h, 7d, 2026-12-08, or 2026-12-08T14:30; '{text}' isn't one.";
                        return false;
                    }

                    if (arg == "--since")
                    {
                        result.Since = time;
                    }
                    else
                    {
                        result.Until = time;
                    }

                    break;
                case "-n" or "--limit":
                    if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit < 1)
                    {
                        error = $"{arg} needs a number of entries, 1 or more. --all lists every entry.";
                        return false;
                    }

                    result.Limit = limit;
                    break;
                default:
                    error = arg.StartsWith('-')
                        ? $"'inu history' has no option '{arg}'.{Suggest(arg)} Run 'inu history --help' to see what it takes."
                        : $"'inu history' takes no arguments, only options; got '{arg}'. Use --host to filter by host.";
                    return false;
            }
        }

        parsed = result;
        error = null;
        return true;
    }

    private static string Suggest(string typed)
    {
        // An attached value (--limit=5) is the commonest slip; otherwise the nearest spelling.
        var name = typed.Split('=')[0];
        if (name != typed && Options.Contains(name))
        {
            return $" Give its value separately: {name} {typed[(name.Length + 1)..]}.";
        }

        var nearest = Options.MinBy(o => Distance(o, name));
        return nearest is not null && Distance(nearest, name) <= 2 ? $" Did you mean '{nearest}'?" : "";
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var current = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = current;
            }
        }

        return row[b.Length];
    }

    private static bool TryParseStatus(string? text, out (int Min, int Max) status)
    {
        status = default;
        if (text is null)
        {
            return false;
        }

        if (text.Length == 3 && text[0] is >= '1' and <= '5' && text[1..].Equals("xx", StringComparison.OrdinalIgnoreCase))
        {
            var first = (text[0] - '0') * 100;
            status = (first, first + 99);
            return true;
        }

        if (text.Length == 3 && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var code) && code >= 100)
        {
            status = (code, code);
            return true;
        }

        return false;
    }

    private static readonly string[] LocalFormats =
    [
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss",
    ];

    /// <summary>
    /// A relative time (<c>30m</c> ago), a date (local midnight; for <c>--until</c>, the end of that
    /// day, so <c>--since 2026-12-08 --until 2026-12-08</c> is that whole day), a local date and
    /// time, or an ISO 8601 time with <c>Z</c> or an offset.
    /// </summary>
    private static bool TryParseTime(string? text, DateTimeOffset now, TimeZoneInfo zone, bool endOfDay, out DateTimeOffset time)
    {
        time = default;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        // A number and a unit, without a Regex: the CLI doesn't otherwise carry the engine.
        if (text.Length is >= 2 and <= 7 && text[..^1].All(char.IsAsciiDigit) && "smhdw".Contains(text[^1], StringComparison.Ordinal))
        {
            var amount = int.Parse(text[..^1], CultureInfo.InvariantCulture);
            var span = text[^1] switch
            {
                's' => TimeSpan.FromSeconds(amount),
                'm' => TimeSpan.FromMinutes(amount),
                'h' => TimeSpan.FromHours(amount),
                'd' => TimeSpan.FromDays(amount),
                _ => TimeSpan.FromDays(7 * amount),
            };
            time = now - span;
            return true;
        }

        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            var day = endOfDay ? date.AddDays(1) : date;
            time = Local(day.ToDateTime(TimeOnly.MinValue), zone);
            return true;
        }

        if (DateTime.TryParseExact(text, LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            time = Local(local, zone);
            return true;
        }

        // An explicit offset or Z: the instant exactly as given.
        if (text.Length > 10 && (text.EndsWith('Z') || text[10..].Contains('+', StringComparison.Ordinal) || text[10..].Contains('-', StringComparison.Ordinal))
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            time = exact;
            return true;
        }

        return false;
    }

    private static DateTimeOffset Local(DateTime wallClock, TimeZoneInfo zone)
    {
        // A wall-clock time skipped by a daylight-saving change has no instant; move past the gap.
        while (zone.IsInvalidTime(wallClock))
        {
            wallClock = wallClock.AddMinutes(30);
        }

        return new DateTimeOffset(wallClock, zone.GetUtcOffset(wallClock));
    }
}
