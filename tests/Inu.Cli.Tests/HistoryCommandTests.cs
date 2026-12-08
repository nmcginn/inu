using System.Text.Json;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.Cli.Tests;

/// <summary><c>inu history</c>: the table, the tab-separated pipe form, <c>--json</c>, the filters, and refusals (decision 53).</summary>
public sealed class HistoryCommandTests
{
    // 14:00 in UTC+9, so local-time handling is visible: the table shows 23:00.
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 14, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.CreateCustomTimeZone("Test+9", TimeSpan.FromHours(9), "Test+9", "Test+9");

    private static Cli Piped(string history) => Cli.Piped with { HistoryDirectory = history, Time = new FixedTime(Now, Tokyo) };

    private static Cli Terminal(string history) => Cli.Terminal with { HistoryDirectory = history, Time = new FixedTime(Now, Tokyo), StdoutSupportsColor = false };

    /// <summary>Four entries: two to api.test, a 404 an hour ago, and a connect failure; plus <paramref name="extra"/> more.</summary>
    private static async Task<string> SeededAsync(int extra = 0)
    {
        var history = TempDirectory.CreateEmpty();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        async Task SaveAsync(string method, string url, int? status, DateTimeOffset at, long bodyBytes = 2, SendOutcome outcome = SendOutcome.Completed)
        {
            var request = new RequestSpec(method, url, []);
            ReceivedResponse? response = status is { } code
                ? new ReceivedResponse { HttpVersion = "HTTP/1.1", StatusCode = code, ReasonPhrase = "", Headers = [], Body = MessageBody.FromBytes(new byte[bodyBytes]), EncodedSizeBytes = bodyBytes }
                : null;
            var timing = new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(12.4));
            var saved = await store.SaveAsync(
                new HistoryRecord
                {
                    Request = request,
                    Options = SendOptions.Default,
                    Result = new SendResult(outcome, [new Exchange(request, default, response, timing, null)], null),
                    StartedAt = at,
                    Source = HistorySource.Cli,
                },
                TestContext.Current.CancellationToken);
            Assert.True(saved.Saved, saved.Error);
        }

        await SaveAsync("GET", "http://api.test/health", 200, Now.AddDays(-2));
        await SaveAsync("POST", "https://API.test:8443/items", 201, Now.AddHours(-3), bodyBytes: 1536);
        await SaveAsync("GET", "http://other.test/missing", 404, Now.AddHours(-1), bodyBytes: 3 * 1024 * 1024);
        await SaveAsync("GET", "http://127.0.0.1:1/down", null, Now.AddMinutes(-5), outcome: SendOutcome.ConnectFailed);
        for (var i = 0; i < extra; i++)
        {
            await SaveAsync("GET", $"http://bulk.test/{i}", 200, Now.AddDays(-30).AddMinutes(i));
        }

