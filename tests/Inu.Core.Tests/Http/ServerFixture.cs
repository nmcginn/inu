using System.Text;
using Inu.Core.Http;
using Inu.Testing;

[assembly: AssemblyFixture(typeof(Inu.Core.Tests.Http.ServerFixture))]

namespace Inu.Core.Tests.Http;

/// <summary>One loopback Kestrel server for the whole test assembly; tests add their own routes with unique paths.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    private LoopbackServer? _server;

    public LoopbackServer Server => _server ?? throw new InvalidOperationException("The server hasn't started.");

    public async ValueTask InitializeAsync() => _server = await LoopbackServer.StartAsync();

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        if (Directory.Exists(History.HistoryTestKit.Root))
        {
            Directory.Delete(History.HistoryTestKit.Root, recursive: true);
        }
    }
}

/// <summary>Shorthand for building requests and sending them through a real <see cref="RequestEngine"/>.</summary>
internal static class Send
{
    public static RequestEngine Engine(IHostResolver? resolver = null) =>
        new(resolver ?? FakeHostResolver.Loopback(), TimeProvider.System);

    public static Task<SendResult> Async(RequestSpec request, SendOptions? options = null, IHostResolver? resolver = null) =>
        Engine(resolver).SendAsync(request, options ?? SendOptions.Default, TestContext.Current.CancellationToken);

    public static RequestSpec Request(string method, string url, params (string Name, string Value)[] headers) =>
        new(method, url, [.. headers.Select(h => new HttpHeader(h.Name, h.Value))]);

    public static RequestSpec Request(string method, string url, byte[] body, params (string Name, string Value)[] headers) =>
        new(method, url, [.. headers.Select(h => new HttpHeader(h.Name, h.Value))], body);

    /// <summary>The response body as text, after asserting the send completed.</summary>
    public static string BodyText(this SendResult result)
    {
        Assert.True(result.Succeeded, $"{result.Outcome}: {result.ErrorMessage}");
        Assert.True(result.Response!.StatusCode < 400, $"The server answered {result.Response.StatusCode}; an echo test is missing a header Kestrel requires, such as Host.");
        return Encoding.UTF8.GetString(result.Response!.Body.ReadAll().Span);
    }

    public static byte[] BodyBytes(this SendResult result)
    {
        Assert.True(result.Succeeded, $"{result.Outcome}: {result.ErrorMessage}");
        Assert.True(result.Response!.StatusCode < 400, $"The server answered {result.Response.StatusCode}.");
        return result.Response!.Body.ToArray();
    }
}
