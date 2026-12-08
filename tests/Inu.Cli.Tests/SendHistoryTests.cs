using System.Text;
using System.Text.Json;
using Inu.Core.History;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// Every <c>inu send</c> is saved to history (PLAN §4.3, §4.4), after the body is printed, and a
/// store that can't be written only ever costs a warning.
/// </summary>
public sealed class SendHistoryTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    private static async Task<IReadOnlyList<HistorySummary>> ListAsync(string directory)
    {
        var listed = await new HistoryStore(new HistoryStoreOptions { Directory = directory }).ListAsync(new HistoryFilter(), TestContext.Current.CancellationToken);
        Assert.True(listed.Succeeded, listed.Error);
        return listed.Entries;
    }

    [Fact]
    public async Task A_send_is_saved_with_the_request_exactly_as_sent()
    {
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { HistoryDirectory = history };

        var run = await cli.RunAsync("send", "-X", "PATCH", "-H", "x-Mixed: 1", "-H", "X-MIXED: 2", "-H", "X-Tight:3", "--data-binary", "body", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        var summary = Assert.Single(await ListAsync(history));
        var entry = (await new HistoryStore(new HistoryStoreOptions { Directory = history }).GetAsync(summary.Id, TestContext.Current.CancellationToken)).Entry!;
        // What the echo server received is what history holds, byte for byte, when sent again.
        var engine = new Inu.Core.Http.RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System);
        var resent = await engine.SendAsync(entry.Request.ToRequestSpec()!, entry.Options, TestContext.Current.CancellationToken);
        Assert.Equal(run.StdoutBytes, resent.Response!.Body.ToArray());
        Assert.Equal(("PATCH", 200), (summary.Method, summary.StatusCode));
        Assert.Equal(run.StdoutBytes, entry.Exchanges[0].Response!.Body.Content.ToArray());
    }

    [Fact]
    public async Task The_body_is_printed_before_history_is_written()
    {
        var history = TempDirectory.CreateEmpty();
        var database = Path.Join(history, "history.db");
        var stdout = new ObservingStream(() => File.Exists(database));
        using var stderr = new MemoryStream();
        var host = new CliHost { Stdout = stdout, Stderr = stderr, WorkingDirectory = history, HistoryDirectory = history, Resolver = FakeHostResolver.Loopback() };

        var exitCode = await CliApp.RunAsync(["send", Server.Url("/echo")], host, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.Equal([false], stdout.ObservedAtEachWrite.Distinct());
        Assert.True(File.Exists(database));
    }

    [Fact]
    public async Task With_json_result_history_is_written_first_so_the_object_carries_the_id()
    {
        var history = TempDirectory.CreateEmpty();
        var database = Path.Join(history, "history.db");
        var stdout = new ObservingStream(() => File.Exists(database));
        using var stderr = new MemoryStream();
        var host = new CliHost { Stdout = stdout, Stderr = stderr, WorkingDirectory = history, HistoryDirectory = history, Resolver = FakeHostResolver.Loopback() };

        var exitCode = await CliApp.RunAsync(["send", "--json-result", Server.Url("/echo")], host, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.Equal([true], stdout.ObservedAtEachWrite.Distinct());
        using var json = JsonDocument.Parse(stdout.ToArray());
        Assert.Equal(Assert.Single(await ListAsync(history)).Id, json.RootElement.GetProperty("historyId").GetString());
    }

    [Fact]
    public async Task No_save_keeps_a_send_out_of_history()
    {
        var history = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", "--no-save", "--json-result", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(await ListAsync(history));
        Assert.Empty(Directory.EnumerateFileSystemEntries(history));
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("historyId").ValueKind);
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("yes", false)]
    [InlineData("0", true)]
    [InlineData("", true)]
    public async Task INU_NO_HISTORY_set_to_anything_but_empty_or_0_turns_saving_off(string value, bool saved)
    {
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { HistoryDirectory = history, Environment = new Dictionary<string, string> { ["INU_NO_HISTORY"] = value } };

        var run = await cli.RunAsync("send", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(saved ? 1 : 0, (await ListAsync(history)).Count);
    }

    [Fact]
    public async Task Verbose_says_where_the_send_was_saved()
    {
        var history = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", "-v", "-u", "admin:hunter2", "-H", "Cookie: a=b", Server.Url("/echo"));

        var id = Assert.Single(await ListAsync(history)).Id;
        Assert.EndsWith($"\n* Saved to history as {id}\n", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Credentials_from_u_and_a_Cookie_header_are_saved_so_the_entry_resends_exactly_as_sent()
    {
        // History keeps requests as sent, secrets included (decision 51); only --json-result
        // redacts them, and inu history never prints headers at all.
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { HistoryDirectory = history };

        var run = await cli.RunAsync("send", "-u", "admin:hunter2", "-H", "Cookie: session=c00kie77", "-H", "Proxy-Authorization: Bearer t0k", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        var id = Assert.Single(await ListAsync(history)).Id;
        var entry = (await new HistoryStore(new HistoryStoreOptions { Directory = history }).GetAsync(id, TestContext.Current.CancellationToken)).Entry!;
        Assert.Contains(new Inu.Core.Http.HttpHeader("Authorization", "Basic YWRtaW46aHVudGVyMg=="), entry.Request.Headers);
        Assert.Contains(new Inu.Core.Http.HttpHeader("Cookie", "session=c00kie77"), entry.Request.Headers);
        var engine = new Inu.Core.Http.RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System);
        var resent = await engine.SendAsync(entry.Request.ToRequestSpec()!, entry.Options, TestContext.Current.CancellationToken);
        Assert.Equal(run.StdoutBytes, resent.Response!.Body.ToArray());

        var table = await cli.RunAsync("history");
        var json = await cli.RunAsync("history", "--json");
        Assert.DoesNotContain("hunter2", table.Stdout + json.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("YWRtaW46aHVudGVyMg==", table.Stdout + json.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("0", true)]
    [InlineData("1", false)]
    public async Task INU_HISTORY_FULL_BODIES_keeps_a_body_over_8_MB_whole(string? value, bool truncated)
    {
        var history = TempDirectory.CreateEmpty();
        var body = new byte[(8 * 1024 * 1024) + 100];
        body.AsSpan().Fill((byte)'b');
        Server.RouteBytes($"/history/large-{value ?? "unset"}", body);
        var environment = value is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["INU_HISTORY_FULL_BODIES"] = value };

        var run = await (Cli.Piped with { HistoryDirectory = history, Environment = environment }).RunAsync("send", Server.Url($"/history/large-{value ?? "unset"}"));

        Assert.Equal(body.Length, run.StdoutBytes.Length);
        var id = Assert.Single(await ListAsync(history)).Id;
        var stored = (await new HistoryStore(new HistoryStoreOptions { Directory = history }).GetAsync(id, TestContext.Current.CancellationToken)).Entry!.Exchanges[0].Response!.Body;
        Assert.Equal(truncated, stored.Truncated);
        Assert.Equal(truncated ? 8 * 1024 * 1024 : body.Length, stored.Content.Length);
        Assert.Equal(body.Length, stored.OriginalSizeBytes);
    }

    [Fact]
    public async Task An_unwritable_history_directory_still_prints_the_body_and_only_warns()
    {
        var parent = TempDirectory.CreateEmpty();
        var blocker = Path.Join(parent, "a-file");
        await File.WriteAllTextAsync(blocker, "", TestContext.Current.CancellationToken);
        var history = Path.Join(blocker, "inu");
        Server.RouteBytes("/history/unwritable", "the body"u8.ToArray());

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", Server.Url("/history/unwritable"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("the body", run.Stdout);
        Assert.StartsWith($"inu: warning: this request wasn't saved to history: couldn't save to history in '{history}': ", run.Stderr, StringComparison.Ordinal);
        Assert.EndsWith(" The response is unaffected; --no-save or INU_NO_HISTORY=1 skips saving.\n", run.Stderr, StringComparison.Ordinal);
        Assert.Single(run.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task A_full_disk_doesnt_change_the_exit_code_of_a_failing_send()
    {
        Server.Route("/history/full", context =>
        {
            context.Response.StatusCode = 500;
            return context.Response.Body.WriteAsync(new byte[300 * 1024]).AsTask();
        });

        var run = await (Cli.Piped with { FileSystem = new FullDiskFileSystem() }).RunAsync("send", "-f", Server.Url("/history/full"));

        Assert.Equal(ExitCodes.HttpError, run.ExitCode);
        Assert.Contains("-f treats a 4xx or 5xx as a failure", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("inu: warning: this request wasn't saved to history", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("No space left on device", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_home_directory_the_body_still_prints_and_inu_says_what_to_set()
    {
        Server.RouteBytes("/history/nohome", "ok"u8.ToArray());

        var run = await (Cli.Piped with { NoHistoryDirectory = true }).RunAsync("send", Server.Url("/history/nohome"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("ok", run.Stdout);
        Assert.Contains("set HOME (LOCALAPPDATA on Windows)", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transport_failure_is_saved_with_how_it_ended_and_still_exits_2()
    {
        var history = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", "http://127.0.0.1:1/");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        var entry = Assert.Single(await ListAsync(history));
        Assert.Equal(Inu.Core.Http.SendOutcome.ConnectFailed, entry.Outcome);
        Assert.DoesNotContain("warning", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ctrl_C_mid_request_is_recorded_as_cancelled_with_nothing_printed()
    {
        var history = TempDirectory.CreateEmpty();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Server.Route("/history/hang", async context =>
        {
            arrived.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = (Cli.Piped with { HistoryDirectory = history }).RunAsync(interrupt.Token, "send", Server.Url("/history/hang"));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await interrupt.CancelAsync();
        var run = await running;

        Assert.Equal(ExitCodes.Cancelled, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        Assert.Equal(Inu.Core.Http.SendOutcome.Cancelled, Assert.Single(await ListAsync(history)).Outcome);
    }

    /// <summary>A stdout that records, at each write, whatever <paramref name="observe"/> says then.</summary>
    private sealed class ObservingStream(Func<bool> observe) : MemoryStream
    {
        public List<bool> ObservedAtEachWrite { get; } = [];

        // Both overloads observe once and go straight to MemoryStream's array write: for a derived
        // type, MemoryStream's span overload falls back to the array one, so routing one through
        // the other would recurse.
        public override void Write(ReadOnlySpan<byte> buffer) => Write(buffer.ToArray(), 0, buffer.Length);

        public override void Write(byte[] buffer, int offset, int count)
        {
            ObservedAtEachWrite.Add(observe());
            base.Write(buffer, offset, count);
        }
    }
}
