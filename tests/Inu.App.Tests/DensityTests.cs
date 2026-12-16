using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.Themes;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Settings;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M35, decision 150: Compact (the default) or Comfortable under Settings, kept with the other
/// settings and applied at once to the whole window: Fluent's controls at its normal density, and
/// INU's own spacing (rows, tab headers, the toolbar, panels) scaled to match.
/// </summary>
public sealed class DensityTests(ServerFixture fixture)
{
    public static TheoryData<DensityPreference> Densities() => [DensityPreference.Compact, DensityPreference.Comfortable];

    [AvaloniaFact]
    public void Fluents_compact_density_is_copied_into_Compact_key_for_key_and_value_for_value()
    {
        // Fluent's own, which FluentTheme's DensityStyle="Compact" looks up first; private, so read here.
        var fluent = (IResourceDictionary)typeof(Avalonia.Themes.Fluent.FluentTheme)
            .GetField("_compactStyles", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(new Avalonia.Themes.Fluent.FluentTheme())!;
        var compact = new CompactDensity();

        Assert.NotEmpty(fluent);
        foreach (var (key, value) in fluent)
        {
            Assert.True(compact.TryGetValue(key, out var copied), $"Compact.axaml is missing Fluent's {key}");
            Assert.Equal(value, copied);
        }

        var fluentKeys = fluent.Keys.Cast<string>().ToHashSet(StringComparer.Ordinal);
        var extra = compact.Keys.Cast<string>().Where(k => !k.StartsWith("Inu", StringComparison.Ordinal) && !fluentKeys.Contains(k)).ToList();
        Assert.True(extra.Count == 0, $"Compact.axaml sets Fluent keys Fluent's compact density doesn't: {string.Join(", ", extra)}");
    }

    [AvaloniaFact]
    public void Every_spacing_INU_sizes_by_density_is_in_both_and_none_is_smaller_in_Comfortable()
    {
        var compact = new CompactDensity();
        var comfortable = Comfortable();
        var compactKeys = compact.Keys.Cast<string>().Where(k => k.StartsWith("Inu", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        var comfortableKeys = comfortable.Keys.Cast<string>().Where(k => k.StartsWith("Inu", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(compactKeys, comfortableKeys);
        foreach (var key in compactKeys)
        {
            var (small, large) = (compact[key], comfortable[key]);
            switch (small, large)
            {
                case (double a, double b):
                    Assert.True(b > a, $"{key}: {b} in Comfortable is not larger than {a} in Compact");
                    break;
                case (Thickness a, Thickness b):
                    Assert.True(
                        b.Left >= a.Left && b.Top >= a.Top && b.Right >= a.Right && b.Bottom >= a.Bottom && b != a,
                        $"{key}: {b} in Comfortable is not larger than {a} in Compact");
                    break;
                default:
                    Assert.Fail($"{key} is {small?.GetType().Name} in Compact and {large?.GetType().Name} in Comfortable");
                    break;
            }
        }

        // Every Fluent size Compact changes, Comfortable leaves at Fluent's normal (but for its tab headers).
        foreach (var key in compact.Keys.Cast<string>().Where(k => !k.StartsWith("Inu", StringComparison.Ordinal)))
        {
            Assert.True(key == "TabItemMinHeight" || !comfortable.ContainsKey(key), $"Comfortable.axaml sets Fluent's {key}");
        }
    }

    [AvaloniaFact]
    public void Nothing_in_INUs_views_keeps_a_fixed_spacing_that_Comfortable_would_not_scale()
    {
        // Every margin, padding, and spacing INU's views and styles set is a density resource
        // (DynamicResource) or one of the few that aren't spacing: zero, a panel's place over the
        // window, and a border's own line.
        var views = Path.Combine(SourceRoot(), "src", "Inu.App");
        var fixedSizes = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(views, "Views"), "*.axaml").Append(Path.Combine(views, "App.axaml")))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                    lines[i], """(?<![\w.])(Margin|Padding|Spacing|ColumnSpacing|RowSpacing)="([^"{][^"]*)|Property="(Margin|Padding|Spacing|MinHeight)" Value="([^"{][^"]*)"""))
                {
                    var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[4].Value;
                    if (value is "0" or "16,56,16,16")
                    {
                        continue;
                    }

                    fixedSizes.Add($"{Path.GetFileName(file)}:{i + 1}: {match.Value.Trim()}");
                }
            }
        }

