using System.Text;
using System.Text.Json;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// <c>--json-result</c> prints one JSON object describing the request, the response's metadata, and
/// timing, in place of the body (decisions 34 and 37). Sensitive request header values never appear in it.
/// </summary>
public sealed class JsonOutputTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task Json_describes_the_request_response_and_timing_on_one_line()
    {
        Server.RouteBytes("/json/ok", "{\"a\":1}"u8.ToArray(), ("Content-Type", "application/json"), ("X-Case", "Kept"));

        var run = await CliRun.OfAsync("send", "--json-result", "-H", "X-Mine: 1", Server.Url("/json/ok"));

        Assert.Equal(0, run.ExitCode);
        Assert.Single(run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        using var json = JsonDocument.Parse(run.StdoutBytes);
        var root = json.RootElement;
        Assert.Equal("completed", root.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);
        Assert.Matches("^[0-9a-f]{8}$", root.GetProperty("historyId").GetString());
        Assert.Equal(200, root.GetProperty("statusCode").GetInt32());
        Assert.True(root.GetProperty("totalMs").GetDouble() > 0);

        var exchange = Assert.Single(root.GetProperty("exchanges").EnumerateArray());
        var request = exchange.GetProperty("request");
        Assert.Equal("GET", request.GetProperty("method").GetString());
        Assert.Equal(Server.Url("/json/ok"), request.GetProperty("url").GetString());
        Assert.Equal(
            ["Host", "User-Agent", "Accept", "X-Mine"],
            request.GetProperty("headers").EnumerateArray().Select(h => h.GetProperty("name").GetString()!).ToArray());
        Assert.Equal($"127.0.0.1:{Server.HttpPort}", exchange.GetProperty("remoteAddress").GetString());

        var response = exchange.GetProperty("response");
        Assert.Equal("HTTP/1.1", response.GetProperty("httpVersion").GetString());
        Assert.Equal("OK", response.GetProperty("reasonPhrase").GetString());
        Assert.Contains(
            response.GetProperty("headers").EnumerateArray(),
            h => h.GetProperty("name").GetString() == "X-Case" && h.GetProperty("value").GetString() == "Kept");
        Assert.Equal(7, response.GetProperty("decodedSizeBytes").GetInt64());
        Assert.Equal("notEncoded", response.GetProperty("decoding").GetString());

        var timing = exchange.GetProperty("timing");
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("dnsMs").ValueKind);
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tlsMs").ValueKind);
        Assert.True(timing.GetProperty("waitMs").GetDouble() >= 0);
    }

    [Fact]
    public async Task Sensitive_header_values_are_redacted_and_never_printed()
    {
        var run = await CliRun.OfAsync(
            "send", "--json-result", "-u", "admin:hunter2", "-H", "Cookie: session=s3cr3t", "-H", "proxy-authorization: Bearer t0ken", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("hunter2", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:hunter2")), run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("t0ken", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", run.Stderr, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(run.StdoutBytes);
        var headers = json.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("headers").EnumerateArray().ToList();
        foreach (var name in new[] { "Authorization", "Cookie", "proxy-authorization" })
        {
            var header = Assert.Single(headers, h => h.GetProperty("name").GetString() == name);
            Assert.True(header.GetProperty("redacted").GetBoolean());
            Assert.False(header.TryGetProperty("value", out _));
        }
    }

    [Fact]
    public async Task Json_lists_every_redirect_hop()
    {
        var run = await CliRun.OfAsync("send", "--json-result", "-L", Server.Url("/redirect/307/2"));

        using var json = JsonDocument.Parse(run.StdoutBytes);
        var statuses = json.RootElement.GetProperty("exchanges").EnumerateArray()
            .Select(e => e.GetProperty("response").GetProperty("statusCode").GetInt32()).ToArray();
        Assert.Equal([307, 307, 200], statuses);
        Assert.Equal(200, json.RootElement.GetProperty("statusCode").GetInt32());
    }

    [Fact]
    public async Task A_transport_failure_is_still_one_json_object_with_the_outcome_and_message()
    {
        var run = await (Cli.Piped with { Resolver = new FakeHostResolver() }).RunAsync("send", "--json-result", "http://nowhere.invalid/");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal("dnsFailed", json.RootElement.GetProperty("outcome").GetString());
        Assert.Contains("nowhere.invalid", json.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("statusCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("exchanges")[0].GetProperty("response").ValueKind);
    }

    [Fact]
    public async Task Json_with_fail_still_prints_the_object_and_exits_3()
    {
        var run = await CliRun.OfAsync("send", "--json-result", "-f", Server.Url("/status/503"));

        Assert.Equal(ExitCodes.HttpError, run.ExitCode);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal(503, json.RootElement.GetProperty("statusCode").GetInt32());
    }

    [Fact]
    public async Task Json_with_output_writes_the_body_to_the_file_and_the_object_to_stdout()
    {
        var directory = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { WorkingDirectory = directory }).RunAsync("send", "--json-result", "-o", "echo.txt", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", await File.ReadAllTextAsync(Path.Combine(directory, "echo.txt"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal(200, json.RootElement.GetProperty("statusCode").GetInt32());
    }

    [Fact]
    public async Task Json_on_a_terminal_is_indented_and_still_parses()
    {
        var run = await (Cli.Terminal with { StdoutSupportsColor = false }).RunAsync("send", "--json-result", Server.Url("/echo"));

        Assert.StartsWith("{\n  \"outcome\": \"completed\",\n", run.Stdout, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal(200, json.RootElement.GetProperty("statusCode").GetInt32());
    }
}
