using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Handoff;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M7's GUI side (decision 80): the window listens for <c>inu open</c>, opens the entry it is
/// handed in a selected tab and comes to the front, and opens the entry it was started on.
/// </summary>
public sealed class OpenHandoffTests
{
    private static AppServices ListeningServices() => Services() with { OpenEndpoint = HandoffPipes.UniqueEndpoint() };

    /// <summary>Saves sends to <paramref name="urls"/> as the CLI would, and returns their ids.</summary>
    private static async Task<string[]> SavedAsync(AppServices services, params string[] urls)
    {
        var ids = new List<string>();
        foreach (var url in urls)
        {
            var request = new RequestSpec("GET", url, [new("Host", "api.test")]);
            var saved = await Store(services).SaveAsync(
                new HistoryRecord
                {
                    Request = request,
                    Options = SendOptions.Default,
                    Result = new SendResult(SendOutcome.ConnectFailed, [], "refused"),
                    StartedAt = DateTimeOffset.UtcNow,
                    Source = HistorySource.Cli,
                },
                Token);
            ids.Add(saved.Id!);
        }

        return [.. ids];
    }

    private static async Task<OpenDelivery> HandOverAsync(AppServices services, string id)
    {
        // The listener's thread posts to the UI thread; the headless dispatcher runs it while waiting.
        var sending = Task.Run(() => OpenClient.SendAsync(services.OpenEndpoint!, id, Token));
        await WaitUntilAsync(() => sending.IsCompleted, because: "the handoff to finish");
        return await sending;
    }

    private static async Task ListeningAsync(MainWindowViewModel vm) =>
        await WaitUntilAsync(() => vm.Handoff is not null, because: "the window to start listening");

    [AvaloniaFact]
    public async Task An_id_handed_over_by_inu_open_opens_that_entry_in_a_selected_tab()
    {
        var services = ListeningServices();
        var ids = await SavedAsync(services, "http://api.test/first", "http://api.test/second", "http://api.test/third");
        await using var vm = new MainWindowViewModel(services);
        var activations = 0;
        vm.ActivationRequested += (_, _) => activations++;
        await vm.StartAsync();
        await ListeningAsync(vm);
        Assert.Equal(OpenListenStatus.Listening, vm.Handoff);

        Assert.Equal(OpenDeliveryStatus.Delivered, (await HandOverAsync(services, ids[1])).Status);
        await WaitUntilAsync(() => vm.SelectedTab?.HistoryId == ids[1], because: "the entry's tab");

        Assert.Equal("http://api.test/second", vm.SelectedTab!.Url);
        Assert.Single(vm.Tabs);
        Assert.Equal(1, activations);
        Assert.Null(vm.OpenError);
    }

    [AvaloniaFact]
    public async Task A_second_id_opens_beside_the_first_and_an_id_already_open_selects_its_tab()
    {
        var services = ListeningServices();
        var ids = await SavedAsync(services, "http://api.test/a", "http://api.test/b");
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await ListeningAsync(vm);

        await HandOverAsync(services, ids[0]);
        await WaitUntilAsync(() => vm.SelectedTab?.HistoryId == ids[0], because: "the first entry");
        await HandOverAsync(services, ids[1]);
        await WaitUntilAsync(() => vm.SelectedTab?.HistoryId == ids[1], because: "the second entry");
        await HandOverAsync(services, ids[0]);
        await WaitUntilAsync(() => vm.SelectedTab?.HistoryId == ids[0], because: "the first entry again");

        Assert.Equal([ids[0], ids[1]], vm.Tabs.Select(t => t.HistoryId));
    }

    [AvaloniaFact]
    public async Task An_id_history_no_longer_has_shows_an_error_instead_of_a_tab()
    {
        var services = ListeningServices();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await ListeningAsync(vm);

        Assert.Equal(OpenDeliveryStatus.Delivered, (await HandOverAsync(services, "0badf00d")).Status);
        await WaitUntilAsync(() => vm.OpenError is not null, because: "the error");

        Assert.Equal("History entry 0badf00d is no longer in history. It may have been pruned to keep history within its limits.", vm.OpenError);
        Assert.Null(Assert.Single(vm.Tabs).HistoryId);
    }

