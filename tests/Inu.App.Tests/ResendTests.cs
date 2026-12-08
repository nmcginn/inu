using System.Text;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.History;
using Inu.Core.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M4's acceptance: an entry opened from history and sent again unchanged produces exactly the
/// request the original did, as the echo fixture received it, whatever its body and headers.
/// </summary>
public sealed class ResendTests(ServerFixture fixture)
{
    public enum Body
    {
        JsonWithCrLfAndEmoji,
        Latin1Text,
        BinaryPng,
        Empty,
    }

    [AvaloniaTheory]
    [InlineData(Body.JsonWithCrLfAndEmoji)]
    [InlineData(Body.Latin1Text)]
    [InlineData(Body.BinaryPng)]
    [InlineData(Body.Empty)]
    public async Task Re_sending_a_history_entry_produces_a_request_identical_to_the_original_on_the_echo_fixture(Body kind)
    {
        var services = Services();
        var bytes = kind switch
        {
            Body.JsonWithCrLfAndEmoji => Encoding.UTF8.GetBytes("{\r\n  \"name\": \"柴犬\",\r\n  \"emoji\": \"🐕\"\r\n}"),
            Body.Latin1Text => Encoding.Latin1.GetBytes("café crème"),
            Body.BinaryPng => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52],
            _ => [],
        };
        var url = fixture.Server.Url("/echo?q=柴犬&page=2");
        List<HttpHeader> headers =
        [
            new("Host", $"127.0.0.1:{fixture.Server.HttpPort}"),
            new("User-Agent", "inu/0.1.0"),
            new("x-dup", "first"),
            new("X-DUP", "second"),
            new("X-Tight", "1") { Separator = ":" },
            new("accept", "*/*"),
        ];
        if (bytes.Length > 0)
        {
            headers.Add(new("Content-Length", bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        // The original, sent and saved as the CLI does: a GET whatever the body, the CLI's defaults
        // marked, and options a reopened tab must carry over.
        var request = new RequestSpec("GET", url, headers, bytes);
        var options = new SendOptions
        {
            FollowRedirects = true,
            KeepMethodOnRedirect = true,
            TimeoutMs = 30_000,
            DefaultHeaderNames = new HashSet<string>(["Host", "User-Agent", "Accept", "Content-Length"], StringComparer.OrdinalIgnoreCase),
        };
        var original = await services.Engine.SendAsync(request, options, Token);
        Assert.True(original.Succeeded, original.ErrorMessage);
        var saved = await Store(services).SaveAsync(
            new HistoryRecord { Request = request, Options = options, Result = original, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli },
            Token);

        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the saved entry");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        var tab = vm.SelectedTab!;
        Assert.Equal(saved.Id, tab.HistoryId);
        Assert.Single(vm.Tabs);
        await tab.SendAsync();

        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the re-send in history");
        var resent = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!;
        Assert.Equal(HistorySource.Gui, resent.Source);
        Assert.Equal(original.Response!.Body.ToArray(), resent.Exchanges[^1].Response!.Body.Content.ToArray());
        // The echo is the request as the server received it: its head and body, nothing more.
        Assert.Equal([.. original.Exchanges[0].RequestHead.ToArray(), .. bytes], original.Response.Body.ToArray());
        Assert.Equal(options.FollowRedirects, resent.Options.FollowRedirects);
        Assert.Equal(options.KeepMethodOnRedirect, resent.Options.KeepMethodOnRedirect);
        Assert.Equal(options.TimeoutMs, resent.Options.TimeoutMs);
        Assert.True(options.DefaultHeaderNames.SetEquals(resent.Options.DefaultHeaderNames));
        Assert.Equal(kind is Body.Latin1Text or Body.BinaryPng, tab.HasKeptBody);
    }

    [AvaloniaFact]
    public async Task A_reopened_entry_shows_the_response_it_got_and_where_it_came_from()
    {
        var services = Services();
        var request = new RequestSpec("GET", fixture.Server.Url("/echo"), [new("Host", $"127.0.0.1:{fixture.Server.HttpPort}")]);
        var result = await services.Engine.SendAsync(request, SendOptions.Default, Token);
        await Store(services).SaveAsync(new HistoryRecord { Request = request, Options = SendOptions.Default, Result = result, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli }, Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the saved entry");

        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);

        var response = vm.SelectedTab!.Response!;
        Assert.Equal("HTTP/1.1 200 OK", response.StatusText);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", response.Body!.Text, StringComparison.Ordinal);
        Assert.Contains("sent from the CLI on", response.Origin, StringComparison.Ordinal);
        Assert.Contains(vm.History.Items[0].Id, response.Origin, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Editing_a_reopened_entrys_URL_and_body_keeps_Host_and_Content_Length_right()
    {
        var services = Services();
        var body = "{\"a\":1}"u8.ToArray();
        var request = new RequestSpec("POST", fixture.Server.Url("/echo"), [new("Host", $"127.0.0.1:{fixture.Server.HttpPort}"), new("Content-Length", "7")], body);
        var result = await services.Engine.SendAsync(request, SendOptions.Default, Token);
        await Store(services).SaveAsync(new HistoryRecord { Request = request, Options = SendOptions.Default, Result = result, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli }, Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the saved entry");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        var tab = vm.SelectedTab!;

        tab.Url = $"http://localhost:{fixture.Server.HttpPort}/echo";
        tab.Body.Text = "{\"a\":12345}";
        await tab.SendAsync();

        Assert.Equal($"POST /echo HTTP/1.1\r\nHost: localhost:{fixture.Server.HttpPort}\r\nContent-Length: 11\r\n\r\n{{\"a\":12345}}", tab.Response!.Body!.Text);
    }

    [AvaloniaFact]
    public async Task An_entry_whose_body_history_cut_short_refuses_to_send_until_the_body_is_replaced()
    {
        var services = Services(history: o => o with { TruncateBodiesOverBytes = 16 });
        var body = Encoding.UTF8.GetBytes(new string('x', 100));
        var request = new RequestSpec("POST", fixture.Server.Url("/echo"), [new("Host", $"127.0.0.1:{fixture.Server.HttpPort}"), new("Content-Length", "100")], body);
        var result = await services.Engine.SendAsync(request, SendOptions.Default, Token);
        await Store(services).SaveAsync(new HistoryRecord { Request = request, Options = SendOptions.Default, Result = result, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli }, Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the saved entry");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        var tab = vm.SelectedTab!;

        Assert.False(tab.KeptBody!.CanSend);
        Assert.Contains("can't be sent again", tab.KeptBody.Description, StringComparison.Ordinal);
        Assert.Contains($"History kept the first 16 B of this {result.Response!.Body.Length} B body", tab.Response!.BodyNotice, StringComparison.Ordinal);
        await tab.SendAsync();
        Assert.Contains("history didn't keep all of it", tab.RequestError, StringComparison.Ordinal);
        Assert.Single((await Store(services).ListAsync(new HistoryFilter(), Token)).Entries);

        tab.ReplaceKeptBodyCommand.Execute(null);
        tab.Body.Text = "short";
        await tab.SendAsync();
        Assert.Null(tab.RequestError);
        Assert.EndsWith("Content-Length: 5\r\n\r\nshort", tab.Response!.Body!.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Opening_an_entry_that_is_already_open_and_idle_selects_its_tab_instead_of_opening_another()
    {
        var services = Services();
        await Store(services).SaveAsync(HistorySidebarTests.Record("http://api.test/once"), Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the saved entry");

        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        var opened = vm.SelectedTab;
        vm.NewTabCommand.Execute(null);
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);

        Assert.Same(opened, vm.SelectedTab);
        Assert.Equal(2, vm.Tabs.Count);
    }
}
