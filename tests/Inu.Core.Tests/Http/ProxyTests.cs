using System.Diagnostics;
using System.Net;
using System.Text;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>
/// Sending through an HTTP proxy (decision 56): absolute form for http://, a CONNECT tunnel for
/// https://, the proxy's answers reported as they came, and its credentials kept to the proxy.
/// </summary>
public sealed class ProxyTests(ServerFixture fixture)
{
    private const string Password = "hunter2-proxy";

    private LoopbackServer Server => fixture.Server;

    private static SendOptions Through(LoopbackProxy proxy, string? credentials = null, string noProxy = "", bool insecure = true)
    {
        var address = credentials is null ? $"http://{proxy.Address}" : $"http://{credentials}@{proxy.Address}";
        return new SendOptions
        {
            AllowInvalidCertificates = insecure,
            Proxy = new ProxySettings
            {
                Http = new ConfiguredProxy(address, "-x"),
                Https = new ConfiguredProxy(address, "-x"),
                NoProxy = NoProxyList.Parse(noProxy),
            },
        };
    }

    private static string Basic(string userAndPassword) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(userAndPassword));

    [Fact]
    public async Task An_http_request_reaches_the_proxy_in_absolute_form_with_headers_byte_identical_to_a_direct_send()
    {
        await using var proxy = LoopbackProxy.Start();
        var resolver = FakeHostResolver.Loopback("origin.test");
        var url = $"http://origin.test:{Server.HttpPort}/echo?q=1";
        var body = "{\"get\":\"with a body\"}"u8.ToArray();
        var request = new RequestSpec(
            "GET",
            url,
            [
                new("Host", $"origin.test:{Server.HttpPort}"),
                new("x-lower", "1"),
                new("X-UPPER", "2"),
                new("x-lower", "3"),
                new("X-Tight", "4") { Separator = ":" },
                new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ],
            body);

        var direct = await Send.Async(request, resolver: resolver);
        var proxied = await Send.Async(request, Through(proxy), resolver);

        var directBytes = direct.BodyText();
        var directHead = directBytes[..(directBytes.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)];
        var headers = directHead[directHead.IndexOf("\r\n", StringComparison.Ordinal)..];
        Assert.StartsWith("GET /echo?q=1 HTTP/1.1\r\n", directHead, StringComparison.Ordinal);
        Assert.Equal($"GET {url} HTTP/1.1{headers}", Assert.Single(proxy.Heads));

        // Through the proxy the server got the same request, so the proxy relayed it whole.
        Assert.Equal(directBytes, proxied.BodyText());
        var exchange = Assert.Single(proxied.Exchanges);
        Assert.Equal(proxy.Address, exchange.RemoteAddress);
        Assert.Equal(proxy.Address, exchange.Proxy!.Authority);
        Assert.Null(exchange.Tunnel);
        Assert.Null(exchange.Timings.Tunnel);
        Assert.Equal(request, exchange.Request);
    }

    [Fact]
    public async Task The_server_name_is_never_resolved_locally_when_a_proxy_carries_the_request()
    {
        await using var proxy = LoopbackProxy.Start();
        var resolver = FakeHostResolver.Loopback("proxy.test");
        var options = new SendOptions
        {
            AllowInvalidCertificates = true,
            Proxy = new ProxySettings
            {
                Http = new ConfiguredProxy($"proxy.test:{proxy.Port}", "http_proxy"),
                Https = new ConfiguredProxy($"proxy.test:{proxy.Port}", "https_proxy"),
            },
        };

        var http = await Send.Async(Send.Request("GET", $"http://origin.test:{Server.HttpPort}/echo", ("Host", "origin.test")), options, resolver);
        var https = await Send.Async(Send.Request("GET", $"https://origin.test:{Server.HttpsPort}/echo", ("Host", "origin.test")), options, resolver);

        Assert.True(http.Succeeded, http.ErrorMessage);
        Assert.True(https.Succeeded, https.ErrorMessage);
        Assert.Equal(["proxy.test", "proxy.test"], resolver.Queries);
        Assert.NotNull(http.Exchanges[0].Timings.Dns);
        Assert.Equal("http_proxy", http.Exchanges[0].Proxy!.SettingName);
        Assert.Equal("https_proxy", https.Exchanges[0].Proxy!.SettingName);
    }

    [Fact]
    public async Task An_https_request_tunnels_with_CONNECT_and_reaches_the_HTTPS_server()
    {
        await using var proxy = LoopbackProxy.Start();
        var target = $"localhost:{Server.HttpsPort}";
        var request = Send.Request("GET", $"https://{target}/echo", ("Host", target), ("User-Agent", "inu-test/1"), ("x-Inner", "only for the server"));

        var result = await Send.Async(request, Through(proxy));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {target}\r\nUser-Agent: inu-test/1\r\nx-Inner: only for the server\r\n\r\n", result.BodyText());
        Assert.Equal($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\nUser-Agent: inu-test/1\r\n\r\n", Assert.Single(proxy.Heads));

        var exchange = Assert.Single(result.Exchanges);
        Assert.Equal(proxy.Address, exchange.RemoteAddress);
        Assert.Equal(target, exchange.Tunnel!.Target);
        Assert.Equal(200, exchange.Tunnel.Response!.StatusCode);
        Assert.Equal("Connection established", exchange.Tunnel.Response.ReasonPhrase);
        Assert.Equal(Encoding.UTF8.GetBytes(Assert.Single(proxy.Heads)), exchange.Tunnel.RequestHead.ToArray());
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", Encoding.UTF8.GetString(exchange.RequestHead.Span), StringComparison.Ordinal);
        Assert.NotNull(exchange.Timings.Connect);
        Assert.NotNull(exchange.Timings.Tunnel);
        Assert.NotNull(exchange.Timings.Tls);
        Assert.NotNull(exchange.Timings.Wait);
    }

    [Fact]
    public async Task A_CONNECT_carries_no_User_Agent_when_the_request_has_none()
    {
        await using var proxy = LoopbackProxy.Start();
        var target = $"localhost:{Server.HttpsPort}";

        var result = await Send.Async(Send.Request("GET", $"https://{target}/echo", ("Host", target)), Through(proxy));

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n", Assert.Single(proxy.Heads));
    }

    [Fact]
    public async Task TLS_through_a_tunnel_is_checked_against_the_servers_name_not_the_proxys()
    {
        await using var proxy = LoopbackProxy.Start();
        var target = $"localhost:{Server.HttpsPort}";

        var result = await Send.Async(Send.Request("GET", $"https://{target}/echo", ("Host", target)), Through(proxy, insecure: false));

        Assert.Equal(SendOutcome.TlsFailed, result.Outcome);
        Assert.Contains("'localhost'", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(200, result.Exchanges[0].Tunnel!.Response!.StatusCode);
        Assert.True(result.Exchanges[0].RequestHead.IsEmpty, "Nothing goes into the tunnel before the certificate is accepted.");
    }

    [Fact]
    public async Task A_407_to_an_http_request_is_the_response_and_is_never_retried()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = Basic("alice:" + Password);

        var result = await Send.Async(Send.Request("GET", Server.Url("/echo"), ("Host", "x")), Through(proxy));

        Assert.Equal(SendOutcome.Completed, result.Outcome);
        Assert.Equal(407, result.Response!.StatusCode);
        Assert.Equal("proxy credentials needed", Encoding.UTF8.GetString(result.Response.Body.ReadAll().Span));
        Assert.Contains("Basic realm=\"inu-test\"", result.Response.HeaderValues("Proxy-Authenticate"));
        Assert.Equal(proxy.Address, result.Exchanges.Single().Proxy!.Authority);
        Assert.Single(proxy.Heads);
        Assert.Equal(1, proxy.ConnectionCount);
    }

    [Fact]
    public async Task A_407_to_CONNECT_ends_the_send_naming_the_proxy_with_its_answer_kept_and_is_never_retried()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = Basic("alice:" + Password);
        var target = $"localhost:{Server.HttpsPort}";

        var result = await Send.Async(Send.Request("GET", $"https://{target}/echo", ("Host", target)), Through(proxy));

        Assert.Equal(SendOutcome.TunnelFailed, result.Outcome);
        Assert.Equal(
            $"The proxy {proxy.Address} (from -x) answered the CONNECT for {target} with 407 Proxy Authentication Required, so nothing was sent to {target}. It wants credentials.",
            result.ErrorMessage);
        var exchange = Assert.Single(result.Exchanges);
        Assert.Null(exchange.Response);
        Assert.True(exchange.RequestHead.IsEmpty);
        Assert.Equal(407, exchange.Tunnel!.Response!.StatusCode);
        Assert.Equal("proxy credentials needed", Encoding.UTF8.GetString(exchange.Tunnel.Response.Body.ReadAll().Span));
        Assert.NotNull(exchange.Timings.Tunnel);
        Assert.Null(exchange.Timings.Tls);
        Assert.Single(proxy.Heads);
        Assert.Equal(1, proxy.ConnectionCount);
    }

    [Fact]
    public async Task Rejected_credentials_are_reported_as_rejected_without_repeating_them()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = Basic("alice:the-right-one");
        var target = $"localhost:{Server.HttpsPort}";

        var result = await Send.Async(Send.Request("GET", $"https://{target}/echo"), Through(proxy, "alice:" + Password));

        Assert.Equal(SendOutcome.TunnelFailed, result.Outcome);
        Assert.EndsWith("It didn't accept the credentials given.", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Basic("alice:" + Password)[6..], result.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(403, "It may not allow connections to this host or port.")]
    [InlineData(502, "It couldn't reach the server")]
    [InlineData(504, "It couldn't reach the server")]
    public async Task A_tunnel_the_proxy_refuses_is_reported_with_its_status(int status, string advice)
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RefuseConnectWith = status;

        var result = await Send.Async(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), Through(proxy));

        Assert.Equal(SendOutcome.TunnelFailed, result.Outcome);
        Assert.Contains($"with {status} Refused", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(advice, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(status, result.Exchanges.Single().Tunnel!.Response!.StatusCode);
    }

    [Fact]
    public async Task Proxy_credentials_follow_Host_on_an_http_request_and_are_what_the_exchange_records()
    {
        await using var proxy = LoopbackProxy.Start();
        var authorization = Basic("al ice:p@ss:" + Password);
        proxy.RequiredAuthorization = authorization;
        var request = Send.Request("GET", Server.Url("/echo"), ("Host", "origin"), ("Accept", "*/*"));

        var result = await Send.Async(request, Through(proxy, "al%20ice:p%40ss%3A" + Password));

        Assert.Equal(
            $"GET {Server.Url("/echo")} HTTP/1.1\r\nHost: origin\r\nProxy-Authorization: {authorization}\r\nAccept: */*\r\n\r\n",
            Assert.Single(proxy.Heads));
        Assert.DoesNotContain("Proxy-Authorization", result.BodyText(), StringComparison.Ordinal);
        Assert.Equal(
            [new("Host", "origin"), new("Proxy-Authorization", authorization), new("Accept", "*/*")],
            result.Exchanges.Single().Request.Headers);
    }

    [Fact]
    public async Task Proxy_credentials_go_on_the_CONNECT_and_never_into_the_tunnel()
    {
        await using var proxy = LoopbackProxy.Start();
        var authorization = Basic("alice:" + Password);
        proxy.RequiredAuthorization = authorization;
        var target = $"localhost:{Server.HttpsPort}";

        var result = await Send.Async(Send.Request("GET", $"https://{target}/echo", ("Host", target)), Through(proxy, "alice:" + Password));

        Assert.Equal($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\nProxy-Authorization: {authorization}\r\n\r\n", Assert.Single(proxy.Heads));
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {target}\r\n\r\n", result.BodyText());
        Assert.Contains(new HttpHeader("Proxy-Authorization", authorization), result.Exchanges[0].Tunnel!.Headers);
    }

    [Fact]
    public async Task A_users_own_Proxy_Authorization_header_is_sent_instead_of_the_proxys()
    {
        await using var proxy = LoopbackProxy.Start();
        var request = Send.Request("GET", Server.Url("/echo"), ("Host", "origin"), ("proxy-authorization", "Bearer mine"));

        await Send.Async(request, Through(proxy, "alice:" + Password));

        Assert.Equal($"GET {Server.Url("/echo")} HTTP/1.1\r\nHost: origin\r\nproxy-authorization: Bearer mine\r\n\r\n", Assert.Single(proxy.Heads));
    }

    [Fact]
    public async Task The_separate_user_and_password_are_used_when_the_address_has_none_and_the_address_wins_when_it_has_some()
    {
        await using var proxy = LoopbackProxy.Start();
        var settings = new ProxySettings { Http = new ConfiguredProxy(proxy.Address, "-x"), UserPassword = "u:" + Password };
        var withOwn = new ProxySettings { Http = new ConfiguredProxy($"own:pw@{proxy.Address}", "-x"), UserPassword = "u:" + Password };

        await Send.Async(Send.Request("GET", Server.Url("/echo")), new SendOptions { Proxy = settings });
        await Send.Async(Send.Request("GET", Server.Url("/echo")), new SendOptions { Proxy = withOwn });

        Assert.Equal(
            [
                $"GET {Server.Url("/echo")} HTTP/1.1\r\nProxy-Authorization: {Basic("u:" + Password)}\r\n\r\n",
                $"GET {Server.Url("/echo")} HTTP/1.1\r\nProxy-Authorization: {Basic("own:pw")}\r\n\r\n",
            ],
            proxy.Heads);
    }

    [Fact]
    public async Task A_redirect_from_http_to_https_switches_from_absolute_form_to_a_tunnel_and_keeps_the_proxys_credentials()
    {
        await using var proxy = LoopbackProxy.Start();
        var authorization = Basic("alice:" + Password);
        proxy.RequiredAuthorization = authorization;
        var target = $"localhost:{Server.HttpsPort}";
        Server.Route("/proxy-to-https", context =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = $"https://{target}/echo";
            return Task.CompletedTask;
        });
        var options = Through(proxy, "alice:" + Password) with { FollowRedirects = true };

        var result = await Send.Async(Send.Request("GET", Server.Url("/proxy-to-https"), ("Host", $"127.0.0.1:{Server.HttpPort}")), options);

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {target}\r\n\r\n", result.BodyText());
        Assert.Equal(
            [
                $"GET {Server.Url("/proxy-to-https")} HTTP/1.1\r\nHost: 127.0.0.1:{Server.HttpPort}\r\nProxy-Authorization: {authorization}\r\n\r\n",
                $"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\nProxy-Authorization: {authorization}\r\n\r\n",
            ],
            proxy.Heads);
        Assert.Null(result.Exchanges[0].Tunnel);
        Assert.NotNull(result.Exchanges[1].Tunnel);
    }

    [Fact]
    public async Task A_host_in_the_no_proxy_list_connects_directly()
    {
        await using var proxy = LoopbackProxy.Start();
        var resolver = FakeHostResolver.Loopback("api.internal.test");

        var result = await Send.Async(
            Send.Request("GET", $"http://api.internal.test:{Server.HttpPort}/echo", ("Host", "api.internal.test")),
            Through(proxy, noProxy: "localhost, .internal.test"),
            resolver);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Empty(proxy.Heads);
        Assert.Null(result.Exchanges[0].Proxy);
        Assert.Equal($"127.0.0.1:{Server.HttpPort}", result.Exchanges[0].RemoteAddress);
    }

    [Fact]
    public async Task A_proxy_for_the_other_scheme_is_never_used_or_parsed()
    {
        await using var proxy = LoopbackProxy.Start();
        var options = new SendOptions
        {
            Proxy = new ProxySettings { Http = new ConfiguredProxy(proxy.Address, "http_proxy"), Https = new ConfiguredProxy("socks5://nowhere", "ALL_PROXY") },
        };

        var result = await Send.Async(Send.Request("GET", Server.Url("/echo"), ("Host", "x")), options);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Single(proxy.Heads);
    }

    [Theory]
    [InlineData("socks5://127.0.0.1:1080", "SOCKS proxy (socks5://)")]
    [InlineData("socks5h://127.0.0.1:1080", "SOCKS proxy (socks5h://)")]
    [InlineData("socks4://127.0.0.1:1080", "SOCKS proxy (socks4://)")]
    [InlineData("https://127.0.0.1:3129", "HTTPS proxy (https://)")]
    [InlineData("ftp://127.0.0.1:21", "supports only http:// proxies")]
    public async Task A_proxy_inu_cant_use_is_refused_by_name_before_anything_is_sent(string address, string named)
    {
        var options = new SendOptions { Proxy = new ProxySettings { Http = new ConfiguredProxy(address, "ALL_PROXY") } };

        var result = await Send.Async(Send.Request("GET", Server.Url("/echo"), ("Host", "x")), options);

        Assert.Equal(SendOutcome.InvalidRequest, result.Outcome);
        Assert.Contains("The proxy in ALL_PROXY", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(named, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(result.Exchanges.Single().RemoteAddress);
    }

    [Fact]
    public async Task A_proxy_that_cant_be_resolved_is_named_without_its_password()
    {
        var options = new SendOptions { Proxy = new ProxySettings { Http = new ConfiguredProxy($"http://alice:{Password}@proxy.invalid:3128", "http_proxy") } };

        var result = await Send.Async(Send.Request("GET", Server.Url("/echo")), options);

        Assert.Equal(SendOutcome.DnsFailed, result.Outcome);
        Assert.StartsWith("Couldn't resolve the proxy's host 'proxy.invalid'", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("in http_proxy", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_refuses_the_connection_is_named_without_its_password()
    {
        var closed = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var options = new SendOptions { Proxy = new ProxySettings { Https = new ConfiguredProxy($"alice:{Password}@127.0.0.1:{port}", "https_proxy") } };

        var result = await Send.Async(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), options);

        Assert.Equal(SendOutcome.ConnectFailed, result.Outcome);
        Assert.StartsWith($"Couldn't connect to the proxy 127.0.0.1:{port} (", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("in https_proxy", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("1080", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_answers_CONNECT_with_garbage_is_a_protocol_error_naming_it()
    {
        await using var proxy = RawServer.Responding("SSH-2.0-OpenSSH_9.6\r\n\r\n");
        var options = new SendOptions { Proxy = new ProxySettings { Https = new ConfiguredProxy($"127.0.0.1:{proxy.Port}", "-x") } };

        var result = await Send.Async(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), options);

        Assert.Equal(SendOutcome.ProtocolError, result.Outcome);
        Assert.StartsWith($"The proxy 127.0.0.1:{proxy.Port} didn't answer the CONNECT for localhost:{Server.HttpsPort} as an HTTP proxy would.", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_closes_without_answering_CONNECT_is_a_lost_connection_naming_it()
    {
        await using var proxy = RawServer.Start(async connection => await connection.ReadRequestHeadAsync());
        var options = new SendOptions { Proxy = new ProxySettings { Https = new ConfiguredProxy($"127.0.0.1:{proxy.Port}", "-x") } };

        var result = await Send.Async(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), options);

        Assert.Equal(SendOutcome.ConnectionLost, result.Outcome);
        Assert.StartsWith($"The proxy 127.0.0.1:{proxy.Port} closed the connection before answering the CONNECT", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_sends_bytes_after_accepting_the_tunnel_is_a_protocol_error()
    {
        await using var proxy = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await connection.WriteAsync("HTTP/1.1 200 OK\r\n\r\nunexpected");
        });
        var options = new SendOptions { Proxy = new ProxySettings { Https = new ConfiguredProxy($"127.0.0.1:{proxy.Port}", "-x") } };

        var result = await Send.Async(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), options);

        Assert.Equal(SendOutcome.ProtocolError, result.Outcome);
        Assert.Contains("sent more after accepting the tunnel", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_never_answers_CONNECT_times_out_saying_so()
    {
        await using var proxy = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await Task.Delay(Timeout.Infinite, connection.Stopping);
        });
        var options = new SendOptions { TimeoutMs = 300, Proxy = new ProxySettings { Https = new ConfiguredProxy($"127.0.0.1:{proxy.Port}", "-x") } };

        var result = await Send.Async(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), options);

        Assert.Equal(SendOutcome.TimedOut, result.Outcome);
        Assert.Contains("(opening a tunnel through the proxy)", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_while_the_proxy_holds_the_CONNECT_returns_within_100_ms()
    {
        await using var proxy = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await Task.Delay(Timeout.Infinite, connection.Stopping);
        });
        var options = new SendOptions { Proxy = new ProxySettings { Https = new ConfiguredProxy($"127.0.0.1:{proxy.Port}", "-x") } };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var sending = Send.Engine().SendAsync(Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo"), options, cancel.Token);
        while (proxy.ReceivedHeads.IsEmpty)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var result = await sending;
        stopwatch.Stop();

        Assert.Equal(SendOutcome.Cancelled, result.Outcome);
        Assert.True(stopwatch.ElapsedMilliseconds < 100, $"Took {stopwatch.ElapsedMilliseconds} ms to return after cancelling.");
    }

    [Fact]
    public async Task A_send_without_proxy_settings_records_no_proxy_and_no_tunnel()
    {
        var result = await Send.Async(Send.Request("GET", Server.Url("/echo"), ("Host", "x")));

        var exchange = Assert.Single(result.Exchanges);
        Assert.Null(exchange.Proxy);
        Assert.Null(exchange.Tunnel);
        Assert.Null(exchange.Timings.Tunnel);
    }

    [Fact]
    public void Nothing_that_holds_proxy_settings_prints_the_password()
    {
        Assert.True(ProxyServer.TryParse($"http://alice:{Password}@proxy.test:3128", "-x", null, out var server, out _));
        var settings = new ProxySettings { Http = new ConfiguredProxy($"http://alice:{Password}@proxy.test:3128", "-x"), UserPassword = "bob:" + Password };
        var options = new SendOptions { Proxy = settings };

        foreach (var text in new[] { server.ToString(), settings.ToString(), settings.Http!.ToString(), options.ToString() })
        {
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
            Assert.DoesNotContain(server.Authorization![6..], text, StringComparison.Ordinal);
        }
    }
}
