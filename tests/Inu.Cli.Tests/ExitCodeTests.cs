using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// PLAN §4.3's exit codes: 0 success, 1 usage error, 2 transport failure, 3 an HTTP error with
/// <c>-f</c>, 130 Ctrl+C. Each failure also says on stderr what went wrong and what to do next.
/// </summary>
public sealed class ExitCodeTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task A_completed_request_exits_0_even_for_a_404_without_fail_and_prints_its_body()
    {
        Server.Route("/exit/not-found-404", async context =>
        {
            context.Response.StatusCode = 404;
            await context.Response.Body.WriteAsync("no such dog"u8.ToArray(), context.RequestAborted);
        });

        var run = await CliRun.OfAsync("send", Server.Url("/exit/not-found-404"));

        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.Equal("no such dog", run.Stdout);
        Assert.Empty(run.StderrBytes);
    }

    [Theory]
    [InlineData(404, "Not Found")]
    [InlineData(500, "Internal Server Error")]
    public async Task Fail_makes_a_4xx_or_5xx_exit_3_and_writes_no_body(int status, string reason)
    {
        var directory = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { WorkingDirectory = directory }).RunAsync("send", "-f", "-o", "body.txt", Server.Url($"/status/{status}"));

        Assert.Equal(ExitCodes.HttpError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.False(File.Exists(Path.Combine(directory, "body.txt")));
        Assert.Contains($"inu: the server answered HTTP/1.1 {status} {reason}, and -f treats a 4xx or 5xx as a failure.", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fail_leaves_a_success_alone()
    {
        var run = await CliRun.OfAsync("send", "-f", Server.Url("/echo"));

        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.NotEmpty(run.StdoutBytes);
    }

    [Fact]
    public async Task A_host_that_doesnt_resolve_exits_2_naming_the_host()
    {
        var run = await (Cli.Piped with { Resolver = new FakeHostResolver() }).RunAsync("send", "http://nowhere.invalid/");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.StartsWith("inu: Couldn't resolve the host 'nowhere.invalid'", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_connection_exits_2_naming_the_address()
    {
        var port = UnusedPort();

        var run = await CliRun.OfAsync("send", $"http://127.0.0.1:{port}/");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.StartsWith($"inu: Couldn't connect to 127.0.0.1:{port}", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_untrusted_certificate_exits_2_and_k_gets_through()
    {
        var refused = await CliRun.OfAsync("send", Server.HttpsUrl("/echo"));
        var insecure = await CliRun.OfAsync("send", "-k", Server.HttpsUrl("/echo"));

        Assert.Equal(ExitCodes.TransportFailure, refused.ExitCode);
        Assert.Contains("isn't trusted", refused.Stderr, StringComparison.Ordinal);
        Assert.Contains("-k in the CLI", refused.Stderr, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, insecure.ExitCode);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", insecure.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_never_answers_times_out_at_max_time_and_exits_2()
    {
        var clock = Stopwatch.StartNew();
        var run = await CliRun.OfAsync("send", "-m", "0.3", Server.Url("/never"));
        clock.Stop();

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Contains("No complete response within 300 ms", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("(-m sets the limit in seconds.)", run.Stderr, StringComparison.Ordinal);
        Assert.True(clock.ElapsedMilliseconds >= 250, $"timed out early, after {clock.ElapsedMilliseconds} ms");
        Timings.Check(CiBudgets.TimeoutFires(300), clock.Elapsed);
    }

    [Fact]
    public async Task A_redirect_loop_with_location_stops_at_the_cap_and_exits_2()
    {
        var run = await CliRun.OfAsync("send", "-L", Server.Url("/loop"));

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("Stopped after following 50 redirects", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_response_cut_short_exits_2()
    {
        await using var server = RawServer.Responding("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nonly part");

        var run = await CliRun.OfAsync("send", server.Url("/"));

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
    }

    [Fact]
    public async Task A_request_the_engine_refuses_to_send_exits_1()
    {
        // Removing Content-Length leaves a body with no framing; the engine refuses rather than guess.
        var run = await CliRun.OfAsync("send", "-d", "x=1", "-H", "Content-Length:", Server.Url("/echo"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("Add Content-Length: 3.", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_mid_response_exits_130_and_prints_nothing()
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Server.Route("/exit/hang", async context =>
        {
            arrived.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });
        // The same path once first, untimed, as the stall tests do (decision 62): a cancelled send is
        // saved to history (decision 52), and the first save in a JIT-compiled test host spends
        // 100 to 300 ms compiling SQLite's path, which the AOT-compiled inu never pays.
        await CancelMidResponseAsync(arrived);
        arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var (run, elapsedMs) = await CancelMidResponseAsync(arrived);

        Assert.Equal(ExitCodes.Cancelled, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
        Timings.Check(CiBudgets.Cancel, TimeSpan.FromMilliseconds(elapsedMs));
    }

    /// <summary>Sends to /exit/hang, presses Ctrl+C once the server has the request, and times how long the send takes to return.</summary>
    private async Task<(CliRun Run, long ElapsedMs)> CancelMidResponseAsync(TaskCompletionSource arrived)
    {
        using var ctrlC = new CancellationTokenSource();
        var running = Cli.Piped.RunAsync(ctrlC.Token, "send", Server.Url("/exit/hang"));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        await ctrlC.CancelAsync();
        var run = await running;
        return (run, clock.ElapsedMilliseconds);
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_a_body_on_stdin_exits_130()
    {
        using var ctrlC = new CancellationTokenSource();
        using var stdin = new BlockingConsoleStream();
        var cli = Cli.Piped with { StdinStream = stdin };

        // Task.Run, because a CLI that reads stdin on the caller's thread would never hand back a task.
        var running = Task.Run(() => cli.RunAsync(ctrlC.Token, "send", "--data-binary", "@-", Server.Url("/echo")), TestContext.Current.CancellationToken);
        Assert.True(stdin.ReadStarted.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "inu never read stdin.");
        var clock = Stopwatch.StartNew();
        await ctrlC.CancelAsync();
        var run = await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        clock.Stop();

        Assert.Equal(ExitCodes.Cancelled, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Timings.Check(CiBudgets.Cancel, clock.Elapsed);
    }

    /// <summary>
    /// A terminal's stdin that nobody types into, behaving like .NET's console stream: every read
    /// blocks the calling thread, including ReadAsync, which completes synchronously and ignores
    /// its token. Disposing releases the read so the test leaves no thread behind.
    /// </summary>
    private sealed class BlockingConsoleStream : Stream
    {
        private readonly ManualResetEventSlim _released = new();

        public ManualResetEventSlim ReadStarted { get; } = new();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadStarted.Set();
            _released.Wait();
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(Read(new byte[1], 0, 1));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _released.Set();
                _released.Dispose();
                ReadStarted.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private static int UnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
