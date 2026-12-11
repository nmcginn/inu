using System.Text;
using Avalonia.Headless.XUnit;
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
/// that gives none stops the send with what it answered.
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
        Assert.Equal("Its OAuth 2.0 auth doesn't fetch a token (autoFetchToken is off) and INU keeps none for http://127.0.0.1:9/token, so it's sent without one, as Bruno sends it. INU fetches a token only when autoFetchToken is on.", tab.Notes);
    }
}