        Assert.True(fixedSizes.Count == 0, "Fixed sizes Comfortable can't scale:\n" + string.Join("\n", fixedSizes));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task Each_density_choice_sizes_the_window_and_the_next_window_opens_in_it(DensityPreference density)
    {
        var services = Services();
        await using (var first = new MainWindowViewModel(services))
        {
            var window = new MainWindow { DataContext = first };
            window.Show();
            await first.StartAsync();
            Assert.Equal(DensityPreference.Compact, first.Settings.Density);
            Assert.Equal(DensityPreference.Compact, WindowDensity.GetDensity(window));
            AssertSizedFor(window, DensityPreference.Compact);

            first.Settings.Density = density;
            await first.Settings.Saving;

            Assert.Null(first.Settings.Error);
            Assert.Equal(density, WindowDensity.GetDensity(window));
            AssertSizedFor(window, density);
            window.Close();
        }

        Assert.Equal(density, (await services.Settings!.LoadAsync(Token)).Settings.Density);
        await using var second = new MainWindowViewModel(services);
        var next = new MainWindow { DataContext = second };
        next.Show();
        await second.StartAsync();

        Assert.Equal(density, second.Settings.Density);
        AssertSizedFor(next, density);
        next.Close();
    }

    [AvaloniaFact]
    public async Task A_density_read_before_the_window_is_made_is_in_place_before_the_window_shows()
    {
        var services = Services();
        Assert.Null(await services.Settings!.SaveAsync(new AppSettings { Density = DensityPreference.Comfortable }, Token));
        services = services.StartLoadingSettings();
        await services.SettingsLoading!;
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };

        // What App does once the window is made, with nothing on the dispatcher run in between.
        Assert.True(vm.Settings.LoadAsync().IsCompleted);

        Assert.Equal(DensityPreference.Comfortable, WindowDensity.GetDensity(window));
        window.Show();
        AssertSizedFor(window, DensityPreference.Comfortable);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Choosing_a_density_in_settings_applies_at_once_to_every_tab_the_open_panel_and_the_flyout()
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        for (var i = 0; i < 4; i++)
        {
            vm.NewTabCommand.Execute(null);
        }

        var first = vm.Tabs[0];
        vm.SelectedTab = first;
        LayOut(window);
        var button = window.Named<Button>("SettingsButton");
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        var panel = (Panel)flyout.Content!;
        await WaitUntilAsync(() => panel.IsVisible && panel.IsArrangeValid, because: "the flyout to open");
        Assert.True(panel.Named<RadioButton>("DensityCompact").IsChecked);
        var radioHeight = panel.Named<RadioButton>("DensityCompact").Bounds.Height;

        panel.Named<RadioButton>("DensityComfortable").IsChecked = true;
        await vm.Settings.Saving;
        LayOut(window);

        // The flyout itself, at once: Fluent's normal radio buttons and INU's spacing between them.
        Assert.Equal(DensityPreference.Comfortable, vm.Settings.Density);
        Assert.False(panel.Named<RadioButton>("DensityCompact").IsChecked);
        Assert.True(panel.Named<RadioButton>("DensityComfortable").Bounds.Height > radioHeight, "the flyout's radio buttons didn't grow");
        Assert.Equal(8, ((StackPanel)panel).Spacing);
        Assert.Equal(DensityPreference.Comfortable, (await services.Settings!.LoadAsync(Token)).Settings.Density);
        flyout.Hide();

        // Every tab, the ones not shown too: each takes its new size as it comes to the front.
        foreach (var tab in vm.Tabs)
        {
            vm.SelectedTab = tab;
            LayOut(window);
            AssertSizedFor(window, DensityPreference.Comfortable);
        }

