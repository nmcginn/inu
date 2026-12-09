using System.Text;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M18: the GUI sends through the proxy <c>inu send</c> would, from the same variables with the
/// same precedence, or through the one in its settings (decision 63); and says what the CLI says
/// when the proxy, not the server, answered.
/// </summary>
public sealed class ProxyTests(ServerFixture fixture)
{
    private const string Password = "hunter2-proxy";

    private static readonly string EncodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:" + Password));

    private LoopbackServer Server => fixture.Server;

    private static AppServices WithEnvironment(IReadOnlyDictionary<string, string> environment) =>
        Services() with { Environment = name => environment.GetValueOrDefault(name) };

    private static async Task<RequestTabViewModel> SendAsync(MainWindowViewModel vm, string url)
    {
        var tab = vm.SelectedTab!;
        tab.Url = url;
        // The loopback server's certificate is self-signed, as -k accepts it in the CLI's cases.
        tab.AllowInvalidCertificates = true;
        await tab.SendAsync();
        Assert.NotNull(tab.Response);
        return tab;
    }

    private static string EchoText(RequestTabViewModel tab)
    {
        Assert.True(tab.Response!.HasBody, $"{tab.Response.StatusText}: {tab.Response.ErrorMessage}");
        return tab.Response.Body!.Text;
    }

    public static TheoryData<string> EnvironmentCases => new(ProxyEnvironmentCases.Names);

    /// <summary>The cases <c>inu send</c> runs too (<c>Inu.Cli.Tests.ProxyTests</c>), with the same expectations.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(EnvironmentCases))]
    public async Task The_proxy_variables_route_a_send_the_same_way_inu_send_does(string name)
    {
        var @case = ProxyEnvironmentCases.Named(name);
        await using var proxy = LoopbackProxy.Start();
        await using var vm = new MainWindowViewModel(WithEnvironment(@case.With(proxy)));

        var tab = await SendAsync(vm, @case.Url(Server));

        Assert.StartsWith("GET /echo HTTP/1.1\r\n", EchoText(tab), StringComparison.Ordinal);
        if (@case.ThroughProxy)
        {
            Assert.StartsWith(@case.ExpectedHeadStart(Server), Assert.Single(proxy.Heads), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(proxy.Heads);
        }
    }

    [AvaloniaFact]
    public async Task The_proxy_setting_overrides_the_variables_and_history_records_it_as_the_CLIs_record_minus_x()
    {
        await using var fromEnvironment = LoopbackProxy.Start();
        await using var fromSettings = LoopbackProxy.Start();
        var services = WithEnvironment(new Dictionary<string, string> { ["https_proxy"] = fromEnvironment.Address, ["http_proxy"] = fromEnvironment.Address });
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        vm.Settings.Proxy = $"http://{fromSettings.Address}";
        await vm.Settings.Saving;

        var tab = await SendAsync(vm, Server.HttpsUrl("/echo"));

        Assert.StartsWith("GET /echo HTTP/1.1\r\n", EchoText(tab), StringComparison.Ordinal);
        Assert.Empty(fromEnvironment.Heads);
        Assert.StartsWith($"CONNECT localhost:{Server.HttpsPort} HTTP/1.1\r\n", Assert.Single(fromSettings.Heads), StringComparison.Ordinal);
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");
        var hop = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!.Exchanges[^1];
        Assert.Equal(new StoredProxy(fromSettings.Address, SettingsViewModel.ProxySettingName), hop.Proxy);
        Assert.Equal($"localhost:{Server.HttpsPort}", hop.Tunnel!.Target);
        Assert.Equal(200, hop.Tunnel.Response!.StatusCode);
    }

    [AvaloniaFact]
    public async Task No_proxy_still_applies_to_the_proxy_setting_as_it_does_to_minus_x()
    {
        await using var proxy = LoopbackProxy.Start();
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string> { ["no_proxy"] = "127.0.0.1" }));
        vm.Settings.Proxy = proxy.Address;

        var tab = await SendAsync(vm, Server.Url("/echo"));

