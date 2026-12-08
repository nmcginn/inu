using System.Text;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>Redirects are off by default; when followed, every hop is recorded and loops stop at the cap.</summary>
public sealed class RedirectTests(ServerFixture fixture)
{
    private static readonly SendOptions Follow = new() { FollowRedirects = true };

    private LoopbackServer Server => fixture.Server;

    private string Host => $"127.0.0.1:{Server.HttpPort}";

    [Fact]
    public async Task Redirects_are_not_followed_by_default()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/redirect/302/1"), ("Host", Host)));

        Assert.Equal(SendOutcome.Completed, result.Outcome);
        Assert.Equal(302, result.Response!.StatusCode);
        Assert.Equal("/echo", result.Response.HeaderValues("Location").Single());
        Assert.Single(result.Exchanges);
    }

    [Fact]
    public async Task When_following_each_hop_is_recorded_with_what_was_sent_and_received()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/redirect/301/3"), ("Host", Host), ("X-Keep", "me")), Follow);

        Assert.Equal(SendOutcome.Completed, result.Outcome);
        Assert.Equal(3, result.RedirectCount);
        Assert.Equal(
            [Server.Url("/redirect/301/3"), Server.Url("/redirect/301/2"), Server.Url("/redirect/301/1"), Server.Url("/echo")],
            result.Exchanges.Select(e => e.Request.Url));
        Assert.Equal([301, 301, 301, 200], result.Exchanges.Select(e => e.Response!.StatusCode));
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\nX-Keep: me\r\n\r\n", result.BodyText());
        Assert.All(result.Exchanges, e => Assert.False(e.RequestHead.IsEmpty));
    }

    [Fact]
    public async Task A_redirect_loop_stops_at_the_cap_with_every_hop_recorded()
    {
        var result = await Send.Async(
            Send.Request("GET", Server.Url("/loop"), ("Host", Host)),
            Follow with { MaxRedirects = 5 });

        Assert.Equal(SendOutcome.RedirectStopped, result.Outcome);
        Assert.Equal(6, result.Exchanges.Count);
        Assert.Equal(302, result.Response!.StatusCode);
        Assert.Contains("Stopped after following 5 redirects", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("/loop", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cap_of_zero_follows_nothing_and_says_so()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/redirect/302/1"), ("Host", Host)), Follow with { MaxRedirects = 0 });

        Assert.Equal(SendOutcome.RedirectStopped, result.Outcome);
        Assert.Single(result.Exchanges);
    }

    [Fact]
    public async Task The_default_cap_matches_curl()
    {
        Assert.Equal(50, SendOptions.Default.MaxRedirects);

        var result = await Send.Async(Send.Request("GET", Server.Url("/loop"), ("Host", Host)), Follow);

        Assert.Equal(SendOutcome.RedirectStopped, result.Outcome);
        Assert.Equal(51, result.Exchanges.Count);
    }

    [Theory]
    [InlineData(303, "POST", "GET")]
    [InlineData(303, "PUT", "GET")]
    [InlineData(302, "POST", "GET")]
    [InlineData(301, "POST", "GET")]
    public async Task A_redirect_that_turns_the_request_into_a_GET_drops_the_body_and_its_framing_but_keeps_the_users_headers(int status, string method, string expectedMethod)
    {
        var body = Encoding.UTF8.GetBytes("{\"a\":1}");
        var result = await Send.Async(
            Send.Request(method, Server.Url($"/redirect/{status}/1"), body,
                ("Host", Host), ("Content-Type", "application/json"), ("Content-Length", "7"), ("X-Keep", "me")),
            Follow);

        // As curl keeps every -H header (decision 46); only Content-Length, which would misframe a bodyless request, goes.
        Assert.Equal($"{expectedMethod} /echo HTTP/1.1\r\nHost: {Host}\r\nContent-Type: application/json\r\nX-Keep: me\r\n\r\n", result.BodyText());
        Assert.True(result.Exchanges[1].Request.Body.IsEmpty);
    }

    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_307_or_308_repeats_the_method_and_body_exactly(int status)
    {
        var body = Encoding.UTF8.GetBytes("{\"a\":1}");
        var result = await Send.Async(
            Send.Request("POST", Server.Url($"/redirect/{status}/1"), body, ("Host", Host), ("Content-Type", "application/json"), ("Content-Length", "7")),
            Follow);

        Assert.Equal($"POST /echo HTTP/1.1\r\nHost: {Host}\r\nContent-Type: application/json\r\nContent-Length: 7\r\n\r\n{{\"a\":1}}", result.BodyText());
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    public async Task A_301_or_302_keeps_methods_other_than_POST(int status)
    {
        var result = await Send.Async(Send.Request("DELETE", Server.Url($"/redirect/{status}/1"), ("Host", Host)), Follow);

        Assert.StartsWith("DELETE /echo HTTP/1.1\r\n", result.BodyText(), StringComparison.Ordinal);
    }

    private static readonly SendOptions FollowKeepingMethod = new() { FollowRedirects = true, KeepMethodOnRedirect = true };

    [Theory]
    [InlineData(301, "POST")]
    [InlineData(302, "POST")]
    [InlineData(303, "POST")]
    [InlineData(301, "PUT")]
    [InlineData(303, "PATCH")]
    public async Task Keeping_the_method_sends_it_on_without_the_body_where_curl_would_switch_to_GET(int status, string method)
    {
        var body = Encoding.UTF8.GetBytes("{\"a\":1}");
        var result = await Send.Async(
            Send.Request(method, Server.Url($"/redirect/{status}/1"), body,
                ("Host", Host), ("Content-Type", "application/json"), ("Content-Length", "7"), ("X-Keep", "me")),
            FollowKeepingMethod);

        Assert.Equal($"{method} /echo HTTP/1.1\r\nHost: {Host}\r\nContent-Type: application/json\r\nX-Keep: me\r\n\r\n", result.BodyText());
        Assert.True(result.Exchanges[1].Request.Body.IsEmpty);
    }

    [Fact]
    public async Task Body_headers_the_front_end_added_go_with_the_body_and_the_users_own_stay()
    {
        var options = Follow with { DefaultHeaderNames = new HashSet<string>(["content-type", "Content-Length"], StringComparer.OrdinalIgnoreCase) };
        var result = await Send.Async(
            Send.Request("POST", Server.Url("/redirect/302/1"), "a=1"u8.ToArray(),
                ("Host", Host), ("Content-Length", "3"), ("Content-Type", "application/x-www-form-urlencoded"), ("Content-Encoding", "identity")),
            options);

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\nContent-Encoding: identity\r\n\r\n", result.BodyText());
    }

    [Fact]
    public async Task A_users_own_framing_headers_never_outlive_the_body()
    {
        var result = await Send.Async(
            Send.Request("PUT", Server.Url("/redirect/303/1"), "abc"u8.ToArray(), ("Host", Host), ("Transfer-Encoding", "chunked")),
            Follow);

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Host}\r\n\r\n", result.BodyText());
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Keeping_the_method_without_a_body_sends_the_same_method_to_every_hop(int status)
    {
        var result = await Send.Async(Send.Request("DELETE", Server.Url($"/redirect/{status}/2"), ("Host", Host)), FollowKeepingMethod);

        Assert.Equal(["DELETE", "DELETE", "DELETE"], result.Exchanges.Select(e => e.Request.Method).ToArray());
        Assert.Equal($"DELETE /echo HTTP/1.1\r\nHost: {Host}\r\n\r\n", result.BodyText());
    }

    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Keeping_the_method_through_a_307_or_308_repeats_the_body_too(int status)
    {
        var result = await Send.Async(
            Send.Request("POST", Server.Url($"/redirect/{status}/1"), "x=1"u8.ToArray(), ("Host", Host), ("Content-Length", "3")),
            FollowKeepingMethod);

        Assert.Equal($"POST /echo HTTP/1.1\r\nHost: {Host}\r\nContent-Length: 3\r\n\r\nx=1", result.BodyText());
    }

    [Fact]
    public async Task A_redirect_to_another_host_drops_credentials_and_names_the_new_host()
    {
        var port = Server.HttpPort;
        Server.Route("/to-other-host", context =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = $"http://other.test:{port}/echo";
            return Task.CompletedTask;
        });

        var result = await Send.Async(
            Send.Request("GET", $"http://first.test:{port}/to-other-host",
                ("Host", $"first.test:{port}"), ("Authorization", "Bearer secret-token"), ("Cookie", "session=1"), ("X-Keep", "me")),
            Follow,
            FakeHostResolver.Loopback("first.test", "other.test"));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: other.test:{port}\r\nX-Keep: me\r\n\r\n", result.BodyText());
    }

    [Fact]
    public async Task A_redirect_on_the_same_origin_keeps_credentials_and_a_custom_Host()
    {
        var result = await Send.Async(
            Send.Request("GET", Server.Url("/redirect/302/1"), ("Host", "virtual.example"), ("Authorization", "Bearer t")),
            Follow);

        Assert.Equal("GET /echo HTTP/1.1\r\nHost: virtual.example\r\nAuthorization: Bearer t\r\n\r\n", result.BodyText());
    }

    [Fact]
    public async Task A_redirect_without_a_Location_is_the_final_response()
    {
        await using var server = RawServer.Responding("HTTP/1.1 302 Found\r\nContent-Length: 0\r\n\r\n");

        var result = await Send.Async(Send.Request("GET", server.Url("/")), Follow);

        Assert.Equal(SendOutcome.Completed, result.Outcome);
        Assert.Equal(302, result.Response!.StatusCode);
    }

    [Fact]
    public async Task A_redirect_to_a_scheme_INU_cannot_follow_stops_with_the_redirect_shown()
    {
        await using var server = RawServer.Responding("HTTP/1.1 302 Found\r\nLocation: ftp://files.example/x\r\nContent-Length: 0\r\n\r\n");

        var result = await Send.Async(Send.Request("GET", server.Url("/")), Follow);

        Assert.Equal(SendOutcome.RedirectStopped, result.Outcome);
        Assert.Contains("ftp://files.example/x", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(302, result.Response!.StatusCode);
    }

    [Fact]
    public async Task A_relative_Location_with_dot_segments_and_a_query_resolves_against_the_current_URL()
    {
        Server.Route("/a/b/relative", context =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = "../../echo?from=relative";
            return Task.CompletedTask;
        });

        var result = await Send.Async(Send.Request("GET", Server.Url("/a/b/relative"), ("Host", Host)), Follow);

        Assert.StartsWith("GET /echo?from=relative HTTP/1.1\r\n", result.BodyText(), StringComparison.Ordinal);
    }
}