        // A panel open over the window follows a change made while it's open.
        vm.OpenVariablesCommand.Execute(null);
        LayOut(window);
        var variables = window.Named<Border>("VariablesPanel");
        Assert.Equal(new Thickness(20), variables.Padding);
        vm.Settings.Density = DensityPreference.Compact;
        await vm.Settings.Saving;
        LayOut(window);
        Assert.Equal(new Thickness(16), variables.Padding);
        AssertSizedFor(window, DensityPreference.Compact);
        window.Close();
    }

    /// <summary>
    /// The frames for the PR, and the layout check: the main window with a response, a collection
    /// tab, Settings, and the New request, Variables, and Paste curl panels, at the window's size in
    /// each density and theme, where nothing may be clipped, squeezed, or overlap, and at its minimum
    /// size, where Comfortable is held to the same (Compact's are measured: M36 has them).
    /// </summary>
    [AvaloniaFact]
    public async Task At_the_windows_minimum_size_in_Comfortable_nothing_is_clipped_or_overlaps_in_any_view_or_panel()
    {
        fixture.Server.RouteBytes("/density-json", Encoding.UTF8.GetBytes("""{"id":42,"name":"Ada Lovelace","admin":true,"tags":["math","engines"]}"""), ("Content-Type", "application/json"));
        var services = Services() with { CollectionPollInterval = TimeSpan.FromHours(1) };
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"));
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        var plain = vm.SelectedTab!;
        plain.Url = fixture.Server.Url("/density-json");
        await plain.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Get user"));
        var collectionTab = vm.SelectedTab!;

        var problems = new List<string>();
        foreach (var view in new[] { "main", "collection-tab", "settings", "new-request", "variables", "paste-curl" })
        {
            foreach (var density in new[] { DensityPreference.Compact, DensityPreference.Comfortable })
            {
                foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
                {
                    vm.Settings.Density = density;
                    vm.Settings.Theme = theme;
                    await vm.Settings.Saving;
                    var close = Show(vm, window, view, plain, collectionTab);
                    await SettleAsync(window);
                    using (var frame = window.CaptureRenderedFrame())
                    {
                        Frames.Keep(frame, $"density-{view}-{density.ToString().ToLowerInvariant()}-{theme.ToString().ToLowerInvariant()}");
                    }

                    // At the window's own size, nothing is broken in either density or theme.
                    var full = LayoutAudit.Problems(AuditRoot(window, view));
                    problems.AddRange(full.Select(p => $"{view}, {density}, {theme}, 1200x760: {p}"));
                    close();
                    await SettleAsync(window);
                }

                // The minimum size: the smallest window anyone can make.
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                var closeSmall = Show(vm, window, view, plain, collectionTab);
                await SettleAsync(window);
                var found = LayoutAudit.Problems(AuditRoot(window, view));
                Frames.Measured($"density {density}, {view} at {window.MinWidth}x{window.MinHeight}: {found.Count} layout problems{(found.Count > 0 ? ": " + string.Join("; ", found) : "")}");
                using (var frame = window.CaptureRenderedFrame())
                {
                    Frames.Keep(frame, $"density-{view}-{density.ToString().ToLowerInvariant()}-minimum");
                }

                if (density == DensityPreference.Comfortable)
                {
                    problems.AddRange(found.Select(p => $"{view}, {density}, {window.MinWidth}x{window.MinHeight}: {p}"));
                }

                closeSmall();
                window.Width = 1200;
                window.Height = 760;
                await SettleAsync(window);
            }
        }

        Assert.True(problems.Count == 0, "At the minimum size in Comfortable:\n" + string.Join("\n", problems));
        window.Close();
    }

    /// <summary>Puts <paramref name="view"/> on screen; returns what takes it off again.</summary>
    private static Action Show(MainWindowViewModel vm, MainWindow window, string view, RequestTabViewModel plain, RequestTabViewModel collectionTab)
    {
        switch (view)
        {
            case "main":
                vm.SelectedTab = plain;
                window.Named<TabItem>("HistoryTab").IsSelected = true;
                return () => { };
            case "collection-tab":
                vm.SelectedTab = collectionTab;
                window.Named<TabItem>("CollectionsTab").IsSelected = true;
                return () => window.Named<TabItem>("HistoryTab").IsSelected = true;
            case "settings":
                vm.SelectedTab = plain;
                var button = window.Named<Button>("SettingsButton");
                var flyout = (Flyout)button.Flyout!;
                flyout.ShowAt(button);
                return flyout.Hide;
            case "new-request":
                window.Named<TabItem>("CollectionsTab").IsSelected = true;
                vm.NewRequestCommand.Execute(vm.Collections.Rows.Single(r => r.Name == "Users"));
                return () =>
                {
                    vm.RequestFile!.CloseCommand.Execute(null);
                    window.Named<TabItem>("HistoryTab").IsSelected = true;
                };
            case "variables":
                vm.SelectedTab = collectionTab;
                vm.OpenVariablesCommand.Execute(null);
                return () => vm.Variables!.CloseCommand.Execute(null);
            case "paste-curl":
                vm.OpenPasteCurlCommand.Execute(null);
                return () => vm.PasteCurl!.CloseCommand.Execute(null);
            default:
                throw new ArgumentOutOfRangeException(nameof(view), view, null);
        }
    }

    /// <summary>What the audit looks at: the window, the flyout's own popup, or the panel over the window.</summary>
    private static Control AuditRoot(MainWindow window, string view) => view switch
    {
        "settings" => (Control)((Flyout)window.Named<Button>("SettingsButton").Flyout!).Content!,
        "new-request" => window.Named<Border>("RequestFilePanel"),
        "variables" => window.Named<Border>("VariablesPanel"),
        "paste-curl" => window.Named<Border>("PasteCurlPanel"),
        _ => window,
    };

    private static void AssertSizedFor(MainWindow window, DensityPreference density)
    {
        LayOut(window);
        var comfortable = density == DensityPreference.Comfortable;
        var url = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "UrlBox" && t.IsEffectivelyVisible);
        Assert.True(url.IsEffectivelyVisible, "the URL box isn't on screen");
        Assert.Equal(comfortable ? 32 : 24, url.MinHeight);
        var cell = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.Theme is not null && t.FindAncestorOfType<ItemsControl>()?.Name == "HeaderRows");
        Assert.Equal(comfortable ? 32 : 26, cell.Bounds.Height, 0.5);
        Assert.Equal(comfortable ? 32 : 26, cell.MinHeight);
        var sidebar = window.Named<TabControl>("Sidebar").FindAncestorOfType<DockPanel>()!;
        Assert.Equal(comfortable ? new Thickness(12, 10, 12, 12) : new Thickness(8, 6, 8, 8), sidebar.Margin);
        Assert.Equal(comfortable ? 36 : 28, window.Named<TabItem>("HistoryTab").Bounds.Height, 0.5);
    }

    /// <summary>The application's Comfortable.axaml, as the XAML compiler merged it.</summary>
    private static IResourceDictionary Comfortable() =>
        Application.Current!.Resources.MergedDictionaries
            .Select(d => d is ResourceInclude include ? include.Loaded : d)
            .OfType<IResourceDictionary>()
            .Single(d => d.ContainsKey("InuCellHeight"));

    private static string SourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) && Directory.Exists(Path.Combine(directory.FullName, "src", "Inu.App")))
            {
                return directory.FullName;
            }
        }

        throw new Xunit.Sdk.XunitException("The repository's source isn't above the test's directory.");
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