        Assert.StartsWith("GET /echo HTTP/1.1\r\n", EchoText(tab), StringComparison.Ordinal);
        Assert.Empty(proxy.Heads);
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_proxy_setting_leaves_the_choice_to_the_variables(string blank)
    {
        await using var proxy = LoopbackProxy.Start();
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string> { ["http_proxy"] = proxy.Address }));
        vm.Settings.Proxy = blank;

        await SendAsync(vm, Server.Url("/echo"));

        Assert.StartsWith($"GET {Server.Url("/echo")} HTTP/1.1\r\n", Assert.Single(proxy.Heads), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_change_to_the_proxy_setting_applies_to_the_next_send_in_the_same_tab()
    {
        await using var proxy = LoopbackProxy.Start();
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string>()));

        var tab = await SendAsync(vm, Server.Url("/echo"));
        vm.Settings.Proxy = proxy.Address;
        await tab.SendAsync();
        vm.Settings.Proxy = "";
        await tab.SendAsync();

        Assert.Single(proxy.Heads);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_entry_the_CLI_sent_through_a_proxy_is_sent_again_through_the_proxy_the_GUI_resolves_now(bool guiHasAProxy)
    {
        await using var recorded = LoopbackProxy.Start();
        await using var now = LoopbackProxy.Start();
        var services = WithEnvironment(guiHasAProxy ? new Dictionary<string, string> { ["http_proxy"] = now.Address } : []);

        // Sent and saved as inu send -x would.
        var request = new RequestSpec("GET", Server.Url("/echo"), [new("Host", $"127.0.0.1:{Server.HttpPort}"), new("Accept", "*/*")], ReadOnlyMemory<byte>.Empty);
        var options = new SendOptions { Proxy = ProxyEnvironment.Resolve(new ProxyOverrides { Proxy = recorded.Address }, _ => null) };
        var original = await services.Engine.SendAsync(request, options, Token);
        Assert.True(original.Succeeded, original.ErrorMessage);
        await Store(services).SaveAsync(new HistoryRecord { Request = request, Options = options, Result = original, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli }, Token);
        Assert.Single(recorded.Heads);

        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the CLI's entry");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        await vm.SelectedTab!.SendAsync();

        Assert.StartsWith("GET /echo HTTP/1.1\r\n", EchoText(vm.SelectedTab!), StringComparison.Ordinal);
        Assert.Single(recorded.Heads);
        Assert.Equal(guiHasAProxy ? 1 : 0, now.Heads.Count);
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the re-send in history");
        var hop = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!.Exchanges[^1];
        Assert.Equal(guiHasAProxy ? new StoredProxy(now.Address, "http_proxy") : null, hop.Proxy);
    }

    [AvaloniaFact]
    public async Task A_407_to_an_http_request_shows_the_CLIs_message_naming_the_proxy_and_where_credentials_go()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic " + EncodedCredentials;
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string> { ["http_proxy"] = proxy.Address }));

        var tab = await SendAsync(vm, Server.Url("/echo"));

        Assert.Equal("HTTP/1.1 407 Proxy Authentication Required", tab.Response!.StatusText);
        // The same words inu send's warning has (Inu.Cli.Tests.ProxyTests), then the GUI's way to give credentials.
        Assert.Equal(
            $"The proxy {proxy.Address} (from http_proxy) answered HTTP/1.1 407 Proxy Authentication Required, so the request didn't reach the server. It wants credentials. "
            + "Credentials go in the proxy's address in http_proxy (http://user:password@host:port), or in a proxy set in Settings, which INU uses instead.",
            tab.Response.ErrorMessage);
    }

    [AvaloniaFact]
    public async Task A_407_to_wrong_credentials_in_the_setting_says_they_were_refused_and_never_shows_the_password()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic " + Convert.ToBase64String("alice:other"u8);
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string>()));
        vm.Settings.Proxy = $"http://alice:{Password}@{proxy.Address}";

        var tab = await SendAsync(vm, Server.Url("/echo"));

        Assert.Equal(
            $"The proxy {proxy.Address} (from {SettingsViewModel.ProxySettingName}) answered HTTP/1.1 407 Proxy Authentication Required, so the request didn't reach the server. It didn't accept the credentials given. "
            + "Credentials go in the proxy's address in Settings: http://user:password@host:port.",
            tab.Response!.ErrorMessage);
        AssertNoSecret(tab.Response.ErrorMessage!);
    }

    [AvaloniaTheory]
    [InlineData(407)]
    [InlineData(403)]
    public async Task A_refused_CONNECT_shows_the_message_inu_send_prints_and_nothing_from_the_server(int status)
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RefuseConnectWith = status;
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string> { ["https_proxy"] = $"http://alice:{Password}@{proxy.Address}" }));

        var tab = await SendAsync(vm, Server.HttpsUrl("/echo"));

        var target = $"localhost:{Server.HttpsPort}";
        Assert.False(tab.Response!.HasBody);
        Assert.Equal("Proxy tunnel refused", tab.Response.StatusText);
        Assert.StartsWith($"The proxy {proxy.Address} (from https_proxy) answered the CONNECT for {target} with {status} ", tab.Response.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains($", so nothing was sent to {target}.", tab.Response.ErrorMessage, StringComparison.Ordinal);
        if (status == 407)
        {
            Assert.EndsWith(
                "It didn't accept the credentials given. Credentials go in the proxy's address in https_proxy (http://user:password@host:port), or in a proxy set in Settings, which INU uses instead.",
                tab.Response.ErrorMessage,
                StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith("It may not allow connections to this host or port.", tab.Response.ErrorMessage, StringComparison.Ordinal);
        }

        AssertNoSecret(tab.Response.ErrorMessage!);
    }

    [AvaloniaFact]
    public async Task A_407_reopened_from_history_says_the_same_as_when_it_came_back()
    {
        await using var proxy = LoopbackProxy.Start();
        proxy.RequiredAuthorization = "Basic " + EncodedCredentials;
        var services = WithEnvironment(new Dictionary<string, string> { ["http_proxy"] = proxy.Address });
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        var sent = await SendAsync(vm, Server.Url("/echo"));
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");

        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);

        Assert.NotSame(sent, vm.SelectedTab);
        Assert.Equal(sent.Response!.ErrorMessage, vm.SelectedTab!.Response!.ErrorMessage);
    }

    [AvaloniaFact]
    public async Task The_timing_table_shows_the_tunnel_phase_through_a_proxy_and_not_without_one()
    {
        await using var proxy = LoopbackProxy.Start();
        await using var direct = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string>()));
        await using var proxied = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string> { ["https_proxy"] = proxy.Address }));

        var withoutProxy = await SendAsync(direct, Server.HttpsUrl("/echo"));
        var throughProxy = await SendAsync(proxied, Server.HttpsUrl("/echo"));

        Assert.Equal(["Proxy", "Connect", "Proxy tunnel", "TLS"], throughProxy.Response!.Timings.Select(t => t.Phase).Where(p => p is "Proxy" or "Connect" or "Proxy tunnel" or "TLS"));
        Assert.Equal($"{proxy.Address} (from https_proxy)", throughProxy.Response.Timings.Single(t => t.Phase == "Proxy").Duration);
        Assert.DoesNotContain(withoutProxy.Response!.Timings, t => t.Phase is "Proxy" or "Proxy tunnel");
        Assert.DoesNotContain(throughProxy.Response.Timings, t => t.Phase == "DNS");
    }

    [AvaloniaFact]
    public async Task An_http_send_through_a_proxy_names_it_in_the_timing_table_and_so_does_its_history_entry()
    {
        await using var proxy = LoopbackProxy.Start();
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string> { ["http_proxy"] = proxy.Address }));
        await vm.StartAsync();

        var tab = await SendAsync(vm, Server.Url("/echo"));
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);

        var named = $"{proxy.Address} (from http_proxy)";
        Assert.Equal(new TimingLine("Proxy", named), tab.Response!.Timings[0]);
        Assert.Equal(new TimingLine("Proxy", named), vm.SelectedTab!.Response!.Timings[0]);
        Assert.DoesNotContain(tab.Response.Timings, t => t.Phase == "Proxy tunnel");
    }

    [AvaloniaTheory]
    [InlineData("socks5://127.0.0.1:1080", "SOCKS")]
    [InlineData("https://127.0.0.1:3128", "HTTPS proxy")]
    public async Task A_proxy_setting_INU_cant_use_is_flagged_as_typed_and_a_send_through_it_says_why(string address, string named)
    {
        await using var vm = new MainWindowViewModel(WithEnvironment(new Dictionary<string, string>()));

        vm.Settings.Proxy = address;

        Assert.True(vm.Settings.HasProxyError);
        Assert.Contains(named, vm.Settings.ProxyError, StringComparison.Ordinal);
        Assert.Contains(SettingsViewModel.ProxySettingName, vm.Settings.ProxyError, StringComparison.Ordinal);
        var tab = await SendAsync(vm, Server.Url("/echo"));
        Assert.Equal("Not sent", tab.Response!.StatusText);
        Assert.Equal(vm.Settings.ProxyError, tab.Response.ErrorMessage);

        vm.Settings.Proxy = "";
        Assert.False(vm.Settings.HasProxyError);
    }

    [AvaloniaFact]
    public async Task The_proxy_setting_is_saved_as_typed_and_read_back_by_the_next_window()
    {
        var services = Services();
        await using (var first = new MainWindowViewModel(services))
        {
            await first.StartAsync();
            // Typed a key at a time: each change saves, and the last one wins.
            foreach (var prefix in Enumerable.Range(1, "http://alice:pw@proxy.test:3128".Length).Select(n => "http://alice:pw@proxy.test:3128"[..n]))
            {
                first.Settings.Proxy = prefix;
            }

            await first.Settings.Saving;
            Assert.Null(first.Settings.Error);
        }

        await using var second = new MainWindowViewModel(services);
        await second.StartAsync();
        Assert.Equal("http://alice:pw@proxy.test:3128", second.Settings.Proxy);
        Assert.Equal("http://alice:pw@proxy.test:3128", (await services.Settings!.LoadAsync(Token)).Settings.Proxy);
    }

    private static void AssertNoSecret(string text)
    {
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.DoesNotContain(EncodedCredentials, text, StringComparison.Ordinal);
    }
}

