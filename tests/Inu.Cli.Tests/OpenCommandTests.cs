using System.Collections.Concurrent;
using System.Diagnostics;
using Inu.Cli.Open;
using Inu.Core.Handoff;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// <c>inu open</c> in-process (M7, decision 80): an id handed to a listening GUI over a real pipe,
/// INU started on it when nothing listens, and refusals for ids history doesn't have.
/// </summary>
public sealed class OpenCommandTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A history directory holding <paramref name="count"/> sends, oldest first, and their ids.</summary>
    private static async Task<(string Directory, string[] Ids)> HistoryWithAsync(int count)
    {
        var directory = TempDirectory.CreateEmpty();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory });
        var ids = new string[count];
        for (var i = 0; i < count; i++)
        {
            var request = new RequestSpec("GET", $"http://api.test/{i}", []);
            var saved = await store.SaveAsync(
                new HistoryRecord
                {
                    Request = request,
                    Options = SendOptions.Default,
                    Result = new SendResult(SendOutcome.ConnectFailed, [], "refused"),
                    StartedAt = new DateTimeOffset(2026, 12, 8, 9, i, 0, TimeSpan.Zero),
                    Source = HistorySource.Cli,
                },
                Token);
            ids[i] = saved.Id!;
        }

        return (directory, ids);
    }

    private sealed class Gui
    {
        public ConcurrentQueue<string> Ids { get; } = new();

        public ConcurrentQueue<GuiLaunchCommand> Launches { get; } = new();

        public Task<string?> LaunchAsync(GuiLaunchCommand command, CancellationToken cancellationToken)
        {
            Launches.Enqueue(command);
            return Task.FromResult<string?>(null);
        }
    }

    private static async Task<OpenListener> ListenAsync(string endpoint, Gui gui)
    {
        var started = await OpenListener.StartAsync(endpoint, new PhysicalFileSystem(), gui.Ids.Enqueue, Token);
        Assert.Equal(OpenListenStatus.Listening, started.Status);
        return started.Listener!;
    }

    [Fact]
    public async Task With_INU_listening_inu_open_hands_it_the_id_and_starts_nothing()
    {
        var (history, ids) = await HistoryWithAsync(3);
        var endpoint = HandoffPipes.UniqueEndpoint();
        var gui = new Gui();
        await using var listener = await ListenAsync(endpoint, gui);

        var run = await (Cli.Piped with { HistoryDirectory = history, OpenEndpoint = endpoint, LaunchGui = gui.LaunchAsync }).RunAsync("open", ids[1]);

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
        Assert.Equal([ids[1]], gui.Ids);
        Assert.Empty(gui.Launches);
    }

    [Fact]
    public async Task Bare_inu_open_hands_over_the_latest_entry()
    {
        var (history, ids) = await HistoryWithAsync(3);
        var endpoint = HandoffPipes.UniqueEndpoint();
        var gui = new Gui();
        await using var listener = await ListenAsync(endpoint, gui);

        var run = await (Cli.Piped with { HistoryDirectory = history, OpenEndpoint = endpoint, LaunchGui = gui.LaunchAsync }).RunAsync("open");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([ids[2]], gui.Ids);
    }

    [Fact]
    public async Task An_id_typed_in_capitals_is_the_same_id()
    {
        var (history, ids) = await HistoryWithAsync(1);
        var endpoint = HandoffPipes.UniqueEndpoint();
        var gui = new Gui();
        await using var listener = await ListenAsync(endpoint, gui);

        var run = await (Cli.Piped with { HistoryDirectory = history, OpenEndpoint = endpoint }).RunAsync("open", ids[0].ToUpperInvariant());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([ids[0]], gui.Ids);
    }

    [Fact]
    public async Task With_nothing_listening_inu_open_starts_INU_on_the_entry_with_this_platforms_command()
    {
        var (history, ids) = await HistoryWithAsync(2);
        var gui = new Gui();
        var clock = Stopwatch.StartNew();

        var run = await (Cli.Piped with { HistoryDirectory = history, LaunchGui = gui.LaunchAsync, InuDirectory = "/opt/INU/bin" }).RunAsync("open", ids[0]);

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        var expected = GuiLaunch.For(HistoryLocation.CurrentPlatform, "/opt/INU/bin", ids[0]);
        var launched = Assert.Single(gui.Launches);
        Assert.Equal((expected.Kind, expected.FileName), (launched.Kind, launched.FileName));
        Assert.Equal(expected.Arguments, launched.Arguments);
        Assert.Equal(["--open", ids[0]], launched.Arguments.TakeLast(2));
        Assert.True(clock.ElapsedMilliseconds < 3_000, $"took {clock.ElapsedMilliseconds} ms to find nothing listening");
    }

    [Fact]
    public async Task With_no_endpoint_at_all_inu_open_starts_INU()
    {
        var (history, _) = await HistoryWithAsync(1);
        var gui = new Gui();
        var dir = TempDirectory.CreateEmpty();
        var host = new CliHost
        {
            Stdout = new MemoryStream(),
            Stderr = new MemoryStream(),
            WorkingDirectory = dir,
            HistoryDirectory = history,
            OpenEndpoint = null,
            LaunchGui = gui.LaunchAsync,
        };

        Assert.Equal(0, await CliApp.RunAsync(["open"], host, Token));
        Assert.Single(gui.Launches);
    }

    [Fact]
    public async Task A_launch_that_fails_says_why_and_exits_1()
    {
        var (history, ids) = await HistoryWithAsync(1);

        var run = await (Cli.Piped with
        {
            HistoryDirectory = history,
            LaunchGui = (_, _) => Task.FromResult<string?>("couldn't find the INU app at '/opt/INU/INU'."),
        }).RunAsync("open", ids[0]);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal("inu: couldn't find the INU app at '/opt/INU/INU'.\n", run.Stderr);
    }

    [Fact]
    public async Task An_unknown_id_is_a_clear_error_with_exit_code_1_and_nothing_is_handed_over_or_started()
    {
        var (history, _) = await HistoryWithAsync(2);
        var endpoint = HandoffPipes.UniqueEndpoint();
        var gui = new Gui();
        await using var listener = await ListenAsync(endpoint, gui);

        var run = await (Cli.Piped with { HistoryDirectory = history, OpenEndpoint = endpoint, LaunchGui = gui.LaunchAsync }).RunAsync("open", "0badf00d");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("inu: there is no history entry '0badf00d'. Run 'inu history' to see the ids, or 'inu open' for the latest entry.\n", run.Stderr);
        Assert.Empty(gui.Ids);
        Assert.Empty(gui.Launches);
    }

    [Theory]
    [InlineData("not-an-id")]
    [InlineData("7f3a 2c01")]
    [InlineData("../../history.db")]
    [InlineData("000000000000000000000000000000000")]
    public async Task Something_that_cannot_be_an_id_is_refused_before_history_is_read(string typed)
    {
        var gui = new Gui();

        var run = await (Cli.Piped with { NoHistoryDirectory = true, LaunchGui = gui.LaunchAsync }).RunAsync("open", typed);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal($"inu: '{typed}' isn't a history id. Ids are 8 characters of 0-9 and a-f, as 'inu history' lists them.\n", run.Stderr);
        Assert.Empty(gui.Launches);
    }

    [Fact]
    public async Task Bare_inu_open_with_empty_history_says_there_is_nothing_to_open()
    {
        var gui = new Gui();

        var run = await (Cli.Piped with { LaunchGui = gui.LaunchAsync }).RunAsync("open");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal("inu: history is empty, so there is nothing to open. Send a request with 'inu send' first.\n", run.Stderr);
        Assert.Empty(gui.Launches);
    }

    [Fact]
    public async Task Without_a_history_directory_it_says_which_variable_to_set()
    {
        var run = await (Cli.Piped with { NoHistoryDirectory = true }).RunAsync("open");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("set HOME", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreadable_history_is_reported_not_thrown()
    {
        var history = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Combine(history, HistoryLocation.DatabaseFileName), "this is not a database", Token);

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("open");

        Assert.Equal(1, run.ExitCode);
        Assert.StartsWith("inu: couldn't read history", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--latest")]
    [InlineData("-x")]
    public async Task An_option_inu_open_does_not_have_is_refused_by_name(string option)
    {
        var run = await CliRun.OfAsync("open", option);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal($"inu: 'inu open' has no option '{option}'. It takes a history id, or nothing for the latest entry; run 'inu open --help' for more.\n", run.Stderr);
    }

    [Fact]
    public async Task Two_ids_are_refused_rather_than_opening_one_of_them()
    {
        var run = await CliRun.OfAsync("open", "00000001", "00000002");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal("inu: 'inu open' opens one entry at a time; got '00000001' and '00000002'. Run it once for each.\n", run.Stderr);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task Help_prints_usage_to_stdout_and_exits_0(string flag)
    {
        var run = await CliRun.OfAsync("open", flag);

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("Usage: inu open [id]\n", run.Stdout, StringComparison.Ordinal);
        Assert.Empty(run.StderrBytes);
    }

    [Fact]
    public async Task INU_running_but_not_answering_is_an_error_saying_so_and_INU_is_not_started_again()
    {
        var (history, ids) = await HistoryWithAsync(1);
        var endpoint = HandoffPipes.UniqueEndpoint();
        var gui = new Gui();
        await using var stuck = await HandoffPipes.MisbehavingListenerAsync(endpoint, answer: null);

        var run = await (Cli.Piped with { HistoryDirectory = history, OpenEndpoint = endpoint, LaunchGui = gui.LaunchAsync }).RunAsync("open", ids[0]);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal("inu: INU is running but didn't answer within 2 seconds. If it has stopped responding, close it and run inu open again.\n", run.Stderr);
        Assert.Empty(gui.Launches);
    }

    [Fact]
    public async Task Ctrl_C_while_waiting_for_INU_exits_130_within_100_ms()
    {
        var (history, ids) = await HistoryWithAsync(1);
        var endpoint = HandoffPipes.UniqueEndpoint();
        await using var stuck = await HandoffPipes.MisbehavingListenerAsync(endpoint, answer: null);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var running = (Cli.Piped with { HistoryDirectory = history, OpenEndpoint = endpoint }).RunAsync(cancel.Token, "open", ids[0]);
        await Task.Delay(300, Token);
        var clock = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var run = await running;

        Assert.Equal(130, run.ExitCode);
        Assert.True(clock.ElapsedMilliseconds < 100, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Windows_gets_the_chance_to_bring_INU_to_the_front_before_the_id_is_handed_over()
    {
        var (history, ids) = await HistoryWithAsync(1);
        var endpoint = HandoffPipes.UniqueEndpoint();
        var order = new ConcurrentQueue<string>();
        var started = await OpenListener.StartAsync(endpoint, new PhysicalFileSystem(), id => order.Enqueue("delivered " + id), Token);
        await using var listener = started.Listener!;
        var dir = TempDirectory.CreateEmpty();
        var host = new CliHost
        {
            Stdout = new MemoryStream(),
            Stderr = new MemoryStream(),
            WorkingDirectory = dir,
            HistoryDirectory = history,
            OpenEndpoint = endpoint,
            BeforeHandingOff = () => order.Enqueue("allowed"),
        };

        Assert.Equal(0, await CliApp.RunAsync(["open", ids[0]], host, Token));
        Assert.Equal(["allowed", "delivered " + ids[0]], order);
    }
}
