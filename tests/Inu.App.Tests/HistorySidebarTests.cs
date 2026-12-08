using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>The sidebar follows the shared store: the CLI's sends appear within PLAN §4.9's 1.5 s, INU's at once.</summary>
public sealed class HistorySidebarTests(ServerFixture fixture)
{
    [AvaloniaFact]
    public async Task A_row_written_by_a_separate_process_appears_in_the_history_view_model_within_1_5_s()
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Reloads > 0, because: "the first load");
        Assert.True(vm.History.IsEmpty);

        using var probe = Probe("write", services.History!.Directory, "from-another-process", "1");
        await probe.WaitForExitAsync(Token);
        var exited = Stopwatch.StartNew();
        Assert.Equal(0, probe.ExitCode);
        await WaitUntilAsync(() => vm.History.Items.Any(i => i.Url.Contains("from-another-process", StringComparison.Ordinal)), because: "the probe's row");
        var seenAfter = exited.Elapsed;

        Assert.True(seenAfter < CiBudgets.CliRequestInGui, $"the row appeared {seenAfter.TotalMilliseconds:0} ms after the writing process exited (PLAN §4.9: 1,500 ms; {CiBudgets.CliRequestInGui.TotalMilliseconds:0} ms allowed in tests, decision 80)");
        var item = Assert.Single(vm.History.Items);
        Assert.Equal("CLI", item.SourceText);
        Assert.Equal("POST", item.Method);
        Assert.Equal("200", item.StatusText);
        Frames.Measured($"separate-process row visible {seenAfter.TotalMilliseconds:0} ms after the writer exited");
    }

    [AvaloniaFact]
    public async Task A_send_from_INU_appears_at_once_newest_first_and_marked_as_from_the_GUI()
    {
        var services = Services();
        await Store(services).SaveAsync(Record("http://api.test/older"), Token);
        await using var vm = new MainWindowViewModel(services with { HistoryPollInterval = TimeSpan.FromMinutes(5) });
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the first load");
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");

        await tab.SendAsync();
        // The regular poll is five minutes away: only the send's own wake-up can show it.
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "INU's own send");

        Assert.Equal(fixture.Server.Url("/echo"), vm.History.Items[0].Url);
        Assert.Equal("GUI", vm.History.Items[0].SourceText);
        Assert.Equal("http://api.test/older", vm.History.Items[1].Url);
        var saved = await Store(services).GetAsync(vm.History.Items[0].Id, Token);
        Assert.Equal(HistorySource.Gui, saved.Entry!.Source);
    }

    [AvaloniaFact]
    public async Task Polling_pauses_while_the_window_is_minimised_and_catches_up_when_restored()
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services with { HistoryPollInterval = TimeSpan.FromMilliseconds(100) });
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Reloads > 0, because: "the first load");

        vm.History.SetActive(false);
        await Task.Delay(150, Token);
        await Store(services).SaveAsync(Record("http://api.test/while-minimised"), Token);
        await Task.Delay(600, Token);
        Assert.Empty(vm.History.Items);

        vm.History.SetActive(true);
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the row saved while minimised");
    }

    [AvaloniaFact]
    public async Task The_selected_row_stays_selected_when_the_list_reloads()
    {
        var services = Services();
        await Store(services).SaveAsync(Record("http://api.test/first"), Token);
        await using var vm = new MainWindowViewModel(services with { HistoryPollInterval = TimeSpan.FromMilliseconds(100) });
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the first load");
        vm.History.SelectedItem = vm.History.Items[0];

        await Store(services).SaveAsync(Record("http://api.test/second", startedAt: DateTimeOffset.UtcNow.AddMinutes(1)), Token);
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the second row");

        Assert.Equal("http://api.test/first", vm.History.SelectedItem?.Url);
    }

    [AvaloniaFact]
    public async Task A_history_database_that_cannot_be_read_is_a_message_in_the_sidebar_and_sends_still_work()
    {
        var services = Services();
        Directory.CreateDirectory(services.History!.Directory);
        await File.WriteAllTextAsync(Path.Combine(services.History.Directory, HistoryLocation.DatabaseFileName), new string('x', 4096), Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();

        await WaitUntilAsync(() => vm.History.HasError, because: "the sidebar's message");
        Assert.Contains("isn't a readable history database", vm.History.Error, StringComparison.Ordinal);

        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        Assert.Equal(StatusKind.Success, tab.Response!.Kind);
        Assert.StartsWith("Not saved to history: ", tab.HistoryWarning, StringComparison.Ordinal);
        Assert.EndsWith("The response above is unaffected.", tab.HistoryWarning, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task With_nowhere_to_keep_history_the_sidebar_says_why_and_requests_still_send()
    {
        var services = Services() with { History = null, Settings = null, Unavailable = "INU can't tell where to keep history because HOME isn't set." };
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();

        Assert.Equal("INU can't tell where to keep history because HOME isn't set.", vm.History.Error);
        Assert.False(vm.Settings.CanSave);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        Assert.Equal(StatusKind.Success, tab.Response!.Kind);
        Assert.Null(tab.HistoryWarning);
    }

    [AvaloniaFact]
    public async Task Opening_an_entry_that_was_pruned_meanwhile_says_so_instead_of_failing()
    {
        await using var vm = new MainWindowViewModel(Services());
        var gone = new HistoryItemViewModel("0badc0de", "GET", "http://api.test/", "200", StatusKind.Success, "", "CLI", "");

        await vm.OpenEntryCommand.ExecuteAsync(gone);

        Assert.Contains("0badc0de is no longer in history", vm.OpenError, StringComparison.Ordinal);
        Assert.Single(vm.Tabs);
    }

    [Fact]
    public void A_row_shows_the_status_or_what_went_wrong_and_the_time_in_local_time()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus-nine", TimeSpan.FromHours(9), "plus-nine", "plus-nine");
        var now = new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.Zero);
        HistorySummary Summary(int? status, SendOutcome outcome, DateTimeOffset at) =>
            new("1a2b3c4d", at, HistorySource.Cli, "GET", "http://api.test/", "api.test", outcome, status, TimeSpan.FromMilliseconds(12), 2);

        var ok = HistoryViewModel.Item(Summary(204, SendOutcome.Completed, now.AddHours(-1)), now, zone);
        var timedOut = HistoryViewModel.Item(Summary(null, SendOutcome.TimedOut, now.AddDays(-3)), now, zone);
        var capped = HistoryViewModel.Item(Summary(302, SendOutcome.RedirectStopped, now), now, zone);

        Assert.Equal(("204", StatusKind.Success, "11:00:00"), (ok.StatusText, ok.Kind, ok.WhenText));
        Assert.Equal(("Timed out", StatusKind.Failed), (timedOut.StatusText, timedOut.Kind));
        Assert.Equal("Dec 5 12:00", timedOut.WhenText);
        Assert.Equal(("302", StatusKind.Failed), (capped.StatusText, capped.Kind));
    }

    internal static HistoryRecord Record(string url, DateTimeOffset? startedAt = null)
    {
        var request = new RequestSpec("GET", url, [new("Host", "api.test")]);
        var response = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = 200,
            ReasonPhrase = "OK",
            Headers = [new("Content-Length", "2")],
            Body = MessageBody.FromBytes("ok"u8.ToArray()),
            EncodedSizeBytes = 2,
        };
        var timings = new PhaseTimings(null, TimeSpan.FromMilliseconds(1), null, null, null, null, TimeSpan.FromMilliseconds(2));
        return new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, ReadOnlyMemory<byte>.Empty, response, timings, "127.0.0.1:80")], null),
            StartedAt = startedAt ?? DateTimeOffset.UtcNow,
            Source = HistorySource.Cli,
        };
    }

    private static Process Probe(params string[] args)
    {
        var probe = Path.Combine(AppContext.BaseDirectory, "Inu.HistoryProbe.dll");
        Assert.True(File.Exists(probe), $"Expected the history probe at {probe}.");
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath ? hostPath : "dotnet";
        var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, RedirectStandardError = true };
        // As the test host runs, with no unoptimised first tier (decision 89).
        start.Environment["DOTNET_TieredCompilation"] = "0";
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(probe);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }
}
