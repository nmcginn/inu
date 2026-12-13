using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Auth;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M11b in the window (decision 133): a collection tab gets its request's OAuth 2.0
/// client-credentials token off the UI thread as <c>inu run</c> gets it, from the same cache in
/// INU's database, so a token either front end got is the one the other sends; a token endpoint
/// that gives none stops the send with what it answered. M11e (decision 136): the tab's Auth says
/// what token INU keeps (when it expires, never its value), gets a new one, and forgets it.
/// </summary>
public sealed class CollectionOAuth2TabTests(ServerFixture fixture)
{
    private static async Task<string> WriteCollectionAsync(params (string Path, string Text)[] files)
    {
        var directory = NewDirectory();
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        return directory;
    }

    private static async Task<MainWindowViewModel> StartedWithAsync(AppServices services, string root)
    {
        var vm = new MainWindowViewModel(services with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        await vm.Collections.OpenAsync(root);
        Assert.Null(vm.Collections.Error);
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        return vm;
    }

    private static async Task<RequestTabViewModel> OpenAsync(MainWindowViewModel vm, string name)
    {
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
        return vm.SelectedTab!;
    }

    private static string Echoed(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    private Task<string> ShopAsync(string tokenUrl) => WriteCollectionAsync(
        ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
        ("users/folder.yml", $"info:\n  name: Users\n  type: folder\n\nrequest:\n  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: \"{tokenUrl}\"\n    credentials:\n      clientId: shop\n      clientSecret: s3cr3t-client\n      placement: body\n    scope: orders:read\n    tokenConfig:\n      placement:\n        header: Bearer\n"),
        ("users/get.yml", $"info:\n  name: Get user\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{fixture.Server.Url("/echo")}\"\n  auth: inherit\n"));

    [AvaloniaFact]
    public async Task A_tab_shows_where_its_token_comes_from_gets_one_sends_it_and_reuses_it()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint.Url));
        var tab = await OpenAsync(vm, "Get user");

        var row = tab.InheritedHeaders.Single(h => h.IsAuth);
        Assert.Equal(("Authorization", $"Bearer <token from {endpoint.Url}>", "OAuth 2.0 auth, Users"), (row.Name, row.Value, row.From));
        Assert.Null(tab.Notes);

        await tab.SendAsync();
        await tab.SendAsync();

