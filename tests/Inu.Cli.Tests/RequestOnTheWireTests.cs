using System.Text;
using Inu.Core;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// What <c>inu send</c> puts on the wire, asserted byte for byte on the echo fixture, which
/// answers with the raw request exactly as it arrived.
/// </summary>
public sealed class RequestOnTheWireTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    private string Authority => $"127.0.0.1:{Server.HttpPort}";

    private static string Ua => $"inu/{ProductInfo.Version}";

    [Fact]
    public async Task A_bare_url_sends_curls_three_default_headers_and_nothing_else()
    {
        var run = await CliRun.OfAsync("send", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task Duplicate_and_mixed_case_headers_reach_the_server_in_order_with_their_case()
    {
        var run = await CliRun.OfAsync(
            "send", Server.Url("/echo"), "-H", "x-trace: 1", "-H", "X-TRACE: 2", "-H", "content-TYPE: text/plain", "-H", "X-Trace: 3");

        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nx-trace: 1\r\nX-TRACE: 2\r\ncontent-TYPE: text/plain\r\nX-Trace: 3\r\n\r\n",
            run.Stdout);
    }

    [Fact]
    public async Task A_get_with_a_body_is_sent_as_written()
    {
        var run = await CliRun.OfAsync("send", "-X", "GET", "-H", "Content-Type: application/json", "-d", "{\"q\":1}", Server.Url("/echo"));

        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nContent-Type: application/json\r\nContent-Length: 7\r\n\r\n{{\"q\":1}}",
            run.Stdout);
    }

    [Fact]
    public async Task Data_makes_a_form_post_with_curls_headers_in_curls_order()
    {
        var run = await CliRun.OfAsync("send", "-d", "name=shiba", "-d", "age=3", Server.Url("/echo"));

        Assert.Equal(
            $"POST /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nContent-Length: 16\r\nContent-Type: application/x-www-form-urlencoded\r\n\r\nname=shiba&age=3",
            run.Stdout);
    }

    [Fact]
    public async Task Basic_auth_goes_between_host_and_user_agent()
    {
        var run = await CliRun.OfAsync("send", "-u", "admin:hunter2", Server.Url("/echo"));

        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nAuthorization: Basic YWRtaW46aHVudGVyMg==\r\nUser-Agent: {Ua}\r\nAccept: */*\r\n\r\n",
            run.Stdout);
    }

    [Fact]
    public async Task Defaults_can_be_replaced_removed_or_sent_empty()
    {
        var run = await CliRun.OfAsync(
            "send", Server.Url("/echo"), "-H", "Accept: application/json", "-H", "User-Agent:", "-H", "X-Empty;");

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nAccept: application/json\r\nX-Empty:\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task Header_lines_reach_the_server_exactly_as_typed_like_curl()
    {
        var run = await CliRun.OfAsync("send", Server.Url("/echo"), "-H", "X-Tight:1", "-H", "X-Wide:   2  ", "-H", "X-Tab:\t3");

        Assert.EndsWith("Accept: */*\r\nX-Tight:1\r\nX-Wide:   2  \r\nX-Tab:\t3\r\n\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("301")]
    [InlineData("302")]
    [InlineData("303")]
    public async Task An_explicit_method_is_kept_on_every_redirect_hop_without_the_body_like_curl(string status)
    {
        var run = await CliRun.OfAsync("send", "-X", "POST", "-d", "x=1", "-L", Server.Url($"/redirect/{status}/1"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal($"POST /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task Without_an_explicit_method_a_302_after_a_post_continues_as_a_get()
    {
        var run = await CliRun.OfAsync("send", "-d", "x=1", "-L", Server.Url("/redirect/302/1"));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task A_content_type_given_with_H_survives_a_redirect_that_drops_the_body_like_curl()
    {
        var run = await CliRun.OfAsync("send", "-d", "{}", "-H", "Content-Type: application/json", "-L", Server.Url("/redirect/302/1"));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nContent-Type: application/json\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task An_explicit_method_and_its_body_survive_a_307()
    {
        var run = await CliRun.OfAsync("send", "-X", "PUT", "-d", "x=1", "-L", Server.Url("/redirect/307/1"));

        Assert.Equal(
            $"PUT /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nContent-Length: 3\r\nContent-Type: application/x-www-form-urlencoded\r\n\r\nx=1",
            run.Stdout);
    }

    [Fact]
    public async Task A_binary_body_from_a_file_and_one_from_stdin_go_out_byte_for_byte()
    {
        byte[] payload = [0x00, 0xFF, 0x0D, 0x0A, 0x89, (byte)'P', (byte)'N', (byte)'G'];
        var directory = TempDirectory.CreateEmpty();
        await File.WriteAllBytesAsync(Path.Combine(directory, "payload.bin"), payload, TestContext.Current.CancellationToken);

        var fromFile = await (Cli.Piped with { WorkingDirectory = directory }).RunAsync("send", "--data-binary", "@payload.bin", Server.Url("/echo"));
        var fromStdin = await (Cli.Piped with { Stdin = payload }).RunAsync("send", "--data-binary", "@-", Server.Url("/echo"));

        foreach (var run in new[] { fromFile, fromStdin })
        {
            Assert.Equal(0, run.ExitCode);
            Assert.Equal(payload, run.StdoutBytes[^payload.Length..]);
            Assert.Contains("Content-Length: 8\r\n", Encoding.Latin1.GetString(run.StdoutBytes), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_chunked_body_is_framed_by_the_engine_when_the_user_asks_for_chunked()
    {
        var run = await CliRun.OfAsync("send", "-H", "Transfer-Encoding: chunked", "--data-binary", "abc", Server.Url("/echo"));

        Assert.EndsWith("Transfer-Encoding: chunked\r\nContent-Type: application/x-www-form-urlencoded\r\n\r\n3\r\nabc\r\n0\r\n\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compressed_asks_for_the_codings_inu_decodes()
    {
        var run = await CliRun.OfAsync("send", "--compressed", Server.Url("/echo"));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nAccept-Encoding: deflate, gzip, br\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task Unicode_in_the_path_and_query_is_percent_encoded_as_utf8_and_an_explicit_port_is_kept()
    {
        var run = await CliRun.OfAsync("send", $"http://localhost:{Server.HttpPort}/echo?q=値&dog=柴");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith($"GET /echo?q=%E5%80%A4&dog=%E6%9F%B4 HTTP/1.1\r\nHost: localhost:{Server.HttpPort}\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ipv6_loopback_url_reaches_the_server()
    {
        Assert.SkipUnless(Server.Ipv6Port is not null, "This machine can't bind [::1]; GitHub's runners can.");

        var run = await CliRun.OfAsync("send", $"http://[::1]:{Server.Ipv6Port}/echo");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith($"GET /echo HTTP/1.1\r\nHost: [::1]:{Server.Ipv6Port}\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_url_without_a_scheme_goes_over_http_and_says_so()
    {
        var run = await CliRun.OfAsync("send", $"127.0.0.1:{Server.HttpPort}/echo");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.StartsWith($"inu: warning: no scheme given, so sending to http://127.0.0.1:{Server.HttpPort}/echo\n", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_save_is_accepted_and_changes_nothing_on_the_wire()
    {
        var plain = await CliRun.OfAsync("send", Server.Url("/echo"));
        var noSave = await CliRun.OfAsync("send", "--no-save", Server.Url("/echo"));

        Assert.Equal(0, noSave.ExitCode);
        Assert.Equal(plain.StdoutBytes, noSave.StdoutBytes);
    }
}
