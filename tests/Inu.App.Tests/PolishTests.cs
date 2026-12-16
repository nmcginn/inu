using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Settings;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M36's fixes, each as the guarantee it makes, in both densities. VisualPolishTests holds every
/// view to the layout audits; these hold the particular things the roadmap named.
/// </summary>
public sealed class PolishTests(ServerFixture fixture)
{
    public static TheoryData<DensityPreference> Densities() => [DensityPreference.Compact, DensityPreference.Comfortable];

    private async Task<(MainWindow Window, MainWindowViewModel Vm, RequestTabViewModel Tab)> SentAsync(DensityPreference density, string path)
    {
        fixture.Server.RouteBytes(path, Encoding.UTF8.GetBytes("""{"id":42,"name":"Ada","tags":["math"]}"""), ("Content-Type", "application/json"));
        var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.Settings.Density = density;
        await vm.Settings.Saving;
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url(path);
        await tab.SendAsync();
        LayOut(window);
        return (window, vm, tab);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task The_editors_leave_a_gap_between_the_line_numbers_and_the_text(DensityPreference density)
    {
        var (window, vm, _) = await SentAsync(density, $"/polish-gutter-{density}");
        var editor = window.Named<TextEditor>("ResponseBody");
        var area = editor.TextArea;
        var numbers = area.LeftMargins.OfType<LineNumberMargin>().Single();
        var rule = area.LeftMargins.Last();

        var numbersRight = numbers.TranslatePoint(new Point(numbers.Bounds.Width, 0), area)!.Value.X;
        var ruleRight = rule.TranslatePoint(new Point(rule.Bounds.Width, 0), area)!.Value.X;
        var textLeft = area.TextView.TranslatePoint(default, area)!.Value.X;

        var gap = density == DensityPreference.Compact ? 4 : 6;
        Assert.True(textLeft - ruleRight >= gap, $"the text starts {textLeft - ruleRight:0.#} px after the rule");
        Assert.True(rule.TranslatePoint(default, area)!.Value.X - numbersRight >= gap, "the numbers touch the rule");
        await vm.DisposeAsync();
        window.Close();
    }

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task The_selected_body_view_is_shaded_as_a_selected_row_and_never_filled_like_Send(DensityPreference density)
    {
        var (window, vm, tab) = await SentAsync(density, $"/polish-toggle-{density}");
        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            vm.Settings.Theme = theme;
            await vm.Settings.Saving;
            LayOut(window);
            var send = Fill(window.Named<Button>("SendButton"));
            var selectedRow = ((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, "InuRowSelected")!).Color;

            Assert.True(tab.Response!.IsPretty);
            Assert.Equal(selectedRow, Fill(window.Named<Button>("PrettyButton")));
            Assert.NotEqual(send, Fill(window.Named<Button>("PrettyButton")));
            Assert.Equal(Colors.Transparent, Fill(window.Named<Button>("RawButton")));

            await tab.Response.ShowRawCommand.ExecuteAsync(null);
            LayOut(window);
            Assert.Equal(selectedRow, Fill(window.Named<Button>("RawButton")));
            Assert.Equal(Colors.Transparent, Fill(window.Named<Button>("PrettyButton")));
            await tab.Response.ShowPrettyCommand.ExecuteAsync(null);
        }

        // Joined, with one height: a toggle, not two buttons.
        var pretty = window.Named<Button>("PrettyButton");
        var raw = window.Named<Button>("RawButton");
        Assert.Equal(pretty.Bounds.Height, raw.Bounds.Height);
        Assert.Equal(pretty.Bounds.Right, raw.Bounds.Left, 0.5);
        await vm.DisposeAsync();
        window.Close();
    }

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task A_tabs_close_button_is_a_square_target_with_its_glyph_centred_and_no_fill_until_pointed_at(DensityPreference density)
    {
        var (window, vm, _) = await SentAsync(density, $"/polish-close-{density}");
        var close = window.Named<TabStrip>("Tabs").GetVisualDescendants().OfType<Button>().First(b => b.Name == "CloseTabButton");
        var size = density == DensityPreference.Compact ? 20 : 24;

        Assert.Equal(size, close.Bounds.Width, 0.5);
        Assert.Equal(size, close.Bounds.Height, 0.5);
        var glyph = close.GetVisualDescendants().OfType<TextBlock>().Single();
        var middle = glyph.TranslatePoint(new Point(glyph.Bounds.Width / 2, glyph.Bounds.Height / 2), close)!.Value;
        Assert.Equal(size / 2.0, middle.X, tolerance: 1);
        Assert.Equal(size / 2.0, middle.Y, tolerance: 1);
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)close.Background!).Color);
        await vm.DisposeAsync();
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_response_has_three_fifths_of_the_tab_a_GraphQL_request_three_fifths_and_a_dragged_split_is_kept()
    {
        var (window, vm, tab) = await SentAsync(DensityPreference.Compact, "/polish-split");
        var grid = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => v.IsEffectivelyVisible).Named<Grid>("TabGrid");
        double Request() => grid.RowDefinitions[2].ActualHeight;
        double Response() => grid.RowDefinitions[4].ActualHeight;

        Assert.Equal(2.0 / 3, Request() / Response(), tolerance: 0.02);

        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.GraphQL);
        LayOut(window);
        Assert.Equal(3.0 / 2, Request() / Response(), tolerance: 0.02);
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind != CollectionBodyKind.GraphQL);
        LayOut(window);
        Assert.Equal(2.0 / 3, Request() / Response(), tolerance: 0.02);

        // Once the person moves the splitter, the split is theirs.
        var splitter = window.GetVisualDescendants().OfType<GridSplitter>().Single(s => s.Name == "PaneSplitter" && s.IsEffectivelyVisible);
        grid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
        grid.RowDefinitions[4].Height = new GridLength(1, GridUnitType.Star);
        splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = new Vector(0, 40) });
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.GraphQL);
        LayOut(window);
        Assert.Equal(1, Request() / Response(), tolerance: 0.02);
        await vm.DisposeAsync();
        window.Close();
    }

    [AvaloniaTheory]
    [MemberData(nameof(Densities))]
    public async Task Every_list_pads_its_rows_alike(DensityPreference density)
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await GraphQLTabTests.StartedWithAsync(Services(), await GraphQLTabTests.ShopAsync(endpoint));
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        vm.Settings.Density = density;
        await vm.Settings.Saving;
        var tab = await GraphQLTabTests.OpenAsync(vm, "Users");
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.QueryProblems.Count > 0, because: "the query's problems");
        await tab.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count > 0, because: "the send in history");
        tab.Docs.IsOpen = true;
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        view.Named<TabItem>("BodyTab").IsSelected = true;
        await WaitUntilAsync(() => tab.Docs.Rows.Count > 0, because: "the docs' rows");
        LayOut(window);

        var padding = (Thickness)window.FindResource("InuListRowPadding")!;
        Assert.Equal(density == DensityPreference.Compact ? new Thickness(6, 3) : new Thickness(8, 6), padding);
        var rows = new Dictionary<string, Control?>
        {
            ["history"] = window.Named<ListBox>("HistoryList").ContainerFromIndex(0),
            ["docs"] = window.Named<ListBox>("DocsList").ContainerFromIndex(0),
            ["problems"] = window.Named<ItemsControl>("QueryProblemsList").GetVisualDescendants().OfType<Button>().FirstOrDefault(),
        };
        window.Named<TabItem>("CollectionsTab").IsSelected = true;
        LayOut(window);
        rows["collections"] = window.Named<ListBox>("CollectionList").ContainerFromIndex(0);

        foreach (var (list, row) in rows)
        {
            Assert.True(row is TemplatedControl, $"the {list} list has no row on screen");
            Assert.True(padding == ((TemplatedControl)row!).Padding, $"the {list} list pads its rows {((TemplatedControl)row).Padding}, not {padding}");
        }

        window.Close();
    }

    [AvaloniaFact]
    public async Task An_empty_list_says_what_goes_in_it()
    {
        var services = Services() with { CollectionPollInterval = TimeSpan.FromHours(1) };
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();

        // A plain tab with every header removed sends none, and says so.
        var plain = vm.SelectedTab!;
        var noHeaders = Visible(window, plain).Named<StackPanel>("NoHeaders");
        Assert.False(noHeaders.IsVisible);
        foreach (var header in plain.Headers.ToList())
        {
            plain.RemoveHeaderCommand.Execute(header);
        }

        LayOut(window);
        Assert.True(noHeaders.IsEffectivelyVisible);
        Assert.Equal("No headers: the request is sent with none. Add header adds one.", ShownText(noHeaders));

        // A collection request with no headers of its own, and none of its parameters.
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"));
        vm.Collections.SetExpanded(vm.Collections.Rows.Single(r => r.Name == "Forms"), true);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Health"));
        var health = vm.SelectedTab!;
        LayOut(window);
        var view = Visible(window, health);
        Assert.Empty(health.Headers);
        Assert.Equal("No headers of its own; those above are still sent. Add header adds one to its file.", ShownText(view.Named<StackPanel>("NoHeaders")));
        Assert.Empty(health.Params);
        view.Named<TabItem>("ParamsTab").IsSelected = true;
        LayOut(window);
        Assert.True(view.Named<TextBlock>("NoParams").IsEffectivelyVisible);
        health.AddParamCommand.Execute(null);
        Assert.False(view.Named<TextBlock>("NoParams").IsVisible);

        // A form with its fields removed.
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Log in"));
        var login = vm.SelectedTab!;
        Assert.True(login.ShowsFormBody);
        LayOut(window);
        Visible(window, login).Named<TabItem>("BodyTab").IsSelected = true;
        LayOut(window);
        var form = Visible(window, login).Named<TextBlock>("NoFormFields");
        Assert.False(form.IsVisible);
        foreach (var field in login.FormFields.ToList())
        {
            login.RemoveFormFieldCommand.Execute(field);
        }

        Assert.True(form.IsVisible);

        // Global variables, and OAuth 2.0 profiles once the one it starts with is removed.
        vm.OpenVariablesCommand.Execute(null);
        LayOut(window);
        Assert.Empty(vm.Variables!.Globals);
        Assert.True(window.Named<TextBlock>("NoGlobals").IsEffectivelyVisible);
        vm.Variables.AddGlobalCommand.Execute(null);
        Assert.False(window.Named<TextBlock>("NoGlobals").IsVisible);
        vm.Variables.CloseCommand.Execute(null);

        vm.OpenOAuth2ProfilesCommand.Execute(null);
        LayOut(window);
        var profiles = vm.OAuth2Profiles!;
        Assert.False(window.Named<TextBlock>("NoProfiles").IsVisible);
        profiles.RemoveProfileCommand.Execute(profiles.Profiles.Single());
        Assert.True(window.Named<TextBlock>("NoProfiles").IsVisible);
        profiles.CloseCommand.Execute(null);

        // A send that got no response: its Body and Headers say nothing came back.
        vm.NewTabCommand.Execute(null);
        var failed = vm.SelectedTab!;
        failed.Url = "http://127.0.0.1:1/refused";
        await failed.SendAsync();
        LayOut(window);
        var response = Visible(window, failed);
        Assert.True(response.Named<TextBlock>("NoResponseBody").IsEffectivelyVisible);
        response.GetVisualDescendants().OfType<ResponseView>().Single().GetVisualDescendants().OfType<TabItem>().Single(t => (string?)t.Header == "Headers").IsSelected = true;
        LayOut(window);
        Assert.True(response.Named<TextBlock>("NoResponseHeaders").IsEffectivelyVisible);

        // And one that did, with a body, says nothing of the kind.
        fixture.Server.RouteBytes("/polish-empty", "{}"u8.ToArray(), ("Content-Type", "application/json"));
        failed.Url = fixture.Server.Url("/polish-empty");
        await failed.SendAsync();
        LayOut(window);
        Assert.False(failed.Response!.HasNoResponse);
        Assert.False(Visible(window, failed).Named<TextBlock>("NoResponseHeaders").IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Tabs_stay_on_one_line_and_the_selected_one_is_scrolled_into_view()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        for (var i = 0; i < 19; i++)
        {
            vm.NewTabCommand.Execute(null);
            vm.SelectedTab!.Url = $"http://example.test/a-rather-long-path/{i}";
        }

        await SettleAsync(window);
        var strip = window.Named<TabStrip>("Tabs");
        var scroll = window.Named<ScrollViewer>("TabsScroll");
        var items = strip.GetVisualDescendants().OfType<TabStripItem>().ToList();
        Assert.Equal(20, items.Count);
        Assert.Single(items.Select(i => i.Bounds.Top).Distinct());
        Assert.True(scroll.Extent.Width > scroll.Viewport.Width, "twenty tabs fit in the strip");
        Assert.True(scroll.Bounds.Height < items[0].Bounds.Height * 1.5, $"the strip is {scroll.Bounds.Height:0} px high, for tabs {items[0].Bounds.Height:0} px high");

        foreach (var index in new[] { 19, 0, 10 })
        {
            vm.SelectedTab = vm.Tabs[index];
            await SettleAsync(window);
            var item = (Control)strip.ContainerFromIndex(index)!;
            var left = item.TranslatePoint(default, scroll)!.Value.X;
            Assert.True(left >= -0.5 && left + item.Bounds.Width <= scroll.Viewport.Width + 0.5, $"tab {index} is at {left:0}, outside the strip's {scroll.Viewport.Width:0} px");
        }

        // The mouse wheel over the strip scrolls it sideways, to the tabs out of view.
        var before = scroll.Offset.X;
        var over = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 2), window)!.Value;
        window.MouseWheel(over, new Vector(0, -3));
        await SettleAsync(window);
        Assert.True(scroll.Offset.X > before, $"the wheel left the strip at {scroll.Offset.X:0}, from {before:0}");

        window.Close();
    }

    [AvaloniaFact]
    public async Task In_a_short_window_Paste_curls_command_box_gives_way_and_its_buttons_stay_inside_the_window()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.OpenPasteCurlCommand.Execute(null);
        await SettleAsync(window);
        var text = window.Named<TextBox>("PasteCurlText");
        Assert.Equal(220, text.Bounds.Height, 0.5);

        var open = window.Named<Button>("PasteCurlOpen");
        double Bottom() => open.TranslatePoint(new Point(0, open.Bounds.Height), window)!.Value.Y;

        // At the window's minimum, whatever the fonts make of the panel, its buttons are in the window.
        window.Height = window.MinHeight;
        await SettleAsync(window);
        Assert.True(Bottom() <= window.Bounds.Height, $"Open in a tab ends at {Bottom():0}, past the window's {window.Bounds.Height:0}");

        // In a window shorter than the panel, the command box gives way, and only it does.
        window.MinHeight = 0;
        window.Height = 380;
        await SettleAsync(window);
        Assert.True(text.Bounds.Height < 220, "the command box didn't give way");
        Assert.True(text.Bounds.Height >= 72, $"the command box is {text.Bounds.Height:0} px");
        Assert.True(Bottom() <= window.Bounds.Height, $"Open in a tab ends at {Bottom():0}, past the window's {window.Bounds.Height:0}");

        window.Height = 760;
        await SettleAsync(window);
        Assert.Equal(220, text.Bounds.Height, 0.5);
        window.Close();
    }

    /// <summary>The background a button is drawn with, in its template.</summary>
    private static Color Fill(Button button)
    {
        var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        return presenter.Background is ISolidColorBrush brush ? brush.Color : Colors.Transparent;
    }

    private static RequestTabView Visible(Window window, RequestTabViewModel tab) =>
        window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));

    private static string ShownText(Panel panel) => string.Join(" ", panel.Children.OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));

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
