using System.Text;
using System.Text.Json;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// <c>inu send</c> through an HTTP proxy, as curl does it (decision 56): <c>-x</c>, <c>-U</c>,
/// <c>--noproxy</c>, and the environment; what stdout, stderr, the exit code, and
/// <c>--json-result</c> say; and the proxy's password kept out of all of them without <c>-v</c>.
/// </summary>
public sealed class ProxyTests(ServerFixture fixture)
{
    private const string Password = "hunter2-proxy";

    private static readonly string EncodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:" + Password));

    private LoopbackServer Server => fixture.Server;

    private string HttpsTarget => $"localhost:{Server.HttpsPort}";

    private static void AssertNoSecret(string text)
    {
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.DoesNotContain(EncodedCredentials, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dash_x_sends_an_http_request_in_absolute_form_and_stdout_is_exactly_the_servers_body()
    {
        await using var proxy = LoopbackProxy.Start();
        var direct = await CliRun.OfAsync("send", Server.Url("/echo"));

        var run = await CliRun.OfAsync("send", "-x", proxy.Address, Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Stderr);
        Assert.Equal(direct.StdoutBytes, run.StdoutBytes);
        var head = Assert.Single(proxy.Heads);
        Assert.Equal($"GET {Server.Url("/echo")} HTTP/1.1\r\n", head[..(head.IndexOf("\r\n", StringComparison.Ordinal) + 2)]);
        Assert.Equal(direct.Stdout[direct.Stdout.IndexOf("\r\n", StringComparison.Ordinal)..], head[head.IndexOf("\r\n", StringComparison.Ordinal)..]);
    }

    [Fact]
    public async Task An_https_url_goes_through_a_CONNECT_tunnel_that_minus_v_shows()
    {
        await using var proxy = LoopbackProxy.Start();

        var run = await CliRun.OfAsync("send", "-k", "-v", "-x", proxy.Address, $"https://{HttpsTarget}/echo");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            $"* Using the proxy {proxy.Address} from -x, through a CONNECT tunnel\n"
            + $"* Connected to {proxy.Address}\n"
            + $"> CONNECT {HttpsTarget} HTTP/1.1\n"
            + $"> Host: {HttpsTarget}\n"
            + $"> User-Agent: inu/{Inu.Core.ProductInfo.Version}\n"
            + ">\n"
            + "< HTTP/1.1 200 Connection established\n"
            + "<\n"
            + $"* Tunnel open to {HttpsTarget}\n"
            + "> GET /echo HTTP/1.1\n",
            run.Stderr,
            StringComparison.Ordinal);
        Assert.Matches(@"\* Timing: connect [0-9.]+ ms, tunnel [0-9.]+ ms, tls [0-9.]+ ms, ", run.Stderr);
    }

    [Fact]
    public async Task Minus_i_shows_the_proxys_answer_to_CONNECT_before_the_servers_as_curl_does()
    {
        await using var proxy = LoopbackProxy.Start();
        Server.RouteBytes("/proxy/include", "hi"u8.ToArray(), ("X-From", "server"));

        var run = await CliRun.OfAsync("send", "-k", "-i", "-x", proxy.Address, $"https://{HttpsTarget}/proxy/include");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("HTTP/1.1 200 Connection established\n\nHTTP/1.1 200 OK\n", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("X-From: server\n", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Minus_v_shows_an_http_request_in_absolute_form_with_the_proxys_credentials()
    {
        await using var proxy = LoopbackProxy.Start();

        var run = await CliRun.OfAsync("send", "-v", "-x", proxy.Address, "-U", "alice:" + Password, Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Contains(
            $"* Using the proxy {proxy.Address} from -x, sending the request to it in absolute form\n"
            + $"* Connected to {proxy.Address}\n"
            + $"> GET {Server.Url("/echo")} HTTP/1.1\n"
            + $"> Host: 127.0.0.1:{Server.HttpPort}\n"
            + $"> Proxy-Authorization: Basic {EncodedCredentials}\n"
            + $"> User-Agent: inu/{Inu.Core.ProductInfo.Version}\n",
            run.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Proxy-Authorization", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_https_proxy_variable_is_used_when_dash_x_isnt_given()
    {
        await using var proxy = LoopbackProxy.Start();
        var cli = Cli.Piped with { Environment = new Dictionary<string, string> { ["https_proxy"] = $"http://{proxy.Address}/" } };

        var run = await cli.RunAsync("send", "-k", "--json-result", $"https://{HttpsTarget}/echo");

        Assert.Equal(0, run.ExitCode);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        var exchange = json.RootElement.GetProperty("exchanges")[0];
        Assert.Equal(proxy.Address, exchange.GetProperty("proxy").GetProperty("authority").GetString());
        Assert.Equal("https_proxy", exchange.GetProperty("proxy").GetProperty("settingName").GetString());
        Assert.StartsWith("CONNECT ", Assert.Single(proxy.Heads), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_in_no_proxy_goes_directly_even_with_dash_x()
    {
        await using var proxy = LoopbackProxy.Start();
        var cli = Cli.Piped with { Environment = new Dictionary<string, string> { ["no_proxy"] = "localhost,127.0.0.0/8" } };

        var run = await cli.RunAsync("send", "-x", proxy.Address, Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(proxy.Heads);
    }

    [Fact]
    public async Task Json_result_records_the_proxy_the_tunnel_and_its_timing_with_credentials_redacted()
    {
        await using var proxy = LoopbackProxy.Start();

        var run = await CliRun.OfAsync("send", "-k", "--json-result", "-x", $"http://alice:{Password}@{proxy.Address}", $"https://{HttpsTarget}/echo");

        Assert.Equal(0, run.ExitCode);
        AssertNoSecret(run.Stdout);
        AssertNoSecret(run.Stderr);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        var exchange = json.RootElement.GetProperty("exchanges")[0];
        Assert.Equal($"{proxy.Address}", exchange.GetProperty("remoteAddress").GetString());
        var tunnel = exchange.GetProperty("tunnel");
        Assert.Equal(HttpsTarget, tunnel.GetProperty("target").GetString());
        Assert.Equal(
            ["Host", "Proxy-Authorization", "User-Agent"],
            tunnel.GetProperty("headers").EnumerateArray().Select(h => h.GetProperty("name").GetString()!).ToArray());
        Assert.True(tunnel.GetProperty("headers")[1].GetProperty("redacted").GetBoolean());
        Assert.Equal(200, tunnel.GetProperty("response").GetProperty("statusCode").GetInt32());
        Assert.True(exchange.GetProperty("timing").GetProperty("tunnelMs").GetDouble() >= 0);
    }

    [Fact]
    public async Task Json_result_has_null_proxy_and_tunnel_for_a_direct_send()
    {
        var run = await CliRun.OfAsync("send", "--json-result", Server.Url("/echo"));

        using var json = JsonDocument.Parse(run.StdoutBytes);
        var exchange = json.RootElement.GetProperty("exchanges")[0];
        Assert.Equal(JsonValueKind.Null, exchange.GetProperty("proxy").ValueKind);
        Assert.Equal(JsonValueKind.Null, exchange.GetProperty("tunnel").ValueKind);
        Assert.Equal(JsonValueKind.Null, exchange.GetProperty("timing").GetProperty("tunnelMs").ValueKind);
    }

    [Fact]
    public async Task A_407_to_CONNECT_exits_2_naming_the_proxy_and_how_to_give_credentials_with_nothing_on_stdout()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic " + EncodedCredentials;

        var run = await CliRun.OfAsync("send", "-x", proxy.Address, $"https://{HttpsTarget}/echo");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(
            $"inu: The proxy {proxy.Address} (from -x) answered the CONNECT for {HttpsTarget} with 407 Proxy Authentication Required, "
            + $"so nothing was sent to {HttpsTarget}. It wants credentials. -U user:password sets the proxy's credentials, "
            + "or put them in its address: http://user:password@host:port.\n",
            run.Stderr);
        Assert.Single(proxy.Heads);
    }

    [Fact]
    public async Task A_refused_tunnel_is_in_minus_i_and_json_result_and_saved_to_history_as_tunnelFailed()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RefuseConnectWith = 403;
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { HistoryDirectory = history };

        var run = await cli.RunAsync("send", "-i", "--json-result", "-x", proxy.Address, $"https://{HttpsTarget}/echo");
        var listed = await cli.RunAsync("history");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.StartsWith("HTTP/1.1 403 Refused\n", run.Stderr, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal("tunnelFailed", json.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("statusCode").ValueKind);
        Assert.Equal(403, json.RootElement.GetProperty("exchanges")[0].GetProperty("tunnel").GetProperty("response").GetProperty("statusCode").GetInt32());
        Assert.Contains("\ttunnelFailed\t", listed.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_407_to_an_http_request_is_printed_as_the_response_with_a_warning_naming_the_proxy()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic " + EncodedCredentials;

        var run = await CliRun.OfAsync("send", "-x", proxy.Address, Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("proxy credentials needed", run.Stdout);
        Assert.Equal(
            $"inu: warning: The proxy {proxy.Address} (from -x) answered HTTP/1.1 407 Proxy Authentication Required, so the request didn't reach the server. "
            + "It wants credentials. -U user:password sets the proxy's credentials, or put them in its address: http://user:password@host:port.\n",
            run.Stderr);
        Assert.Single(proxy.Heads);
    }

    [Fact]
    public async Task A_407_to_an_http_request_with_minus_f_exits_3_and_still_names_the_proxy()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic something-else";

        var run = await CliRun.OfAsync("send", "-f", "-x", proxy.Address, "-U", "alice:" + Password, Server.Url("/echo"));

        Assert.Equal(ExitCodes.HttpError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains($"The proxy {proxy.Address} (from -x) answered HTTP/1.1 407", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("It didn't accept the credentials given.", run.Stderr, StringComparison.Ordinal);
        Assert.EndsWith($"inu: the proxy {proxy.Address} answered HTTP/1.1 407 Proxy Authentication Required, and -f treats a 4xx or 5xx as a failure. The body wasn't written.\n", run.Stderr, StringComparison.Ordinal);
        AssertNoSecret(run.Stderr);
    }

    [Fact]
    public async Task No_proxy_password_reaches_stdout_or_stderr_without_minus_v_whatever_happens()
    {
        await using var proxy = LoopbackProxy.Start();
        await using var rejecting = LoopbackProxy.Start();
        rejecting.RequiredAuthorization = "Basic not-these";
        var withPassword = $"http://alice:{Password}@{proxy.Address}";
        string[][] runs =
        [
            ["send", "-x", withPassword, Server.Url("/echo")],
            ["send", "-k", "-i", "-x", withPassword, $"https://{HttpsTarget}/echo"],
            ["send", "-x", $"http://alice:{Password}@{rejecting.Address}", $"https://{HttpsTarget}/echo"],
            ["send", "-i", "-x", rejecting.Address, "-U", "alice:" + Password, Server.Url("/echo")],
            ["send", "--json-result", "-x", rejecting.Address, "-U", "alice:" + Password, $"https://{HttpsTarget}/echo"],
            ["send", "-x", $"http://alice:{Password}@proxy.invalid:3128", Server.Url("/echo")],
            ["send", "-x", $"socks5://alice:{Password}@127.0.0.1:1080", Server.Url("/echo")],
            ["send", "-x", $"http://alice:{Password}@127.0.0.1:99999", Server.Url("/echo")],
        ];

        foreach (var args in runs)
        {
            var run = await CliRun.OfAsync(args);

            // The proxied echo is the server's view, which never has the proxy's credentials either.
            AssertNoSecret(run.Stdout);
            AssertNoSecret(run.Stderr);
        }
    }

    [Fact]
    public async Task A_SOCKS_proxy_is_refused_by_name_with_exit_1_and_nothing_sent()
    {
        var run = await CliRun.OfAsync("send", "-x", "socks5h://127.0.0.1:1080", Server.Url("/echo"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(
            "inu: The proxy in -x is a SOCKS proxy (socks5h://), which INU doesn't support yet. Use an HTTP proxy (http://host:port).\n",
            run.Stderr);
    }

    [Fact]
    public async Task A_SOCKS_proxy_in_ALL_PROXY_is_refused_only_when_a_url_would_use_it()
    {
        var socks = Cli.Piped with { Environment = new Dictionary<string, string> { ["ALL_PROXY"] = "socks5://127.0.0.1:1080", ["no_proxy"] = "127.0.0.1" } };

        var bypassed = await socks.RunAsync("send", Server.Url("/echo"));
        var used = await socks.RunAsync("send", $"http://localhost:{Server.HttpPort}/echo");

        Assert.Equal(0, bypassed.ExitCode);
        Assert.Equal(ExitCodes.UsageError, used.ExitCode);
        Assert.StartsWith("inu: The proxy in ALL_PROXY is a SOCKS proxy", used.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_is_down_exits_2_naming_it_and_its_setting()
    {
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        closed.Start();
        var port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var cli = Cli.Piped with { Environment = new Dictionary<string, string> { ["http_proxy"] = $"127.0.0.1:{port}" } };

        var run = await cli.RunAsync("send", Server.Url("/echo"));

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.StartsWith($"inu: Couldn't connect to the proxy 127.0.0.1:{port} (", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("in http_proxy.", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-U")]
    [InlineData("--proxy-user")]
    public async Task Dash_U_without_a_password_is_refused_without_echoing_it(string option)
    {
        var run = await CliRun.OfAsync("send", "-x", "127.0.0.1:1", option, "alice-the-user", Server.Url("/echo"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal("inu: -U needs the proxy user and password together as one argument, user:password. inu doesn't prompt for a password.\n", run.Stderr);
    }

    [Fact]
    public async Task Dash_U_followed_by_a_bare_password_is_refused_without_echoing_it()
    {
        var run = await CliRun.OfAsync("send", "-U", "alice", Password, Server.Url("/echo"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        AssertNoSecret(run.Stderr);
        Assert.Contains("-U needs the proxy user and password together", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dash_U_with_no_proxy_set_warns_that_the_credentials_go_unused()
    {
        var run = await CliRun.OfAsync("send", "-U", "alice:" + Password, Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            "inu: warning: -U gives a proxy's credentials, but no proxy is set (with -x, or http_proxy, https_proxy, or ALL_PROXY), so they aren't used.\n",
            run.Stderr);
        AssertNoSecret(run.Stdout);
    }

    [Theory]
    [InlineData("-x", "-x needs a proxy, such as -x http://proxy.example.com:3128, or -x \"\" to use none.")]
    [InlineData("--noproxy", "--noproxy needs a list of hosts, such as --noproxy localhost,.internal.example.com, or --noproxy \"\" for none.")]
    [InlineData("-U", "-U needs a user and password, such as -U alice:secret.")]
    public async Task A_proxy_option_without_its_value_says_what_it_needs(string option, string message)
    {
        var run = await CliRun.OfAsync("send", Server.Url("/echo"), option);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal($"inu: {message}\n", run.Stderr);
    }

    [Fact]
    public async Task Proxy_options_bundle_and_attach_like_other_short_options()
    {
        await using var proxy = LoopbackProxy.Start();

        var run = await CliRun.OfAsync("send", "-fx" + proxy.Address, Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Single(proxy.Heads);
    }

    [Fact]
    public async Task Help_documents_the_proxy_options_and_variables()
    {
        var run = await CliRun.OfAsync("send", "--help");

        foreach (var text in new[] { "-x, --proxy", "--noproxy <hosts>", "-U, --proxy-user", "http_proxy (lowercase only)", "no_proxy or NO_PROXY", "SOCKS" })
        {
            Assert.Contains(text, run.Stdout, StringComparison.Ordinal);
        }
    }

    public static TheoryData<string> EnvironmentCases => new(ProxyEnvironmentCases.Names);

    /// <summary>The same cases the GUI runs (<c>Inu.App.Tests.ProxyTests</c>), so both front ends route a request alike (M18).</summary>
    [Theory]
    [MemberData(nameof(EnvironmentCases))]
    public async Task The_proxy_variables_route_a_send_the_same_way_the_desktop_app_does(string name)
    {
        var @case = ProxyEnvironmentCases.Named(name);
        await using var proxy = LoopbackProxy.Start();
        var cli = Cli.Piped with { Environment = @case.With(proxy) };

        var run = await cli.RunAsync("send", "-k", @case.Url(Server));

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", run.Stdout, StringComparison.Ordinal);
        if (@case.ThroughProxy)
        {
            Assert.StartsWith(@case.ExpectedHeadStart(Server), Assert.Single(proxy.Heads), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(proxy.Heads);
        }
    }
}
