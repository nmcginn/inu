using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

// TEMPORARY experiment (M20): where the 1,000-entry sidebar spends its UI-thread time.
[Collection(nameof(UiStallTests))]
public sealed class SidebarExperiment
{
    [AvaloniaFact]
    public async Task SidebarExperiment_steps()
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
        var lines = new List<string>();
        HistoryViewModel.ExperimentTrace = t => lines.Add(t);
        for (var round = 0; round < 6; round++)
        {
            lines.Clear();
            await using var vm = new MainWindowViewModel(services);
            var window = new MainWindow { DataContext = vm };
            HistoryViewModel.ExperimentAfterSwap = () => window.UpdateLayout();
            var sw = Stopwatch.StartNew();
            window.Show();
            var show = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var start = vm.StartAsync();
            var sync = sw.Elapsed.TotalMilliseconds;
            await start;
            await WaitUntilAsync(() => vm.History.Items.Count == HistoryViewModel.ListedEntries, because: "fill");
            var realized = window.GetVisualDescendants().OfType<ListBoxItem>().Count();
            // A reload, as after a CLI send.
            await store.SaveAsync(HistorySidebarTests.Record($"http://api.test/new/{round}", DateTimeOffset.UtcNow), Token);
            await WaitUntilAsync(() => vm.History.Reloads >= 2, because: "reload");
            var line = $"EXPERIMENT round {round}: window {window.ClientSize}, show {show:0.0} ms, StartAsync sync part {sync:0.0} ms, rows realized {realized}; first: {lines.ElementAtOrDefault(0)}; reload: {lines.ElementAtOrDefault(1)}";
            Frames.Measured(line);
            TestContext.Current.TestOutputHelper?.WriteLine(line);
            Console.WriteLine(line);
            window.Close();
        }

        HistoryViewModel.ExperimentAfterSwap = null;
        HistoryViewModel.ExperimentTrace = null;
    }
}
