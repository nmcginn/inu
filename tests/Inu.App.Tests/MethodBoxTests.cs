using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M34's method box (decision 141): the standard methods in a list that can't be mistyped, a letter
/// choosing as a native list does, Custom… for any other HTTP token, and a method from a file,
/// history, or a pasted command shown and sent exactly as written, in a plain tab, a collection
/// tab, and New request alike.
/// </summary>
public sealed class MethodBoxTests(ServerFixture fixture)
{
    private static readonly string[] Listed = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"];

    private static async Task<(MainWindowViewModel Vm, MainWindow Window)> ShownAsync(AppServices? services = null)
    {
        var vm = new MainWindowViewModel(services ?? Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        Settle(window);
        return (vm, window);
    }

    /// <summary>Lets bindings and the tab's view catch up, as the next frame would.</summary>
    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The box on screen: every tab keeps its view, and only the selected one is visible.</summary>
    private static MethodBox Box(Window window, string name) =>
        window.GetVisualDescendants().OfType<MethodBox>().Single(b => b.Name == name && b.IsEffectivelyVisible);

    private static ComboBox List(MethodBox box) => box.Named<ComboBox>("MethodChoices");

    private static IEnumerable<string> Items(MethodBox box) => List(box).Items.Cast<MethodChoice>().Select(c => c.Display);

    private static string? Selected(MethodBox box) => (List(box).SelectedItem as MethodChoice)?.Method;

    /// <summary>The text the closed box shows: its selection, drawn with the list's own template.</summary>
    private static TextBlock Shown(MethodBox box) =>
        List(box).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("methodChoice"));

    private static Flyout CustomFlyout(MethodBox box) => (Flyout)FlyoutBase.GetAttachedFlyout(List(box))!;

    private static StackPanel CustomPanel(MethodBox box) => (StackPanel)CustomFlyout(box).Content!;

    /// <summary>Chooses Custom… as a click in the open list does, and waits for its field to have the keyboard.</summary>
    private static async Task<TextBox> OpenCustomAsync(MethodBox box)
    {
        List(box).SelectedItem = MethodChoice.CustomEntry;
        var field = CustomPanel(box).Named<TextBox>("CustomMethodText");
        await WaitUntilAsync(() => CustomFlyout(box).IsOpen && field.IsFocused, because: "the custom field to open with the keyboard in it");
        return field;
    }

    /// <summary>A key pressed where the control is: the flyout's own top level, or the window's.</summary>
    private static void Press(Control control, PhysicalKey key) => TopLevel.GetTopLevel(control)!.KeyPressQwerty(key, RawInputModifiers.None);