        Assert.Null(tab.RequestError);
        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: {Core.Http.RequestDefaults.UserAgent}\r\nAccept: */*\r\nAuthorization: Bearer tok-1\r\n\r\n",
            Echoed(tab));
        Assert.Equal(1, endpoint.Count);
        Assert.EndsWith("\r\n\r\ngrant_type=client_credentials&scope=orders%3Aread&client_id=shop&client_secret=s3cr3t-client", endpoint.Requests.Single(), StringComparison.Ordinal);
        Assert.Null(tab.Notes);
    }

    [AvaloniaFact]
    public async Task A_token_inu_run_kept_is_the_one_the_window_sends_and_one_the_window_got_is_kept_for_inu_run()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server);
        var services = Services();
        var root = await ShopAsync(endpoint.Url);
        // What inu run keeps, through the same store over the same database (CliHistory.TokenCache).
        var cli = new OAuth2TokenStore(services.History!, TimeProvider.System);
        var key = new OAuth2TokenKey(endpoint.Url, "shop", "orders:read");
        Assert.Null(await cli.SaveAsync(key, new OAuth2Token("from-inu-run", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)), Token));
        await using var vm = await StartedWithAsync(services, root);
        var tab = await OpenAsync(vm, "Get user");

        await tab.SendAsync();
        Assert.Contains("\r\nAuthorization: Bearer from-inu-run\r\n", Echoed(tab), StringComparison.Ordinal);
        Assert.Equal(0, endpoint.Count);

        // Expired, the window asks for another and keeps it where inu run will find it.
        Assert.Null(await cli.SaveAsync(key, new OAuth2Token("from-inu-run", "ref", DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1)), Token));
        await tab.SendAsync();
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", Echoed(tab), StringComparison.Ordinal);
        Assert.Equal("tok-1", (await cli.GetAsync(key, Token)).Token!.AccessToken);
    }

    [AvaloniaFact]
    public async Task A_token_endpoint_that_refuses_stops_the_send_and_says_what_it_answered()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server) { Answer = _ => (400, "{\"error\":\"invalid_scope\"}") };
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint.Url));
        var tab = await OpenAsync(vm, "Get user");

        await tab.SendAsync();

        Assert.Null(tab.Response);
        Assert.Equal(
            $"Getting an OAuth 2.0 token from {endpoint.Url} failed: it answered 400 Bad Request (invalid_scope). Check the client id, client secret, and scope its auth sends. The request wasn't sent.",
            tab.RequestError);
        Assert.DoesNotContain("s3cr3t", tab.RequestError, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Cancelling_while_the_token_endpoint_says_nothing_stops_the_send_without_an_error()
    {
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(fixture.Server.Url("/never")));
        var tab = await OpenAsync(vm, "Get user");

        var sending = tab.SendCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.IsSending);
        var cancelled = System.Diagnostics.Stopwatch.StartNew();
        tab.SendCancelCommand.Execute(null);
        await sending;

        Timings.Check(CiBudgets.Cancel, cancelled.Elapsed);
        Assert.False(tab.IsSending);
        Assert.Null(tab.RequestError);
        Assert.Null(tab.Response);
    }

    [AvaloniaFact]
    public async Task A_warning_that_doesn_t_stop_the_send_joins_the_tab_s_notes()
    {
        var root = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
            ("r.yml", $"info:\n  name: R\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{fixture.Server.Url("/echo")}\"\n  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://127.0.0.1:9/token\n    credentials:\n      clientId: shop\n    tokenConfig:\n      placement:\n        header: Bearer\n    settings:\n      autoFetchToken: false\n"));
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = await OpenAsync(vm, "R");

        await tab.SendAsync();

        Assert.Null(tab.RequestError);
        Assert.DoesNotContain("Authorization", Echoed(tab), StringComparison.Ordinal);
        Assert.Equal("Its OAuth 2.0 auth doesn't fetch a token (autoFetchToken is off) and INU keeps none for http://127.0.0.1:9/token, so it's sent without one, as Bruno sends it. Get a token on the request's Auth tab in INU's window, or turn autoFetchToken on in Bruno or the file.", tab.Notes);
    }

    /// <summary>A request with its own client-credentials auth, which never fetches a token on its own (autoFetchToken off).</summary>
    private Task<string> NoFetchAsync(string tokenUrl) => WriteCollectionAsync(
        ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
        ("r.yml", $"info:\n  name: R\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{fixture.Server.Url("/echo")}\"\n  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: \"{tokenUrl}\"\n    credentials:\n      clientId: shop\n      clientSecret: s3cr3t-client\n    tokenConfig:\n      placement:\n        header: Bearer\n    settings:\n      autoFetchToken: false\n"));

    private static readonly DateTimeOffset Morning = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    private static AppServices ClockedServices(ManualClock clock) => Services() with { Time = clock };

    private static Task<TimeSpan> ShownAsync(RequestTabViewModel tab) => WaitUntilAsync(() => tab.TokenStatus is not null, because: "the token's status");

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Getting_a_token_keeps_it_a_send_with_autoFetchToken_off_uses_it_and_forgetting_it_sends_without()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server);
        var clock = new ManualClock(Morning);
        var services = ClockedServices(clock);
        await using var vm = await StartedWithAsync(services, await NoFetchAsync(endpoint.Url));
        var tab = await OpenAsync(vm, "R");
        await ShownAsync(tab);

        Assert.True(tab.ShowsOAuth2Token);
        Assert.False(tab.HasKeptToken);
        Assert.False(tab.ForgetTokenCommand.CanExecute(null));
        Assert.Equal("INU keeps no token for this auth, and the auth doesn't fetch one (autoFetchToken is off), so it's sent without one until you get one here.", tab.TokenStatus);

        await tab.GetTokenCommand.ExecuteAsync(null);

        Assert.Null(tab.TokenMessage);
        Assert.Equal(1, endpoint.Count);
        Assert.EndsWith("\r\n\r\ngrant_type=client_credentials&client_id=shop&client_secret=s3cr3t-client", endpoint.Requests.Single(), StringComparison.Ordinal);
        Assert.True(tab.HasKeptToken);
        Assert.Equal("INU keeps a token for this auth, got 2026-12-13 09:00:00. It expires at 2026-12-13 10:00:00.", tab.TokenStatus);
        // Kept where inu run looks for it.
        var cli = new OAuth2TokenStore(services.History!, clock);
        Assert.Equal("tok-1", (await cli.GetAsync(new OAuth2TokenKey(endpoint.Url, "shop", ""), Token)).Token!.AccessToken);

        await tab.SendAsync();
        Assert.Null(tab.RequestError);
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", Echoed(tab), StringComparison.Ordinal);
        Assert.Equal(1, endpoint.Count);

        Assert.True(tab.ForgetTokenCommand.CanExecute(null));
        await tab.ForgetTokenCommand.ExecuteAsync(null);

        Assert.Null(tab.TokenMessage);
        Assert.False(tab.HasKeptToken);
        Assert.Null((await cli.GetAsync(new OAuth2TokenKey(endpoint.Url, "shop", ""), Token)).Token);
        await tab.SendAsync();
        Assert.DoesNotContain("Authorization", Echoed(tab), StringComparison.Ordinal);
        Assert.Equal(1, endpoint.Count);
        Assert.StartsWith("Its OAuth 2.0 auth doesn't fetch a token (autoFetchToken is off)", tab.Notes, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Forgetting_an_inherited_token_makes_the_next_send_ask_for_a_new_one()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint.Url));
        var tab = await OpenAsync(vm, "Get user");
        await ShownAsync(tab);
        Assert.Equal("INU keeps no token for this auth. The next send asks for one.", tab.TokenStatus);

        await tab.SendAsync();
        await WaitUntilAsync(() => tab.HasKeptToken, because: "the status to follow the send");
        Assert.StartsWith("INU keeps a token for this auth, got ", tab.TokenStatus, StringComparison.Ordinal);

        await tab.ForgetTokenCommand.ExecuteAsync(null);
        Assert.Equal("INU keeps no token for this auth. The next send asks for one.", tab.TokenStatus);
        await tab.SendAsync();

        Assert.Equal(2, endpoint.Count);
        Assert.Contains("\r\nAuthorization: Bearer tok-2\r\n", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Getting_a_token_asks_anew_even_with_one_kept_and_the_status_follows_time_and_other_tabs()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server) { Answer = n => (200, FakeTokenEndpoint.Token($"tok-{n}", expiresIn: 60, refreshToken: "never-shown")) };
        var clock = new ManualClock(Morning);
        var services = ClockedServices(clock);
        await using var vm = await StartedWithAsync(services, await ShopAsync(endpoint.Url));
        var tab = await OpenAsync(vm, "Get user");
        await tab.GetTokenCommand.ExecuteAsync(null);
        clock.Advance(TimeSpan.FromMinutes(5));
        await tab.GetTokenCommand.ExecuteAsync(null);

        Assert.Equal(2, endpoint.Count);
        Assert.Equal("INU keeps a token for this auth, got 2026-12-13 09:05:00. It expires at 2026-12-13 09:06:00. It came with a refresh token.", tab.TokenStatus);

        // inu run, or another tab, forgets it; coming back to this tab, it says so.
        vm.NewTabCommand.Execute(null);
        var other = vm.SelectedTab!;
        Assert.NotSame(tab, other);
        Assert.Null(await new OAuth2TokenStore(services.History!, clock).ForgetAsync(new OAuth2TokenKey(endpoint.Url, "shop", "orders:read"), Token));
        vm.SelectedTab = tab;
        await WaitUntilAsync(() => !tab.HasKeptToken, because: "the status to be read again");
        Assert.Equal("INU keeps no token for this auth. The next send asks for one.", tab.TokenStatus);
    }

    [AvaloniaFact]
    public async Task A_token_endpoint_that_refuses_is_said_in_the_auth_tab_and_nothing_is_sent_or_kept()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server) { Answer = _ => (401, "{\"error\":\"invalid_client\",\"error_description\":\"Bad client\"}") };
        await using var vm = await StartedWithAsync(Services(), await NoFetchAsync(endpoint.Url));
        var tab = await OpenAsync(vm, "R");

        await tab.GetTokenCommand.ExecuteAsync(null);

        Assert.Equal($"Getting an OAuth 2.0 token from {endpoint.Url} failed: it answered 401 Unauthorized (invalid_client: Bad client). Check the client id, client secret, and scope its auth sends.", tab.TokenMessage);
        Assert.DoesNotContain("s3cr3t", tab.TokenMessage, StringComparison.Ordinal);
        Assert.False(tab.HasKeptToken);
        Assert.Null(tab.Response);
        Assert.Null(tab.RequestError);
    }

    [AvaloniaFact]
    public async Task Cancelling_a_token_being_got_stops_it_without_a_message()
    {
        await using var vm = await StartedWithAsync(Services(), await NoFetchAsync(fixture.Server.Url("/never")));
        var tab = await OpenAsync(vm, "R");

        var getting = tab.GetTokenCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.IsGettingToken);
        Assert.False(tab.ForgetTokenCommand.CanExecute(null));
        var cancelled = System.Diagnostics.Stopwatch.StartNew();
        tab.GetTokenCancelCommand.Execute(null);
        await getting;

        Timings.Check(CiBudgets.Cancel, cancelled.Elapsed);
        Assert.False(tab.IsGettingToken);
        Assert.Null(tab.TokenMessage);
        Assert.False(tab.HasKeptToken);
    }

    [AvaloniaFact]
    public async Task The_token_panel_shows_only_while_the_chosen_auth_gets_a_token_and_never_shows_the_token()
    {
        var endpoint = new FakeTokenEndpoint(fixture.Server) { Answer = _ => (200, FakeTokenEndpoint.Token("tok-shown-nowhere", expiresIn: 3600, refreshToken: "refresh-shown-nowhere")) };
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint.Url));
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, "Get user");
        Settle(window);
        window.Named<TabItem>("AuthTab").IsSelected = true;
        await tab.GetTokenCommand.ExecuteAsync(null);
        Settle(window);

        Assert.True(window.Named<StackPanel>("OAuth2TokenPanel").IsEffectivelyVisible);
        Assert.StartsWith("INU keeps a token for this auth", window.Named<TextBlock>("TokenStatusText").Text, StringComparison.Ordinal);
        Assert.True(window.Named<Button>("ForgetTokenButton").IsEffectivelyEnabled);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("shown-nowhere", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), t => t.Text?.Contains("shown-nowhere", StringComparison.Ordinal) == true);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-oauth2-token");
        }

        // Bearer sends no OAuth 2.0 token, so there's nothing to show; inherit gets the folder's again.
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "bearer");
        Settle(window);
        Assert.False(tab.ShowsOAuth2Token);
        Assert.False(window.Named<StackPanel>("OAuth2TokenPanel").IsEffectivelyVisible);
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "inherit");
        await WaitUntilAsync(() => tab.ShowsOAuth2Token, because: "inherit to get the folder's auth again");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_request_whose_auth_gets_no_token_shows_no_token_panel()
    {
        var root = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
            ("r.yml", $"info:\n  name: R\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{fixture.Server.Url("/echo")}\"\n  auth:\n    type: oauth2\n    flow: authorization_code\n    accessTokenUrl: http://127.0.0.1:9/token\n    credentials:\n      clientId: shop\n"),
            ("plain.yml", $"info:\n  name: Plain\n  type: http\n  seq: 2\n\nhttp:\n  method: GET\n  url: \"{fixture.Server.Url("/echo")}\"\n  auth: inherit\n"));
        await using var vm = await StartedWithAsync(Services(), root);

        foreach (var name in new[] { "R", "Plain" })
        {
            var tab = await OpenAsync(vm, name);
            await tab.RefreshTokenAsync();
            Assert.False(tab.ShowsOAuth2Token);
            Assert.Null(tab.TokenStatus);
        }
    }
}
