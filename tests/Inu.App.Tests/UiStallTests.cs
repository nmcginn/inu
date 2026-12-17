using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Bodies;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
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
/// path with the window on screen and a <see cref="DispatcherStallProbe"/> watching. Performance
/// tests (decision 93): <c>make perf</c> runs them with their bars gated, and CI reports that run
/// without failing on it.
/// </summary>
[Collection(nameof(UiStallTests))]
[Trait("Category", "Performance")]
public sealed class UiStallTests(ServerFixture fixture)
{
    private const double StallLimitMs = 50;

    /// <summary>More rows than the sidebar shows, so the warm-up's list scrolls and recycles rows as the 1,000-entry one does.</summary>
    private const int WarmUpEntries = 40;

    /// <summary>Enough reloads for the rows' code to run past the JIT's first, unoptimised tier (decision 88).</summary>
    private const int WarmUpReloads = 3;

    /// <summary>
    /// Runs every path once before the probe starts. The tests run JIT-compiled, and compiling a
    /// method the first time it runs takes tens of milliseconds the shipped app never spends: it is
    /// compiled ahead of time (decision 5). Without this the probe measures the JIT, not INU.
    /// The sidebar is warmed at full height, with a scroll bar, and reloaded: one or two rows left
    /// the 1,000-entry list's first layout to compile the rest, 85 to 325 ms on CI's Intel macOS
    /// runner (decision 88).
    /// </summary>
    private static async Task WarmUpAsync(string url)
    {
        var services = Services();
        var store = Store(services);
        await Task.Run(async () =>
        {
            for (var i = 0; i < WarmUpEntries; i++)
            {
                await store.SaveAsync(HistorySidebarTests.Record($"http://api.test/warm/{i}"), Token);
            }
        }, Token);
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == WarmUpEntries, because: "the warm-up entries");
        for (var reload = 1; reload <= WarmUpReloads; reload++)
        {
            await store.SaveAsync(HistorySidebarTests.Record($"http://api.test/warm/reload/{reload}"), Token);
            vm.History.PollNow();
            await WaitUntilAsync(() => vm.History.Items.Count == WarmUpEntries + reload, because: "a warm-up reload");
        }

        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        vm.NewTabCommand.Execute(null);
        vm.SelectedTab!.Url = url;
        await vm.SelectedTab.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == WarmUpEntries + WarmUpReloads + 1, because: "the warm-up send");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_UI_thread_is_never_blocked_for_50_ms_during_a_slowly_trickling_response()
    {
        StartFromACollectedHeap();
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
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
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
        AssertNoStall(probe);
        Report("trickling response", probe);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Loading_a_full_sidebar_of_1000_entries_and_opening_one_with_a_2_MB_body_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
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
            Body = MessageBody.FromBytes(large),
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
        await WaitUntilAsync(() => loading.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        // The list arriving on the UI thread; its layout follows. The stall, when there is one, is
        // between this mark and the next sample (decision 88).
        vm.History.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HistoryViewModel.Items))
            {
                loading.Mark($"{vm.History.Items.Count} rows swapped in");
            }
        };
        loading.Mark("start");
        await vm.StartAsync();
        loading.Mark("started");
        await WaitUntilAsync(() => vm.History.Items.Count == HistoryViewModel.ListedEntries, because: "the sidebar to fill");
        loading.Mark("listed");
        await loading.SampleOnAsync(50, because: "more samples");
        // A CLI send arriving while the sidebar is full: the reload every send causes, as against
        // the first fill above.
        var reloads = vm.History.Reloads;
        loading.Mark("a CLI send");
        await store.SaveAsync(HistorySidebarTests.Record("http://api.test/from-the-cli", now.AddMinutes(2)), Token);
        vm.History.PollNow();
        await WaitUntilAsync(() => vm.History.Reloads > reloads, because: "the CLI send in the sidebar");
        loading.Mark("relisted");
        await loading.SampleOnAsync(50, because: "more samples");
        loading.Dispose();
        Assert.Equal(["http://api.test/from-the-cli", "http://api.test/large"], vm.History.Items.Take(2).Select(i => i.Url));
        Assert.Equal(HistoryViewModel.ListedEntries, vm.History.Items.Count);
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > 5, because: "the probe to start");
        probe.Mark("open");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[1]);
        probe.Mark("opened");
        await probe.SampleOnAsync(50, because: "more samples");
        probe.Dispose();
        Report("1,000-entry sidebar loading", loading);
        AssertNoStall(loading, "loading the sidebar");

        Assert.Equal("http://api.test/large", vm.SelectedTab!.Url);
        Assert.True(vm.SelectedTab.HasKeptBody, "a body over 2 MB is kept, not opened for editing");
        Assert.True(vm.SelectedTab.Response!.HasBody);
        Assert.Contains("Showing the first 2 MB of", vm.SelectedTab.Response.BodyNotice, StringComparison.Ordinal);
        AssertNoStall(probe);
        Report("opening a 2 MB entry", probe);
        window.Close();
    }

    /// <summary>
    /// M31's acceptance: a sidebar of 1,000 entries, every other one a GraphQL body of its own, is
    /// listed and marked; then a 20 MB JSON body that isn't GraphQL opens as text, and a 1.9 MB
    /// GraphQL body (a 45,000-line query) opens in the query editor, its Body on screen. Telling one
    /// body from another, and reading the query, all happen off the UI thread.
    /// </summary>
    [AvaloniaFact]
    public async Task Marking_1000_entries_and_opening_a_20_MB_JSON_entry_and_a_2_MB_GraphQL_entry_never_blocks_for_50_ms()
    {
        var services = Services(history: o => o with { KeepFullBodies = true });
        var store = Store(services);
        var now = DateTimeOffset.UtcNow;
        static string GraphQL(int fields, int seed) => System.Text.Encoding.UTF8.GetString(Core.GraphQL.GraphQLRequestBody.Build(
            $"query Q{seed}($id: ID) {{\n  me: user(id: $id) {{ id }}\n{string.Join("\n", Enumerable.Range(0, fields).Select(i => $"  u{i}: user(id: \"{i}\") {{ id name }}"))}\n}}",
            "{\"id\": \"1\"}")!);
        static HistoryRecord Record(string url, string body, DateTimeOffset at)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(body);
            var request = new RequestSpec("POST", url, [new("Host", "api.test"), new("Content-Length", bytes.Length.ToString(CultureInfo.InvariantCulture)), new("Content-Type", "application/json")], bytes);
            var response = new ReceivedResponse
            {
                HttpVersion = "HTTP/1.1",
                StatusCode = 200,
                ReasonPhrase = "OK",
                Headers = [new("Content-Length", "2")],
                Body = MessageBody.FromBytes("{}"u8.ToArray()),
                EncodedSizeBytes = 2,
            };
            var timings = new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(5));
            return new HistoryRecord
            {
                Request = request,
                Options = SendOptions.Default,
                Result = new SendResult(SendOutcome.Completed, [new Exchange(request, ReadOnlyMemory<byte>.Empty, response, timings, null)], null),
                StartedAt = at,
                Source = HistorySource.Cli,
            };
        }

        // Built and saved inside, so the test's own 20 MB of text is garbage, collected below,
        // before anything is measured: only INU's own work and memory are.
        var (jsonBytes, graphQLChars) = await Task.Run(async () =>
        {
            var json = "{\"items\":[" + string.Join(",", Enumerable.Range(0, 700_000).Select(i => $"{{\"id\":{i},\"name\":\"shiba\"}}")) + "]}";
            var graphQL = GraphQL(45_000, 0);
            Assert.True(json.Length > 20_000_000, $"{json.Length} characters");
            Assert.True(graphQL.Length is > 1_500_000 and < RequestTabViewModel.EditableBodyLimitBytes, $"{graphQL.Length} characters");
            for (var i = 0; i < HistoryViewModel.ListedEntries - 2; i++)
            {
                var body = i % 2 == 0 ? GraphQL(3, i) : $"{{\"name\":\"shiba {i}\"}}";
                await store.SaveAsync(Record($"http://api.test/item/{i}", body, now.AddSeconds(-i)), Token);
            }

            // Small ones first, for the warm-up.
            await store.SaveAsync(Record("http://api.test/small-json", "{\"items\":[]}", now.AddMinutes(1)), Token);
            await store.SaveAsync(Record("http://api.test/small-graphql", GraphQL(10, 1), now.AddMinutes(2)), Token);
            await store.SaveAsync(Record("http://api.test/large-json", json, now.AddMinutes(3)), Token);
            await store.SaveAsync(Record("http://api.test/large-graphql", graphQL, now.AddMinutes(4)), Token);
            return (json.Length, graphQL.Length);
        }, Token);

        StartFromACollectedHeap();
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        var loading = new DispatcherStallProbe();
        await WaitUntilAsync(() => loading.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        vm.History.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HistoryViewModel.Items))
            {
                loading.Mark($"{vm.History.Items.Count} rows swapped in");
            }
        };
        loading.Mark("start");
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == HistoryViewModel.ListedEntries, because: "the sidebar to fill", timeoutMs: 30_000);
        loading.Mark("listed");
        await loading.SampleOnAsync(50, because: "more samples");
        loading.Dispose();
        var items = vm.History.Items;
        Assert.Equal(["query Q0", "http://api.test/large-json", "query Q1", "http://api.test/small-json"], items.Take(4).Select(i => i.Label));
        Assert.Equal(HistoryViewModel.ListedEntries / 2, items.Count(i => i.IsGraphQL));

        // The warm-up: both kinds of entry opened once, small, so the probe measures INU, not the JIT.
        await OpenEntryStepsAsync(vm, window, items[3], probe: null);
        await OpenEntryStepsAsync(vm, window, items[2], probe: null);

        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var text = await OpenEntryStepsAsync(vm, window, items[1], probe);
        var opened = await OpenEntryStepsAsync(vm, window, items[0], probe);
        probe.Dispose();

        Assert.True(text.ShowsTextBody);
        Assert.True(text.HasKeptBody, "a 20 MB body is kept, not opened for editing");
        Assert.Equal(jsonBytes, text.KeptBody!.Bytes.Length);
        Assert.True(opened.ShowsGraphQLBody);
        Assert.Equal(45_003, opened.GraphQLQuery.LineCount);
        Assert.Equal(graphQLChars, opened.KeptBody!.Bytes.Length);
        Report("1,000 entries marked", loading);
        AssertNoStall(loading, "marking the sidebar");
        Report("history entries opened: 20 MB JSON as text, a 1.9 MB GraphQL body in the query editor", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
        window.Close();
    }

    /// <summary>Opens <paramref name="item"/> from the sidebar and shows its Body; a GraphQL one is checked and its editor scrolled to the end.</summary>
    private static async Task<RequestTabViewModel> OpenEntryStepsAsync(MainWindowViewModel vm, MainWindow window, HistoryItemViewModel item, DispatcherStallProbe? probe)
    {
        probe?.Mark($"open {item.Label}");
        await vm.OpenEntryCommand.ExecuteAsync(item);
        var tab = vm.SelectedTab!;
        await SettleAsync();
        probe?.Mark("show its body");
        window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab)).Named<TabItem>("BodyTab").IsSelected = true;
        await SettleAsync();
        if (tab.ShowsGraphQLBody)
        {
            probe?.Mark("check the query");
            await WaitUntilAsync(() => tab.QueryProblems.Count == 0 && tab.Headers.Single(h => h.Name == "Content-Length").Value.Length > 0, because: "the query to be checked and measured", timeoutMs: 30_000);
            probe?.Mark("scroll the query");
            await ScrollToEndAsync(window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor" && ReferenceEquals(e.DataContext, tab)));
        }

        return tab;
    }

    /// <summary>M5's acceptance: a generated 20 MB single-line JSON body shows a preview, and the end of it, without a stall.</summary>
    [AvaloniaFact]
    public async Task A_20_MB_single_line_JSON_response_shows_a_preview_and_its_end_without_blocking_for_50_ms()
    {
        StartFromACollectedHeap();
        RouteLargeBodies();
        await WarmUpAsync(fixture.Server.Url("/echo"));
        // Every step once on a smaller body, so the JIT compiles them before the probe starts.
        await using (var warm = await LargeResponseAsync("/stall-3mb"))
        {
            await PreviewStepsAsync(warm, probe: null);
        }

        await using var shown = await ResponseWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        await SendLargeAsync(shown, "/stall-20mb", probe);
        var preview = await PreviewStepsAsync(shown, probe);
        probe.Dispose();

        Report("20 MB JSON: send, preview, its end", probe);
        Frames.Measured($"20 MB JSON: last byte to preview on screen {preview.TotalMilliseconds:0} ms (PLAN §4.9: 1,500 ms)");
        Assert.True(probe.Samples > 100, $"only {probe.Samples} samples");
        Timings.Check(CiBudgets.LastByteToPreview, preview);
        AssertNoStall(probe);
    }

    /// <summary>The pane's actions on the same body: Raw, Pretty again, and Load full with its end, while it loads and after.</summary>
    [AvaloniaFact]
    public async Task Switching_a_20_MB_JSON_response_to_raw_and_back_and_loading_it_in_full_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        RouteLargeBodies();
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warm = await LargeResponseAsync("/stall-3mb"))
        {
            await SwitchAndLoadFullAsync(warm, probe: null);
        }

        await using var shown = await LargeResponseAsync("/stall-20mb");
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > 5, because: "the probe to start");
        var full = await SwitchAndLoadFullAsync(shown, probe);
        probe.Dispose();

        Report("20 MB JSON: raw, pretty, load full, its end", probe);
        Frames.Measured($"20 MB JSON: Load full's first 200,000 lines in {full.TotalMilliseconds:0} ms");
        Assert.True(probe.Samples > 100, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>
    /// M19's acceptance in the GUI: a 200 MB JSON response is received into a temporary file, shown
    /// pretty-printed, and saved to history, with no more than 8 MB of it in memory at once and no
    /// stall. Memory is measured as everything allocated meanwhile, which bounds the peak from above.
    /// </summary>
    [AvaloniaFact]
    public async Task A_200_MB_response_is_shown_from_its_temporary_file_without_holding_it_or_blocking_for_50_ms()
    {
        StartFromACollectedHeap();
        RouteLargeBodies();
        const int part = 1024 * 1024;
        const int parts = 200;
        var record = Encoding.ASCII.GetBytes("{\"id\":1,\"name\":\"shiba\"},");
        var chunk = new byte[part];
        for (var i = 0; i < part; i++)
        {
            chunk[i] = record[i % record.Length];
        }

        // Whole records only, so the body stays valid JSON: "[" + records + "{}]".
        var used = part - (part % record.Length);
        fixture.Server.Route("/stall-200mb", async context =>
        {
            context.Response.ContentType = "application/json";
            context.Response.ContentLength = 1 + ((long)used * parts) + 3;
            await context.Response.Body.WriteAsync("["u8.ToArray(), context.RequestAborted);
            for (var i = 0; i < parts; i++)
            {
                await context.Response.Body.WriteAsync(chunk.AsMemory(0, used), context.RequestAborted);
            }

            await context.Response.Body.WriteAsync("{}]"u8.ToArray(), context.RequestAborted);
        });
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (await LargeResponseAsync("/stall-20mb"))
        {
        }

        await using var shown = await ResponseWindowAsync();
        StartFromACollectedHeap();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var before = GC.GetTotalAllocatedBytes(precise: true);
        await SendLargeAsync(shown, "/stall-200mb", probe);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        probe.Dispose();

        Report("200 MB JSON: send, spill, preview, history", probe);
        Frames.Measured($"200 MB JSON in the window: {allocated / (1024 * 1024)} MB allocated in all while receiving, showing, and saving it");
        Assert.True(shown.Tab.Response!.Snapshot.Body.IsInFile);
        Assert.Equal(1 + ((long)used * parts) + 3, shown.Tab.Response.Snapshot.Body.Length);
        Assert.StartsWith("[\n  {\n    \"id\": 1,", shown.Tab.Response.Body!.Text, StringComparison.Ordinal);
        Assert.Null(shown.Tab.HistoryWarning);
        // The 2 MB preview, its text and document, history's 8 MB copy buffers, and the server's share:
        // well under one copy of the body, which alone would be 200 MB.
        Assert.True(allocated < 100L * 1024 * 1024, $"allocated {allocated / (1024 * 1024)} MB for a 200 MB response");
        AssertNoStall(probe);
    }

    /// <summary>
    /// M8's acceptance: a collection of 2,000 requests (1,500 of them in one folder) opens, its big
    /// folder expands and scrolls to the end, and a request opens in a tab, with no stall; in
    /// OpenCollection YAML, and in <c>.bru</c> (M15, decision 118).
    /// </summary>
    [AvaloniaTheory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task A_collection_of_2000_requests_opens_expands_scrolls_and_opens_a_request_without_blocking_for_50_ms(string format)
    {
        StartFromACollectedHeap();
        var large = await WriteCollectionAsync(bulk: 1_500, folders: 10, perFolder: 50, format);
        var warm = await WriteCollectionAsync(bulk: 60, folders: 2, perFolder: 5, format);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await CollectionStepsAsync(warmed, warm, probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var opened = await CollectionStepsAsync(shown, large, probe);
        probe.Dispose();

        Assert.Equal(2_000, shown.Vm.Collections.Open.Single().RequestCount);
        Report($"2,000-request .{format} collection: open, expand 1,500, scroll, open one", probe);
        Frames.Measured($"2,000-request .{format} collection read and listed in {opened.TotalMilliseconds:0} ms");

        // What an open collection holds: every file's text and parsed nodes, kept for saving (M9).
        // Measured once the probe has stopped, since a forced collection blocks the UI thread.
        shown.Vm.Collections.CloseCommand.Execute(shown.Vm.Collections.Rows[0]);
        await SettleAsync();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        await shown.Vm.Collections.OpenAsync(large, save: false);
        await SettleAsync();
        var after = GC.GetTotalMemory(forceFullCollection: true);
        Frames.Measured($"2,000-request .{format} collection held open: {(after - before) / (1024.0 * 1024):0.0} MB of managed heap");
        Assert.Equal("request 1500", shown.Vm.SelectedTab!.RequestName);
        Assert.True(probe.Samples > 50, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>
    /// M9's "Save to collection" (decision 94) into the 1,500-request folder of a 2,000-request
    /// collection: the panel opening, the entry read, the file written, the collection read again,
    /// and the new request revealed at the end of its expanded folder, all with no stall. In YAML
    /// and in <c>.bru</c> (M23, decision 121).
    /// </summary>
    [AvaloniaTheory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task Saving_a_send_into_a_2000_request_collection_and_revealing_it_never_blocks_for_50_ms(string format)
    {
        StartFromACollectedHeap();
        var large = await WriteCollectionAsync(bulk: 1_500, folders: 10, perFolder: 50, format);
        var warm = await WriteCollectionAsync(bulk: 60, folders: 2, perFolder: 5, format);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await SaveStepsAsync(warmed, warm, fixture.Server.Url("/echo?warm"), probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var saved = await SaveStepsAsync(shown, large, fixture.Server.Url("/echo?large"), probe);
        probe.Dispose();

        Assert.Equal(Path.Combine(large, "bulk", $"GET echo.{format}"), saved);
        Assert.Equal(saved, shown.Vm.Collections.SelectedRow?.Item.Path);
        Assert.Equal(2_001, shown.Vm.Collections.Open.Single().RequestCount);
        Report($"Save to collection: 2,000-request collection ({format}), revealed in its 1,500-request folder", probe);
        Assert.True(probe.Samples > 50, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>Opens the collection, sends, saves the send into its bulk folder, and closes the panel. Returns the new file.</summary>
    private static async Task<string> SaveStepsAsync(CollectionWindow shown, string directory, string url, DispatcherStallProbe? probe)
    {
        var (vm, _) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        await SettleAsync();
        var tab = vm.SelectedTab!;
        tab.Url = url;
        await tab.SendAsync();
        await SettleAsync();

        probe?.Mark("open the panel");
        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        await SettleAsync();
        probe?.Mark("choose the bulk folder");
        panel.SelectedFolder = panel.Folders.Single(f => f.Folder.Name == "bulk");
        await SettleAsync();
        probe?.Mark("save, read again, and reveal");
        await panel.SaveCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        await SettleAsync();
        probe?.Mark("close");
        panel.CloseCommand.Execute(null);
        await SettleAsync();
        probe?.Mark("done");
        return panel.SavedFile!;
    }

    /// <summary>
    /// M9's New request, Rename, and Move (decision 95) in a 2,000-request collection: renaming the
    /// last of the 1,500 requests in its expanded folder, moving it to another folder, and creating
    /// an HTTP request and a GraphQL one there (M12b, opening in its query editor), each with the
    /// collection read again and the request revealed, with no stall. In
    /// YAML and in <c>.bru</c> (M23, decision 121).
    /// </summary>
    [AvaloniaTheory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task Creating_renaming_and_moving_in_a_2000_request_collection_never_blocks_for_50_ms(string format)
    {
        StartFromACollectedHeap();
        var large = await WriteCollectionAsync(bulk: 1_500, folders: 10, perFolder: 50, format);
        var warm = await WriteCollectionAsync(bulk: 60, folders: 2, perFolder: 5, format);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await RequestFileStepsAsync(warmed, warm, probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var created = await RequestFileStepsAsync(shown, large, probe);
        probe.Dispose();

        Assert.Equal(Path.Combine(large, "folder-01", $"Created.{format}"), created);
        Assert.True(File.Exists(Path.Combine(large, "folder-01", $"Renamed.{format}")));
        Assert.Equal(2_002, shown.Vm.Collections.Open.Single().RequestCount);
        Report($"New request (HTTP and GraphQL), Rename, Move: 2,000-request collection ({format}), the last of a 1,500-request folder", probe);
        Assert.True(probe.Samples > 50, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>
    /// M9's Save (decision 105) in a 2,000-request collection: opening the last of the 1,500
    /// requests in its expanded folder as its file holds it, editing its URL (the parameters table
    /// following it), a header, and its body, saving it (written, read again, and taken in by the
    /// tab), switching its body type, and saving again, with no stall. In YAML and in <c>.bru</c>
    /// (M23, decision 121).
    /// </summary>
    [AvaloniaTheory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task Editing_and_saving_a_request_of_a_2000_request_collection_never_blocks_for_50_ms(string format)
    {
        StartFromACollectedHeap();
        var large = await WriteCollectionAsync(bulk: 1_500, folders: 10, perFolder: 50, format);
        var warm = await WriteCollectionAsync(bulk: 60, folders: 2, perFolder: 5, format);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await EditAndSaveStepsAsync(warmed, warm, probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var text = await EditAndSaveStepsAsync(shown, large, probe);
        probe.Dispose();

        Assert.Contains(format == "bru" ? "url: {{baseUrl}}/items/:item?expand=owner&page=2\n" : "url: \"{{baseUrl}}/items/:item?expand=owner&page=2\"", text, StringComparison.Ordinal);
        Assert.Contains(format == "bru" ? "body: formUrlEncoded" : "type: form-urlencoded", text, StringComparison.Ordinal);
        Assert.Contains(format == "bru" ? "auth:bearer {\n  token: {{token}}\n}" : "type: bearer\n    token: \"{{token}}\"", text, StringComparison.Ordinal);
        Report($"Edit and Save: 2,000-request collection ({format}), the last of a 1,500-request folder", probe);
        Assert.True(probe.Samples > 50, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>Opens the bulk folder's last request, edits and saves it, then changes its body type and saves again. Returns the file's text.</summary>
    private static async Task<string> EditAndSaveStepsAsync(CollectionWindow shown, string directory, DispatcherStallProbe? probe)
    {
        var (vm, window) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "bulk"));
        var last = vm.Collections.Rows.Last(r => r.IsRequest && r.Item.Parent?.Name == "bulk");
        vm.Collections.SelectedRow = last;
        window.Named<ListBox>("CollectionList").ScrollIntoView(last);
        probe?.Mark("open the request as its file holds it");
        await vm.OpenCollectionRowCommand.ExecuteAsync(last);
        await SettleAsync();
        var tab = vm.SelectedTab!;

        probe?.Mark("type a path parameter and a query parameter into the URL");
        tab.Url = tab.Url.Replace("/items/1500?", "/items/:item?", StringComparison.Ordinal) + "&page=2";
        await SettleAsync();
        probe?.Mark("edit a header and the body");
        tab.Headers[1].Value = "edited";
        tab.Body.Insert(1, "\n  \"edited\": true,");
        await SettleAsync();
        probe?.Mark("choose Bearer Token auth and type a token (decision 135)");
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "bearer");
        tab.AuthToken = "{{token}}";
        await SettleAsync();
        Assert.True(tab.HasUnsavedChanges);

        probe?.Mark("save, read again, and take the file in");
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Null(tab.SaveError);
        await SettleAsync();
        Assert.False(tab.HasUnsavedChanges);

        probe?.Mark("switch the body to a form and add a field");
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.FormUrlEncoded);
        tab.AddFormFieldCommand.Execute(null);
        tab.FormFields[0].Name = "name";
        await SettleAsync();
        probe?.Mark("save again");
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Null(tab.SaveError);
        await SettleAsync();
        probe?.Mark("done");
        return await File.ReadAllTextAsync(tab.CollectionPath!, Token);
    }

    /// <summary>
    /// Opens the collection, opens the bulk folder's last request, renames it, moves it to
    /// folder-01, and creates an HTTP request and a GraphQL one there. Returns the HTTP request's file.
    /// </summary>
    private static async Task<string> RequestFileStepsAsync(CollectionWindow shown, string directory, DispatcherStallProbe? probe)
    {
        var (vm, window) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        var bulk = vm.Collections.Rows.Single(r => r.Name == "bulk");
        vm.Collections.Toggle(bulk);
        var last = vm.Collections.Rows.Last(r => r.IsRequest && r.Item.Parent?.Name == "bulk");
        vm.Collections.SelectedRow = last;
        window.Named<ListBox>("CollectionList").ScrollIntoView(last);
        await vm.OpenCollectionRowCommand.ExecuteAsync(last);
        await SettleAsync();

        probe?.Mark("open Rename");
        vm.RenameRequestCommand.Execute(last);
        var panel = vm.RequestFile!;
        await SettleAsync();
        probe?.Mark("type a name");
        panel.Name = "Renamed";
        await SettleAsync();
        probe?.Mark("rename, read again, and reveal");
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        await SettleAsync();

        probe?.Mark("open Move");
        vm.MoveRequestCommand.Execute(null);
        panel = vm.RequestFile!;
        panel.SelectedFolder = panel.Folders.Single(f => f.Folder.Name == "folder-01");
        await SettleAsync();
        probe?.Mark("move, read again, reveal, and follow the tab");
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        await SettleAsync();

        probe?.Mark("open New request");
        vm.NewRequestCommand.Execute(null);
        panel = vm.RequestFile!;
        panel.Name = "Created";
        await SettleAsync();
        probe?.Mark("create, read again, reveal, and open it");
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        await SettleAsync();
        var created = vm.SelectedTab!.CollectionPath!;

        // M12b: a GraphQL request, which opens on its query editor with the caret in it.
        probe?.Mark("open New request, GraphQL");
        vm.NewRequestCommand.Execute(null);
        panel = vm.RequestFile!;
        panel.IsGraphQL = true;
        panel.Name = "Created GraphQL";
        await SettleAsync();
        probe?.Mark("create GraphQL, read again, reveal, and open it in the query editor");
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        await SettleAsync();
        Assert.True(vm.SelectedTab!.ShowsGraphQLBody);
        Assert.False(vm.SelectedTab.StartsInQuery);
        probe?.Mark("done");
        return created;
    }

    /// <summary>
    /// M9's reload on external change (decision 96) in a 2,000-request collection, with the last of
    /// the 1,500 requests in its expanded folder open in a tab: a check that finds nothing, a request
    /// rewritten and one added outside INU (read again, rows kept, the tab reloaded), and the folder's
    /// folder.yml changed while the tab has edits (every row's request differs, the tab offers to
    /// reload), with no stall.
    /// </summary>
    [AvaloniaFact]
    public async Task Taking_in_changes_made_outside_INU_to_a_2000_request_collection_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var large = await WriteCollectionAsync(bulk: 1_500, folders: 10, perFolder: 50);
        var warm = await WriteCollectionAsync(bulk: 60, folders: 2, perFolder: 5);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await ReloadStepsAsync(warmed, await OpenLastBulkRequestAsync(warmed, warm), warm, probe: null);
        }

        // Opening the collection and its request is measured by the test above; here it's done, and
        // its garbage collected, before the probe starts.
        await using var shown = await CollectionWindowAsync();
        var last = await OpenLastBulkRequestAsync(shown, large);
        StartFromACollectedHeap();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var (unchanged, changed) = await ReloadStepsAsync(shown, last, large, probe);
        probe.Dispose();

        Assert.Equal(2_001, shown.Vm.Collections.Open.Single().RequestCount);
        Report("Changes outside INU: 2,000-request collection, the last of a 1,500-request folder open", probe);
        Frames.Measured($"2,000-request collection checked for changes in {unchanged.TotalMilliseconds:0} ms with none, and one change read again and taken in in {changed.TotalMilliseconds:0} ms");
        Assert.True(probe.Samples > 50, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>Opens the collection, expands its bulk folder, and opens its last request, selected and in view. Returns its row.</summary>
    private static async Task<CollectionRowViewModel> OpenLastBulkRequestAsync(CollectionWindow shown, string directory)
    {
        var (vm, window) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        var bulk = vm.Collections.Rows.Single(r => r.Name == "bulk");
        vm.Collections.Toggle(bulk);
        var last = vm.Collections.Rows.Last(r => r.IsRequest && r.Item.Parent?.Name == "bulk");
        vm.Collections.SelectedRow = last;
        window.Named<ListBox>("CollectionList").ScrollIntoView(last);
        await vm.OpenCollectionRowCommand.ExecuteAsync(last);
        await SettleAsync();
        return last;
    }

    /// <summary>
    /// Changes the collection's files as another program would, with its last bulk request open,
    /// and has the sidebar check. Returns how long a check that found nothing took, and one that
    /// read a change again and took it in.
    /// </summary>
    private static async Task<(TimeSpan Unchanged, TimeSpan Changed)> ReloadStepsAsync(CollectionWindow shown, CollectionRowViewModel last, string directory, DispatcherStallProbe? probe)
    {
        var vm = shown.Vm;
        var tab = vm.SelectedTab!;
        var file = tab.CollectionPath!;

        probe?.Mark("check: nothing changed");
        var clock = Stopwatch.StartNew();
        await vm.Collections.CheckForChangesAsync();
        var unchanged = clock.Elapsed;
        await SettleAsync();

        probe?.Mark("a request rewritten and one added: read again, rows kept, its tab reloaded");
        var text = await File.ReadAllTextAsync(file, Token);
        await File.WriteAllTextAsync(file, text.Replace("value: application/json", "value: application/json; charset=utf-8", StringComparison.Ordinal), Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "bulk", "added.yml"), RequestFile("added", 9_999), Token);
        var taken = vm.Collections.ChangesTakenIn;
        clock.Restart();
        await vm.Collections.CheckForChangesAsync();
        await WaitUntilAsync(() => vm.Collections.ChangesTakenIn > taken && vm.SelectedTab != tab, because: "the change to be taken in");
        var changed = clock.Elapsed;
        Assert.Same(last, vm.Collections.SelectedRow);
        await SettleAsync();

        probe?.Mark("folder.yml changed with the tab edited: the tab shows the folder's new header and keeps its edits");
        tab = vm.SelectedTab!;
        tab.Url += "&edited";
        await File.AppendAllTextAsync(Path.Combine(directory, "bulk", "folder.yml"), "\nrequest:\n  headers:\n    - name: X-Folder\n      value: bulk\n", Token);
        taken = vm.Collections.ChangesTakenIn;
        await vm.Collections.CheckForChangesAsync();
        await WaitUntilAsync(() => vm.Collections.ChangesTakenIn > taken && tab.InheritedHeaders.Any(h => h.Name == "X-Folder"), because: "the folder change to be taken in");
        Assert.EndsWith("&edited", tab.Url, StringComparison.Ordinal);
        await SettleAsync();
        probe?.Mark("done");
        return (unchanged, changed);
    }

    /// <summary>
    /// M11e (decision 136): a collection tab's Auth reads the token INU keeps, gets a new one from an
    /// endpoint that takes its time, and forgets it, and choosing another auth and back prepares the
    /// request again; all of it off the UI thread.
    /// </summary>
    [AvaloniaFact]
    public async Task Getting_and_forgetting_an_OAuth2_token_in_a_collection_tab_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var path = $"/stall-token/{Guid.NewGuid():N}";
        var asked = 0;
        fixture.Server.Route(path, async context =>
        {
            // An authorization server that thinks for a while, so the wait is the tab's, not the server's.
            await Task.Delay(300, context.RequestAborted);
            var body = Encoding.UTF8.GetBytes(FakeTokenEndpoint.Token($"tok-{Interlocked.Increment(ref asked)}", expiresIn: 3600, refreshToken: "ref"));
            context.Response.ContentType = "application/json";
            context.Response.ContentLength = body.Length;
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        });
        var directory = NewDirectory();
        Directory.CreateDirectory(Path.Combine(directory, "users"));
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n", Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "users", "folder.yml"), $"info:\n  name: Users\n  type: folder\n\nrequest:\n  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: \"{fixture.Server.Url(path)}\"\n    credentials:\n      clientId: shop\n      clientSecret: s3cr3t\n    tokenConfig:\n      placement:\n        header: Bearer\n", Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "users", "get.yml"), $"info:\n  name: Get user\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{fixture.Server.Url("/echo")}\"\n  auth: inherit\n", Token);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await TokenStepsAsync(warmed, directory, probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var tab = await TokenStepsAsync(shown, directory, probe);
        probe.Dispose();

        Assert.Null(tab.TokenMessage);
        Assert.Contains("\r\nAuthorization: Bearer tok-", Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span), StringComparison.Ordinal);
        Report("OAuth 2.0 token: read, got from a 300 ms endpoint, sent, forgotten, auth changed and back", probe);
        Assert.True(probe.Samples > 50, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    private static async Task<RequestTabViewModel> TokenStepsAsync(CollectionWindow shown, string directory, DispatcherStallProbe? probe)
    {
        var (vm, window) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "Users"));
        probe?.Mark("open the request, and read the token kept for its auth");
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Get user"));
        var tab = vm.SelectedTab!;
        await SettleAsync();
        window.Named<TabItem>("AuthTab").IsSelected = true;
        await WaitUntilAsync(() => tab.TokenStatus is not null, because: "the token's status");
        await SettleAsync();
        probe?.Mark("get a token (the endpoint takes 300 ms)");
        await tab.GetTokenCommand.ExecuteAsync(null);
        await SettleAsync();
        probe?.Mark("send with it");
        await tab.SendCommand.ExecuteAsync(null);
        await SettleAsync();
        probe?.Mark("forget it");
        await tab.ForgetTokenCommand.ExecuteAsync(null);
        await SettleAsync();
        probe?.Mark("choose Bearer Token, then inherit again (prepared again)");
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "bearer");
        await SettleAsync();
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "inherit");
        await WaitUntilAsync(() => tab.ShowsOAuth2Token, because: "inherit's token to show again");
        await SettleAsync();
        probe?.Mark("done");
        return tab;
    }

    /// <summary>
    /// M33 (decision 148): a schema the GitHub public schema's size (1,000 generated types) kept by
    /// an earlier run is read from the history database, unpacked, and parsed off the UI thread
    /// when a tab first sends there; the query is checked against it; then it's forgotten.
    /// </summary>
    [AvaloniaFact]
    public async Task Reading_a_kept_1000_type_schema_and_forgetting_it_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var services = Services();
        var warmUrl = "http://127.0.0.1:9/warm/graphql";
        var largeUrl = "http://127.0.0.1:9/large/graphql";
        await Task.Run(async () =>
        {
            var store = new Core.GraphQL.GraphQLSchemaStore(services.History!);
            foreach (var (url, types) in new[] { (warmUrl, 5), (largeUrl, 1_000) })
            {
                var answer = GeneratedIntrospection.Answer(types);
                using var json = System.Text.Json.JsonDocument.Parse(answer);
                var schema = Core.GraphQL.GraphQLSchema.FromIntrospection(json.RootElement).Schema!;
                var packed = Core.GraphQL.GraphQLSchemaStore.Pack(new MemoryStream(answer));
                Assert.Null(await store.SaveAsync(Core.GraphQL.GraphQLSchemaKey.Unscoped(url), new Core.GraphQL.GraphQLCachedSchema(schema, url, DateTimeOffset.UtcNow.AddDays(-2)), packed, Token));
            }
        }, Token);
        StartFromACollectedHeap();
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await vm.StartAsync();
        await SettleAsync();

        await KeptSchemaStepsAsync(vm, window, warmUrl, probe: null);

        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var tab = await KeptSchemaStepsAsync(vm, window, largeUrl, probe);
        probe.Dispose();

        Assert.Null(tab.QuerySchema);
        Report("kept 1,000-type GraphQL schema: read from the database when a tab sends there, the query checked against it, then forgotten", probe);
        Assert.True(probe.Samples > 10, $"only {probe.Samples} samples");
        AssertNoStall(probe);
        window.Close();
    }

    /// <summary>A GraphQL tab whose query asks for a field the schema hasn't, sent to <paramref name="url"/>: its kept schema read, the query checked, then forgotten.</summary>
    private static async Task<RequestTabViewModel> KeptSchemaStepsAsync(MainWindowViewModel vm, MainWindow window, string url, DispatcherStallProbe? probe)
    {
        probe?.Mark("new GraphQL tab");
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        await SettleAsync();
        window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab)).Named<TabItem>("BodyTab").IsSelected = true;
        tab.GraphQLQuery.Text = "{ type3 { id field3 { id } nope } }";
        await SettleAsync();
        probe?.Mark("type the URL: the kept schema is read");
        tab.Url = url;
        await WaitUntilAsync(() => tab.QuerySchema is not null, because: $"the kept schema: {tab.SchemaMessage}");
        await WaitUntilAsync(() => tab.QueryProblems.Count == 1, because: "the query checked against it");
        Assert.StartsWith("Cannot query field \"nope\"", tab.QueryProblems[0].Message, StringComparison.Ordinal);
        Assert.Contains("fetched 2 days ago", tab.SchemaStatus, StringComparison.Ordinal);
        await SettleAsync();
        probe?.Mark("forget it");
        await tab.ForgetSchemaCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.QueryProblems.Count == 0, because: "the query checked without it");
        await SettleAsync();
        return tab;
    }

    /// <summary>
    /// M12's slow paths (decision 137): a 3,000-line query with a problem on every line, typed in,
    /// checked against the fixture's schema, completed at the caret, and scrolled from end to end,
    /// with no stall. Checking and completing run off the UI thread; colouring and underlining look
    /// only at the lines on screen; the list below the query shows the first 50 problems.
    /// </summary>
    [AvaloniaFact]
    public async Task Typing_checking_and_completing_in_a_3000_line_query_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        static string Query(int count) =>
            $"query Q {{\n{string.Join("\n", Enumerable.Range(0, count).Select(i => $"  u{i}: user(id: \"{i}\") {{ id name nope{i} posts(first: 2) {{ title }} }}"))}\n}}";
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Big\n", Token);
        foreach (var (name, query) in new[] { ("warm", Query(1)), ("large", Query(3_000)) })
        {
            var body = string.Join("\n", query.Split('\n').Select(l => "      " + l));
            await File.WriteAllTextAsync(Path.Combine(directory, $"{name}.yml"), $"info:\n  name: {name}\n  type: graphql\n  seq: 1\n\ngraphql:\n  method: POST\n  url: \"{endpoint.Url}\"\n  body:\n    query: |-\n{body}\n", Token);
        }

        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using var shown = await CollectionWindowAsync();
        var (vm, window) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        await SettleAsync();

        // The warm-up: every step once, on a small query, so the probe measures INU, not the JIT.
        var warm = await GraphQLStepsAsync(vm, window, "warm", probe: null);
        Assert.Single(warm.QueryProblems);

        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var tab = await GraphQLStepsAsync(vm, window, "large", probe);
        probe.Dispose();

        Assert.Equal(3_000, tab.QueryProblems.Count);
        Assert.Equal(RequestTabViewModel.ListedProblemsLimit, tab.ListedQueryProblems.Count);
        Assert.Equal("3000 problems in the query; the first 50 are listed", tab.QueryProblemsSummary);
        Report("3,000-line GraphQL query: open, check, type, complete, scroll", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>Opens a GraphQL request, fetches its schema, waits for its check, types on its last line, completes there, and scrolls up and down.</summary>
    private static async Task<RequestTabViewModel> GraphQLStepsAsync(MainWindowViewModel vm, MainWindow window, string name, DispatcherStallProbe? probe)
    {
        probe?.Mark("open");
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
        var tab = vm.SelectedTab!;
        await SettleAsync();
        window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab)).Named<TabItem>("BodyTab").IsSelected = true;
        await SettleAsync();
        probe?.Mark("fetch schema");
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Assert.NotNull(tab.QuerySchema);
        var lineCount = tab.GraphQLQuery.LineCount;
        var problems = lineCount - 2;
        await WaitUntilAsync(() => tab.QueryProblems.Count == problems, because: "the check against the schema");
        await SettleAsync();

        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor" && ReferenceEquals(e.DataContext, tab));
        editor.TextArea.Focus();
        var last = tab.GraphQLQuery.GetLineByNumber(lineCount - 1);
        editor.CaretOffset = last.Offset + last.Length - 2;
        editor.ScrollToEnd();
        await SettleAsync();
        probe?.Mark("type");
        foreach (var c in " em")
        {
            window.KeyTextInput(c.ToString());
            await Task.Delay(30, Token);
            Dispatcher.UIThread.RunJobs();
        }

        await WaitUntilAsync(() => GraphQLEditor.OpenCompletion(editor) is not null, because: "the suggestions as a word begins");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        probe?.Mark("complete");
        await GraphQLEditor.CompleteAsync(editor);
        Assert.NotNull(GraphQLEditor.OpenCompletion(editor));
        // Each check makes a new list; any started before Enter is dropped unseen.
        var before = tab.QueryProblems;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Contains("nope", last.Length > 0 ? tab.GraphQLQuery.GetText(last) : "", StringComparison.Ordinal);
        Assert.Contains(" email", tab.GraphQLQuery.GetText(last), StringComparison.Ordinal);
        await WaitUntilAsync(() => !ReferenceEquals(tab.QueryProblems, before) && tab.QueryProblems.Count == problems, because: "the check after typing");
        probe?.Mark("scroll");
        editor.ScrollToHome();
        await SettleAsync();
        editor.ScrollToEnd();
        await SettleAsync();
        return tab;
    }

    /// <summary>
    /// M32's slow paths: the docs pane over a schema the GitHub public schema's size (1,000 types of
    /// its own, generated), opened at its roots (every type a row), scrolled end to end, searched as
    /// a name is typed, a result followed, F1 in the query, and Back and Forward. Pages and searches
    /// are built off the UI thread, and the list builds only the rows on screen.
    /// </summary>
    [AvaloniaFact]
    public async Task Opening_searching_and_following_the_docs_of_a_1000_type_schema_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using var shown = await CollectionWindowAsync();
        var (vm, window) = shown;

        // The warm-up: every step once, on a small schema, so the probe measures INU, not the JIT.
        endpoint.Answer = LargeSchema.Introspection(40);
        await DocsStepsAsync(vm, window, endpoint.Url, probe: null);

        endpoint.Answer = LargeSchema.Introspection(1_000);
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var tab = await DocsStepsAsync(vm, window, endpoint.Url + "?large", probe);
        probe.Dispose();

        Assert.True(tab.QuerySchema!.Types.Count() > 1_000);
        Report("docs pane, a 1,000-type schema: open at its roots, scroll, search, follow, F1, Back and Forward", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>A new GraphQL tab to <paramref name="url"/>, its schema fetched, and every way through its docs pane.</summary>
    private static async Task<RequestTabViewModel> DocsStepsAsync(MainWindowViewModel vm, MainWindow window, string url, DispatcherStallProbe? probe)
    {
        const string Query = "{\n  repository0(id: \"1\") { name owner { id } }\n}";
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = url;
        tab.GraphQLQuery.Text = Query;
        await SettleAsync();
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Assert.NotNull(tab.QuerySchema);
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        var docs = tab.Docs;
        async Task PageAsync(string title)
        {
            await WaitUntilAsync(() => docs is { IsBuilding: false, Rows.Count: > 0 } && docs.Title == title, because: $"the docs to show {title}");
            await SettleAsync();
        }

        probe?.Mark("open the docs at the schema's roots");
        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Shift);
        await PageAsync("Schema");
        var list = view.Named<ListBox>("DocsList");
        probe?.Mark("scroll the types end to end");
        list.ScrollIntoView(docs.Rows.Count - 1);
        await SettleAsync();
        list.ScrollIntoView(0);
        await SettleAsync();

        probe?.Mark("search as typed");
        view.Named<TextBox>("DocsSearchBox").Focus();
        foreach (var c in "owner")
        {
            window.KeyTextInput(c.ToString());
            await Task.Delay(30, Token);
            Dispatcher.UIThread.RunJobs();
        }

        await WaitUntilAsync(() => !docs.IsBuilding && docs.SearchText == "owner" && docs.Rows.Count > 1, because: "the search");
        await SettleAsync();
        probe?.Mark("follow a result");
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitUntilAsync(() => !docs.IsBuilding && !docs.IsSearching, because: "the result's page");
        await SettleAsync();

        probe?.Mark("F1 in the query");
        var editor = view.Named<TextEditor>("GraphQLQueryEditor");
        editor.TextArea.Focus();
        editor.CaretOffset = Query.IndexOf("repository0", StringComparison.Ordinal) + 3;
        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        await PageAsync("Query.repository0");
        probe?.Mark("Back and Forward");
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await WaitUntilAsync(() => !docs.IsBuilding && docs.Title != "Query.repository0", because: "Back");
        await SettleAsync();
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await PageAsync("Search");
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        await WaitUntilAsync(() => !docs.IsBuilding && !docs.IsSearching, because: "Forward");
        await SettleAsync();
        return tab;
    }

    /// <summary>
    /// M30: a tab's body switched between text and GraphQL, with no stall. A 5 MB text body that
    /// isn't GraphQL is read off the UI thread and kept; a 2 MB GraphQL body's 45,000-line query
    /// opens in the editor, is checked, edited, and becomes the text body again, built and measured
    /// off the UI thread.
    /// </summary>
    [AvaloniaFact]
    public async Task Switching_a_5_MB_text_body_to_GraphQL_and_back_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        static string Json(int count) => "{\"items\":[" + string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"id\":{i},\"name\":\"shiba {i}\"}}")) + "]}";
        static string GraphQL(int count) => System.Text.Encoding.UTF8.GetString(Core.GraphQL.GraphQLRequestBody.Build(
            $"query Q($id: ID) {{\n{string.Join("\n", Enumerable.Range(0, count).Select(i => $"  u{i}: user(id: \"{i}\") {{ id name }}"))}\n}}",
            "{\"id\": \"1\"}")!);

        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using var shown = await CollectionWindowAsync();
        var (vm, window) = shown;

        // The warm-up: every step once, on small bodies, so the probe measures INU, not the JIT.
        await BodySwitchStepsAsync(vm, window, Json(10), probe: null);
        await BodySwitchStepsAsync(vm, window, GraphQL(10), probe: null);

        var text = Json(150_000);
        var graphQL = GraphQL(45_000);
        Assert.True(text.Length > 5_000_000, $"{text.Length} characters");
        Assert.True(graphQL.Length is > 1_500_000 and < 2_000_000, $"{graphQL.Length} characters");
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var kept = await BodySwitchStepsAsync(vm, window, text, probe);
        var edited = await BodySwitchStepsAsync(vm, window, graphQL, probe);
        probe.Dispose();

        Assert.Equal(text, System.Text.Encoding.UTF8.GetString(kept.KeptBody!.Bytes.Span));
        Assert.Equal(45_002, edited.GraphQLQuery.LineCount);
        Report("Body switched to GraphQL and back: a 5 MB text body, a 2 MB GraphQL body", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>
    /// A new tab given <paramref name="body"/> (kept as bytes, as a paste that large is), its Body on
    /// screen, switched to GraphQL; a GraphQL body's query is checked and edited there; then back to text.
    /// </summary>
    private static async Task<RequestTabViewModel> BodySwitchStepsAsync(MainWindowViewModel vm, MainWindow window, string body, DispatcherStallProbe? probe)
    {
        vm.NewTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = "http://127.0.0.1:9/graphql";
        if (!tab.KeepIfTooLargeToEdit(body, 0, 0))
        {
            tab.Body.Text = body;
        }

        await SettleAsync();
        window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab)).Named<TabItem>("BodyTab").IsSelected = true;
        await SettleAsync();

        probe?.Mark("to GraphQL");
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == Core.Collections.CollectionBodyKind.GraphQL);
        await tab.BodySwitching;
        await SettleAsync();
        Assert.True(tab.ShowsGraphQLBody);
        var isGraphQL = tab.GraphQLQuery.TextLength > 0;
        if (isGraphQL)
        {
            probe?.Mark("check and edit");
            await WaitUntilAsync(() => tab.QueryProblems.Count == 0 && tab.Headers.Single(h => h.Name == "Content-Length").Value.Length > 0, because: "the query to be checked and measured");
            var editor = window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor" && ReferenceEquals(e.DataContext, tab));
            editor.TextArea.Focus();
            editor.CaretOffset = tab.GraphQLQuery.GetLineByNumber(2).EndOffset - 2;
            await SettleAsync();
            foreach (var c in " email")
            {
                window.KeyTextInput(c.ToString());
                await Task.Delay(20, Token);
                Dispatcher.UIThread.RunJobs();
            }

            await SettleAsync();
        }
        else
        {
            Assert.NotNull(tab.BodySwitchNote);
        }

        probe?.Mark("to text");
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == Core.Collections.CollectionBodyKind.Text);
        await tab.BodySwitching;
        await SettleAsync();
        Assert.True(tab.ShowsTextBody);
        if (isGraphQL)
        {
            // Rebuilt from the edited query: one long line, kept as bytes.
            var rebuilt = tab.KeptBody is { } keptBody ? System.Text.Encoding.UTF8.GetString(keptBody.Bytes.Span) : tab.Body.Text;
            Assert.Contains(" id name email", rebuilt, StringComparison.Ordinal);
        }

        return tab;
    }

    private sealed record CollectionWindow(MainWindowViewModel Vm, MainWindow Window) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Vm.DisposeAsync();
        }
    }

    private static async Task<CollectionWindow> CollectionWindowAsync()
    {
        var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await vm.StartAsync();
        window.Named<TabControl>("Sidebar").SelectedItem = window.Named<TabItem>("CollectionsTab");
        await SettleAsync();
        return new CollectionWindow(vm, window);
    }

    /// <summary>Opens the collection, expands its bulk folder, scrolls to its last request, and opens it. Returns how long opening took.</summary>
    private static async Task<TimeSpan> CollectionStepsAsync(CollectionWindow shown, string directory, DispatcherStallProbe? probe)
    {
        var (vm, window) = shown;
        var list = window.Named<ListBox>("CollectionList");
        probe?.Mark("open");
        var clock = Stopwatch.StartNew();
        await vm.Collections.OpenAsync(directory, save: false);
        var opened = clock.Elapsed;
        await SettleAsync();
        probe?.Mark("expand");
        var bulk = vm.Collections.Rows.Single(r => r.Name == "bulk");
        vm.Collections.SelectedRow = bulk;
        vm.Collections.Toggle(bulk);
        await SettleAsync();
        probe?.Mark("scroll to the end");
        var last = vm.Collections.Rows.Last(r => r.IsRequest && r.Item.Parent?.Name == "bulk");
        vm.Collections.SelectedRow = last;
        list.ScrollIntoView(last);
        await SettleAsync();
        probe?.Mark("open the last request");
        await vm.OpenCollectionRowCommand.ExecuteAsync(last);
        await SettleAsync();
        probe?.Mark("collapse");
        vm.Collections.Toggle(bulk);
        await SettleAsync();
        probe?.Mark("done");
        return opened;
    }

    /// <summary>A collection on disk: <paramref name="bulk"/> requests in one folder, and <paramref name="folders"/> more of <paramref name="perFolder"/> each.</summary>
    private static async Task<string> WriteCollectionAsync(int bulk, int folders, int perFolder, string format = "yml")
    {
        var bru = format == "bru";
        Func<string, int, string> request = bru ? BruRequestFile : RequestFile;
        var directory = NewDirectory();
        Directory.CreateDirectory(Path.Combine(directory, "bulk"));
        if (bru)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Large\",\n  \"type\": \"collection\"\n}\n", Token);
            await File.WriteAllTextAsync(Path.Combine(directory, "bulk", "folder.bru"), "meta {\n  name: bulk\n  seq: 1\n}\n", Token);
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Large\n", Token);
            await File.WriteAllTextAsync(Path.Combine(directory, "bulk", "folder.yml"), "info:\n  name: bulk\n  type: folder\n  seq: 1\n", Token);
        }

        for (var i = 1; i <= bulk; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "bulk", $"request-{i:0000}.{format}"), request($"request {i}", i), Token);
        }

        for (var f = 1; f <= folders; f++)
        {
            var folder = Path.Combine(directory, $"folder-{f:00}");
            Directory.CreateDirectory(folder);
            for (var i = 1; i <= perFolder; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, $"r-{i:000}.{format}"), request($"folder {f} request {i}", i), Token);
            }
        }

        return directory;
    }

    /// <summary>The same request as <see cref="RequestFile"/>, as Bruno writes it in <c>.bru</c>.</summary>
    private static string BruRequestFile(string name, int seq) => $$$"""
        meta {
          name: {{{name}}}
          type: http
          seq: {{{seq}}}
        }

        post {
          url: {{baseUrl}}/items/{{{seq}}}?expand=owner
          body: json
          auth: inherit
        }

        headers {
          Content-Type: application/json
          X-Request-Id: {{{seq}}}
        }

        body:json {
          {
            "name": "item {{{seq}}}",
            "tags": ["a", "b", "c"]
          }
        }

        settings {
          encodeUrl: true
          timeout: 0
          followRedirects: true
          maxRedirects: 5
        }

        """;

    private static string RequestFile(string name, int seq) => $$$"""
        info:
          name: {{{name}}}
          type: http
          seq: {{{seq}}}

        http:
          method: POST
          url: "{{baseUrl}}/items/{{{seq}}}?expand=owner"
          headers:
            - name: Content-Type
              value: application/json
            - name: X-Request-Id
              value: "{{{seq}}}"
          body:
            type: json
            data: |-
              {
                "name": "item {{{seq}}}",
                "tags": ["a", "b", "c"]
              }
          auth: inherit

        settings:
          encodeUrl: true
          timeout: 0
          followRedirects: true
          maxRedirects: 5
          forwardAuthorizationHeader: true

        """;

    private void RouteLargeBodies()
    {
        fixture.Server.RouteBytes("/stall-20mb", ResponsePaneTests.BodyPresenterLargeJson(20 * 1024 * 1024), ("Content-Type", "application/json"));
        fixture.Server.RouteBytes("/stall-3mb", ResponsePaneTests.BodyPresenterLargeJson(3 * 1024 * 1024), ("Content-Type", "application/json"));
    }

    /// <summary>
    /// A window open and started, its sidebar listed, as a user has it before sending. The large
    /// response tests start their probe only after this, as every other stall test does: opening the
    /// window is INU starting up, which PLAN §4.9's cold start covers, not showing a response
    /// (decision 90).
    /// </summary>
    private static async Task<Shown> ResponseWindowAsync()
    {
        var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Reloads > 0, because: "the sidebar's first listing");
        await SettleAsync();
        return new Shown(vm, window, vm.SelectedTab!);
    }

    /// <summary>Sends <paramref name="path"/> in the window, and waits until it is saved and its whole preview is in the editor.</summary>
    private async Task SendLargeAsync(Shown shown, string path, DispatcherStallProbe? probe)
    {
        var tab = shown.Tab;
        tab.Url = fixture.Server.Url(path);
        probe?.Mark("send");
        await tab.SendAsync();
        probe?.Mark("sent and saved");
        await tab.Response!.LoadingRest;
        probe?.Mark("the rest of the preview in");
        await SettleAsync();
        probe?.Mark("settled");
        Assert.True(tab.Response.IsPretty);
        Assert.True(tab.Response.CanShowMore);
        Assert.True(tab.Response.HighlightJson);
    }

    /// <summary>A window holding the response to <paramref name="path"/>, sent and saved, its preview on screen.</summary>
    private async Task<Shown> LargeResponseAsync(string path)
    {
        var shown = await ResponseWindowAsync();
        await SendLargeAsync(shown, path, probe: null);
        return shown;
    }

    /// <summary>
    /// Presents the response that arrived again, which is everything between the engine's last read
    /// and the preview on screen (PLAN §4.9's "last byte to first visible preview"), then shows its end.
    /// </summary>
    private static async Task<TimeSpan> PreviewStepsAsync(Shown shown, DispatcherStallProbe? probe)
    {
        var (_, _, tab) = shown;
        var editor = shown.Editor;
        probe?.Mark("present again");
        var clock = Stopwatch.StartNew();
        var presented = await ResponseViewModel.CreateAsync(tab.Response!.Snapshot, CancellationToken.None);
        probe?.Mark("presented");
        tab.Response = presented;
        probe?.Mark("old response released");
        await WaitUntilAsync(() => ReferenceEquals(editor.Document, tab.Response.Body), because: "the preview in the editor");
        probe?.Mark("in the editor");
        editor.UpdateLayout();
        var preview = clock.Elapsed;
        probe?.Mark("scroll to the end of the preview");
        await ScrollToEndAsync(editor);
        await tab.Response.LoadingRest;
        await ScrollToEndAsync(editor);
        probe?.Mark("done");
        return preview;
    }

    /// <summary>Raw, Pretty again, then Load full, scrolled to the end while the rest goes in and after. Returns how long Load full took.</summary>
    private static async Task<TimeSpan> SwitchAndLoadFullAsync(Shown shown, DispatcherStallProbe? probe)
    {
        var (_, _, tab) = shown;
        var editor = shown.Editor;
        var response = tab.Response!;
        probe?.Mark("raw");
        await response.ShowRawCommand.ExecuteAsync(null);
        await response.LoadingRest;
        await SettleAsync();
        await ScrollToEndAsync(editor);
        probe?.Mark("pretty");
        await response.ShowPrettyCommand.ExecuteAsync(null);
        await response.LoadingRest;
        await SettleAsync();
        probe?.Mark("load full");
        var clock = Stopwatch.StartNew();
        await response.LoadFullCommand.ExecuteAsync(null);
        probe?.Mark("scroll while the rest loads");
        await ScrollToEndAsync(editor);
        await WaitUntilAsync(() => response.LoadingRest.IsCompleted, timeoutMs: 60_000, because: "all of it in the editor");
        var full = clock.Elapsed;
        Assert.False(response.CanShowMore);
        Assert.Equal(BodyPresenter.MaxLines + 1, response.Body!.LineCount);
        probe?.Mark("scroll to the end of all of it");
        await ScrollToEndAsync(editor);
        probe?.Mark("done");
        return full;
    }

    /// <summary>A window showing a large response, closed and disposed with it.</summary>
    private sealed record Shown(MainWindowViewModel Vm, MainWindow Window, RequestTabViewModel Tab) : IAsyncDisposable
    {
        public TextEditor Editor => Window.Named<TextEditor>("ResponseBody");

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Vm.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Pasting_a_5_MB_single_line_into_the_request_body_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var line = "{\"items\":[" + string.Join(",", Enumerable.Repeat("\"shiba\"", 700_000)) + "]}";
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await PasteAsync(line[..(line.Length / 4)] + "]}", probe: null);

        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > 5, because: "the probe to start");
        await PasteAsync(line, probe);
        probe.Dispose();

        Report("pasting a 5 MB line into the request body", probe);
        AssertNoStall(probe);
    }

    /// <summary>
    /// M13 (decision 138): a curl command with a 5 MB body pasted into the Paste curl panel is kept
    /// out of its text box, read off the UI thread, and opened in a tab with the body kept as pasted.
    /// </summary>
    [AvaloniaFact]
    public async Task Pasting_a_5_MB_curl_command_and_opening_it_in_a_tab_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var body = "{\"items\":[" + string.Join(",", Enumerable.Repeat("\"shiba\"", 700_000)) + "]}";
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await PasteCurlAsync($"curl '{fixture.Server.Url("/echo")}' \\\n  -H 'Content-Type: application/json' \\\n  --data-raw '{body[..(body.Length / 4)]}]}}' --compressed", probe: null);

        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > 5, because: "the probe to start");
        await PasteCurlAsync($"curl '{fixture.Server.Url("/echo")}' \\\n  -H 'Content-Type: application/json' \\\n  --data-raw '{body}' --compressed", probe);
        probe.Dispose();

        Report("pasting a 5 MB curl command and opening it in a tab", probe);
        AssertNoStall(probe);
    }

    /// <summary>
    /// M13b (decision 153): a Postman export of 3,000 requests in 30 folders, each with a script and
    /// a saved response, is read, written, and opened off the UI thread, and its report of 6,000
    /// lines goes into the panel's list at once, which draws only what's on screen.
    /// </summary>
    [AvaloniaFact]
    public async Task Importing_a_3000_request_Postman_export_with_a_6000_line_report_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var warm = await WritePostmanExportAsync(folders: 3, requestsPerFolder: 20);
        var large = await WritePostmanExportAsync(folders: 30, requestsPerFolder: 100);
        await ImportAsync(warm, probe: null);

        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var notes = await ImportAsync(large, probe);
        probe.Dispose();

        Assert.Equal(6_000, notes);
        Report("importing a 3,000-request Postman export and showing its 6,000-line report", probe);
        AssertNoStall(probe);
    }

    private const string RequestTemplate =
        """{"name": "Request @R", "event": [{"listen": "prerequest", "script": {"exec": ["pm.variables.set('n', @R);"]}}], "request": {"method": "POST", "header": [{"key": "Accept", "value": "application/json"}, {"key": "X-Request", "value": "@R"}], "body": {"mode": "raw", "raw": "{\"n\": @R}", "options": {"raw": {"language": "json"}}}, "url": {"raw": "{{baseUrl}}/items/@R?page=1", "query": [{"key": "page", "value": "1"}]}}, "response": [{"name": "OK", "code": 200, "body": "{}"}]}""";

    /// <summary>An export of <paramref name="folders"/> folders of requests, each with headers, a JSON body, a pre-request script, and a saved response.</summary>
    private static async Task<string> WritePostmanExportAsync(int folders, int requestsPerFolder)
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        var json = new System.Text.StringBuilder();
        json.Append("""{"info": {"name": "Large", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json"}, "item": [""");
        for (var f = 0; f < folders; f++)
        {
            json.Append(f == 0 ? "" : ",").Append("{\"name\": \"Folder ").Append(f).Append("\", \"item\": [");
            for (var r = 0; r < requestsPerFolder; r++)
            {
                json.Append(r == 0 ? "" : ",").Append(RequestTemplate.Replace("@R", r.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
            }

            json.Append("]}");
        }

        json.Append("]}");
        var path = Path.Combine(directory, "large.postman_collection.json");
        await File.WriteAllTextAsync(path, json.ToString(), Token);
        return path;
    }

    /// <summary>Imports <paramref name="export"/> through the panel, marking each step; the report's line count.</summary>
    private static async Task<int> ImportAsync(string export, DispatcherStallProbe? probe)
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await SettleAsync();
        window.Named<TabItem>("CollectionsTab").IsSelected = true;
        vm.OpenImportCollectionCommand.Execute(null);
        var import = vm.ImportCollection!;
        import.ExportPath = export;
        import.Location = Path.GetDirectoryName(export)!;
        await SettleAsync();
        probe?.Mark("import");
        var importing = import.ImportCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => import.IsDone || import.HasError, timeoutMs: 60_000, because: "the import");
        Assert.Null(import.Error);
        await importing;
        probe?.Mark("imported");
        await WaitUntilAsync(() => vm.Collections.Open.Count == 1 && !vm.Collections.IsOpening, timeoutMs: 60_000, because: "the collection in the sidebar");
        await SettleAsync();
        var list = window.Named<ListBox>("ImportNotes");
        probe?.Mark("scroll the report");
        list.ScrollIntoView(import.Notes.Count - 1);
        await SettleAsync();
        probe?.Mark("close");
        import.CloseCommand.Execute(null);
        await SettleAsync();
        window.Close();
        return import.Notes.Count;
    }

    private static async Task PasteCurlAsync(string command, DispatcherStallProbe? probe)
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await SettleAsync();
        await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync("not a curl command");
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => vm.PasteCurl is not null, because: "the panel");
        await SettleAsync();
        window.Named<TextBox>("PasteCurlText").Focus();
        await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync(command);
        probe?.Mark("paste");
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.PasteCurl!.HasKeptCommand, because: "the paste");
        await SettleAsync();
        probe?.Mark("open");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.PasteCurl is null && vm.SelectedTab!.HasKeptBody, because: "the tab");
        probe?.Mark("opened");
        await SettleAsync();
        window.Close();
    }

    /// <summary>
    /// M28 (decision 128): a collection tab marks the references nothing sets as it's edited. The
    /// body editor asks only about the lines it draws, so a body at the editable limit with
    /// references on every line costs what's on screen: opening it, scrolling, typing a reference,
    /// and choosing an environment, which marks every field again.
    /// </summary>
    [AvaloniaFact]
    public async Task Marking_undefined_variables_in_a_2_MB_body_with_references_on_every_line_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var large = await WriteReferencesCollectionAsync(lines: 22_000);
        var warm = await WriteReferencesCollectionAsync(lines: 500);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await MarkStepsAsync(warmed, warm, probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var tab = await MarkStepsAsync(shown, large, probe);
        probe.Dispose();

        Assert.True(tab.HasEditableBody, "the body was kept out of the editor, so nothing was marked in it");
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(tab.Body.Text), 1_800_000, RequestTabViewModel.EditableBodyLimitBytes);
        Report("marking undefined variables in a 2 MB body with references on every line", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>A collection with one request whose JSON body has <paramref name="lines"/> lines, each with references set, unset, and Bruno's.</summary>
    private static async Task<string> WriteReferencesCollectionAsync(int lines)
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(Path.Combine(directory, "environments"));
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: References\n\nrequest:\n  variables:\n    - name: region\n      value: eu\n", Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "environments", "local.yml"), "name: local\nvariables:\n  - name: baseUrl\n    value: http://h.test\n", Token);
        // The body as YAML's block scalar holds it: each line indented under data.
        const string indent = "      ";
        var body = new StringBuilder(indent + "{\n");
        for (var i = 0; i < lines; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $"{indent}  \"k{i}\": \"{{{{baseUrl}}}}/{{{{missing{i % 7}}}}}/{{{{region}}}}/{{{{$randomUUID}}}}/{{{{baseUrl}}}}/{{{{other}}}}\",\n");
        }

        body.Append(indent + "  \"end\": true\n" + indent + "}\n");
        var request = $"info:\n  name: Large body\n  type: http\n  seq: 1\n\nhttp:\n  method: POST\n  url: \"{{{{baseUrl}}}}/items/{{{{missing0}}}}\"\n  headers:\n    - name: X-Region\n      value: \"{{{{region}}}}-{{{{missing1}}}}\"\n  body:\n    type: json\n    data: |-\n{body}";
        await File.WriteAllTextAsync(Path.Combine(directory, "large.yml"), request, Token);
        return directory;
    }

    /// <summary>Opens the request on its body, scrolls to its end, types a reference there and in the URL, chooses an environment, and scrolls back to the middle.</summary>
    private static async Task<RequestTabViewModel> MarkStepsAsync(CollectionWindow shown, string directory, DispatcherStallProbe? probe)
    {
        var (vm, window) = shown;
        await vm.Collections.OpenAsync(directory, save: false);
        await SettleAsync();
        window.Named<TabItem>("BodyTab").IsSelected = true;
        probe?.Mark("open the request, its body marked");
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Large body"));
        await SettleAsync();
        var tab = vm.SelectedTab!;
        window.Named<TabItem>("BodyTab").IsSelected = true;
        await SettleAsync();
        var editor = window.Named<TextEditor>("BodyEditor");
        Assert.Contains(editor.TextArea.TextView.VisualLines.SelectMany(l => l.Elements), e => e.BackgroundBrush is not null);

        probe?.Mark("scroll to the end");
        await ScrollToEndAsync(editor);
        probe?.Mark("type a reference into the body");
        tab.Body.Insert(tab.Body.TextLength - 2, ",\n  \"typed\": \"{{typed}}\"");
        await SettleAsync();
        probe?.Mark("type one into the URL");
        tab.Url += "?q={{query}}";
        await SettleAsync();

        probe?.Mark("choose an environment");
        var before = tab.VariableMarks;
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        await WaitUntilAsync(() => !ReferenceEquals(tab.VariableMarks, before), because: "the marks to follow the environment");
        await SettleAsync();
        probe?.Mark("scroll to the middle");
        editor.ScrollTo(editor.Document.LineCount / 2, 1);
        await SettleAsync();
        Assert.Contains(editor.TextArea.TextView.VisualLines.SelectMany(l => l.Elements), e => e.BackgroundBrush is not null);
        probe?.Mark("done");
        return tab;
    }

    /// <summary>
    /// M27 (decision 124): closing a collection tab with edits asks first, and whether it has any is
    /// worked out off the UI thread, since comparing reads the whole body; so is building what Save
    /// writes. A body just under the editable limit, edited, then closed and cancelled, closed and
    /// saved, edited and closed without saving, and edited again and quit with Save all.
    /// </summary>
    [AvaloniaFact]
    public async Task Closing_and_quitting_with_an_edited_2_MB_body_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        var large = await WriteLargeBodyCollectionAsync(lines: 33_000);
        var warm = await WriteLargeBodyCollectionAsync(lines: 500);
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warmed = await CollectionWindowAsync())
        {
            await CloseStepsAsync(warmed, warm, probe: null);
        }

        await using var shown = await CollectionWindowAsync();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        var text = await CloseStepsAsync(shown, large, probe);
        probe.Dispose();

        Assert.InRange(Encoding.UTF8.GetByteCount(text), 1_800_000, 2 * RequestTabViewModel.EditableBodyLimitBytes);
        Assert.Contains("\"quit\": 3", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"not saved\"", text, StringComparison.Ordinal);
        Report("closing and quitting with an edited 2 MB body", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>A collection with one request whose JSON body has <paramref name="lines"/> lines.</summary>
    private static async Task<string> WriteLargeBodyCollectionAsync(int lines)
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Large\n", Token);
        const string indent = "      ";
        var body = new StringBuilder(indent + "{\n");
        for (var i = 0; i < lines; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $"{indent}  \"key{i:00000}\": \"a value of some length, as a real body has\",\n");
        }

        body.Append(indent + "  \"end\": true\n" + indent + "}\n");
        var request = $"info:\n  name: Large body\n  type: http\n  seq: 1\n\nhttp:\n  method: POST\n  url: http://h.test/items\n  body:\n    type: json\n    data: |-\n{body}";
        await File.WriteAllTextAsync(Path.Combine(directory, "large.yml"), request, Token);
        return directory;
    }

    /// <summary>Opens the request, edits its body, and closes it, asked each way; then edits it again and quits. Returns the file's text.</summary>
    private static async Task<string> CloseStepsAsync(CollectionWindow shown, string directory, DispatcherStallProbe? probe)
    {
        var (vm, window) = shown;
        var command = Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        await vm.Collections.OpenAsync(directory, save: false);
        await SettleAsync();
        var row = vm.Collections.Rows.Single(r => r.Name == "Large body");
        probe?.Mark("open the request");
        await vm.OpenCollectionRowCommand.ExecuteAsync(row);
        await SettleAsync();
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TabItem>().Single(t => t.Name == "BodyTab" && t.IsEffectivelyVisible).IsSelected = true;
        await SettleAsync();
        var tab = vm.SelectedTab!;
        Assert.True(tab.HasEditableBody);

        probe?.Mark("edit the body");
        tab.Body.Insert(2, "  \"saved\": 1,\n");
        await SettleAsync();
        probe?.Mark("Ctrl+W, and Escape");
        window.KeyPressQwerty(PhysicalKey.W, command);
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "closing to ask");
        await SettleAsync();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.UnsavedEdits is null, because: "Escape to cancel");
        await SettleAsync();

        probe?.Mark("Ctrl+W, and Save");
        window.KeyPressQwerty(PhysicalKey.W, command);
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "closing to ask");
        await SettleAsync();
        vm.UnsavedEdits!.SaveCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Tabs.Contains(tab), because: "Save to close the tab");
        await SettleAsync();

        probe?.Mark("open it again, edit, Ctrl+W, and Don't save");
        await vm.OpenCollectionRowCommand.ExecuteAsync(row);
        await SettleAsync();
        tab = vm.SelectedTab!;
        tab.Body.Insert(2, "  \"not saved\": 2,\n");
        await SettleAsync();
        window.KeyPressQwerty(PhysicalKey.W, command);
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "closing to ask");
        await SettleAsync();
        vm.UnsavedEdits!.DontSaveCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Tabs.Contains(tab), because: "Don't save to close the tab");
        await SettleAsync();

        probe?.Mark("open it again, edit, quit, and Save all");
        await vm.OpenCollectionRowCommand.ExecuteAsync(row);
        await SettleAsync();
        tab = vm.SelectedTab!;
        tab.Body.Insert(2, "  \"quit\": 3,\n");
        await SettleAsync();
        var quitting = vm.ConfirmQuitAsync();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "quitting to ask");
        await SettleAsync();
        vm.UnsavedEdits!.SaveCommand.Execute(null);
        Assert.True(await quitting);
        await SettleAsync();
        probe?.Mark("done");
        return await File.ReadAllTextAsync(tab.CollectionPath!, Token);
    }

    private static async Task PasteAsync(string text, DispatcherStallProbe? probe)
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        window.Named<TabItem>("BodyTab").IsSelected = true;
        await SettleAsync();
        var editor = window.Named<TextEditor>("BodyEditor");
        editor.TextArea.Focus();
        await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync(text);
        probe?.Mark("paste");
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.SelectedTab!.HasKeptBody, because: "the paste");
        probe?.Mark("pasted");
        await SettleAsync();
        window.Close();
    }

    private static async Task ScrollToEndAsync(TextEditor editor)
    {
        editor.TextArea.Caret.Offset = editor.Document.TextLength;
        editor.TextArea.Caret.BringCaretToView();
        await SettleAsync();
    }

    /// <summary>Lets layout and rendering run for a few frames.</summary>
    private static async Task SettleAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(5, Token);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// Decision 119: changing the theme re-resolves every themed colour in the window on the UI
    /// thread, and redraws the JSON on screen in the new one. It can't move off that thread, so it
    /// has to be quick with the window at its fullest: a 20 MB response's preview, a collection's
    /// tree, history, and the settings flyout it is changed from.
    /// </summary>
    [AvaloniaFact]
    public async Task Switching_between_light_and_dark_with_a_20_MB_response_open_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        RouteLargeBodies();
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warm = await LargeResponseAsync("/stall-3mb"))
        {
            await SwitchThemesAsync(warm, probe: null);
        }

        await using var shown = await LargeResponseAsync("/stall-20mb");
        await shown.Vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"));
        await SettleAsync();
        // Receiving 20 MB leaves its garbage behind, and collecting it paused every thread for up
        // to 190 ms, the probe's too, before the first switch: that is the send's cost, which the
        // large-response tests measure, not the switch's.
        StartFromACollectedHeap();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        await SwitchThemesAsync(shown, probe);
        probe.Dispose();

        Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, shown.Window.ActualThemeVariant);
        Report("switching light and dark with 20 MB JSON open", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>
    /// M35, decision 150: changing density puts one dictionary in the window's resources or takes
    /// it out, and every control sized by it measures again on the UI thread. It has to be quick
    /// with the window at its fullest: 20 tabs (a collection's requests among them), one holding a
    /// 20 MB response's preview, history, the collection's tree, and the flyout it is changed from.
    /// Tabs behind the selected one lay out as they come to the front, so that is measured too.
    /// </summary>
    [AvaloniaFact]
    public async Task Switching_density_with_20_tabs_open_one_holding_a_20_MB_response_never_blocks_for_50_ms()
    {
        StartFromACollectedHeap();
        RouteLargeBodies();
        await WarmUpAsync(fixture.Server.Url("/echo"));
        await using (var warm = await LargeResponseAsync("/stall-3mb"))
        {
            await OpenTwentyTabsAsync(warm);
            await SwitchDensitiesAsync(warm, probe: null);
        }

        await using var shown = await LargeResponseAsync("/stall-20mb");
        await OpenTwentyTabsAsync(shown);
        StartFromACollectedHeap();
        using var probe = new DispatcherStallProbe();
        await WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start");
        await SwitchDensitiesAsync(shown, probe);
        probe.Dispose();

        Assert.Equal(20, shown.Vm.Tabs.Count);
        Assert.Equal(Core.Settings.DensityPreference.Comfortable, WindowDensity.GetDensity(shown.Window));
        Report("switching density with 20 tabs and 20 MB JSON open", probe);
        Assert.True(probe.Samples > 20, $"only {probe.Samples} samples");
        AssertNoStall(probe);
    }

    /// <summary>The collection's requests in tabs of their own, and plain tabs, to 20, with the large response's tab in front.</summary>
    private static async Task OpenTwentyTabsAsync(Shown shown)
    {
        var vm = shown.Vm;
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"));
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        foreach (var row in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Request).Take(8).ToList())
        {
            await vm.OpenCollectionRowCommand.ExecuteAsync(row);
            await SettleAsync();
        }

        while (vm.Tabs.Count < 20)
        {
            vm.NewTabCommand.Execute(null);
            await SettleAsync();
        }

        vm.SelectedTab = shown.Tab;
        await SettleAsync();
    }

    /// <summary>Comfortable, Compact, Comfortable from the settings flyout, the window drawn in each; then three tabs behind it brought to the front and back.</summary>
    private static async Task SwitchDensitiesAsync(Shown shown, DispatcherStallProbe? probe)
    {
        var settingsButton = shown.Window.Named<Button>("SettingsButton");
        var flyout = (Flyout)settingsButton.Flyout!;
        flyout.ShowAt(settingsButton);
        var panel = (Panel)flyout.Content!;
        await WaitUntilAsync(() => panel.IsVisible && panel.IsArrangeValid, because: "the flyout to open");
        foreach (var name in new[] { "DensityComfortable", "DensityCompact", "DensityComfortable" })
        {
            probe?.Mark(name);
            panel.Named<RadioButton>(name).IsChecked = true;
            await SettleAsync();
            using (shown.Window.CaptureRenderedFrame())
            {
            }

            probe?.Mark("drawn");
            await shown.Vm.Settings.Saving;
        }

        flyout.Hide();
        foreach (var tab in new[] { shown.Vm.Tabs[1], shown.Vm.Tabs[5], shown.Vm.Tabs[^1], shown.Tab })
        {
            probe?.Mark($"tab {tab.Title}");
            shown.Vm.SelectedTab = tab;
            await SettleAsync();
            using (shown.Window.CaptureRenderedFrame())
            {
            }
        }
    }

    /// <summary>Light, dark, light, dark from the settings flyout, the window drawn in each.</summary>
    private static async Task SwitchThemesAsync(Shown shown, DispatcherStallProbe? probe)
    {
        var settingsButton = shown.Window.Named<Button>("SettingsButton");
        var flyout = (Flyout)settingsButton.Flyout!;
        flyout.ShowAt(settingsButton);
        var panel = (Panel)flyout.Content!;
        await WaitUntilAsync(() => panel.IsVisible && panel.IsArrangeValid, because: "the flyout to open");
        foreach (var name in new[] { "ThemeLight", "ThemeDark", "ThemeLight", "ThemeDark" })
        {
            probe?.Mark(name);
            panel.Named<RadioButton>(name).IsChecked = true;
            await SettleAsync();
            using (shown.Window.CaptureRenderedFrame())
            {
            }

            probe?.Mark("drawn");
            await shown.Vm.Settings.Saving;
        }

        flyout.Hide();
    }

    /// <summary>
    /// Collects whatever earlier tests left on the heap, so a collection of their garbage isn't
    /// measured as this test's stall. The stall tests share one process, and the large-body ones
    /// leave hundreds of megabytes behind.
    /// </summary>
    private static void StartFromACollectedHeap()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    /// <summary>
    /// CLAUDE.md's 50 ms bar, with the allowance these JIT-compiled tests get on CI's slow runners
    /// (decision 80, <see cref="CiBudgets.UiStall"/>): no stall over 250 ms, failing only where
    /// timings are gated (decision 93). How many went past 50 ms is in the detail and the report, so
    /// a path creeping towards the bar shows before it fails.
    /// </summary>
    private static void AssertNoStall(DispatcherStallProbe probe, string during = "", [System.Runtime.CompilerServices.CallerMemberName] string test = "") =>
        Timings.Check(
            CiBudgets.UiStall,
            probe.WorstStall,
            $"{(during.Length > 0 ? during + ": " : "")}{probe.StallsOver(StallLimitMs)} over {StallLimitMs} ms, over {probe.Samples} samples: {probe.Timeline}",
            test);

    private static void Report(string what, DispatcherStallProbe probe) =>
        Frames.Measured($"stall, {what}: worst {probe.WorstStall.TotalMilliseconds:0.0} ms, {probe.StallsOver(StallLimitMs)} over {StallLimitMs} ms, over {probe.Samples} samples");
}
