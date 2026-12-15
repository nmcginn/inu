using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Settings;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// A request tab's editable lists (headers, with a collection request's inherited ones above them,
/// query parameters, and form fields) scroll above their Add button however many rows there are and
/// however tall the font draws them. Laid out one above the other without a scroll viewer, a pane too
/// short for them drew rows over Add header and left the last rows where nothing could reach them:
/// on Windows' fonts at Comfortable's minimum size, and at any size with the inherited headers open.
/// </summary>
public sealed class RowListLayoutTests
{
    public static TheoryData<DensityPreference> Densities() => [DensityPreference.Compact, DensityPreference.Comfortable];

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task A_collection_requests_inherited_headers_opened_scroll_with_its_own_rows_and_never_cover_Add_header(DensityPreference density)
    {
        var (vm, window) = await OpenAsync(density);
        await using var _ = vm;
        var tab = vm.SelectedTab!;
        Assert.True(tab.InheritedHeaders.Count >= 5, "the fixture's request inherits enough headers to fill the pane");
        for (var i = 0; i < 12; i++)
        {
            tab.Headers.Add(new HeaderRowViewModel($"X-Own-{i}", $"{i}"));
        }

        window.Named<Expander>("InheritedExpander").IsExpanded = true;
        foreach (var (width, height) in new[] { (1200.0, 760.0), (window.MinWidth, window.MinHeight) })
        {
            window.Width = width;
            window.Height = height;
            await SettleAsync(window);
            // The headers pane only: the rest of the window at Compact's minimum is M36's (decision 150).
            var problems = LayoutAudit.Problems(window.Named<ScrollViewer>("HeadersScroll").GetVisualParent()!);
            Assert.True(problems.Count == 0, $"{density} at {width}x{height}, inherited headers open:\n{string.Join("\n", problems)}");

            await AssertLastRowCanBeScrolledToAsync(window, window.Named<ScrollViewer>("HeadersScroll"), window.Named<ItemsControl>("HeaderRows"), tab.Headers[^1]);
        }

        window.Close();
    }

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task Many_query_parameters_and_form_fields_scroll_above_their_Add_buttons_to_the_last_one(DensityPreference density)
    {
        var (vm, window) = await OpenAsync(density);
        await using var _ = vm;
        var tab = vm.SelectedTab!;
        for (var i = 0; i < 30; i++)
        {
            tab.AddParamCommand.Execute(null);
            tab.Params[^1].Name = $"p{i}";
        }

        window.Named<TabItem>("ParamsTab").IsSelected = true;
        await SettleAsync(window);
        var problems = LayoutAudit.Problems(window);
        Assert.True(problems.Count == 0, $"{density}, 30 parameters:\n{string.Join("\n", problems)}");
        var paramRows = window.Named<ItemsControl>("ParamRows");
        await AssertLastRowCanBeScrolledToAsync(window, paramRows.FindAncestorOfType<ScrollViewer>()!, paramRows, tab.Params[^1]);

        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.FormUrlEncoded);
        for (var i = 0; i < 30; i++)
        {
            tab.AddFormFieldCommand.Execute(null);
            tab.FormFields[^1].Name = $"f{i}";
        }

        window.Named<TabItem>("BodyTab").IsSelected = true;
        await SettleAsync(window);
        problems = LayoutAudit.Problems(window);
        Assert.True(problems.Count == 0, $"{density}, 30 form fields:\n{string.Join("\n", problems)}");
        var formRows = window.Named<ItemsControl>("FormRows");
        await AssertLastRowCanBeScrolledToAsync(window, formRows.FindAncestorOfType<ScrollViewer>()!, formRows, tab.FormFields[^1]);

        window.Close();
    }

    [AvaloniaFact]
    public async Task Header_rows_inside_the_headers_scroll_are_built_only_where_they_are_in_view()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        var tab = vm.SelectedTab!;
        for (var i = 0; i < 400; i++)
        {
            tab.Headers.Add(new HeaderRowViewModel($"X-Many-{i}", $"{i}"));
        }

        await SettleAsync(window);
        var rows = window.Named<ItemsControl>("HeaderRows");
        Assert.InRange(rows.GetRealizedContainers().Count(), 1, 100);

        await AssertLastRowCanBeScrolledToAsync(window, window.Named<ScrollViewer>("HeadersScroll"), rows, tab.Headers[^1]);
        Assert.InRange(rows.GetRealizedContainers().Count(), 1, 100);
        window.Close();
    }

    /// <summary>A window showing a copy of <c>orders-api</c>'s Get user, at <paramref name="density"/>.</summary>
    private static async Task<(MainWindowViewModel, MainWindow)> OpenAsync(DensityPreference density)
    {
        var root = NewDirectory();
        CopyDirectory(Path.Combine(CollectionTests.Fixtures, "orders-api"), root);
        var vm = new MainWindowViewModel(Services() with { CollectionPollInterval = TimeSpan.FromHours(1) });
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.Settings.Density = density;
        await vm.Settings.Saving;
        await vm.Collections.OpenAsync(root);
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Get user"));
        window.Named<TabItem>("CollectionsTab").IsSelected = true;
        await SettleAsync(window);
        return (vm, window);
    }

    /// <summary>
    /// Scrolls to the foot of <paramref name="scroll"/>; the row for <paramref name="item"/> is then built
    /// and at the foot of what's in view, all of it if the pane is as tall as a row.
    /// </summary>
    private static async Task AssertLastRowCanBeScrolledToAsync(Window window, ScrollViewer scroll, ItemsControl list, object item)
    {
        scroll.ScrollToEnd();
        await SettleAsync(window);
        var row = list.ContainerFromItem(item);
        Assert.True(row is not null, "the last row isn't built once scrolled to");
        var top = row.TranslatePoint(default, scroll)!.Value.Y;
        var bottom = top + row.Bounds.Height;
        Assert.True(
            bottom <= scroll.Viewport.Height + 0.5 && top >= Math.Min(0, scroll.Viewport.Height - row.Bounds.Height) - 0.5,
            $"the last row is at {top}..{bottom}, not at the foot of the scroll viewer's {scroll.Viewport.Height} px");
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Join(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(10, Token);
        }
    }
}