/// <summary>The proxy field in the settings flyout, as the user meets it.</summary>
public sealed class ProxySettingViewTests
{
    [AvaloniaFact]
    public async Task The_settings_flyout_has_a_proxy_field_bound_to_the_setting_that_flags_an_address_INU_cant_use()
    {
        await using var vm = new MainWindowViewModel(Services());
        var main = new Inu.App.Views.MainWindow { DataContext = vm };
        main.Show();
        var button = main.Named<Avalonia.Controls.Button>("SettingsButton");
        var flyout = (Avalonia.Controls.Flyout)button.Flyout!;
        flyout.ShowAt(button);
        var panel = (Avalonia.Controls.Panel)flyout.Content!;
        await WaitUntilAsync(() => panel.IsVisible && panel.IsArrangeValid, because: "the flyout to open");
        var box = panel.Named<Avalonia.Controls.TextBox>("ProxyBox");

        box.Text = "socks5://127.0.0.1:1080";
        await WaitUntilAsync(() => vm.Settings.HasProxyError, because: "the setting to take the typed address");
        await WaitUntilAsync(() => true);

        Assert.Equal("socks5://127.0.0.1:1080", vm.Settings.Proxy);
        var error = panel.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Single(t => t.Text == vm.Settings.ProxyError);
        Assert.True(error.IsEffectivelyVisible);
        using (var frame = main.CaptureRenderedFrame())
        {
            Frames.Keep(frame!, "settings-proxy-refused");
        }

        box.Text = "http://proxy.corp.test:3128";
        await WaitUntilAsync(() => !vm.Settings.HasProxyError, because: "the error to clear");
        Assert.False(error.IsEffectivelyVisible);
        using (var frame = main.CaptureRenderedFrame())
        {
            Frames.Keep(frame!, "settings-proxy");
        }

        flyout.Hide();
        main.Close();
    }
}