    [AvaloniaFact]
    public async Task Started_with_open_and_an_id_the_window_opens_that_entry()
    {
        var services = Services();
        var ids = await SavedAsync(services, "http://api.test/a", "http://api.test/b");
        await using var vm = new MainWindowViewModel(services);

        await vm.StartAsync(StartupArguments.OpenId(["--open", ids[0]]));

        Assert.Equal(ids[0], vm.SelectedTab!.HistoryId);
        Assert.Equal("http://api.test/a", vm.SelectedTab.Url);
    }

    [AvaloniaTheory]
    [InlineData("../history.db")]
    [InlineData("")]
    public async Task Started_with_open_and_something_that_is_not_an_id_the_window_says_so(string value)
    {
        await using var vm = new MainWindowViewModel(Services());

        await vm.StartAsync(StartupArguments.OpenId(value.Length == 0 ? ["--open"] : ["--open", value]));

        Assert.Equal($"INU was asked to open '{value}', which isn't a history id. Ids are 8 characters of 0-9 and a-f, as inu history lists them.", vm.OpenError);
        Assert.Null(Assert.Single(vm.Tabs).HistoryId);
    }

    [Fact]
    public void Only_open_is_read_from_the_command_line()
    {
        Assert.Null(StartupArguments.OpenId(null));
        Assert.Null(StartupArguments.OpenId([]));
        Assert.Null(StartupArguments.OpenId(["--footprint"]));
        Assert.Equal("7f3a2c01", StartupArguments.OpenId(["--footprint", "--open", "7f3a2c01"]));
    }

    [AvaloniaFact]
    public async Task A_second_window_leaves_the_handoff_to_the_first()
    {
        var services = ListeningServices();
        var ids = await SavedAsync(services, "http://api.test/a");
        await using var first = new MainWindowViewModel(services);
        await first.StartAsync();
        await ListeningAsync(first);
        await using var second = new MainWindowViewModel(services);
        await second.StartAsync();
        await ListeningAsync(second);

        Assert.Equal(OpenListenStatus.AlreadyListening, second.Handoff);
        await HandOverAsync(services, ids[0]);
        await WaitUntilAsync(() => first.SelectedTab?.HistoryId == ids[0], because: "the first window to open it");
        Assert.Null(second.SelectedTab!.HistoryId);
    }

    [AvaloniaFact]
    public async Task When_the_first_window_closes_a_second_one_takes_over_the_handoff()
    {
        var services = ListeningServices() with { HandoffRetryInterval = TimeSpan.FromMilliseconds(100) };
        var ids = await SavedAsync(services, "http://api.test/a");
        var first = new MainWindowViewModel(services);
        await first.StartAsync();
        await ListeningAsync(first);
        await using var second = new MainWindowViewModel(services);
        await second.StartAsync();
        await ListeningAsync(second);
        Assert.Equal(OpenListenStatus.AlreadyListening, second.Handoff);

        await first.DisposeAsync();
        await WaitUntilAsync(() => second.Handoff == OpenListenStatus.Listening, because: "the second window to take over");

        Assert.Equal(OpenDeliveryStatus.Delivered, (await HandOverAsync(services, ids[0])).Status);
        await WaitUntilAsync(() => second.SelectedTab?.HistoryId == ids[0], because: "the second window to open it");
    }

    [AvaloniaFact]
    public async Task Closing_the_window_stops_listening_so_the_next_INU_can()
    {
        var services = ListeningServices();
        var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await ListeningAsync(vm);

        await vm.DisposeAsync();

        Assert.Equal(OpenDeliveryStatus.NoListener, (await OpenClient.SendAsync(services.OpenEndpoint!, "00000001", Token)).Status);
        await using var next = new MainWindowViewModel(services);
        await next.StartAsync();
        await ListeningAsync(next);
        Assert.Equal(OpenListenStatus.Listening, next.Handoff);
    }

    [AvaloniaFact]
    public async Task A_minimised_window_is_restored_and_brought_to_the_front_when_an_id_arrives()
    {
        var services = ListeningServices();
        var ids = await SavedAsync(services, "http://api.test/a");
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        await ListeningAsync(vm);
        window.WindowState = WindowState.Minimized;

        await HandOverAsync(services, ids[0]);
        await WaitUntilAsync(() => vm.SelectedTab?.HistoryId == ids[0], because: "the entry's tab");

        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.True(window.IsActive);
        window.Close();
    }
}
