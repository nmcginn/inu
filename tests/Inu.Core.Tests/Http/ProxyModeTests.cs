using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Http;

/// <summary>
/// The GUI's proxy setting as a mode and an address (decision 100), against a loopback proxy with
/// <c>http_proxy</c> pointing at another: the environment's goes through the variable's, "always"
/// through the address (with <c>no_proxy</c> still applying), and "never" directly, and history
/// records which, naming the setting where it decided.
/// </summary>
public sealed class ProxyModeTests(ServerFixture fixture)
{
    private const string Setting = "INU's proxy setting";

    private LoopbackServer Server => fixture.Server;

    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(v => v.Name == name).Value;

    private static async Task<(SendResult Result, HistoryEntry Entry)> SendAndSaveAsync(string url, ProxySettings? proxy)
    {
        var request = Send.Request("GET", url);
        var options = new SendOptions { Proxy = proxy, AllowInvalidCertificates = true };
        var result = await Send.Async(request, options);
        var store = Store(NewDirectory());
        var id = await store.SaveAsync(new HistoryRecord { Request = request, Options = options, Result = result, StartedAt = DateTimeOffset.UnixEpoch, Source = HistorySource.Gui });
        return (result, await store.GetAsync(id));
    }

    [Fact]
    public async Task The_environment_mode_goes_through_http_proxy_and_history_names_the_variable()
    {
        await using var variable = LoopbackProxy.Start();
        await using var setting = LoopbackProxy.Start();

        var proxy = ProxyEnvironment.ForSetting(ProxyMode.Environment, $"http://{setting.Address}", Setting, Environment(("http_proxy", variable.Address)));
        var (result, entry) = await SendAndSaveAsync(Server.Url("/echo"), proxy);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Single(variable.Heads);
        Assert.Empty(setting.Heads);
        Assert.Equal(new StoredProxy(variable.Address, "http_proxy"), entry.Exchanges[0].Proxy);
        Assert.Null(entry.Options.Proxy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_always_mode_goes_through_its_address_whatever_http_proxy_says_and_history_names_the_setting(bool https)
    {
        await using var variable = LoopbackProxy.Start();
        await using var setting = LoopbackProxy.Start();
        var environment = Environment(("http_proxy", variable.Address), ("https_proxy", variable.Address));

        var proxy = ProxyEnvironment.ForSetting(ProxyMode.Always, $"  http://{setting.Address}  ", Setting, environment);
        var (result, entry) = await SendAndSaveAsync(https ? Server.HttpsUrl("/echo") : Server.Url("/echo"), proxy);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Empty(variable.Heads);
        Assert.StartsWith(https ? "CONNECT " : $"GET {Server.Url("/echo")} ", Assert.Single(setting.Heads), StringComparison.Ordinal);
        Assert.Equal(new StoredProxy(setting.Address, Setting), entry.Exchanges[0].Proxy);
    }

    [Fact]
    public async Task No_proxy_still_applies_to_the_always_mode_as_it_does_to_minus_x()
    {
        await using var setting = LoopbackProxy.Start();

        var proxy = ProxyEnvironment.ForSetting(ProxyMode.Always, setting.Address, Setting, Environment(("no_proxy", "127.0.0.1")));
        var (result, entry) = await SendAndSaveAsync(Server.Url("/echo"), proxy);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Empty(setting.Heads);
        Assert.Null(entry.Exchanges[0].Proxy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_never_mode_goes_directly_whatever_the_variables_say_and_history_records_that_the_setting_decided(bool https)
    {
        await using var variable = LoopbackProxy.Start();
        var environment = Environment(("http_proxy", variable.Address), ("https_proxy", variable.Address), ("ALL_PROXY", variable.Address));

        var proxy = ProxyEnvironment.ForSetting(ProxyMode.Never, "http://unused.test:1", Setting, environment);
        var (result, entry) = await SendAndSaveAsync(https ? Server.HttpsUrl("/echo") : Server.Url("/echo"), proxy);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Empty(variable.Heads);
        Assert.Null(entry.Exchanges[0].Proxy);
        Assert.Null(entry.Exchanges[0].Tunnel);
        Assert.Equal(Setting, entry.Options.Proxy?.DirectBy);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task The_always_mode_with_no_address_fails_the_send_saying_so_rather_than_going_directly(string blank)
    {
        var proxy = ProxyEnvironment.ForSetting(ProxyMode.Always, blank, Setting, Environment());
        var (result, _) = await SendAndSaveAsync(Server.Url("/echo"), proxy);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(result.Exchanges, e => e.Response is not null);
        Assert.Equal("The proxy in INU's proxy setting has no address. Give one, as http://host:port.", result.ErrorMessage);
    }

    [Fact]
    public async Task A_send_no_setting_turned_direct_records_nothing_new_in_history()
    {
        var (_, entry) = await SendAndSaveAsync(Server.Url("/echo"), ProxyEnvironment.Resolve(new ProxyOverrides { Proxy = "" }, Environment()));

        Assert.Null(entry.Options.Proxy);
    }
}
