using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Bodies;
using Inu.Core.History;
using Inu.Core.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// The request body editor never takes a body it can't lay out within 50 ms (M5): a pasted
/// multi-megabyte line is kept and sent exactly as pasted, and JSON can be pretty-printed to edit.
/// </summary>
public sealed class RequestBodyTests(ServerFixture fixture)
{
    private string Echo => fixture.Server.Url("/echo");

    [AvaloniaFact]
    public async Task Pasting_a_multi_megabyte_single_line_keeps_it_out_of_the_editor_and_sends_it_exactly_as_pasted()
    {
        var (window, vm, editor) = await OpenAsync();
        var tab = vm.SelectedTab!;
        tab.Method = "POST";
        tab.Url = Echo;
        var pasted = "{\"items\":[" + string.Join(",", Enumerable.Repeat("\"柴犬\"", 400_000)) + "]}";

        editor.TextArea.Selection.ReplaceSelectionWithText(pasted);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(tab.HasKeptBody);
        Assert.Equal(0, tab.Body.TextLength);
        Assert.False(editor.IsEffectivelyVisible);
        var expected = Encoding.UTF8.GetBytes(pasted);
        Assert.Equal(expected, tab.KeptBody!.Bytes.ToArray());
        Assert.Equal($"A {ByteSize.Format(expected.Length)} body, too large to edit here. It will be sent exactly as pasted.", tab.KeptBody.Description);
        Assert.Equal(expected.Length.ToString(CultureInfo.InvariantCulture), tab.Headers.Single(h => h.Name == "Content-Length").Value);

        await tab.SendAsync();

        var echoed = tab.Response!.Snapshot.Body.ToArray();
        Assert.Equal(expected, echoed.AsSpan(echoed.Length - expected.Length).ToArray());
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_keyboard_paste_too_large_to_edit_never_reaches_the_editor_and_keeps_the_text_around_it()
    {
        var (window, vm, editor) = await OpenAsync();
        var tab = vm.SelectedTab!;
        editor.Document.Text = "{\"before\": 1, \"data\": SELECTED}";
        var pasted = "[" + string.Join(",", Enumerable.Repeat("1234567890", 1_000)) + "]";
        var start = editor.Document.Text.IndexOf("SELECTED", StringComparison.Ordinal);
        editor.TextArea.Focus();
        editor.Select(start, "SELECTED".Length);
        var changes = 0;
        editor.Document.Changed += (_, e) => changes += e.InsertionLength > 1 ? 1 : 0;
        await TopLevel(window).Clipboard!.SetTextAsync(pasted);

        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntilAsync(() => tab.HasKeptBody, because: "the paste");

        Assert.Equal(0, changes);
        Assert.Equal(0, editor.Document.TextLength);
        Assert.Equal("{\"before\": 1, \"data\": " + pasted + "}", Encoding.UTF8.GetString(tab.KeptBody!.Bytes.Span));
        Assert.True(tab.CanFormatKeptBody);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Dropping_text_too_large_to_edit_on_the_editor_keeps_it_as_a_paste_would()
    {
        var (window, vm, editor) = await OpenAsync();
        var tab = vm.SelectedTab!;
        var dropped = "{\"items\":[" + string.Join(",", Enumerable.Repeat("\"shiba\"", 40_000)) + "]}";
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText(dropped));
        var point = editor.TranslatePoint(new Avalonia.Point(40, 20), window)!.Value;

        window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragOver, data, DragDropEffects.Copy, RawInputModifiers.None);
        window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
        await WaitUntilAsync(() => tab.HasKeptBody, because: "the drop");

        Assert.Equal(0, editor.Document.TextLength);
        Assert.Equal(dropped, Encoding.UTF8.GetString(tab.KeptBody!.Bytes.Span));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_keyboard_paste_of_ordinary_text_replaces_the_selection_as_usual()
    {
        var (window, vm, editor) = await OpenAsync();
        var tab = vm.SelectedTab!;
        editor.Document.Text = "{\"name\": \"OLD\"}";
        editor.TextArea.Focus();
        editor.Select(editor.Document.Text.IndexOf("OLD", StringComparison.Ordinal), 3);
        await TopLevel(window).Clipboard!.SetTextAsync("柴犬");

        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntilAsync(() => editor.Document.Text.Contains("柴犬", StringComparison.Ordinal), because: "the paste");

        Assert.Equal("{\"name\": \"柴犬\"}", editor.Document.Text);
        Assert.False(tab.HasKeptBody);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_pasted_line_too_long_to_lay_out_is_kept_and_pretty_printing_it_opens_it_for_editing()
    {
        var (window, vm, editor) = await OpenAsync();
        var tab = vm.SelectedTab!;
        tab.Method = "POST";
        tab.Url = Echo;
        editor.Document.Text = "";
        var minified = "{\"dogs\":[" + string.Join(",", Enumerable.Range(0, 2_000).Select(i => $"{{\"id\":{i},\"name\":\"shiba\"}}")) + "]}";

        editor.TextArea.Selection.ReplaceSelectionWithText(minified);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(tab.HasKeptBody);
        Assert.True(tab.CanFormatKeptBody);
        Assert.Contains("a line too long to edit here (over", tab.KeptBody!.Description, StringComparison.Ordinal);
        Assert.EndsWith("Pretty-printing it may make it short enough to edit.", tab.KeptBody.Description, StringComparison.Ordinal);

        await tab.FormatKeptBodyCommand.ExecuteAsync(null);
        window.UpdateLayout();

        Assert.False(tab.HasKeptBody);
        Assert.True(editor.IsEffectivelyVisible);
        Assert.StartsWith("{\n  \"dogs\": [\n    {\n      \"id\": 0,", tab.Body.Text, StringComparison.Ordinal);

        await tab.SendAsync();

        Assert.EndsWith("\r\n\r\n" + tab.Body.Text, Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Pretty_printing_a_kept_body_that_isnt_JSON_says_so_and_keeps_it()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        var notJson = "[" + new string('x', 10_000);

        tab.Body.Insert(0, notJson);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        await tab.FormatKeptBodyCommand.ExecuteAsync(null);

        Assert.True(tab.HasKeptBody);
        Assert.Equal(Encoding.UTF8.GetBytes(notJson), tab.KeptBody!.Bytes.ToArray());
        Assert.Equal("It isn't valid JSON, so it can't be pretty-printed. It will still be sent exactly as it is.", tab.KeptBodyMessage);
    }

    [AvaloniaFact]
    public async Task A_pasted_body_that_is_large_but_made_of_short_lines_stays_editable()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        var pretty = string.Concat(Enumerable.Repeat("  {\"name\": \"shiba\"},\n", 40_000));

        tab.Body.Insert(0, pretty);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.False(tab.HasKeptBody);
        Assert.Equal(pretty, tab.Body.Text);
    }

    [AvaloniaFact]
    public async Task Typing_one_character_at_a_time_never_moves_the_body_out_of_the_editor()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Body.Insert(0, new string('a', RequestTabViewModel.EditableLineLimitChars));

        tab.Body.Insert(tab.Body.TextLength, "b");

        Assert.False(tab.HasKeptBody);
        Assert.Equal(RequestTabViewModel.EditableLineLimitChars + 1, tab.Body.TextLength);
    }

    [AvaloniaFact]
    public async Task A_history_entry_whose_body_has_a_very_long_line_opens_kept_and_resends_byte_for_byte()
    {
        var services = Services();
        var body = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat("{\"name\":\"shiba\"}", 20_000)) + "]");
        var request = new RequestSpec("POST", Echo, [new("Host", $"127.0.0.1:{fixture.Server.HttpPort}"), new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture))], body);
        var response = new ReceivedResponse { HttpVersion = "HTTP/1.1", StatusCode = 200, ReasonPhrase = "OK", Headers = [], Body = MessageBody.Empty, EncodedSizeBytes = 0 };
        await Store(services).SaveAsync(new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, ReadOnlyMemory<byte>.Empty, response, new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(1)), null)], null),
            StartedAt = DateTimeOffset.UtcNow,
            Source = HistorySource.Cli,
        }, Token);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry");

        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        var tab = vm.SelectedTab!;

        Assert.True(tab.HasKeptBody);
        Assert.True(tab.CanFormatKeptBody);
        Assert.Contains("It will be sent exactly as before.", tab.KeptBody!.Description, StringComparison.Ordinal);
        await tab.SendAsync();
        var echoed = tab.Response!.Snapshot.Body.ToArray();
        Assert.Equal(body, echoed.AsSpan(echoed.Length - body.Length).ToArray());
    }

    private static Avalonia.Controls.TopLevel TopLevel(MainWindow window) => Avalonia.Controls.TopLevel.GetTopLevel(window)!;

    private static async Task<(MainWindow Window, MainWindowViewModel Vm, TextEditor Editor)> OpenAsync()
    {
        var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 800 };
        window.Show();
        await vm.StartAsync();
        window.Closed += (_, _) => UiWork.Start(() => vm.DisposeAsync().AsTask());
        window.Named<Avalonia.Controls.TabItem>("BodyTab").IsSelected = true;
        window.UpdateLayout();
        var editor = window.Named<TextEditor>("BodyEditor");
        return (window, vm, editor);
    }
}
