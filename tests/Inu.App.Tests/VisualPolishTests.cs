using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Settings;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M36: a visual polish pass over every view and panel, in light and dark at both densities, for a
/// demo to a team replacing Insomnium (decision 141). The frames are kept under INU_TEST_FRAMES
/// (CI's <c>frames-linux-x64</c> artifact) as <c>polish-*.png</c>.
/// </summary>
public sealed class VisualPolishTests(ServerFixture fixture)
{
    private static readonly DensityPreference[] Densities = [DensityPreference.Compact, DensityPreference.Comfortable];

    private static readonly ThemePreference[] Themes = [ThemePreference.Light, ThemePreference.Dark];

    /// <summary>
    /// Every view and panel the roadmap names, at 1200×760 in each density and theme and at each
    /// density's minimum size, where <see cref="LayoutAudit"/> may find nothing cut off, squeezed,
    /// or overlapping, and a panel over the window fits inside it.
    /// </summary>
    [AvaloniaFact]
    public async Task Every_view_and_panel_has_nothing_cut_off_squeezed_or_overlapping_in_either_theme_or_density_or_at_the_minimum_size()
    {
        var problems = new List<string>();

        // The window as it first opens: nothing sent, nothing open.
        await using (var empty = new MainWindowViewModel(Services()))
        {
            var window = new MainWindow { DataContext = empty, Width = 1200, Height = 760 };
            window.Show();
            await empty.StartAsync();
            problems.AddRange(await CaptureAsync(empty, window, "empty", () => Task.FromResult<Action>(() => { }), w => w));
            window.Close();
        }

        fixture.Server.RouteBytes("/polish-json", Encoding.UTF8.GetBytes("""{"id":42,"name":"Ada Lovelace","admin":true,"tags":["math","engines"],"manager":null}"""), ("Content-Type", "application/json"));
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var shop = await GraphQLTabTests.ShopAsync(endpoint);
        var services = Services();
        await using var vm = await GraphQLTabTests.StartedWithAsync(services, shop);
        var main = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        main.Show();

        // Shop's GraphQL request first: orders-api has a folder of the same name.
        var graphql = await GraphQLTabTests.OpenAsync(vm, "Users");
        await graphql.FetchSchemaCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => graphql.QueryProblems.Count > 0, because: "the query's problems");
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"));
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder && !r.IsExpanded).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        var sent = AddTab(vm);
        sent.Url = fixture.Server.Url("/polish-json");
        await sent.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");

        // A connection refused: nothing listens on port 1.
        var failed = AddTab(vm);
        failed.Url = "http://127.0.0.1:1/refused";
        await failed.SendAsync();
        Assert.True(failed.Response?.HasError, "the refused send shows an error");

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Get user"));
        var collectionTab = vm.SelectedTab!;
        var usersFolder = vm.Collections.Rows.Single(r => r.Name == "Users" && r.Kind == CollectionRowKind.Folder);

        foreach (var (view, show, root) in new (string, Func<Task<Action>>, Func<MainWindow, Control>)[]
        {
            ("response", () => Select(vm, main, sent), w => w),
            ("error", () => Select(vm, main, failed), w => w),
            ("collection", () => Select(vm, main, collectionTab, collections: true), w => w),
            ("graphql", () => ShowGraphQL(vm, main, graphql), w => w),
            ("settings", () => ShowSettings(vm, main, sent), w => ((Control)((Flyout)w.Named<Button>("SettingsButton").Flyout!).Content!).FindAncestorOfType<FlyoutPresenter>()!),
            ("variables", () => Panel(vm, collectionTab, () => vm.OpenVariablesCommand.Execute(null), () => vm.Variables!.CloseCommand.Execute(null)), w => w.Named<Border>("VariablesPanel")),
            ("oauth2-profiles", () => Panel(vm, sent, () => vm.OpenOAuth2ProfilesCommand.Execute(null), () => vm.OAuth2Profiles!.CloseCommand.Execute(null)), w => w.Named<Border>("OAuth2ProfilesPanel")),
            ("paste-curl", () => Panel(vm, sent, () => vm.OpenPasteCurlCommand.Execute(null), () => vm.PasteCurl!.CloseCommand.Execute(null)), w => w.Named<Border>("PasteCurlPanel")),
            ("new-request", () => Panel(vm, sent, () => vm.NewRequestCommand.Execute(usersFolder), () => vm.RequestFile!.CloseCommand.Execute(null)), w => w.Named<Border>("RequestFilePanel")),
            ("save-to-collection", () => Panel(vm, sent, () => sent.SaveToCollectionCommand.Execute(null), () => vm.SaveToCollection!.CloseCommand.Execute(null)), w => w.Named<Border>("SavePanel")),
            ("unsaved-edits", () => ShowUnsavedEdits(vm, collectionTab), w => w.Named<Border>("UnsavedEditsPanel")),
        })
        {
            problems.AddRange(await CaptureAsync(vm, main, view, show, root));
        }

        main.Close();
        Assert.True(problems.Count == 0, "Layout problems:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Shows <paramref name="view"/> in each density and theme at 1200×760, then at each density's
    /// minimum size, keeping a frame of each; returns what <see cref="LayoutAudit"/> found.
    /// </summary>
    private static async Task<List<string>> CaptureAsync(MainWindowViewModel vm, MainWindow window, string view, Func<Task<Action>> show, Func<MainWindow, Control> root)
    {
        var problems = new List<string>();
        foreach (var density in Densities)
        {
            foreach (var theme in Themes)
            {
                vm.Settings.Density = density;
                vm.Settings.Theme = theme;
                await vm.Settings.Saving;
                window.Width = 1200;
                window.Height = 760;
                problems.AddRange(await AuditAsync(window, view, show, root, $"{Name(density)}-{Name(theme)}"));
            }

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            problems.AddRange(await AuditAsync(window, view, show, root, $"{Name(density)}-minimum"));
        }

        window.Width = 1200;
        window.Height = 760;
        await SettleAsync(window);
        return problems;
    }

    private static async Task<IEnumerable<string>> AuditAsync(MainWindow window, string view, Func<Task<Action>> show, Func<MainWindow, Control> root, string variant)
    {
        var hide = await show();
        await SettleAsync(window);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, $"polish-{view}-{variant}");
        }

        var audited = root(window);
        var found = LayoutAudit.Problems(audited);
        if (!ReferenceEquals(audited, window) && audited.TransformToVisual(window) is { } transform)
        {
            // A panel over the window, or the flyout's popup, must fit inside the window.
            var bounds = new Rect(audited.Bounds.Size).TransformToAABB(transform);
            if (audited.FindAncestorOfType<MainWindow>() is not null && !new Rect(window.Bounds.Size).Inflate(0.5).Contains(bounds))
            {
                found.Add($"the panel ({bounds.X:0},{bounds.Y:0} {bounds.Width:0}x{bounds.Height:0}) runs past the window ({window.Bounds.Width:0}x{window.Bounds.Height:0})");
            }
        }

        var size = $"{window.Bounds.Width:0}x{window.Bounds.Height:0}";
        Frames.Measured($"polish {view}, {variant}, {size}: {found.Count} layout problems{(found.Count > 0 ? ": " + string.Join("; ", found) : "")}");
        hide();
        await SettleAsync(window);
        return found.Select(p => $"{view}, {variant}, {size}: {p}");
    }

    private static string Name<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static RequestTabViewModel AddTab(MainWindowViewModel vm)
    {
        vm.NewTabCommand.Execute(null);
        return vm.SelectedTab!;
    }

    private static Task<Action> Select(MainWindowViewModel vm, MainWindow window, RequestTabViewModel tab, bool collections = false)
    {
        vm.SelectedTab = tab;
        window.Named<TabItem>(collections ? "CollectionsTab" : "HistoryTab").IsSelected = true;
        return Task.FromResult<Action>(() => window.Named<TabItem>("HistoryTab").IsSelected = true);
    }

    /// <summary>The GraphQL tab's query editor, its problems listed and completion open at the misspelt field.</summary>
    private static async Task<Action> ShowGraphQL(MainWindowViewModel vm, MainWindow window, RequestTabViewModel tab)
    {
        vm.SelectedTab = tab;
        window.Named<TabItem>("CollectionsTab").IsSelected = true;
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        view.Named<TabItem>("BodyTab").IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var editor = view.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor");
        editor.Focus();
        editor.CaretOffset = tab.GraphQLQuery.Text.IndexOf("nam ", StringComparison.Ordinal) + 3;
        await GraphQLEditor.CompleteAsync(editor);
        Dispatcher.UIThread.RunJobs();
        return () =>
        {
            GraphQLEditor.OpenCompletion(editor)?.Close();
            Dispatcher.UIThread.RunJobs();
            window.Named<TabItem>("HistoryTab").IsSelected = true;
        };
    }

    private static Task<Action> ShowSettings(MainWindowViewModel vm, MainWindow window, RequestTabViewModel tab)
    {
        vm.SelectedTab = tab;
        var flyout = (Flyout)window.Named<Button>("SettingsButton").Flyout!;
        flyout.ShowAt(window.Named<Button>("SettingsButton"));
        return Task.FromResult<Action>(flyout.Hide);
    }

    private static Task<Action> Panel(MainWindowViewModel vm, RequestTabViewModel tab, Action open, Action close)
    {
        vm.SelectedTab = tab;
        open();
        return Task.FromResult(close);
    }

    /// <summary>"Save your edits?" for the collection tab, edited; Cancel puts it back as it was.</summary>
    private static async Task<Action> ShowUnsavedEdits(MainWindowViewModel vm, RequestTabViewModel tab)
    {
        vm.SelectedTab = tab;
        var url = tab.Url;
        tab.Url = url + "?edited=1";
        vm.CloseTabCommand.Execute(tab);
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "the unsaved edits panel");
        return () =>
        {
            vm.UnsavedEdits!.CancelCommand.Execute(null);
            tab.Url = url;
        };
    }

    private static void LayOut(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            LayOut(window);
            await Task.Delay(10, Token);
        }

        LayOut(window);
    }
}
