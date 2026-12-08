using System.Diagnostics;
using System.Text;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.History;
using Inu.Core.Http;
using Microsoft.AspNetCore.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// Every headless test shares one UI thread, so these run on their own, after the rest: another
/// test's work on that thread would otherwise be measured as a stall here.
/// </summary>
[CollectionDefinition(nameof(UiStallTests), DisableParallelization = true)]
public sealed class UiStallRunsAlone
{
}

/// <summary>
/// CLAUDE.md priority 2: the UI thread is never blocked for 50 ms or more. Each test runs a slow
/// path with the window on screen and a <see cref="DispatcherStallProbe"/> watching.
/// </summary>
[Collection(nameof(UiStallTests))]
public sealed class UiStallTests(ServerFixture fixture)
{
    private const double StallLimitMs = 50;

    /// <summary>
    /// Runs every path once before the probe starts. The tests run JIT-compiled, and compiling a
    /// method the first time it runs takes tens of milliseconds the shipped app never spends: it is
    /// compiled ahead of time (decision 5). Without this the probe measures the JIT, not INU.
    /// </summary>
    private static async Task WarmUpAsync(string url)
    {
        var services = Services();
        await Store(services).SaveAsync(HistorySidebarTests.Record("http://api.test/warm"), Token);
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the warm-up entry");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        vm.NewTabCommand.Execute(null);
        vm.SelectedTab!.Url = url;
        await vm.SelectedTab.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the warm-up send");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_UI_thread_is_never_blocked_for_50_ms_during_a_slowly_trickling_response()
    {
        fixture.Server.Route("/stall-trickle", async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.StartAsync(context.RequestAborted);
            await context.Response.WriteAsync("[", context.RequestAborted);
            for (var i = 0; i < 40; i++)
            {
                var chunk = new StringBuilder(i == 0 ? "" : ",");
                chunk.Append("{\"i\":").Append(i).Append(",\"pad\":\"").Append('x', 8_000).Append("\"}");
                await context.Response.WriteAsync(chunk.ToString(), context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(25, context.RequestAborted);
            }

            await context.Response.WriteAsync("]", context.RequestAborted);
        });
        await WarmUpAsync(fixture.Server.Url("/stall-trickle"));
        var services = Services();
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/stall-trickle");

        using var probe = new DispatcherStallProbe();
        var clock = Stopwatch.StartNew();
        probe.Mark("send");
        await tab.SendAsync();
        probe.Mark("sent and saved");
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");
        probe.Mark("listed");
        clock.Stop();
        probe.Dispose();

        Assert.Equal(StatusKind.Success, tab.Response!.Kind);
        Assert.True(clock.ElapsedMilliseconds >= 1_000, $"the response should trickle for over a second, took {clock.ElapsedMilliseconds} ms");
        Assert.True(probe.Samples > 100, $"only {probe.Samples} samples");
        Assert.True(probe.WorstStall.TotalMilliseconds < StallLimitMs, $"worst UI-thread stall {probe.WorstStall.TotalMilliseconds:0.0} ms over {probe.Samples} samples: {probe.Timeline}");
        Report("trickling response", probe);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Loading_a_full_sidebar_of_1000_entries_and_opening_one_with_a_2_MB_body_never_blocks_for_50_ms()
    {
        var services = Services();
        var store = Store(services);
        var now = DateTimeOffset.UtcNow;
        await Task.Run(async () =>
        {
            for (var i = 0; i < HistoryViewModel.ListedEntries + 20; i++)
            {
                await store.SaveAsync(HistorySidebarTests.Record($"http://api.test/item/{i}", now.AddSeconds(-i)), Token);
            }
        }, Token);
        var large = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat("{\"name\":\"shiba\",\"good\":true}", 75_000)) + "]");
        var request = new RequestSpec("POST", "http://api.test/large", [new("Host", "api.test"), new("Content-Length", large.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))], large);
        var response = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = 200,
            ReasonPhrase = "OK",
            Headers = [new("Content-Type", "application/json")],
            Body = large,
            EncodedSizeBytes = large.Length,
        };
        var timings = new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(5));
        await store.SaveAsync(new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, ReadOnlyMemory<byte>.Empty, response, timings, null)], null),
            StartedAt = now.AddMinutes(1),
            Source = HistorySource.Cli,
        }, Token);

        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var loading = new DispatcherStallProbe();
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == HistoryViewModel.ListedEntries, because: "the sidebar to fill");
        await WaitUntilAsync(() => loading.Samples > 50, because: "more samples");
        loading.Dispose();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > 5, because: "the probe to start");
        probe.Mark("open");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        probe.Mark("opened");
        await WaitUntilAsync(() => probe.Samples > 50, because: "more samples");
        probe.Dispose();
        Report("1,000-entry sidebar loading", loading);
        Assert.True(loading.WorstStall.TotalMilliseconds < StallLimitMs, $"worst UI-thread stall loading the sidebar {loading.WorstStall.TotalMilliseconds:0.0} ms over {loading.Samples} samples");

        Assert.Equal("http://api.test/large", vm.SelectedTab!.Url);
        Assert.True(vm.SelectedTab.HasKeptBody, "a body over 2 MB is kept, not opened for editing");
        Assert.True(vm.SelectedTab.Response!.HasBody);
        Assert.Contains("Showing the first 2 MB of", vm.SelectedTab.Response.BodyNotice, StringComparison.Ordinal);
        Assert.True(probe.WorstStall.TotalMilliseconds < StallLimitMs, $"worst UI-thread stall {probe.WorstStall.TotalMilliseconds:0.0} ms over {probe.Samples} samples: {probe.Timeline}");
        Report("opening a 2 MB entry", probe);
        window.Close();
    }

    private static void Report(string what, DispatcherStallProbe probe) =>
        Frames.Measured($"stall, {what}: worst {probe.WorstStall.TotalMilliseconds:0.0} ms over {probe.Samples} samples");
}
