using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>Keyboard-first (CLAUDE.md priority 5), and what the window shows, driven through real input.</summary>
public sealed class KeyboardAndViewTests(ServerFixture fixture)
{
    [AvaloniaFact]
    public async Task Ctrl_Enter_in_the_body_editor_sends_and_types_no_newline()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.Body.Text = "{}";
        window.Named<TabItem>("BodyTab").IsSelected = true;
        window.UpdateLayout();
        var editor = window.Named<TextEditor>("BodyEditor");
        editor.TextArea.Focus();
        editor.TextArea.Caret.Offset = 2;

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => tab.Response is not null, because: "the send");

        Assert.Equal("{}", tab.Body.Text);
        Assert.EndsWith("\r\n\r\n{}", tab.Response!.Body!.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_Enter_while_sending_cancels()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/never");
        window.Named<TextBox>("UrlBox").Focus();

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => tab.IsSending, because: "the send to start");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => tab.Response is not null, because: "the cancellation");

        Assert.Equal("Cancelled", tab.Response!.StatusText);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_T_opens_a_tab_and_Ctrl_W_closes_it_and_the_last_tab_is_replaced_by_an_empty_one()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var first = vm.SelectedTab!;
        first.Url = "http://api.test/";

        window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
        Assert.Equal(2, vm.Tabs.Count);
        Assert.NotSame(first, vm.SelectedTab);
        Assert.True(vm.SelectedTab!.IsSelected);
        Assert.False(first.IsSelected);

        window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
        Assert.Same(first, Assert.Single(vm.Tabs));
        window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
        Assert.Equal("New request", Assert.Single(vm.Tabs).Title);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_on_a_history_row_opens_it_in_a_tab()
    {
        var services = Services();
        await Store(services).SaveAsync(HistorySidebarTests.Record("http://api.test/from-the-list"), Token);
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry");
        var list = window.Named<ListBox>("HistoryList");
        vm.History.SelectedItem = vm.History.Items[0];
        window.UpdateLayout();
        list.ContainerFromIndex(0)!.Focus();

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.SelectedTab?.HistoryId == vm.History.Items[0].Id && vm.SelectedTab.HasResponse, because: "the entry to open");

        Assert.Equal("http://api.test/from-the-list", vm.SelectedTab!.Url);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Accepting_invalid_certificates_shows_a_warning_for_as_long_as_it_is_on()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var warning = window.Named<TextBlock>("InsecureWarning");
        Assert.False(warning.IsEffectivelyVisible);

        vm.SelectedTab!.AllowInvalidCertificates = true;
        window.UpdateLayout();
        Assert.True(warning.IsEffectivelyVisible);

        vm.SelectedTab.AllowInvalidCertificates = false;
        window.UpdateLayout();
        Assert.False(warning.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_window_with_history_and_a_response_renders_a_frame()
    {
        var services = Services();
        await Store(services).SaveAsync(HistorySidebarTests.Record("http://api.test/items?page=2"), Token);
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry");
        var tab = vm.SelectedTab!;
        tab.Method = "POST";
        tab.Url = fixture.Server.Url("/echo?q=柴犬");
        tab.Body.Text = "{\n  \"name\": \"shiba\"\n}";
        await tab.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the send");

        using var frame = window.CaptureRenderedFrame();
        Frames.Keep(frame, "main-window-sent");

        Assert.NotNull(frame);
        Assert.Equal("HTTP/1.1 200 OK", window.Named<TextBlock>("StatusText").Text);
        window.Close();
    }
}