/// <summary>
/// What a person would see as broken layout, found from the visual tree: a control cut off by the
/// window or a clipping parent, one arranged smaller than it needs (a squeezed button, a label
/// without an ellipsis cut short), or two controls drawn over each other. Content inside a scroll
/// viewer is allowed to run past it, since it scrolls.
/// </summary>
internal static class LayoutAudit
{
    /// <summary>Two lines of the editors' 13 px text, and their padding.</summary>
    private const double MinimumEditorHeight = 40;

    public static List<string> Problems(Visual root)
    {
        var leaves = Leaves(root).ToList();
        var problems = new List<string>();
        var rects = new Dictionary<Control, Rect>();
        foreach (var leaf in leaves)
        {
            if (leaf is TextEditor { Bounds.Height: < MinimumEditorHeight } editor)
            {
                problems.Add($"{Describe(editor)} is squeezed to {editor.Bounds.Height:0} px, under two lines");
                continue;
            }

            if (leaf.TransformToVisual(root) is not { } transform)
            {
                continue;
            }

            var rect = new Rect(leaf.Bounds.Size).TransformToAABB(transform);
            var (area, scrolls) = VisibleArea(leaf, root);
            var shown = rect.Intersect(area);
            if (shown.Width > 0 && shown.Height > 0)
            {
                // What is drawn, for overlaps: a row scrolled half out of view is cut by its viewport.
                rects[leaf] = shown;
            }

            if (!scrolls && (shown.Width < rect.Width - 1 || shown.Height < rect.Height - 1))
            {
                problems.Add($"{Describe(leaf)} is cut off: {Show(rect)} shown in {Show(area)}");
            }

            var needs = leaf.DesiredSize.Deflate(leaf.Margin);
            var squeezedWide = needs.Width > leaf.Bounds.Width + 1 && !(leaf is TextBlock text && (text.TextTrimming != Avalonia.Media.TextTrimming.None || text.TextWrapping != Avalonia.Media.TextWrapping.NoWrap));
            var squeezedHigh = needs.Height > leaf.Bounds.Height + 1;
            if (squeezedWide || squeezedHigh)
            {
                problems.Add($"{Describe(leaf)} is squeezed: needs {needs.Width:0}x{needs.Height:0}, has {leaf.Bounds.Width:0}x{leaf.Bounds.Height:0}");
            }
        }

        var list = rects.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            for (var j = i + 1; j < list.Count; j++)
            {
                var overlap = list[i].Value.Intersect(list[j].Value);
                if (overlap.Width > 1 && overlap.Height > 1 && !Nested(list[i].Key, list[j].Key))
                {
                    problems.Add($"{Describe(list[i].Key)} {Show(list[i].Value)} overlaps {Describe(list[j].Key)} {Show(list[j].Value)}");
                }
            }
        }

