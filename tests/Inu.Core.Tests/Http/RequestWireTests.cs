using System.Text;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>
/// What reaches the server is exactly what was specified. Every assertion compares the raw bytes
/// the loopback server's /echo endpoint captured below Kestrel's parser.
/// </summary>
public sealed class RequestWireTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    private const string NoContent = "HTTP/1.1 204 No Content\r\n\r\n";

    private string Host => $"127.0.0.1:{Server.HttpPort}";

    [Fact]
    public async Task Header_case_order_and_duplicates_reach_the_server_exactly()
    {
        var result = await Send.Async(Send.Request(
            "GET",
            Server.Url("/echo"),
            ("Host", Host),
            ("x-trace", "1"),
            ("accept", "application/json"),
            ("X-TRACE", "2"),
            ("Content-type", "text/plain"),
            ("x-trace", "3")));

        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Host}\r\nx-trace: 1\r\naccept: application/json\r\nX-TRACE: 2\r\nContent-type: text/plain\r\nx-trace: 3\r\n\r\n",
            result.BodyText());
    }

    [Fact]
    public async Task The_recorded_request_head_is_byte_for_byte_what_the_server_received()
    {
        var body = "{\"name\":\"shiba\"}"u8.ToArray();
        var result = await Send.Async(Send.Request(
            "POST", Server.Url("/echo"), body, ("Host", Host), ("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var received = result.BodyBytes();
        var head = result.Exchanges.Single().RequestHead.ToArray();
        Assert.Equal([.. head, .. body], received);
    }

    [Fact]
    public async Task A_GET_with_a_body_is_sent_as_written()
    {
        var result = await Send.Async(Send.Request(
            "GET", Server.Url("/echo"), "{\"q\":1}"u8.ToArray(), ("Host", Host), ("Content-Length", "7")));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\nContent-Length: 7\r\n\r\n{{\"q\":1}}", result.BodyText());
    }

    [Theory]
    [InlineData("PURGE")]
    [InlineData("PROPFIND")]
    [InlineData("brew")]
    [InlineData("DELETE")]
    public async Task Custom_and_unusual_methods_are_sent_verbatim(string method)
    {
        var result = await Send.Async(Send.Request(method, Server.Url("/echo"), ("Host", Host)));

        Assert.StartsWith($"{method} /echo HTTP/1.1\r\n", result.BodyText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_header_is_added_that_the_request_does_not_list()
    {
        // Kestrel rightly rejects a request without Host, so a raw server records this one.
        await using var server = RawServer.Responding(NoContent);

        var result = await Send.Async(Send.Request("GET", server.Url("/bare"), ("X-Only", "this")));

        // No Host, no User-Agent, no Accept, no Accept-Encoding, no Connection: nothing.
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("GET /bare HTTP/1.1\r\nX-Only: this\r\n\r\n", server.SingleHead);
    }

    [Fact]
    public async Task The_default_User_Agent_is_an_ordinary_visible_header_that_can_be_removed()
    {
        var url = Server.Url("/echo");
        var defaults = RequestDefaults.For(url, 0, out _)!;
        Assert.Equal(["Host", "User-Agent", "Accept"], defaults.Select(h => h.Name));

        var withDefaults = await Send.Async(new RequestSpec("GET", url, defaults));
        var withoutUserAgent = await Send.Async(new RequestSpec("GET", url, [.. defaults.Where(h => h.Name != "User-Agent")]));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\n\r\n", withDefaults.BodyText());
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\nAccept: */*\r\n\r\n", withoutUserAgent.BodyText());
    }

    [Fact]
    public async Task Unicode_in_the_path_and_query_reaches_the_server_as_UTF8_percent_escapes()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/echo?q=日本&name=café"), ("Host", Host)));

        Assert.StartsWith("GET /echo?q=%E6%97%A5%E6%9C%AC&name=caf%C3%A9 HTTP/1.1\r\n", result.BodyText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Existing_escapes_plus_signs_and_odd_characters_in_the_target_are_left_exactly_as_typed()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/echo?a=%2F%2f&b=x+y&c=%zz&d=[1]&e=a%20b"), ("Host", Host)));

        Assert.StartsWith("GET /echo?a=%2F%2f&b=x+y&c=%zz&d=[1]&e=a%20b HTTP/1.1\r\n", result.BodyText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_fragment_is_never_sent()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/echo?x=1#section"), ("Host", Host)));

        Assert.StartsWith("GET /echo?x=1 HTTP/1.1\r\n", result.BodyText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_explicit_port_is_connected_to_and_kept_in_the_default_Host_header()
    {
        var url = Server.Url("/echo");
        var result = await Send.Async(new RequestSpec("GET", url, RequestDefaults.For(url, 0, out _)!));

        Assert.Contains($"\r\nHost: 127.0.0.1:{Server.HttpPort}\r\n", result.BodyText(), StringComparison.Ordinal);
        Assert.Equal($"127.0.0.1:{Server.HttpPort}", result.Exchanges.Single().RemoteAddress);
    }

    [Fact]
    public async Task An_IPv6_loopback_literal_is_connected_to_with_a_bracketed_Host_header()
    {
        Assert.SkipUnless(LoopbackServer.HasIpv6Loopback, "This machine can't bind [::1]; the test runs where IPv6 loopback exists (CI does).");

        var url = $"http://[::1]:{Server.Ipv6Port}/echo?v=6";
        var result = await Send.Async(new RequestSpec("GET", url, RequestDefaults.For(url, 0, out _)!));

        Assert.StartsWith($"GET /echo?v=6 HTTP/1.1\r\nHost: [::1]:{Server.Ipv6Port}\r\n", result.BodyText(), StringComparison.Ordinal);
        Assert.Equal($"[::1]:{Server.Ipv6Port}", result.Exchanges.Single().RemoteAddress);
        Assert.Null(result.Exchanges.Single().Timings.Dns);
    }

    [Fact]
    public async Task A_host_name_is_resolved_through_the_injected_resolver_and_kept_as_typed_in_Host()
    {
        var resolver = FakeHostResolver.Loopback("Api.Internal.Test");
        var url = $"http://Api.Internal.Test:{Server.HttpPort}/echo";
        var result = await Send.Async(new RequestSpec("GET", url, RequestDefaults.For(url, 0, out _)!), resolver: resolver);

        Assert.Contains($"\r\nHost: Api.Internal.Test:{Server.HttpPort}\r\n", result.BodyText(), StringComparison.Ordinal);
        Assert.Equal(["Api.Internal.Test"], resolver.Queries);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    [InlineData("TRACE")]
    [InlineData("CONNECT")]
    [InlineData("PURGE")]
    [InlineData("propfind")]
    [InlineData("get")]
    [InlineData("M-SEARCH")]
    [InlineData("!#$%&'*+-.^_`|~")]
    public async Task Every_method_the_window_lists_and_any_other_token_goes_out_exactly_as_written(string method)
    {
        // Decision 141: the method box lists RFC 9110's methods, and Custom… takes any token. Kestrel
        // turns CONNECT and TRACE away before /echo, so a raw server records what arrived.
        await using var server = RawServer.Responding(NoContent);

        var result = await Send.Async(Send.Request(method, server.Url("/cache/柴?x=1"), ("Host", "x")));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal($"{method} /cache/%E6%9F%B4?x=1 HTTP/1.1\r\nHost: x\r\n\r\n", server.SingleHead);
    }

    [Fact]
    public async Task Header_values_are_sent_as_UTF8()
    {
        // Kestrel refuses non-ASCII header bytes by default, so a raw server records this one.
        await using var server = RawServer.Responding(NoContent);

        var result = await Send.Async(Send.Request("GET", server.Url("/"), ("Host", "x"), ("X-Name", "柴犬 café")));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("GET / HTTP/1.1\r\nHost: x\r\nX-Name: 柴犬 café\r\n\r\n", server.SingleHead);
    }

    [Fact]
    public async Task Header_values_keep_their_leading_and_trailing_spaces_and_empty_values_keep_their_colon()
    {
        await using var server = RawServer.Responding(NoContent);

        var result = await Send.Async(Send.Request("GET", server.Url("/"), ("X-Empty", ""), ("X-Spaced", "  padded  ")));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("GET / HTTP/1.1\r\nX-Empty: \r\nX-Spaced:   padded  \r\n\r\n", server.SingleHead);
    }

    [Fact]
    public async Task A_header_typed_with_no_space_or_several_after_its_colon_goes_out_exactly_as_typed()
    {
        await using var server = RawServer.Responding(NoContent);
        var request = new RequestSpec(
            "GET",
            server.Url("/"),
            [
                new HttpHeader("X-Tight", "1") { Separator = ":" },
                new HttpHeader("X-Wide", "2") { Separator = ":  \t" },
                new HttpHeader("X-Empty", "") { Separator = ":" },
                new HttpHeader("X-Usual", "3"),
            ]);

        var result = await Send.Async(request);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("GET / HTTP/1.1\r\nX-Tight:1\r\nX-Wide:  \t2\r\nX-Empty:\r\nX-Usual: 3\r\n\r\n", server.SingleHead);
    }

    [Theory]
    [InlineData("")]
    [InlineData(";")]
    [InlineData(" :")]
    [InlineData(": x")]
    [InlineData(":\r\nInjected: yes\r\nX:")]
    public async Task A_separator_other_than_a_colon_and_spaces_or_tabs_is_refused_before_anything_is_sent(string separator)
    {
        var request = new RequestSpec("GET", Server.Url("/echo"), [new HttpHeader("X-Bad", "v") { Separator = separator }]);

        var result = await Send.Async(request);

        Assert.Equal(SendOutcome.InvalidRequest, result.Outcome);
        Assert.Contains("X-Bad header's separator must be a colon followed only by spaces or tabs", result.ErrorMessage, StringComparison.Ordinal);
        Assert.All(result.Exchanges, exchange => Assert.True(exchange.RequestHead.IsEmpty));
    }

    [Fact]
    public void Headers_that_write_the_same_bytes_are_equal_however_the_separator_was_given()
    {
        Assert.Equal(new HttpHeader("X", "1"), new HttpHeader("X", "1") { Separator = ": " });
        Assert.NotEqual(new HttpHeader("X", "1"), new HttpHeader("X", "1") { Separator = ":" });
        Assert.Equal("X:1", (new HttpHeader("X", "1") { Separator = ":" }).ToString());
        Assert.Equal(": ", default(HttpHeader).Separator);
    }

    [Fact]
    public async Task A_chunked_request_body_is_framed_as_chunks()
    {
        var result = await Send.Async(Send.Request("PUT", Server.Url("/echo"), "hello"u8.ToArray(), ("Host", Host), ("Transfer-Encoding", "chunked")));

        Assert.Equal($"PUT /echo HTTP/1.1\r\nHost: {Host}\r\nTransfer-Encoding: chunked\r\n\r\n5\r\nhello\r\n0\r\n\r\n", result.BodyText());
    }

    [Fact]
    public async Task A_large_binary_request_body_arrives_intact()
    {
        var body = new byte[3 * 1024 * 1024];
        new Random(7).NextBytes(body);
        var result = await Send.Async(Send.Request(
            "POST", Server.Url("/echo"), body, ("Host", Host), ("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var received = result.BodyBytes();
        Assert.Equal(body, received[^body.Length..]);
        Assert.Equal(result.Exchanges.Single().RequestHead.Length + body.Length, received.Length);
    }

    [Theory]
    [InlineData("GET", "X-Bad", "a\r\nInjected: yes", "line break")]
    [InlineData("GET", "X-Bad", "a\nb", "line break")]
    [InlineData("GET", "X-Bad", "a\0b", "NUL")]
    [InlineData("GET", "Bad Name", "v", "isn't a valid header name")]
    [InlineData("GET", "", "v", "empty name")]
    [InlineData("GET", "X:Colon", "v", "isn't a valid header name")]
    [InlineData("GE T", "X-Ok", "v", "isn't a valid HTTP method")]
    [InlineData("", "X-Ok", "v", "method is empty")]
    public async Task A_request_that_would_not_go_out_as_written_is_refused_before_anything_is_sent(
        string method, string name, string value, string expected)
    {
        var resolver = FakeHostResolver.Loopback();
        var result = await Send.Async(Send.Request(method, "http://localhost:1/x", (name, value)), resolver: resolver);

        Assert.Equal(SendOutcome.InvalidRequest, result.Outcome);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(result.Exchanges.Single().RequestHead.IsEmpty);
        Assert.Empty(resolver.Queries);
    }

    [Theory]
    [InlineData(5, null, null, "no header gives its length")]
    [InlineData(5, "4", null, "Content-Length says 4 bytes but the body is 5")]
    [InlineData(0, "3", null, "Content-Length says 3 bytes but the body is 0")]
    [InlineData(5, "five", null, "isn't a whole number")]
    [InlineData(5, "5", "chunked", "both Content-Length and Transfer-Encoding")]
    [InlineData(5, null, "gzip", "last coding is chunked")]
    public async Task A_body_whose_length_the_headers_do_not_state_correctly_is_refused_with_the_fix(
        int bodyLength, string? contentLength, string? transferEncoding, string expected)
    {
        var headers = new List<(string, string)>();
        if (contentLength is not null)
        {
            headers.Add(("Content-Length", contentLength));
        }

        if (transferEncoding is not null)
        {
            headers.Add(("Transfer-Encoding", transferEncoding));
        }

        var result = await Send.Async(Send.Request("POST", Server.Url("/echo"), new byte[bodyLength], [.. headers]));

        Assert.Equal(SendOutcome.InvalidRequest, result.Outcome);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Content_length_headers_that_disagree_are_refused()
    {
        var result = await Send.Async(Send.Request(
            "POST", Server.Url("/echo"), new byte[2], ("Content-Length", "2"), ("content-length", "3")));

        Assert.Equal(SendOutcome.InvalidRequest, result.Outcome);
        Assert.Contains("disagree", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repeated_identical_content_length_headers_are_sent_as_written()
    {
        // Kestrel refuses any repeated Content-Length, so a raw server records this one.
        await using var server = RawServer.Responding(NoContent);

        var result = await Send.Async(Send.Request(
            "POST", server.Url("/"), "ab"u8.ToArray(), ("Content-Length", "2"), ("Content-Length", "2")));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal("POST / HTTP/1.1\r\nContent-Length: 2\r\nContent-Length: 2\r\n\r\n", server.SingleHead);
    }

    [Fact]
    public async Task The_engine_sends_nothing_extra_for_a_request_built_from_the_defaults_with_a_body()
    {
        var url = Server.Url("/echo");
        var body = Encoding.UTF8.GetBytes("name=shiba");
        var headers = RequestDefaults.For(url, body.Length, out _)!;

        var result = await Send.Async(new RequestSpec("POST", url, headers, body));

        Assert.Equal(
            $"POST /echo HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nContent-Length: 10\r\n\r\nname=shiba",
            result.BodyText());
    }
}
