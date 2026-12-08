using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Inu.Core.Handoff;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Core.Tests.Handoff;

/// <summary>
/// The <c>inu open</c> pipe end to end over a real named pipe (a Unix socket on macOS and Linux):
/// the id reaches a listening GUI, nothing else does, and one GUI per user listens (decision 81).
/// </summary>
public sealed class OpenHandoffTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Received
    {
        public ConcurrentQueue<string> Ids { get; } = new();

        public void Add(string id) => Ids.Enqueue(id);
    }

    private static async Task<OpenListener> ListenAsync(string endpoint, Received received, int connectionTimeoutMs = OpenListener.ConnectionTimeoutMs)
    {
        var started = await OpenListener.StartAsync(endpoint, new PhysicalFileSystem(), received.Add, connectionTimeoutMs, Token);
        Assert.Equal(OpenListenStatus.Listening, started.Status);
        return started.Listener!;
    }

    [Fact]
    public async Task A_listening_GUI_receives_the_id_and_the_sender_is_told_it_was_delivered()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var received = new Received();
        await using var listener = await ListenAsync(endpoint, received);

        var delivery = await OpenClient.SendAsync(endpoint, "7f3a2c01", Token);

        Assert.Equal(OpenDeliveryStatus.Delivered, delivery.Status);
        Assert.Equal(["7f3a2c01"], received.Ids);
    }

    [Fact]
    public async Task One_listener_takes_message_after_message()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var received = new Received();
        await using var listener = await ListenAsync(endpoint, received);

        foreach (var id in new[] { "00000001", "00000002", "00000003" })
        {
            Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, id, Token)).Status);
        }

        Assert.Equal(["00000001", "00000002", "00000003"], received.Ids);
    }

    [Fact]
    public async Task With_nothing_listening_the_sender_is_told_so_without_waiting()
    {
        var clock = Stopwatch.StartNew();

        var delivery = await OpenClient.SendAsync(HandoffPipes.UniqueEndpoint(), "7f3a2c01", Token);

        Assert.Equal(OpenDeliveryStatus.NoListener, delivery.Status);
        // A Unix socket refuses at once; Windows waits its 200 ms for a busy pipe. Either way, far
        // less than the wait for an answer that never comes.
        Assert.True(clock.ElapsedMilliseconds < OpenClient.AnswerTimeoutMs, $"took {clock.ElapsedMilliseconds} ms");
    }

    public static TheoryData<string, int> Malformed => new()
    {
        { "", -1 },
        { "open 7f3a2c01", -1 },
        { "open 7F3A2C01\n", -1 },
        { "open 7f3a2c01\r\n", -1 },
        { "open 7f3a2c01\nopen 00000000\n", -1 },
        { "focus\n", -1 },
        { "GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", -1 },
        { "open ../../../etc/passwd\n", -1 },
        { "open 7f3a2c01\n" + new string('x', 4096), -1 },
        { new string('o', 100_000) + "\n", -1 },
        { "open 7f3a2c01 junk\n", 8 },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task The_listener_drops_anything_but_a_well_formed_message_unanswered_and_keeps_listening(string sent, int splitAt)
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var received = new Received();
        await using var listener = await ListenAsync(endpoint, received);

        var answer = await HandoffPipes.ExchangeAsync(endpoint, Encoding.UTF8.GetBytes(sent), Token, splitAt);

        Assert.Empty(answer);
        Assert.Empty(received.Ids);
        Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, "00c0ffee", Token)).Status);
        Assert.Equal(["00c0ffee"], received.Ids);
    }

    [Fact]
    public async Task A_message_split_across_writes_is_still_one_message()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var received = new Received();
        await using var listener = await ListenAsync(endpoint, received);

        var answer = await HandoffPipes.ExchangeAsync(endpoint, "open 7f3a2c01\n"u8.ToArray(), Token, splitAt: 7);

        Assert.Equal("ok\n"u8.ToArray(), answer);
        Assert.Equal(["7f3a2c01"], received.Ids);
    }

    [Fact]
    public async Task A_client_that_connects_and_says_nothing_is_dropped_after_the_time_allowed_and_the_next_one_gets_through()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var received = new Received();
        await using var listener = await ListenAsync(endpoint, received, connectionTimeoutMs: 300);
        await using var silent = new System.IO.Pipes.NamedPipeClientStream(".", endpoint, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await silent.ConnectAsync(5_000, Token);

        // The listener hangs up on the silent client once its 300 ms are up, well before the
        // default allowance would have.
        var buffer = new byte[8];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(OpenListener.ConnectionTimeoutMs);
        int read;
        try
        {
            read = await silent.ReadAsync(buffer, limit.Token);
        }
        catch (IOException)
        {
            read = 0;
        }

        Assert.Equal(0, read);
        Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, "0000beef", Token)).Status);
        Assert.Equal(["0000beef"], received.Ids);
    }

    [Fact]
    public async Task A_second_GUI_leaves_the_first_one_listening()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var first = new Received();
        await using var listener = await ListenAsync(endpoint, first);

        var second = await OpenListener.StartAsync(endpoint, new PhysicalFileSystem(), _ => Assert.Fail("The second GUI took an id."), Token);

        Assert.Equal(OpenListenStatus.AlreadyListening, second.Status);
        Assert.Null(second.Listener);
        Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, "00000002", Token)).Status);
        Assert.Equal(["00000002"], first.Ids);
    }

    [Fact]
    public async Task Once_a_GUI_closes_the_next_one_can_listen()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        var first = await ListenAsync(endpoint, new Received());
        await first.DisposeAsync();
        Assert.Equal(OpenDeliveryStatus.NoListener, (await OpenClient.SendAsync(endpoint, "00000001", Token)).Status);

        var received = new Received();
        await using var second = await ListenAsync(endpoint, received);

        Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, "00000002", Token)).Status);
        Assert.Equal(["00000002"], received.Ids);
    }

    [Fact]
    public async Task A_GUI_that_never_answers_is_reported_as_running_but_not_answering()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        await using var stuck = await HandoffPipes.MisbehavingListenerAsync(endpoint, answer: null);

        var delivery = await OpenClient.SendAsync(endpoint, "7f3a2c01", Token);

        Assert.Equal(OpenDeliveryStatus.Failed, delivery.Status);
        Assert.Contains("didn't answer within 2 seconds", delivery.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listener_that_answers_anything_but_ok_has_not_taken_the_id()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        await using var other = await HandoffPipes.MisbehavingListenerAsync(endpoint, "no\n"u8.ToArray());

        var delivery = await OpenClient.SendAsync(endpoint, "7f3a2c01", Token);

        Assert.Equal(OpenDeliveryStatus.Failed, delivery.Status);
        Assert.Contains("turned the request down", delivery.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_the_answer_returns_promptly()
    {
        var endpoint = HandoffPipes.UniqueEndpoint();
        await using var stuck = await HandoffPipes.MisbehavingListenerAsync(endpoint, answer: null);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var sending = OpenClient.SendAsync(endpoint, "7f3a2c01", cancel.Token);
        await Task.Delay(200, Token);
        var clock = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var delivery = await sending;

        Assert.Equal(OpenDeliveryStatus.Cancelled, delivery.Status);
        Assert.True(clock.Elapsed < CiBudgets.Cancel, CiBudgets.CancelTook(clock.ElapsedMilliseconds));
    }

    [Fact]
    public async Task On_macOS_and_Linux_the_listener_makes_the_data_directory_its_socket_lives_in()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows pipes aren't files.");
        var directory = HandoffPipes.ShortTemporaryDirectory();
        var endpoint = Path.Combine(directory, "data", "inu.sock");
        var received = new Received();
        try
        {
            await using (var listener = await ListenAsync(endpoint, received))
            {
                Assert.True(File.Exists(endpoint));
                Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, "abcdef12", Token)).Status);
                Assert.Equal(["abcdef12"], received.Ids);
            }

            Assert.False(File.Exists(endpoint), "the socket outlived its listener");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task On_macOS_and_Linux_a_socket_file_left_by_a_crashed_GUI_does_not_stop_the_next_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows pipes aren't files.");
        var directory = HandoffPipes.ShortTemporaryDirectory();
        Directory.CreateDirectory(directory);
        var endpoint = Path.Combine(directory, "inu.sock");

        // A socket file that refuses connections: what a killed GUI leaves behind. Bound and never
        // listened on, and kept open until the end, because closing it would delete the file.
        var stale = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        try
        {
            stale.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(endpoint));
            Assert.True(File.Exists(endpoint));
            Assert.Equal(OpenDeliveryStatus.NoListener, (await OpenClient.SendAsync(endpoint, "00000001", Token)).Status);

            var received = new Received();
            await using (var listener = await ListenAsync(endpoint, received))
            {
                Assert.Equal(OpenDeliveryStatus.Delivered, (await OpenClient.SendAsync(endpoint, "00000002", Token)).Status);
            }

            Assert.Equal(["00000002"], received.Ids);
        }
        finally
        {
            stale.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_data_directory_that_cannot_be_made_is_a_failure_value_not_an_exception()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows pipes aren't files.");
        var directory = HandoffPipes.ShortTemporaryDirectory();
        Directory.CreateDirectory(directory);
        // A file where the data directory should be, so it can't be made even as root.
        var blocker = Path.Combine(directory, "data");
        await File.WriteAllTextAsync(blocker, "not a directory", Token);
        try
        {
            var started = await OpenListener.StartAsync(Path.Combine(blocker, "inu.sock"), new PhysicalFileSystem(), _ => { }, Token);

            Assert.Equal(OpenListenStatus.Failed, started.Status);
            Assert.Null(started.Listener);
            Assert.Contains("inu open", started.Error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
