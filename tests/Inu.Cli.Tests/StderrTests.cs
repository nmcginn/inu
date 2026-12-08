using Inu.Core;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// stderr carries everything about the exchange: the status line by default, the response
/// headers with <c>-i</c>, and the request as sent plus timing with <c>-v</c>. None of it ever
/// reaches stdout.
/// </summary>
public sealed class StderrTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task By_default_stderr_stays_empty_like_curls_even_for_an_error_status()
    {
        Server.Route("/stderr/teapot", context =>
        {
            context.Response.StatusCode = 418;
            context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>()!.ReasonPhrase = "I'm a little teapot";
            return Task.CompletedTask;
        });

        var run = await CliRun.OfAsync("send", Server.Url("/stderr/teapot"));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
    }

    [Fact]
    public async Task Include_prints_the_status_line_and_headers_in_order_and_case_and_leaves_stdout_alone()
    {
        // Kestrel re-cases header names, so a raw server sends these exactly.
        await using var server = RawServer.Responding("HTTP/1.1 200 Fine\r\nX-Lower: 1\r\nContent-Length: 4\r\nx-lower: 2\r\n\r\nbody");

        var plain = await CliRun.OfAsync("send", server.Url("/"));
        var included = await CliRun.OfAsync("send", "-i", server.Url("/"));

        Assert.Equal("body", plain.Stdout);
        Assert.Equal(plain.StdoutBytes, included.StdoutBytes);
        Assert.Equal("HTTP/1.1 200 Fine\nX-Lower: 1\nContent-Length: 4\nx-lower: 2\n\n", included.Stderr);
    }

    [Fact]
    public async Task Include_with_location_prints_every_hop()
    {
        var run = await CliRun.OfAsync("send", "-i", "-L", Server.Url("/redirect/302/2"));

        Assert.Equal(0, run.ExitCode);
        var statusLines = run.Stderr.Split('\n').Where(line => line.StartsWith("HTTP/1.1 ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["HTTP/1.1 302 Found", "HTTP/1.1 302 Found", "HTTP/1.1 200 OK"], statusLines);
    }

    [Fact]
    public async Task Verbose_prints_the_request_head_exactly_as_sent_including_authorization()
    {
        var run = await CliRun.OfAsync("send", "-v", "-u", "admin:hunter2", "-d", "x=1", Server.Url("/echo"));

        var port = Server.HttpPort;
        Assert.Equal(0, run.ExitCode);
        Assert.Contains(
            $"* Connected to 127.0.0.1:{port}\n"
            + "> POST /echo HTTP/1.1\n"
            + $"> Host: 127.0.0.1:{port}\n"
            + "> Authorization: Basic YWRtaW46aHVudGVyMg==\n"
            + $"> User-Agent: inu/{ProductInfo.Version}\n"
            + "> Accept: */*\n"
            + "> Content-Length: 3\n"
            + "> Content-Type: application/x-www-form-urlencoded\n"
            + ">\n"
            + "* Sent 3 bytes of body\n"
            + "< HTTP/1.1 200 OK\n",
            run.Stderr,
            StringComparison.Ordinal);
        // Then, since M3, where history saved it, and that the Authorization value was kept out (decisions 47, 51).
        Assert.Matches(
            @"\* Timing: connect [\d.]+ ms, send [\d.]+ ms, wait [\d.]+ ms, download [\d.]+ ms, total [\d.]+ ms\n"
            + @"\* Saved to history as [0-9a-f]{8}\n"
            + @"\* The Authorization value wasn't saved: no secret store is available, so history keeps only the header's name\n$",
            run.Stderr);
    }

    [Fact]
    public async Task Verbose_says_when_a_body_was_decoded_and_from_how_many_bytes()
    {
        var payload = new string('a', 1000);
        using var compressed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionLevel.Optimal))
        {
            gzip.Write(System.Text.Encoding.ASCII.GetBytes(payload));
        }

        Server.RouteBytes("/stderr/gzip", compressed.ToArray(), ("Content-Encoding", "gzip"));

        var run = await CliRun.OfAsync("send", "-v", "--compressed", Server.Url("/stderr/gzip"));

        Assert.Contains($"* Received 1,000 bytes of body, decoded from {compressed.ToArray().Length} bytes on the wire\n", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verbose_shows_each_redirect_hop_as_its_own_request()
    {
        var run = await CliRun.OfAsync("send", "-v", "-L", Server.Url("/redirect/301/1"));

        Assert.Contains("> GET /redirect/301/1 HTTP/1.1\n", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("< Location: /echo\n", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("> GET /echo HTTP/1.1\n", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(2, run.Stderr.Split("* Timing:").Length - 1);
    }

    [Fact]
    public async Task An_undecodable_body_is_printed_as_received_with_a_warning_saying_why()
    {
        Server.RouteBytes("/stderr/zstd", [1, 2, 3], ("Content-Encoding", "zstd"));

        var run = await CliRun.OfAsync("send", "--compressed", Server.Url("/stderr/zstd"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([1, 2, 3], run.StdoutBytes);
        Assert.Contains("inu: warning: The body is zstd-encoded and INU can't decode zstd; it is shown as received.\n", run.Stderr, StringComparison.Ordinal);
    }
}