        return problems;
    }

    /// <summary>The controls a person reads or uses: text, buttons, boxes, editors, tab headers; never the parts inside one.</summary>
    private static IEnumerable<Control> Leaves(Visual root)
    {
        var pending = new Stack<Visual>([root]);
        while (pending.Count > 0)
        {
            var visual = pending.Pop();
            // A scroll bar is drawn over its content (Fluent's, until the pointer is near it), and a
            // popup (completion, a flyout, a tooltip) is meant to be drawn over the window.
            if (visual is Control { IsEffectivelyVisible: false } or ScrollBar || (visual != root && visual is OverlayLayer or OverlayPopupHost or PopupRoot))
            {
                continue;
            }

            // An editor with no room for two lines can't be used, though nothing overlaps it.
            if (visual is TextEditor { Bounds.Height: < MinimumEditorHeight } editor)
            {
                yield return editor;
                continue;
            }

            if (visual is Control c && (c.Bounds.Width <= 0 || c.Bounds.Height <= 0))
            {
                continue;
            }

            if (visual != root && visual is TextBlock or Button or TextBox or ComboBox or NumericUpDown or TextEditor or TabItem or TabStripItem or ProgressBar or SplitButton)
            {
                yield return (Control)visual;
                continue;
            }

            foreach (var child in visual.GetVisualChildren())
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>
    /// The part of <paramref name="leaf"/>'s ancestors that can show it, in <paramref name="root"/>'s
    /// space, and whether it is inside a scroll viewer, whose content may run past it.
    /// </summary>
    private static (Rect Area, bool Scrolls) VisibleArea(Control leaf, Visual root)
    {
        var area = new Rect(root.Bounds.Size);
        var scrolls = false;
        for (var ancestor = leaf.GetVisualParent(); ancestor is not null && ancestor != root; ancestor = ancestor.GetVisualParent())
        {
            scrolls |= ancestor is ScrollContentPresenter;
            if ((ancestor.ClipToBounds || ancestor is ScrollContentPresenter) && ancestor.TransformToVisual(root) is { } transform)
            {
                area = area.Intersect(new Rect(ancestor.Bounds.Size).TransformToAABB(transform));
            }
        }

        return (area, scrolls);
    }

    private static bool Nested(Visual a, Visual b) => a.IsVisualAncestorOf(b) || b.IsVisualAncestorOf(a);

    private static string Show(Rect r) => $"({r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0})";

    private static string Describe(Control c)
    {
        var what = c switch
        {
            TextBlock t => $"\"{Trim(t.Text ?? string.Join("", t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []))}\"",
            ContentControl { Content: string s } => $"\"{Trim(s)}\"",
            TextBox t => $"\"{Trim(t.PlaceholderText ?? t.Text ?? "")}\"",
            _ => "",
        };
        return $"{c.GetType().Name}{(c.Name is { Length: > 0 } name ? "#" + name : "")}{(what.Length > 0 ? " " + what : "")}";
    }

    private static string Trim(string s) => s.Length > 30 ? s[..30] + "…" : s;
}
