using System.Text;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Tests.Http;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>A hop through a proxy is saved with the proxy it used and its CONNECT exchange, as sent (decisions 51, 56).</summary>
public sealed class HistoryProxyTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    private static async Task<HistoryEntry> SaveAndReadAsync(RequestSpec request, SendOptions options, SendResult result)
    {
        var store = Store(NewDirectory());
        var id = await store.SaveAsync(new HistoryRecord { Request = request, Options = options, Result = result, StartedAt = DateTimeOffset.UnixEpoch, Source = HistorySource.Cli });
        return await store.GetAsync(id);
    }

    [Fact]
    public async Task A_tunnelled_send_reads_back_with_its_proxy_CONNECT_headers_answer_and_timing()
    {
        await using var proxy = LoopbackProxy.Start();
        var authorization = "Basic " + Convert.ToBase64String("alice:pw"u8);
        var target = $"localhost:{Server.HttpsPort}";
        var request = Send.Request("GET", $"https://{target}/echo", ("Host", target), ("User-Agent", "inu-test"));
        var options = new SendOptions
        {
            AllowInvalidCertificates = true,
            Proxy = new ProxySettings { Https = new ConfiguredProxy($"http://alice:pw@{proxy.Address}", "https_proxy") },
        };
        var result = await Send.Async(request, options);
        Assert.True(result.Succeeded, result.ErrorMessage);

        var entry = await SaveAndReadAsync(request, options, result);

        var hop = Assert.Single(entry.Exchanges);
        Assert.Equal(new StoredProxy(proxy.Address, "https_proxy"), hop.Proxy);
        Assert.Equal(target, hop.Tunnel!.Target);
        Assert.Equal([new("Host", target), new("Proxy-Authorization", authorization), new("User-Agent", "inu-test")], hop.Tunnel.Headers);
        Assert.Equal((200, "Connection established"), (hop.Tunnel.Response!.StatusCode, hop.Tunnel.Response.ReasonPhrase));
        Assert.Equal(result.Exchanges[0].Timings, hop.Timings);
        Assert.NotNull(hop.Timings.Tunnel);
        Assert.Equal(proxy.Address, hop.RemoteAddress);
    }

    [Fact]
    public async Task A_refused_tunnel_is_saved_as_tunnelFailed_with_the_proxys_answer_and_body()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic nobody";
        var request = Send.Request("GET", $"https://localhost:{Server.HttpsPort}/echo");
        var options = new SendOptions { Proxy = new ProxySettings { Https = new ConfiguredProxy(proxy.Address, "-x") } };
        var result = await Send.Async(request, options);

        var entry = await SaveAndReadAsync(request, options, result);

        Assert.Equal(SendOutcome.TunnelFailed, entry.Outcome);
        Assert.Equal(result.ErrorMessage, entry.ErrorMessage);
        var hop = Assert.Single(entry.Exchanges);
        Assert.Null(hop.Response);
        Assert.Equal(407, hop.Tunnel!.Response!.StatusCode);
        Assert.Equal("proxy credentials needed", Encoding.UTF8.GetString(hop.Tunnel.Response.Body.Content.ReadAll().Span));
    }

    [Fact]
    public async Task An_absolute_form_send_keeps_the_proxys_credentials_in_the_hop_as_sent_and_the_request_as_specified()
    {
        await using var proxy = LoopbackProxy.Start();
        var request = Send.Request("GET", Server.Url("/echo"), ("Host", "origin"));
        var options = new SendOptions { Proxy = new ProxySettings { Http = new ConfiguredProxy(proxy.Address, "-x"), UserPassword = "alice:pw" } };
        var result = await Send.Async(request, options);

        var entry = await SaveAndReadAsync(request, options, result);

        Assert.Equal(request.Headers, entry.Request.Headers);
        Assert.Equal([new("Host", "origin"), new("Proxy-Authorization", "Basic " + Convert.ToBase64String("alice:pw"u8))], entry.Exchanges[0].Request.Headers);
        Assert.Equal(new StoredProxy(proxy.Address, "-x"), entry.Exchanges[0].Proxy);
        Assert.Null(entry.Exchanges[0].Tunnel);
        Assert.Null(entry.Exchanges[0].Timings.Tunnel);
    }

    [Fact]
    public async Task A_direct_hop_reads_back_with_no_proxy_or_tunnel()
    {
        var record = Record();
        var store = Store(NewDirectory());

        var entry = await store.GetAsync(await store.SaveAsync(record));

        Assert.Null(entry.Exchanges[0].Proxy);
        Assert.Null(entry.Exchanges[0].Tunnel);
        Assert.Null(entry.Exchanges[0].Timings.Tunnel);
    }
}