        return history;
    }

    private static string[] Lines(CliRun run) => run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task Piped_it_prints_one_tab_separated_line_per_entry_oldest_first_with_no_heading()
    {
        var history = await SeededAsync();

        var run = await Piped(history).RunAsync("history");

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        var lines = Lines(run);
        Assert.Equal(4, lines.Length);
        var fields = lines[1].Split('\t');
        Assert.Matches("^[0-9a-f]{8}$", fields[0]);
        Assert.Equal(["2026-12-08T11:00:00.000Z", "POST", "201", "12", "1536", "https://API.test:8443/items"], fields[1..]);
        Assert.Equal(["connectFailed", "", "http://127.0.0.1:1/down"], lines[3].Split('\t')[3..].Where((_, i) => i != 1));
    }

    [Fact]
    public async Task On_a_terminal_it_prints_an_aligned_table_in_local_time()
    {
        var history = await SeededAsync();

        var run = await Terminal(history).RunAsync("history");

        var lines = Lines(run);
        Assert.Equal(5, lines.Length);
        Assert.Matches(@"^ID\s+STARTED\s+METHOD\s+STATUS\s+TIME\s+SIZE\s+URL$", lines[0]);
        Assert.Matches(@"^[0-9a-f]{8}  2026-12-08 20:00:00  POST\s+201\s+12 ms\s+1\.5 KB  https://API\.test:8443/items$", lines[2]);
        Assert.Matches(@"^[0-9a-f]{8}  2026-12-08 22:00:00  GET\s+404\s+12 ms\s+3\.0 MB  http://other\.test/missing$", lines[3]);
        Assert.Matches(@"^[0-9a-f]{8}  2026-12-08 22:55:00  GET\s+connectFailed  12 ms\s+-  http://127\.0\.0\.1:1/down$", lines[4]);
        // Every row puts the URL in the same column.
        Assert.Single(lines.Select(l => l.IndexOf(l.Split("  ", StringSplitOptions.RemoveEmptyEntries)[^1], StringComparison.Ordinal)).Distinct());
    }

    [Fact]
    public async Task Json_prints_one_array_of_entries()
    {
        var history = await SeededAsync();

        var run = await Piped(history).RunAsync("history", "--json");

        Assert.Single(Lines(run));
        using var json = JsonDocument.Parse(run.StdoutBytes);
        var entries = json.RootElement.EnumerateArray().ToList();
        Assert.Equal(4, entries.Count);
        var post = entries[1];
        Assert.Equal("2026-12-08T11:00:00.000Z", post.GetProperty("startedAt").GetString());
        Assert.Equal(("cli", "POST", "https://API.test:8443/items", "api.test", "completed"), (post.GetProperty("source").GetString(), post.GetProperty("method").GetString(), post.GetProperty("url").GetString(), post.GetProperty("host").GetString(), post.GetProperty("outcome").GetString()));
        Assert.Equal((201, 12.4, 1536L), (post.GetProperty("statusCode").GetInt32(), post.GetProperty("totalMs").GetDouble(), post.GetProperty("responseBodySizeBytes").GetInt64()));
        Assert.Equal(JsonValueKind.Null, entries[3].GetProperty("statusCode").ValueKind);
        Assert.Equal("connectFailed", entries[3].GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Json_on_a_terminal_is_indented()
    {
        var history = await SeededAsync();

        var run = await Terminal(history).RunAsync("history", "--json");

        Assert.StartsWith("[\n  {\n    \"id\": ", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task By_default_the_20_most_recent_are_listed_and_all_and_n_change_that()
    {
        var history = await SeededAsync(extra: 30);

        Assert.Equal(20, Lines(await Piped(history).RunAsync("history")).Length);
        Assert.Equal(34, Lines(await Piped(history).RunAsync("history", "--all")).Length);
        var two = Lines(await Piped(history).RunAsync("history", "-n", "2"));
        Assert.Equal(["http://other.test/missing", "http://127.0.0.1:1/down"], two.Select(l => l.Split('\t')[^1]));
    }

    [Theory]
    [InlineData(new[] { "--host", "API.TEST" }, new[] { "http://api.test/health", "https://API.test:8443/items" })]
    [InlineData(new[] { "--status", "4xx" }, new[] { "http://other.test/missing" })]
    [InlineData(new[] { "--status", "201" }, new[] { "https://API.test:8443/items" })]
    [InlineData(new[] { "--since", "2h" }, new[] { "http://other.test/missing", "http://127.0.0.1:1/down" })]
    [InlineData(new[] { "--since", "1d", "--until", "30m" }, new[] { "https://API.test:8443/items", "http://other.test/missing" })]
    // Dates are local (UTC+9 here): 2026-12-08 runs from 2026-12-07T15:00Z to 2026-12-08T15:00Z.
    [InlineData(new[] { "--since", "2026-12-08", "--until", "2026-12-08" }, new[] { "https://API.test:8443/items", "http://other.test/missing", "http://127.0.0.1:1/down" })]
    [InlineData(new[] { "--until", "2026-12-08T21:00" }, new[] { "http://api.test/health", "https://API.test:8443/items" })]
    [InlineData(new[] { "--since", "2026-12-08T12:30:00Z" }, new[] { "http://other.test/missing", "http://127.0.0.1:1/down" })]
    [InlineData(new[] { "--host", "api.test", "--status", "2xx", "--since", "1w" }, new[] { "http://api.test/health", "https://API.test:8443/items" })]
    [InlineData(new[] { "--host", "api.test", "--since", "1d" }, new[] { "https://API.test:8443/items" })]
    public async Task Filters_select_by_host_status_and_time(string[] filter, string[] urls)
    {
        var history = await SeededAsync();

        var run = await Piped(history).RunAsync(["history", .. filter]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(urls, Lines(run).Select(l => l.Split('\t')[^1]));
    }

    [Theory]
    [InlineData(new[] { "--hots", "x" }, "'inu history' has no option '--hots'. Did you mean '--host'?")]
    [InlineData(new[] { "--limit=5" }, "Give its value separately: --limit 5.")]
    [InlineData(new[] { "api.test" }, "'inu history' takes no arguments, only options; got 'api.test'. Use --host to filter by host.")]
    [InlineData(new[] { "--status", "4x" }, "--status needs a status code such as 404, or a class such as 5xx.")]
    [InlineData(new[] { "--status", "99" }, "--status needs a status code such as 404, or a class such as 5xx.")]
    [InlineData(new[] { "--since", "yesterday" }, "--since needs a time such as 30m, 2h, 7d, 2026-12-08, or 2026-12-08T14:30; 'yesterday' isn't one.")]
    [InlineData(new[] { "--until" }, "--until needs a time such as")]
    [InlineData(new[] { "-n", "0" }, "-n needs a number of entries, 1 or more. --all lists every entry.")]
    [InlineData(new[] { "--host" }, "--host needs a host name")]
    public async Task A_bad_option_is_refused_by_name_with_exit_1(string[] args, string message)
    {
        var run = await Piped(TempDirectory.CreateEmpty()).RunAsync(["history", .. args]);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains(message, run.Stderr, StringComparison.Ordinal);
        Assert.StartsWith("inu: ", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_history_yet_is_not_an_error()
    {
        var history = TempDirectory.CreateEmpty();

        var piped = await Piped(history).RunAsync("history");
        var terminal = await Terminal(history).RunAsync("history");
        var json = await Piped(history).RunAsync("history", "--json");

        Assert.Equal((0, "", ""), (piped.ExitCode, piped.Stdout, piped.Stderr));
        Assert.Equal((0, "", "No history entries match.\n"), (terminal.ExitCode, terminal.Stdout, terminal.Stderr));
        Assert.Equal("[]\n", json.Stdout);
        Assert.Empty(Directory.EnumerateFileSystemEntries(history));
    }

    [Fact]
    public async Task A_damaged_database_is_an_error_that_says_what_to_do()
    {
        var history = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Join(history, "history.db"), new string('x', 4096), TestContext.Current.CancellationToken);

        var run = await Piped(history).RunAsync("history");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("isn't a readable history database. It may be damaged; move it aside to start a new history.", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_home_directory_it_says_what_to_set()
    {
        var run = await (Cli.Piped with { NoHistoryDirectory = true }).RunAsync("history");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("set HOME (LOCALAPPDATA on Windows)", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Control_characters_in_a_saved_URL_are_escaped_so_they_cant_drive_the_terminal()
    {
        // The engine refuses such a URL, but history keeps a refused request as it was given,
        // and the GUI may save anything a user pasted.
        var history = TempDirectory.CreateEmpty();
        var request = new RequestSpec("GET", "http://evil.test/\u001b[2J\tx", []);
        await new HistoryStore(new HistoryStoreOptions { Directory = history }).SaveAsync(
            new HistoryRecord { Request = request, Options = SendOptions.Default, Result = new SendResult(SendOutcome.InvalidRequest, [], "refused"), StartedAt = Now, Source = HistorySource.Gui },
            TestContext.Current.CancellationToken);

        var run = await Terminal(history).RunAsync("history");

        Assert.Contains("http://evil.test/%1B[2J%09x", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', run.Stdout);
    }

    [Fact]
    public async Task Sends_from_the_CLI_appear_in_inu_history()
    {
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { HistoryDirectory = history };
        await cli.RunAsync("send", "http://127.0.0.1:1/first");
        await cli.RunAsync("send", "-X", "DELETE", "http://127.0.0.1:1/second");

        var run = await cli.RunAsync("history");

        Assert.Equal(["GET\tconnectFailed", "DELETE\tconnectFailed"], Lines(run).Select(l => string.Join('\t', l.Split('\t')[2..4])));
    }

    [Fact]
    public async Task Help_lists_every_option_and_where_history_lives()
    {
        var run = await Piped(TempDirectory.CreateEmpty()).RunAsync("history", "--help");

        Assert.Equal(0, run.ExitCode);
        foreach (var option in new[] { "--host", "--status", "--since", "--until", "--limit", "--all", "--json", "--help" })
        {
            Assert.Contains(option, run.Stdout, StringComparison.Ordinal);
        }

        Assert.Contains("%LOCALAPPDATA%\\INU", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inu_help_lists_the_history_command_and_a_typo_gets_a_suggestion()
    {
        var help = await Piped(TempDirectory.CreateEmpty()).RunAsync("--help");
        var typo = await Piped(TempDirectory.CreateEmpty()).RunAsync("histroy");

        Assert.Contains("inu history [options]", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("unknown command 'histroy'. Did you mean 'history'?", typo.Stderr, StringComparison.Ordinal);
    }

    private sealed class FixedTime(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => zone;
    }
}
