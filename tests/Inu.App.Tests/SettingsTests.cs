using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Microsoft.Data.Sqlite;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>The GUI's settings, in the history database (decision 100): keep-full-bodies (decision 55), moving an earlier <c>settings.json</c> in, and saves that fail.</summary>
public sealed class SettingsTests(ServerFixture fixture)
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_keep_full_bodies_setting_decides_whether_a_large_response_is_cut_in_history(bool keepWhole)
    {
        var body = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(new string('x', 63) + "\n", 64)));
        fixture.Server.RouteBytes($"/settings-large-{keepWhole}", body, ("Content-Type", "text/plain"));
        // The real cut-off is 8 MB; a smaller one keeps the test quick without changing the rule.
        var services = Services(history: o => o with { TruncateBodiesOverBytes = 1024 });
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        vm.Settings.KeepFullHistoryBodies = keepWhole;
        await vm.Settings.Saving;
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url($"/settings-large-{keepWhole}");

        await tab.SendAsync();

        Assert.Equal("4 KB", tab.Response!.SizeText);
        Assert.Null(tab.Response.BodyNotice);
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");
        var saved = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!.Exchanges[^1].Response!.Body;
        Assert.Equal(keepWhole ? 4096 : 1024, saved.Content.Length);
        Assert.Equal(!keepWhole, saved.Truncated);
    }

    [AvaloniaFact]
    public async Task A_changed_setting_is_saved_and_read_back_by_the_next_window()
    {
        var services = Services();
        await using (var first = new MainWindowViewModel(services))
        {
            await first.StartAsync();
            Assert.False(first.Settings.KeepFullHistoryBodies);
            first.Settings.KeepFullHistoryBodies = true;
            await first.Settings.Saving;
            Assert.Null(first.Settings.Error);
        }

        await using var second = new MainWindowViewModel(services);
        await second.StartAsync();

        Assert.True(second.Settings.KeepFullHistoryBodies);
        Assert.True((await services.Settings!.LoadAsync(Token)).Settings.KeepFullHistoryBodies);
    }

    [AvaloniaFact]
    public async Task Changing_a_setting_never_reloads_the_history_list_but_a_send_still_does()
    {
        var services = Services() with { HistoryPollInterval = TimeSpan.FromMilliseconds(20) };
        await Store(services).SaveAsync(HistoryRecordFor("http://api.test/one"), Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the first load");
        var reloads = vm.History.Reloads;

        vm.Settings.KeepFullHistoryBodies = true;
        await vm.Settings.Saving;
        vm.Settings.NeverUsesProxy = true;
        await vm.Settings.Saving;
        // Many polls' worth: any of them would have reloaded if the settings' commits counted.
        await Task.Delay(400, Token);
        var afterSettings = vm.History.Reloads;
        await Store(services).SaveAsync(HistoryRecordFor("http://api.test/two"), Token);
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the new entry");

        Assert.Equal(reloads, afterSettings);
        Assert.True(vm.History.Reloads > afterSettings);
    }

    private static HistoryRecord HistoryRecordFor(string url)
    {
        var request = new RequestSpec("GET", url, [new("Host", "api.test")], ReadOnlyMemory<byte>.Empty);
        return new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.ConnectFailed, [], "refused"),
            StartedAt = DateTimeOffset.UtcNow,
            Source = HistorySource.Cli,
        };
    }

    [AvaloniaFact]
    public async Task An_earlier_INUs_settings_file_starts_with_its_settings_and_says_once_that_they_moved()
    {
        var services = Services();
        Directory.CreateDirectory(services.History!.Directory);
        var legacy = Path.Combine(services.History.Directory, SettingsStore.LegacyFileName);
        await File.WriteAllTextAsync(legacy, """{"keepFullHistoryBodies":true,"proxy":"http://alice:pw@proxy.test:3128","openCollections":[]}""", Token);

        await using (var first = new MainWindowViewModel(services))
        {
            await first.StartAsync();

            Assert.True(first.Settings.KeepFullHistoryBodies);
            Assert.True(first.Settings.AlwaysUsesProxy);
            Assert.Equal("http://alice:pw@proxy.test:3128", first.Settings.Proxy);
            Assert.Null(first.Settings.Error);
            Assert.True(first.Settings.HasNotice);
            Assert.Contains("now kept in INU's database", first.Settings.Notice, StringComparison.Ordinal);
            Assert.False(File.Exists(legacy));
        }

        await using var second = new MainWindowViewModel(services);
        await second.StartAsync();

        Assert.True(second.Settings.KeepFullHistoryBodies);
        Assert.True(second.Settings.AlwaysUsesProxy);
        Assert.False(second.Settings.HasNotice);
        Assert.False(second.Settings.HasError);
    }

    [AvaloniaFact]
    public async Task A_damaged_settings_file_shows_a_message_and_the_defaults_once()
    {
        var services = Services();
        Directory.CreateDirectory(services.History!.Directory);
        await File.WriteAllTextAsync(Path.Combine(services.History.Directory, SettingsStore.LegacyFileName), "{oops", Token);
        await using (var vm = new MainWindowViewModel(services))
        {
            await vm.StartAsync();

            Assert.False(vm.Settings.KeepFullHistoryBodies);
            Assert.True(vm.Settings.UsesEnvironmentProxy);
            Assert.StartsWith("Settings: ", vm.Settings.Error, StringComparison.Ordinal);
            Assert.Contains("defaults are in use", vm.Settings.Error, StringComparison.Ordinal);
            Assert.False(vm.Settings.HasNotice);
        }

        await using var next = new MainWindowViewModel(services);
        await next.StartAsync();
        Assert.False(next.Settings.HasError);
    }

    [AvaloniaFact]
    public async Task No_settings_at_all_start_with_the_defaults_and_no_message()
    {
        await using var vm = new MainWindowViewModel(Services());

        await vm.StartAsync();

        Assert.False(vm.Settings.KeepFullHistoryBodies);
        Assert.True(vm.Settings.UsesEnvironmentProxy);
        Assert.Equal("", vm.Settings.Proxy);
        Assert.False(vm.Settings.HasError);
        Assert.False(vm.Settings.HasNotice);
    }

    [AvaloniaFact]
    public async Task A_setting_that_cannot_be_saved_says_why_and_still_applies_until_INU_quits()
    {
        var parent = NewDirectory();
        Directory.CreateDirectory(parent);
        var blocker = Path.Combine(parent, "file");
        await File.WriteAllTextAsync(blocker, "x", Token);
        var services = Services() with { Settings = new SettingsStore(new HistoryStoreOptions { Directory = Path.Combine(blocker, "inu") }) };
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();

        vm.Settings.KeepFullHistoryBodies = true;
        await vm.Settings.Saving;

        Assert.StartsWith("Settings: couldn't save settings", vm.Settings.Error, StringComparison.Ordinal);
        Assert.EndsWith("The change applies until INU quits.", vm.Settings.Error, StringComparison.Ordinal);
        Assert.True(vm.Settings.KeepFullHistoryBodies);
    }

    [AvaloniaFact]
    public async Task A_setting_changed_while_another_process_holds_the_database_says_so_and_the_change_still_applies()
    {
        var services = Services();
        var impatient = services with { Settings = new SettingsStore(services.History! with { BusyTimeoutMs = 200 }) };
        Assert.Null(await services.Settings!.SaveAsync(AppSettings.Default, Token));
        await using var vm = new MainWindowViewModel(impatient);
        await vm.StartAsync();

        await using (var holder = new SqliteConnection($"Data Source={Path.Join(services.History!.Directory, "history.db")};Pooling=False"))
        {
            await holder.OpenAsync(Token);
            await using var hold = holder.BeginTransaction(deferred: false);
            vm.Settings.NeverUsesProxy = true;
            await vm.Settings.Saving;
        }

        Assert.Contains("stayed locked by another process", vm.Settings.Error, StringComparison.Ordinal);
        Assert.Equal(ProxyMode.Never, vm.Settings.ProxyMode);
        Assert.Equal(SettingsViewModel.ProxySettingName, vm.Settings.ResolveProxy(_ => null)?.DirectBy);

        // The next change, with the database free again, saves everything, the earlier one included.
        vm.Settings.KeepFullHistoryBodies = true;
        await vm.Settings.Saving;
        Assert.Null(vm.Settings.Error);
        Assert.Equal(new AppSettings { KeepFullHistoryBodies = true, ProxyMode = ProxyMode.Never }, (await services.Settings.LoadAsync(Token)).Settings);
    }

    [AvaloniaFact]
    public async Task Two_windows_open_at_once_keep_the_settings_each_other_saved()
    {
        var services = Services();
        await using var first = new MainWindowViewModel(services);
        await using var second = new MainWindowViewModel(services);
        await first.StartAsync();
        await second.StartAsync();

        var globals = new StoredVariables { Globals = [new CollectionVariable("token", "abc", true, Secret: true)] };
        first.Settings.SaveVariables(globals);
        await first.Settings.Saving;
        second.Settings.NeverUsesProxy = true;
        await second.Settings.Saving;

        Assert.Null(first.Settings.Error);
        Assert.Null(second.Settings.Error);
        var stored = (await services.Settings!.LoadAsync(Token)).Settings;
        Assert.Equal(globals.Globals, stored.Variables.Globals);
        Assert.Equal(ProxyMode.Never, stored.ProxyMode);
    }
}
