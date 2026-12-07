using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>
/// Failures before a response (DNS, connect, TLS), timeouts, and cancellation all come back as
/// values with a message that says what to do, and cancelling returns within 100 ms.
/// </summary>
public sealed class TransportTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task A_host_that_does_not_resolve_is_a_DNS_failure_naming_the_host()
    {
        var result = await Send.Async(Send.Request("GET", "http://nowhere.invalid/"), resolver: new FakeHostResolver());

        Assert.Equal(SendOutcome.DnsFailed, result.Outcome);
        Assert.Contains("'nowhere.invalid'", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("DNS or VPN", result.ErrorMessage, StringComparison.Ordinal);
        Assert.NotNull(result.Exchanges.Single().Timings.Dns);
    }

    [Fact]
    public async Task A_port_with_nothing_listening_is_a_connect_failure_naming_the_address()
    {
        var port = UnusedPort();

        var result = await Send.Async(Send.Request("GET", $"http://127.0.0.1:{port}/"));

        Assert.Equal(SendOutcome.ConnectFailed, result.Outcome);
        Assert.Contains($"127.0.0.1:{port}", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Check the server is running", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_resolved_address_is_tried_in_order_until_one_connects()
    {
        // [::1] fails at once on every machine: refused where IPv6 exists (the fixture's IPv6
        // listener has its own port), unsupported where it doesn't. Then 127.0.0.1 answers.
        var resolver = new FakeHostResolver().Map("multi.test", IPAddress.IPv6Loopback, IPAddress.Loopback);
        var port = Server.HttpPort;

        var result = await Send.Async(Send.Request("GET", $"http://multi.test:{port}/echo", ("Host", "multi.test")), resolver: resolver);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal($"127.0.0.1:{port}", result.Exchanges.Single().RemoteAddress);
    }

    [Fact]
    public async Task A_server_that_never_responds_times_out_at_the_limit_and_says_where_it_was_waiting()
    {
        var clock = Stopwatch.StartNew();
        var result = await Send.Async(Send.Request("GET", Server.Url("/never"), ("Host", "localhost")), new SendOptions { TimeoutMs = 300 });
        clock.Stop();

        Assert.Equal(SendOutcome.TimedOut, result.Outcome);
        Assert.Contains("within 300 ms (waiting for the response)", result.ErrorMessage, StringComparison.Ordinal);
        Assert.InRange(clock.ElapsedMilliseconds, 290, 1500);
        Assert.NotNull(result.Exchanges.Single().Timings.Send);
        Assert.Null(result.Exchanges.Single().Timings.Wait);
    }

    [Fact]
    public async Task The_timeout_covers_a_body_that_trickles_past_it()
    {
        Server.Route("/slow-body", async context =>
        {
            context.Response.ContentLength = 100;
            await context.Response.Body.WriteAsync("start"u8.ToArray());
            await context.Response.Body.FlushAsync();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });

        var result = await Send.Async(Send.Request("GET", Server.Url("/slow-body"), ("Host", "localhost")), new SendOptions { TimeoutMs = 300 });

        Assert.Equal(SendOutcome.TimedOut, result.Outcome);
        Assert.Contains("(reading the response)", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_timeout_covers_every_redirect_hop_together()
    {
        Server.Route("/redirect-then-never", context =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = "/never";
            return Task.CompletedTask;
        });

        var result = await Send.Async(
            Send.Request("GET", Server.Url("/redirect-then-never"), ("Host", "localhost")),
            new SendOptions { TimeoutMs = 300, FollowRedirects = true });

        Assert.Equal(SendOutcome.TimedOut, result.Outcome);
        Assert.Equal(2, result.Exchanges.Count);
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_a_response_returns_within_100_ms()
    {
        using var cancel = new CancellationTokenSource();
        var sending = Send.Engine().SendAsync(Send.Request("GET", Server.Url("/never"), ("Host", "localhost")), SendOptions.Default, cancel.Token);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(sending.IsCompleted);

        var clock = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var result = await sending;
        clock.Stop();

        Assert.Equal(SendOutcome.Cancelled, result.Outcome);
        Assert.True(clock.ElapsedMilliseconds < 100, $"Cancelling took {clock.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task Cancelling_while_a_resolver_ignores_the_token_still_returns_within_100_ms()
    {
        var hanging = new DelegateHostResolver((_, _) => new TaskCompletionSource<HostResolution>().Task);
        using var cancel = new CancellationTokenSource();
        var sending = Send.Engine(hanging).SendAsync(Send.Request("GET", "http://stuck.test/"), SendOptions.Default, cancel.Token);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        var clock = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var result = await sending;
        clock.Stop();

        Assert.Equal(SendOutcome.Cancelled, result.Outcome);
        Assert.True(clock.ElapsedMilliseconds < 100, $"Cancelling took {clock.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task Cancelling_mid_body_returns_within_100_ms()
    {
        Server.Route("/endless", async context =>
        {
            var chunk = new byte[4096];
            while (!context.RequestAborted.IsCancellationRequested)
            {
                await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                await Task.Delay(5, context.RequestAborted);
            }
        });

        using var cancel = new CancellationTokenSource();
        var sending = Send.Engine().SendAsync(Send.Request("GET", Server.Url("/endless"), ("Host", "localhost")), SendOptions.Default, cancel.Token);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        var clock = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var result = await sending;
        clock.Stop();

        Assert.Equal(SendOutcome.Cancelled, result.Outcome);
        Assert.True(clock.ElapsedMilliseconds < 100, $"Cancelling took {clock.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task An_already_cancelled_send_sends_nothing()
    {
        await using var server = RawServer.Responding("HTTP/1.1 204 No Content\r\n\r\n");

        var result = await Send.Engine().SendAsync(Send.Request("GET", server.Url("/")), SendOptions.Default, new CancellationToken(canceled: true));

        Assert.Equal(SendOutcome.Cancelled, result.Outcome);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(server.ReceivedHeads);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("localhost:8080/x", "no scheme")]
    [InlineData("ftp://host/x", "not ftp://")]
    [InlineData("http://user:pass@host/x", "Authorization header")]
    [InlineData("http://host:99999/x", "isn't a port")]
    [InlineData("http://host\r\nX-Injected: 1/", "control character")]
    [InlineData(" http://host/", "space")]
    [InlineData("http:///path", "no host")]
    [InlineData("http://::1/x", "Put it in brackets")]
    public async Task A_URL_that_cannot_be_sent_is_refused_with_a_message_saying_what_to_fix(string url, string expected)
    {
        var result = await Send.Async(Send.Request("GET", url));

        Assert.Equal(SendOutcome.InvalidRequest, result.Outcome);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(result.Exchanges);
    }

    private static int UnusedPort()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }
}
