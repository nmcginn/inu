using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.Settings;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>The GUI's half of decision 55: a setting to keep history bodies over the cut-off whole.</summary>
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
    public async Task A_damaged_settings_file_shows_a_message_and_the_defaults()
    {
        var services = Services();
        Directory.CreateDirectory(services.History!.Directory);
        await File.WriteAllTextAsync(Path.Combine(services.History.Directory, SettingsStore.FileName), "{oops", Token);
        await using var vm = new MainWindowViewModel(services);

        await vm.StartAsync();

        Assert.False(vm.Settings.KeepFullHistoryBodies);
        Assert.StartsWith("Settings: ", vm.Settings.Error, StringComparison.Ordinal);
        Assert.Contains("defaults are in use", vm.Settings.Error, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_setting_that_cannot_be_saved_says_why()
    {
        var parent = NewDirectory();
        Directory.CreateDirectory(parent);
        var blocker = Path.Combine(parent, "file");
        await File.WriteAllTextAsync(blocker, "x", Token);
        var services = Services() with { Settings = new SettingsStore(Path.Combine(blocker, "inu"), new Inu.Core.Storage.PhysicalFileSystem()) };
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();

        vm.Settings.KeepFullHistoryBodies = true;
        await vm.Settings.Saving;

        Assert.StartsWith("Settings: couldn't save settings", vm.Settings.Error, StringComparison.Ordinal);
    }
}
