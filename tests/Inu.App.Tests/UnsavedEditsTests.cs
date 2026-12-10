using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M27 (decision 124): closing a collection tab whose file doesn't have its edits, or quitting INU
/// with any open, asks first, in a panel over the window: Save, Don't save, Cancel, or Save all
/// when quitting with several. History tabs, and collection tabs with nothing to save, close as
/// they always have. A save that's refused keeps the tab, and INU, open.
/// </summary>
public sealed class UnsavedEditsTests(ServerFixture fixture)
{
    private const string Request = "info:\n  name: Get user\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: URL/users/42\n  headers:\n    - name: X-Team\n      value: payments\n  auth: inherit\n\nsettings:\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n";

    /// <summary>A collection named <paramref name="name"/> with one request, get-user.yml.</summary>
    private async Task<string> WriteCollectionAsync(string name)
    {
        var root = NewDirectory();
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), $"opencollection: 1.0.0\n\ninfo:\n  name: {name}\n", Token);
        await File.WriteAllTextAsync(Path.Join(root, "get-user.yml"), Request.Replace("URL", fixture.Server.Url("/echo"), StringComparison.Ordinal), Token);
        return root;
    }

    private static string FileOf(string root) => Path.Join(root, "get-user.yml");

    private static async Task<MainWindowViewModel> StartedAsync(params string[] roots)
    {
        var vm = new MainWindowViewModel(Services() with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        foreach (var root in roots)
        {
            await vm.Collections.OpenAsync(root, save: false);
            Assert.Null(vm.Collections.Error);
        }

        return vm;
    }

    /// <summary>Opens the collection at <paramref name="root"/>'s request in a tab of its own.</summary>
    private static async Task<RequestTabViewModel> OpenAsync(MainWindowViewModel vm, string root)
    {
        vm.NewTabCommand.Execute(null);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Item.Path == FileOf(root)));
        var tab = vm.SelectedTab!;
        Assert.True(tab.IsCollectionRequest);
        return tab;
    }

    /// <summary>An edit the file doesn't have: its header's value.</summary>
    private static void Edit(RequestTabViewModel tab, string value = "edited")
    {
        tab.Headers.Single(h => h.Name == "X-Team").Value = value;
        Dispatcher.UIThread.RunJobs();
        Assert.True(tab.HasUnsavedChanges);
    }

    /// <summary>What Save writes for <see cref="Edit"/>: the one value changed, in place.</summary>
    private static byte[] Edited(byte[] original, string value = "edited") =>
        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Replace("value: payments", $"value: {value}", StringComparison.Ordinal));

    /// <summary>Starts closing <paramref name="tab"/> and waits for the panel to ask, or for the close to finish without asking.</summary>
    private static async Task<Task> StartClosingAsync(MainWindowViewModel vm, RequestTabViewModel tab)
    {
        var closing = vm.CloseTabCommand.ExecuteAsync(tab);
        await WaitUntilAsync(() => vm.UnsavedEdits is not null || closing.IsCompleted, because: "closing the tab to ask, or finish");
        return closing;
    }

    /// <summary>The panel is on screen, with the keyboard on Save.</summary>
    private static bool SaveHasTheKeyboard(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "UnsavedEditsSave" && b.IsKeyboardFocusWithin);

    [AvaloniaFact]
    public async Task A_clean_collection_tab_and_an_edited_history_tab_close_without_asking()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var clean = await OpenAsync(vm, root);
        // Accepting invalid certificates is the tab's own, and never saved: nothing to lose.
        clean.AllowInvalidCertificates = true;

        await (await StartClosingAsync(vm, clean));
        Assert.DoesNotContain(clean, vm.Tabs);
        Assert.Null(vm.UnsavedEdits);

        vm.NewTabCommand.Execute(null);
        var history = vm.SelectedTab!;
        history.Url = fixture.Server.Url("/echo");
        await history.SendAsync();
        history.Url += "/edited";
        history.Body.Text = "typed";
        await vm.CloseTabCommand.ExecuteAsync(history);
        Assert.DoesNotContain(history, vm.Tabs);
        Assert.Null(vm.UnsavedEdits);
    }

    [AvaloniaFact]
    public async Task Cancel_keeps_the_tab_open_with_its_edits_and_the_file_as_it_was()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        var original = await File.ReadAllBytesAsync(FileOf(root), Token);
        Edit(tab);
        vm.NewTabCommand.Execute(null);

        var closing = await StartClosingAsync(vm, tab);

        var panel = vm.UnsavedEdits!;
        Assert.True(vm.IsPanelOpen);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("Save your edits to Get user?", panel.Heading);
        Assert.Contains("get-user.yml doesn't have yet", panel.Message, StringComparison.Ordinal);
        Assert.Equal("Save", panel.SaveLabel);
        panel.CancelCommand.Execute(null);
        await closing;

        Assert.Null(vm.UnsavedEdits);
        Assert.Contains(tab, vm.Tabs);
        Assert.Equal("edited", tab.Headers.Single(h => h.Name == "X-Team").Value);
        Assert.Equal(original, await File.ReadAllBytesAsync(FileOf(root), Token));
    }

    [AvaloniaFact]
    public async Task Save_writes_the_edits_into_the_file_and_closes_the_tab()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        var original = await File.ReadAllBytesAsync(FileOf(root), Token);
        Edit(tab);

        var closing = await StartClosingAsync(vm, tab);
        vm.UnsavedEdits!.SaveCommand.Execute(null);
        await closing;

        Assert.Null(vm.UnsavedEdits);
        Assert.DoesNotContain(tab, vm.Tabs);
        Assert.Equal(Edited(original), await File.ReadAllBytesAsync(FileOf(root), Token));
    }

    [AvaloniaFact]
    public async Task Don_t_save_closes_the_tab_and_leaves_the_file_byte_for_byte()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        var original = await File.ReadAllBytesAsync(FileOf(root), Token);
        Edit(tab);

        var closing = await StartClosingAsync(vm, tab);
        vm.UnsavedEdits!.DontSaveCommand.Execute(null);
        await closing;

        Assert.Null(vm.UnsavedEdits);
        Assert.DoesNotContain(tab, vm.Tabs);
        Assert.Equal(original, await File.ReadAllBytesAsync(FileOf(root), Token));
    }

    [AvaloniaFact]
    public async Task An_edit_typed_just_before_closing_is_asked_about_though_the_dot_hasn_t_caught_up()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        Dispatcher.UIThread.RunJobs();
        Assert.False(tab.HasUnsavedChanges);

        // No RunJobs: the dot's check, which waits for the typing to finish, hasn't run.
        tab.Headers.Single(h => h.Name == "X-Team").Value = "typed";
        Assert.False(tab.HasUnsavedChanges);
        var closing = await StartClosingAsync(vm, tab);

        Assert.NotNull(vm.UnsavedEdits);
        vm.UnsavedEdits!.CancelCommand.Execute(null);
        await closing;
        Assert.Contains(tab, vm.Tabs);
    }

    [AvaloniaFact]
    public async Task A_save_refused_because_the_file_changed_outside_INU_keeps_the_tab_open_with_its_edits_and_the_notice()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        Edit(tab);
        var closing = await StartClosingAsync(vm, tab);
        var outside = (await File.ReadAllTextAsync(FileOf(root), Token)).Replace("users/42", "users/43", StringComparison.Ordinal);
        await File.WriteAllTextAsync(FileOf(root), outside, Token);

        vm.UnsavedEdits!.SaveCommand.Execute(null);
        await closing;

        Assert.Null(vm.UnsavedEdits);
        Assert.Contains(tab, vm.Tabs);
        Assert.Same(tab, vm.SelectedTab);
        Assert.NotNull(tab.SaveError);
        Assert.True(tab.OffersReload, "decision 96's notice offers to reload, or keep the edits");
        Assert.Equal("edited", tab.Headers.Single(h => h.Name == "X-Team").Value);
        Assert.Equal(outside, await File.ReadAllTextAsync(FileOf(root), Token));
    }

    [AvaloniaFact]
    public async Task Quitting_with_two_edited_tabs_in_different_collections_asks_once_and_Save_all_writes_both()
    {
        var shop = await WriteCollectionAsync("Shop");
        var billing = await WriteCollectionAsync("Billing");
        await using var vm = await StartedAsync(shop, billing);
        var first = await OpenAsync(vm, shop);
        var second = await OpenAsync(vm, billing);
        var originals = (await File.ReadAllBytesAsync(FileOf(shop), Token), await File.ReadAllBytesAsync(FileOf(billing), Token));
        Edit(first, "one");
        Edit(second, "two");

        var quitting = vm.ConfirmQuitAsync();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "quitting to ask");
        var panel = vm.UnsavedEdits!;
        Assert.True(panel.IsQuitting);
        Assert.Equal("Save all", panel.SaveLabel);
        Assert.Equal(["Shop › get-user.yml", "Billing › get-user.yml"], panel.Tabs.Select(t => t.Where));
        // A second request to quit, while asking, doesn't ask again.
        Assert.False(await vm.ConfirmQuitAsync());

        panel.SaveCommand.Execute(null);
        Assert.True(await quitting);

        Assert.True(vm.QuitConfirmed);
        Assert.Equal(Edited(originals.Item1, "one"), await File.ReadAllBytesAsync(FileOf(shop), Token));
        Assert.Equal(Edited(originals.Item2, "two"), await File.ReadAllBytesAsync(FileOf(billing), Token));
        Assert.True(await vm.ConfirmQuitAsync(), "once said, quitting doesn't ask again");
    }

    [AvaloniaFact]
    public async Task Quitting_when_one_save_is_refused_saves_the_other_and_stays_open_with_that_tab_selected()
    {
        var shop = await WriteCollectionAsync("Shop");
        var billing = await WriteCollectionAsync("Billing");
        await using var vm = await StartedAsync(shop, billing);
        var first = await OpenAsync(vm, shop);
        var second = await OpenAsync(vm, billing);
        var original = await File.ReadAllBytesAsync(FileOf(billing), Token);
        Edit(first, "one");
        Edit(second, "two");
        var outside = (await File.ReadAllTextAsync(FileOf(shop), Token)).Replace("users/42", "users/43", StringComparison.Ordinal);
        await File.WriteAllTextAsync(FileOf(shop), outside, Token);

        var quitting = vm.ConfirmQuitAsync();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "quitting to ask");
        vm.UnsavedEdits!.SaveCommand.Execute(null);

        Assert.False(await quitting);
        Assert.False(vm.QuitConfirmed);
        Assert.Null(vm.UnsavedEdits);
        Assert.Same(first, vm.SelectedTab);
        Assert.NotNull(first.SaveError);
        Assert.Equal("one", first.Headers.Single(h => h.Name == "X-Team").Value);
        Assert.Equal(outside, await File.ReadAllTextAsync(FileOf(shop), Token));
        Assert.Equal(Edited(original, "two"), await File.ReadAllBytesAsync(FileOf(billing), Token));
    }

    [AvaloniaFact]
    public async Task Quitting_with_Don_t_save_writes_nothing_with_Cancel_stays_and_with_nothing_edited_doesn_t_ask()
    {
        var root = await WriteCollectionAsync("Shop");
        await using (var untouched = await StartedAsync(root))
        {
            await OpenAsync(untouched, root);
            Assert.True(await untouched.ConfirmQuitAsync());
            Assert.Null(untouched.UnsavedEdits);
        }

        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        var original = await File.ReadAllBytesAsync(FileOf(root), Token);
        Edit(tab);

        var cancelled = vm.ConfirmQuitAsync();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "quitting to ask");
        Assert.Equal("Save", vm.UnsavedEdits!.SaveLabel);
        vm.UnsavedEdits.CancelCommand.Execute(null);
        Assert.False(await cancelled);
        Assert.Contains(tab, vm.Tabs);

        var quitting = vm.ConfirmQuitAsync();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "quitting to ask again");
        vm.UnsavedEdits!.DontSaveCommand.Execute(null);
        Assert.True(await quitting);
        Assert.Equal(original, await File.ReadAllBytesAsync(FileOf(root), Token));
    }

    [AvaloniaFact]
    public async Task Quitting_while_a_tab_s_close_is_asked_about_asks_once_over_it()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var tab = await OpenAsync(vm, root);
        Edit(tab);
        var closing = await StartClosingAsync(vm, tab);
        var tabPanel = vm.UnsavedEdits!;

        var quitting = vm.ConfirmQuitAsync();
        await WaitUntilAsync(() => vm.UnsavedEdits is { IsQuitting: true }, because: "quitting to ask over the tab's question");
        await closing;
        Assert.Contains(tab, vm.Tabs);
        Assert.True(tabPanel.Choice.IsCompleted);

        vm.UnsavedEdits!.CancelCommand.Execute(null);
        Assert.False(await quitting);
        Assert.Null(vm.UnsavedEdits);
        Assert.Contains(tab, vm.Tabs);
    }

    [AvaloniaFact]
    public async Task In_the_window_Ctrl_W_the_tab_s_button_and_a_middle_click_ask_and_the_panel_has_the_keyboard()
    {
        var root = await WriteCollectionAsync("Shop");
        await using var vm = await StartedAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, root);
        var original = await File.ReadAllBytesAsync(FileOf(root), Token);
        Edit(tab);
        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

        // Ctrl+W asks; while it does, the window's shortcuts are off, and Escape cancels.
        window.KeyPressQwerty(PhysicalKey.W, command);
        await WaitUntilAsync(() => SaveHasTheKeyboard(window), because: "Ctrl+W to ask, with the keyboard on Save");
        Assert.True(window.Named<Panel>("UnsavedEditsOverlay").IsVisible);
        Assert.Equal("Save your edits to Get user?", window.Named<TextBlock>("UnsavedEditsHeading").Text);
        Assert.False(window.Named<ItemsControl>("UnsavedEditsTabs").IsVisible);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "unsaved-edits-close-tab");
        }

        var tabs = vm.Tabs.Count;
        window.KeyPressQwerty(PhysicalKey.T, command);
        window.KeyPressQwerty(PhysicalKey.W, command);
        Assert.Equal(tabs, vm.Tabs.Count);
        Assert.Same(tab, vm.SelectedTab);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.UnsavedEdits is null, because: "Escape to cancel");
        Assert.Contains(tab, vm.Tabs);
        Assert.Equal(original, await File.ReadAllBytesAsync(FileOf(root), Token));

        // A middle click on the tab asks too; Don't save, by the keyboard.
        var header = window.Named<TabStrip>("Tabs").GetVisualDescendants().OfType<TabStripItem>().Single(i => i.DataContext == tab);
        var middle = header.TranslatePoint(new Point(10, header.Bounds.Height / 2), window)!.Value;
        window.MouseDown(middle, MouseButton.Middle);
        window.MouseUp(middle, MouseButton.Middle);
        await WaitUntilAsync(() => SaveHasTheKeyboard(window), because: "a middle click to ask");
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(window.Named<Button>("UnsavedEditsDontSave").IsFocused, "Tab moves between the panel's buttons");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.UnsavedEdits is null, because: "Escape to cancel");

        // The tab's own button asks, and Enter saves and closes it.
        var close = header.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CloseTabButton");
        close.Command!.Execute(close.CommandParameter);
        await WaitUntilAsync(() => SaveHasTheKeyboard(window), because: "the tab's button to ask");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitUntilAsync(() => !vm.Tabs.Contains(tab), because: "Enter to save and close");
        Assert.Equal(Edited(original), await File.ReadAllBytesAsync(FileOf(root), Token));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_middle_click_closes_a_history_tab_at_once()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();
        vm.NewTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = "http://typed.test/";
        Dispatcher.UIThread.RunJobs();

        var header = window.Named<TabStrip>("Tabs").GetVisualDescendants().OfType<TabStripItem>().Single(i => i.DataContext == tab);
        var middle = header.TranslatePoint(new Point(10, header.Bounds.Height / 2), window)!.Value;
        window.MouseDown(middle, MouseButton.Middle);
        window.MouseUp(middle, MouseButton.Middle);

        Assert.DoesNotContain(tab, vm.Tabs);
        Assert.Null(vm.UnsavedEdits);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_the_window_with_edits_asks_and_Cancel_keeps_it_open_and_Save_all_closes_it()
    {
        var shop = await WriteCollectionAsync("Shop");
        var billing = await WriteCollectionAsync("Billing");
        await using var vm = await StartedAsync(shop, billing);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        Edit(await OpenAsync(vm, shop), "one");
        Edit(await OpenAsync(vm, billing), "two");

        window.Close();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "closing the window to ask");
        Assert.False(closed);
        Assert.True(window.Named<ItemsControl>("UnsavedEditsTabs").IsVisible);
        Assert.Equal("Save all", window.Named<Button>("UnsavedEditsSave").Content);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "unsaved-edits-quit");
        }

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.UnsavedEdits is null, because: "Escape to cancel");
        Dispatcher.UIThread.RunJobs();
        Assert.False(closed);

        window.Close();
        await WaitUntilAsync(() => vm.UnsavedEdits is not null, because: "closing the window to ask again");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitUntilAsync(() => closed, because: "Save all to close the window");
        Assert.Contains("value: one", await File.ReadAllTextAsync(FileOf(shop), Token), StringComparison.Ordinal);
        Assert.Contains("value: two", await File.ReadAllTextAsync(FileOf(billing), Token), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_with_no_collection_tab_closes_it_at_once()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        await vm.StartAsync();
        vm.SelectedTab!.Url = "http://typed.test/";

        window.Close();

        Assert.True(closed);
    }
}