    private static string Echoed(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    [AvaloniaFact]
    public async Task The_box_lists_the_standard_methods_then_Custom_and_cannot_be_typed_in()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var box = Box(window, "MethodBox");

        Assert.False(List(box).IsEditable);
        Assert.Equal([.. Listed, "Custom…"], Items(box));
        Assert.Equal("GET", Selected(box));
        Assert.Equal("GET", Shown(box).Text);

        // Open, each method in its colour and Custom… in the window's own text.
        vm.SelectedTab!.Method = "PURGE";
        List(box).IsDropDownOpen = true;
        Settle(window);
        var drawn = List(box).GetLogicalDescendants().OfType<ComboBoxItem>()
            .Select(i => i.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("methodChoice"))).ToList();
        Assert.Equal([.. Listed, "PURGE", "Custom…"], drawn.Select(t => t.Text));
        Assert.Equal(Colour("InuMethodDelete", ThemeVariant.Light), ((ISolidColorBrush)drawn[4].Foreground!).Color);
        Assert.Equal(Colour("InuMethodOther", ThemeVariant.Light), ((ISolidColorBrush)drawn[9].Foreground!).Color);
        Assert.Equal(FontWeight.Normal, drawn[^1].FontWeight);
        Frames.Keep(window.CaptureRenderedFrame(), "method-box-list");
        List(box).IsDropDownOpen = false;
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("D", "DELETE")]
    [InlineData("p", "POST")]
    [InlineData("PA", "PATCH")]
    [InlineData("o", "OPTIONS")]
    [InlineData("h", "HEAD")]
    [InlineData("C", "CONNECT")]
    [InlineData("T", "TRACE")]
    [InlineData("Z", "GET")]
    public async Task Typing_in_the_closed_box_chooses_the_first_method_that_starts_with_what_was_typed(string typed, string chosen)
    {
        // As a native list does: letters typed together narrow the choice (PA is PATCH, not POST),
        // in either case, and a letter nothing starts with changes nothing.
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var box = Box(window, "MethodBox");
        Assert.True(List(box).Focus());

        window.KeyTextInput(typed);
        Settle(window);

        Assert.Equal(chosen, vm.SelectedTab!.Method);
        Assert.Equal(chosen, Shown(box).Text);
        Assert.False(List(box).IsDropDownOpen);
        Assert.False(CustomFlyout(box).IsOpen);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Typing_Cu_in_the_closed_box_chooses_Custom_and_opens_its_field()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var box = Box(window, "MethodBox");
        Assert.True(List(box).Focus());

        window.KeyTextInput("Cu");
        var field = CustomPanel(box).Named<TextBox>("CustomMethodText");
        await WaitUntilAsync(() => CustomFlyout(box).IsOpen && field.IsFocused, because: "the custom field to open with the keyboard in it");

        Assert.Equal("GET", vm.SelectedTab!.Method);
        Press(field, PhysicalKey.Escape);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Escape to close the field");
        Assert.Equal("GET", Selected(box));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Custom_takes_only_an_HTTP_token_says_why_it_refuses_the_rest_and_sends_the_method_exactly_as_typed()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        var box = Box(window, "MethodBox");
        var field = await OpenCustomAsync(box);
        var panel = CustomPanel(box);
        Assert.Equal("", field.Text);
        Frames.Keep(window.CaptureRenderedFrame(), "method-box-custom-empty");

        field.Text = "PUR GE";
        Settle(window);
        Assert.True(panel.Named<TextBlock>("CustomMethodProblem").IsEffectivelyVisible);
        Assert.Equal(
            "A method can't contain a space. Use only letters, digits, and !#$%&'*+-.^_`|~ (an HTTP token, RFC 9110).",
            panel.Named<TextBlock>("CustomMethodProblem").Text);
        Assert.False(panel.Named<Button>("CustomMethodUse").IsEffectivelyEnabled);
        Frames.Keep(window.CaptureRenderedFrame(), "method-box-custom-refused");

        // Enter on a refused method does nothing: the field stays open with what was typed.
        Press(field, PhysicalKey.Enter);
        Settle(window);
        Assert.True(CustomFlyout(box).IsOpen);
        Assert.Equal("GET", tab.Method);

        field.Text = "PURGE";
        Settle(window);
        Assert.False(panel.Named<TextBlock>("CustomMethodProblem").IsEffectivelyVisible);
        Press(field, PhysicalKey.Enter);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Enter to use the method");

        Assert.Equal("PURGE", tab.Method);
        Assert.Equal([.. Listed, "PURGE", "Custom…"], Items(box));
        Assert.Equal("PURGE", Selected(box));
        Assert.Equal("PURGE", Shown(box).Text);
        Assert.True(List(box).IsFocused);
        await tab.SendAsync();
        Assert.StartsWith("PURGE /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);

        // Lower case is the user's to choose: sent as typed, with a word on what that means.
        field = await OpenCustomAsync(box);
        Assert.Equal("PURGE", field.Text);
        Assert.Equal("PURGE", field.SelectedText);
        field.Text = "get";
        Settle(window);
        Assert.Equal(
            "Sent as written: methods are case-sensitive, so a server may not read get as GET.",
            panel.Named<TextBlock>("CustomMethodNote").Text);
        Assert.True(panel.Named<TextBlock>("CustomMethodNote").IsEffectivelyVisible);
        Frames.Keep(window.CaptureRenderedFrame(), "method-box-custom-note");
        panel.Named<Button>("CustomMethodUse").Command!.Execute(null);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Use to use the method");

        // The newest custom method takes the last one's place.
        Assert.Equal("get", tab.Method);
        Assert.Equal([.. Listed, "get", "Custom…"], Items(box));
        await tab.SendAsync();
        Assert.StartsWith("get /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Escape_Cancel_or_a_click_outside_the_custom_field_keeps_the_method_as_it_was()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var tab = vm.SelectedTab!;
        tab.Method = "DELETE";
        Settle(window);
        var box = Box(window, "MethodBox");

        var field = await OpenCustomAsync(box);
        field.Text = "PROPFIND";
        Press(field, PhysicalKey.Escape);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Escape to close the field");
        Assert.Equal("DELETE", tab.Method);
        Assert.Equal("DELETE", Selected(box));
        Assert.Equal([.. Listed, "Custom…"], Items(box));
        Assert.True(List(box).IsFocused);

        field = await OpenCustomAsync(box);
        field.Text = "PROPFIND";
        CustomPanel(box).Named<Button>("CustomMethodCancel").Command!.Execute(null);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Cancel to close the field");
        Assert.Equal("DELETE", tab.Method);
        Assert.Equal("DELETE", Selected(box));

        // A click elsewhere closes a flyout without a word to the box.
        field = await OpenCustomAsync(box);
        field.Text = "PROPFIND";
        CustomFlyout(box).Hide();
        Settle(window);
        Assert.Equal("DELETE", tab.Method);
        Assert.Equal("DELETE", Selected(box));
        Assert.Equal("DELETE", Shown(box).Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_custom_method_stays_in_the_list_after_another_is_chosen_so_it_can_be_chosen_again()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.Method = "PURGE";
        Settle(window);
        var box = Box(window, "MethodBox");
        var list = List(box);

        list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == "POST");
        Assert.Equal("POST", tab.Method);
        Assert.Equal([.. Listed, "PURGE", "Custom…"], Items(box));

        list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == "PURGE");
        Assert.Equal("PURGE", tab.Method);
        Assert.False(CustomFlyout(box).IsOpen);
        await tab.SendAsync();
        Assert.StartsWith("PURGE /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TRACE_and_CONNECT_chosen_from_the_list_go_out_as_written()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var box = Box(window, "MethodBox");
        var list = List(box);

        foreach (var method in new[] { "TRACE", "CONNECT" })
        {
            // Kestrel turns both away before /echo; a raw server records what arrived.
            await using var server = RawServer.Responding("HTTP/1.1 204 No Content\r\n\r\n");
            var tab = vm.SelectedTab!;
            tab.Url = server.Url("/where?x=1");
            list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == method);

            await tab.SendAsync();

            Assert.Equal(StatusKind.Success, tab.Response!.Kind);
            Assert.StartsWith($"{method} /where?x=1 HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\n", server.SingleHead, StringComparison.Ordinal);
        }

        window.Close();
    }

    [AvaloniaFact]
    public async Task Lower_case_get_and_PURGE_from_history_are_their_own_items_and_are_sent_again_as_written()
    {
        var services = Services();
        foreach (var method in new[] { "get", "PURGE" })
        {
            var request = new RequestSpec(method, fixture.Server.Url("/echo"), [new("Host", $"127.0.0.1:{fixture.Server.HttpPort}")]);
            var result = await services.Engine.SendAsync(request, SendOptions.Default, Token);
            Assert.True(result.Succeeded, result.ErrorMessage);
            await Store(services).SaveAsync(new HistoryRecord { Request = request, Options = SendOptions.Default, Result = result, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli }, Token);
        }

        var (vm, window) = await ShownAsync(services);
        await using var _ = vm;
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "both entries");

        foreach (var method in new[] { "get", "PURGE" })
        {
            await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items.Single(i => i.Method == method));
            Settle(window);
            var tab = vm.SelectedTab!;
            var box = Box(window, "MethodBox");

            Assert.Equal(method, tab.Method);
            Assert.Equal(method, Selected(box));
            Assert.Equal([.. Listed, method, "Custom…"], Items(box));
            Assert.Equal(method, Shown(box).Text);
            await tab.SendAsync();
            Assert.StartsWith($"{method} /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);
        }

        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("-X PURGE", "PURGE")]
    [InlineData("-X get", "get")]
    [InlineData("--request M-SEARCH", "M-SEARCH")]
    public async Task A_pasted_curl_command_s_method_is_shown_and_sent_as_written(string flag, string method)
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        vm.OpenPasteCurlCommand.Execute(null);
        vm.PasteCurl!.Text = $"curl {flag} '{fixture.Server.Url("/echo")}'";
        await vm.PasteCurl.OpenCommand.ExecuteAsync(null);
        Settle(window);
        var tab = vm.SelectedTab!;
        var box = Box(window, "MethodBox");

        Assert.Equal(method, tab.Method);
        Assert.Equal(method, Selected(box));
        Assert.Equal(method, Shown(box).Text);
        await tab.SendAsync();
        Assert.StartsWith($"{method} /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_collection_request_s_method_off_the_list_is_shown_as_its_own_item_sent_as_written_and_saved_back_unchanged()
    {
        var url = fixture.Server.Url("/echo");
        var root = NewDirectory();
        Directory.CreateDirectory(root);
        var files = new Dictionary<string, string>
        {
            ["opencollection.yml"] = "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n",
            ["lower.yml"] = $"info:\n  name: Lower\n  type: http\n  seq: 1\n\nhttp:\n  method: get\n  url: {url}\n",
            ["purge.yml"] = $"info:\n  name: Purge\n  type: http\n  seq: 2\n\nhttp:\n  method: PURGE\n  url: {url}\n",
            ["listed.yml"] = $"info:\n  name: Listed\n  type: http\n  seq: 3\n\nhttp:\n  method: DELETE\n  url: {url}\n",
        };
        foreach (var (path, text) in files)
        {
            await File.WriteAllTextAsync(Path.Join(root, path), text, Token);
        }

        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        await vm.Collections.OpenAsync(root);
        Assert.Null(vm.Collections.Error);

        foreach (var (name, file, method) in new[] { ("Lower", "lower.yml", "get"), ("Purge", "purge.yml", "PURGE") })
        {
            await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
            Settle(window);
            var tab = vm.SelectedTab!;
            var box = Box(window, "MethodBox");
            var list = List(box);
            Assert.Equal(method, tab.Method);
            Assert.Equal(method, Selected(box));
            Assert.Equal([.. Listed, method, "Custom…"], Items(box));
            Assert.False(tab.HasUnsavedChanges);

            // Away and back through the list is no edit at all.
            list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == "POST");
            Settle(window);
            Assert.True(tab.HasUnsavedChanges);
            list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == method);
            Settle(window);
            Assert.False(tab.HasUnsavedChanges);

            await tab.SendAsync();
            Assert.StartsWith($"{method} /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);

            // Saved with another edit, the method is written back exactly as the file had it.
            tab.Url = url + "/saved";
            Settle(window);
            await tab.SaveCommand.ExecuteAsync(null);
            Assert.Null(tab.SaveError);
            Assert.Equal(files[file].Replace(url + "\n", url + "/saved\n", StringComparison.Ordinal), await File.ReadAllTextAsync(Path.Join(root, file), Token));
        }

        // A listed method in a file selects its own item, with nothing added.
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Listed"));
        Settle(window);
        Assert.Equal("DELETE", Selected(Box(window, "MethodBox")));
        Assert.Equal([.. Listed, "Custom…"], Items(Box(window, "MethodBox")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Bruno_s_custom_method_in_a_bru_file_is_shown_as_Bruno_sends_it_and_saved_back_in_the_file_s_own_case()
    {
        var root = NewDirectory();
        CopyDirectory(Path.Combine(CollectionTests.Fixtures, "bru-hand-edited"), root);
        var file = Path.Join(root, "custom-method.bru");
        var before = await File.ReadAllBytesAsync(file, Token);
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        await vm.Collections.OpenAsync(root);
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder && !r.IsExpanded).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Purge cache"));
        Settle(window);
        var tab = vm.SelectedTab!;
        var box = Box(window, "MethodBox");

        // `http { method: purge }`: Bruno reads it upper-cased (decision 118), and so does INU.
        Assert.Equal("PURGE", tab.Method);
        Assert.Equal("PURGE", Selected(box));
        Assert.Equal("PURGE", Shown(box).Text);
        Assert.False(tab.HasUnsavedChanges);
        var list = List(box);
        list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == "GET");
        list.SelectedItem = list.Items.Cast<MethodChoice>().Single(c => c.Method == "PURGE");
        Settle(window);
        Assert.False(tab.HasUnsavedChanges);
        Assert.Equal(before, await File.ReadAllBytesAsync(file, Token));
        window.Close();
    }

    [AvaloniaFact]
    public async Task New_request_uses_the_same_box_and_writes_a_custom_method_as_typed()
    {
        var url = fixture.Server.Url("/echo");
        var root = NewDirectory();
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n", Token);
        await File.WriteAllTextAsync(Path.Join(root, "one.yml"), $"info:\n  name: One\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}\n", Token);
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        await vm.Collections.OpenAsync(root);

        vm.NewRequestCommand.Execute(vm.Collections.Rows.Single(r => r.Name == "One"));
        Settle(window);
        var panel = vm.RequestFile!;
        var box = Box(window, "RequestFileMethod");
        Assert.False(List(box).IsEditable);
        Assert.Equal([.. Listed, "Custom…"], Items(box));
        Assert.Equal("GET", Selected(box));

        // GraphQL makes it POST, and the box follows.
        panel.IsGraphQL = true;
        Settle(window);
        Assert.Equal("POST", Selected(box));
        panel.IsGraphQL = false;
        Settle(window);
        Assert.Equal("GET", Selected(box));

        // Escape in the field closes the field, not the panel under it.
        var field = await OpenCustomAsync(box);
        Press(field, PhysicalKey.Escape);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Escape to close the field");
        Assert.Same(panel, vm.RequestFile);
        Assert.Equal("GET", panel.Method);

        field = await OpenCustomAsync(box);
        field.Text = "PropFind";
        Press(field, PhysicalKey.Enter);
        await WaitUntilAsync(() => !CustomFlyout(box).IsOpen, because: "Enter to use the method");
        Assert.Equal("PropFind", panel.Method);
        Assert.Equal("PropFind", Shown(box).Text);
        Frames.Keep(window.CaptureRenderedFrame(), "method-box-new-request");
        panel.Url = url;
        panel.Name = "Find";
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Null(panel.Error);
        Assert.Contains("http:\n  method: PropFind\n", await File.ReadAllTextAsync(Path.Join(root, "Find.yml"), Token), StringComparison.Ordinal);
        var tab = vm.SelectedTab!;
        Assert.Equal("PropFind", tab.Method);

        // The new tab's view is built by the window's next layout, as for every step above.
        Settle(window);
        Assert.Equal("PropFind", Selected(Box(window, "MethodBox")));
        await tab.SendAsync();
        Assert.StartsWith("PropFind /echo HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_method_is_drawn_centred_in_the_box_in_its_colour_in_both_themes()
    {
        var root = NewDirectory();
        CopyDirectory(Path.Combine(CollectionTests.Fixtures, "orders-api"), root);
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        await vm.Collections.OpenAsync(root);

        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            vm.Settings.Theme = variant == ThemeVariant.Dark ? ThemePreference.Dark : ThemePreference.Light;
            vm.NewTabCommand.Execute(null);
            var plain = vm.SelectedTab!;
            foreach (var (method, key) in new[] { ("GET", "InuMethodGet"), ("POST", "InuMethodPost"), ("PUT", "InuMethodPut"), ("PATCH", "InuMethodPatch"), ("DELETE", "InuMethodDelete"), ("PURGE", "InuMethodOther"), ("get", "InuMethodGet") })
            {
                vm.SelectedTab = plain;
                plain.Method = method;
                Settle(window);
                AssertCentredInColour(window, Box(window, "MethodBox"), Colour(key, variant), $"{method} in {variant}");
            }

            Frames.Keep(window.CaptureRenderedFrame(), $"method-box-{(variant == ThemeVariant.Dark ? "dark" : "light")}");

            // A collection tab, and New request over the window.
            foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder && !r.IsExpanded).ToList())
            {
                vm.Collections.SetExpanded(folder, true);
            }

            await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.First(r => r.Kind == CollectionRowKind.Request));
            Settle(window);
            var collectionTab = vm.SelectedTab!;
            AssertCentredInColour(window, Box(window, "MethodBox"), Colour(Tint.MethodKey(collectionTab.Method), variant), $"a collection tab in {variant}");

            vm.NewRequestCommand.Execute(vm.Collections.Rows.First(r => r.Kind == CollectionRowKind.Request));
            Settle(window);
            vm.RequestFile!.Method = "DELETE";
            Settle(window);
            AssertCentredInColour(window, Box(window, "RequestFileMethod"), Colour("InuMethodDelete", variant), $"New request in {variant}");
            Frames.Keep(window.CaptureRenderedFrame(), $"method-box-new-request-{(variant == ThemeVariant.Dark ? "dark" : "light")}");
            vm.RequestFile.CloseCommand.Execute(null);
            Settle(window);
        }

        window.Close();
    }

    [AvaloniaFact]
    public async Task Choosing_a_method_never_rewrites_one_that_came_in_whatever_it_is()
    {
        var (vm, window) = await ShownAsync();
        await using var _ = vm;
        var tab = vm.SelectedTab!;
        var box = Box(window, "MethodBox");

        // Whatever the tab holds is shown as it is, even what can't be sent; the send says why.
        foreach (var method in new[] { "Get", "WS", "GE T", "GET" })
        {
            tab.Method = method;
            Settle(window);
            Assert.Equal(method, tab.Method);
            Assert.Equal(method, Selected(box));
            Assert.Equal(method, Shown(box).Text);
        }

        // Typing in the closed box after that still chooses from the list.
        List(box).Focus();
        window.KeyTextInput("H");
        Settle(window);
        Assert.Equal("HEAD", tab.Method);
        window.Close();
    }

    private static void AssertCentredInColour(MainWindow window, MethodBox box, Color colour, string what)
    {
        window.UpdateLayout();
        var list = List(box);
        var text = Shown(box);
        Assert.Equal(colour, ((ISolidColorBrush)text.Foreground!).Color);

        // The text's line, centred in the box as laid out.
        var textMiddle = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), window)!.Value.Y;
        var boxTop = list.TranslatePoint(default, window)!.Value;
        var boxMiddle = boxTop.Y + (list.Bounds.Height / 2);
        Assert.True(Math.Abs(textMiddle - boxMiddle) <= 1, $"{what}: the text's middle is at {textMiddle:0.0}, the box's at {boxMiddle:0.0}");

        // And as drawn: the method's ink, wherever the frame differs from the box's own surface
        // beside the text, sits in the box's middle. A method's capitals have no descenders, so
        // their ink is what a reader sees centred. The box's border rows are left out.
        using var frame = window.CaptureRenderedFrame()!;
        var textLeft = (int)text.TranslatePoint(default, window)!.Value.X;
        var surface = Pixel(frame, textLeft - 3, (int)boxMiddle);
        var inked = new List<int>();
        for (var y = (int)boxTop.Y + 2; y < (int)(boxTop.Y + list.Bounds.Height) - 2; y++)
        {
            for (var x = textLeft; x < textLeft + (int)text.Bounds.Width; x++)
            {
                if (!Near(Pixel(frame, x, y), surface))
                {
                    inked.Add(y);
                    break;
                }
            }
        }

        Assert.True(inked.Count > 0, $"{what}: no ink in the box");
        var inkMiddle = (inked[0] + inked[^1] + 1) / 2.0;
        Frames.Measured($"method box, {what}: ink {inked[0]}–{inked[^1]} (middle {inkMiddle:0.0}), box {boxTop.Y:0}–{boxTop.Y + list.Bounds.Height:0} (middle {boxMiddle:0.0})");
        // Capitals centre to the pixel; a descender (get's g) takes the ink lower, as it should.
        var tolerance = text.Text!.AsSpan().IndexOfAny("gjpqy") < 0 ? 0.5 : 2;
        Assert.True(Math.Abs(inkMiddle - boxMiddle) <= tolerance, $"{what}: the method's ink is centred at {inkMiddle:0.0}, the box at {boxMiddle:0.0}");
    }

    private static bool Near(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 60;

    private static Color Colour(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value), $"no {key} in {variant}");
        return ((ISolidColorBrush)value!).Color;
    }

    private static Color Pixel(WriteableBitmap frame, int x, int y)
    {
        using var buffer = frame.Lock();
        var value = Marshal.ReadInt32(buffer.Address, (y * buffer.RowBytes) + (x * 4));
        byte Byte(int shift) => (byte)((value >> shift) & 0xFF);
        return buffer.Format == PixelFormat.Rgba8888
            ? Color.FromArgb(Byte(24), Byte(0), Byte(8), Byte(16))
            : Color.FromArgb(Byte(24), Byte(16), Byte(8), Byte(0));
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
}

/// <summary>The box's list without a window: what <see cref="MethodBox"/> shows and raises.</summary>
public sealed class MethodChoicesTests
{
    [Fact]
    public void Showing_a_method_raises_nothing_and_choosing_one_raises_it_once()
    {
        var choices = new MethodChoicesViewModel();
        var chosen = new List<string>();
        choices.MethodChosen += (_, m) => chosen.Add(m);

        choices.Show("PURGE");
        choices.Show("GET");
        Assert.Empty(chosen);

        choices.Selected = choices.Choices.Single(c => c.Method == "PUT");
        Assert.Equal(["PUT"], chosen);
        Assert.Equal("PUT", choices.Method);
    }

    [Fact]
    public void Custom_opens_the_field_with_the_box_s_own_method_and_commits_only_a_token()
    {
        var choices = new MethodChoicesViewModel();
        var opened = 0;
        choices.CustomRequested += (_, _) => opened++;
        choices.Show("PURGE");

        choices.Selected = MethodChoice.CustomEntry;
        Assert.Equal(1, opened);
        Assert.True(choices.IsCustomOpen);
        Assert.Equal("PURGE", choices.CustomText);

        choices.CustomText = "";
        Assert.Null(choices.CustomProblem);
        Assert.False(choices.CommitCustomCommand.CanExecute(null));
        choices.CustomText = "BAN/ALL";
        Assert.Equal("A method can't contain '/'. Use only letters, digits, and !#$%&'*+-.^_`|~ (an HTTP token, RFC 9110).", choices.CustomProblem);
        Assert.False(choices.CommitCustomCommand.CanExecute(null));
        choices.CommitCustomCommand.Execute(null);
        Assert.True(choices.IsCustomOpen);
        Assert.Equal("PURGE", choices.Method);

        choices.CustomText = "BAN";
        choices.CommitCustomCommand.Execute(null);
        Assert.False(choices.IsCustomOpen);
        Assert.Equal("BAN", choices.Method);
        Assert.Equal("BAN", choices.Selected?.Method);
        Assert.Equal(["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT", "BAN", "Custom…"], choices.Choices.Select(c => c.Display));
    }

    [Fact]
    public void A_standard_method_opens_an_empty_field_and_cancel_goes_back_to_it()
    {
        var choices = new MethodChoicesViewModel();
        choices.Show("PATCH");

        choices.Selected = MethodChoice.CustomEntry;
        Assert.Equal("", choices.CustomText);
        choices.CustomText = "X";
        choices.CancelCustomCommand.Execute(null);

        Assert.False(choices.IsCustomOpen);
        Assert.Equal("PATCH", choices.Selected?.Method);
        Assert.Equal("PATCH", choices.Method);
    }

    [Fact]
    public void Nothing_is_selected_for_no_method_at_all()
    {
        var choices = new MethodChoicesViewModel();
        choices.Show("");
        Assert.Null(choices.Selected);
        choices.Show(null);
        Assert.Null(choices.Selected);
        Assert.Equal(10, choices.Choices.Count);
    }
}
