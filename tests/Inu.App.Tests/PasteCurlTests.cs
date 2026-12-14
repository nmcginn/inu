using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Curl;
using Inu.Core.Http;
using Inu.Core.Storage;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M13's paste-a-curl (decisions 41, 138): a curl command pasted into the window opens in a tab
/// that sends exactly what <c>inu send</c> sends for the same arguments, byte for byte on the echo
/// fixture, from whichever shell it was copied.
/// </summary>
public sealed class PasteCurlTests(ServerFixture fixture)
{
    public static TheoryData<string> Commands() => new(PastedCommands.Keys.Order(StringComparer.Ordinal));

    /// <summary>
    /// Each command as a shell would hold it, with <c>{url}</c> for the echo fixture's address, and
    /// the arguments that shell hands curl, written out by hand from its quoting rules.
    /// </summary>
    private static readonly Dictionary<string, (string CommandLine, Func<string, string> Url, string[] Argv)> PastedCommands = new(StringComparer.Ordinal)
    {
        ["bash, a GET with a body and duplicate mixed-case headers"] = (
            "curl -X GET '{url}' -H 'x-dup: first' -H 'X-DUP: second' -H 'X-Tight:1' -H 'Accept:' --data-raw '{\"name\":\"柴犬 🐕\"}'",
            url => url,
            ["-X", "GET", "{url}", "-H", "x-dup: first", "-H", "X-DUP: second", "-H", "X-Tight:1", "-H", "Accept:", "--data-raw", "{\"name\":\"柴犬 🐕\"}"]),
        ["bash, as a browser copies it"] = (
            "curl '{url}' \\\n  -H 'Content-Type: application/json' \\\n  --data-raw $'{\"line\":\"a\\nb\",\"quote\":\"it\\'s\"}' \\\n  --compressed -L -m 30",
            url => url,
            ["{url}", "-H", "Content-Type: application/json", "--data-raw", "{\"line\":\"a\nb\",\"quote\":\"it's\"}", "--compressed", "-L", "-m", "30"]),
        ["PowerShell, with backtick continuations"] = (
            "curl.exe '{url}' `\n  -u 'admin:it''s' `\n  -d \"{`\"k`\":`\"v`\"}\"",
            url => url,
            ["{url}", "-u", "admin:it's", "-d", "{\"k\":\"v\"}"]),
        ["Command Prompt, as Chrome copies it"] = (
            "curl ^\"{url}^\" ^\n  -H ^\"Accept: application/json^\" ^\n  --data-raw ^\"^{^\\^\"k^\\^\":^\\^\"100^% ^& more^\\^\"^}^\" -k",
            CmdEscape,
            ["{url}", "-H", "Accept: application/json", "--data-raw", "{\"k\":\"100% & more\"}", "-k"]),
    };

    [AvaloniaTheory]
    [MemberData(nameof(Commands))]
    public async Task A_pasted_curl_command_sends_exactly_the_bytes_inu_send_sends_for_it(string name)
    {
        var (commandLine, escape, argv) = PastedCommands[name];
        var url = fixture.Server.Url("/echo?q=柴犬&page=2");
        var services = Services();

        // What inu send sends: its arguments built by Core's builder, which the CLI calls (decision 41).
        Assert.True(SendArguments.TryParse(argv.Select(a => a.Replace("{url}", url, StringComparison.Ordinal)).ToList(), out var parsed, out var parseError), parseError);
        var built = (await RequestBuilder.BuildAsync(parsed, new CurlInputs { Files = new PhysicalFileSystem(), WorkingDirectory = Path.GetTempPath(), Stdin = ReadOnlyMemory<byte>.Empty }, Token)).Built!;
        var fromCli = await services.Engine.SendAsync(built.Request, built.Options, Token);
        Assert.True(fromCli.Succeeded, fromCli.ErrorMessage);

        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        vm.OpenPasteCurlCommand.Execute(null);
        vm.PasteCurl!.Text = commandLine.Replace("{url}", escape(url), StringComparison.Ordinal);
        await vm.PasteCurl.OpenCommand.ExecuteAsync(null);
        Assert.Null(vm.PasteCurl);
        var tab = vm.SelectedTab!;
        await tab.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the tab's send in history");

        var sent = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!;
        // The echo is the request as the server received it: its head and body, nothing more.
        Assert.Equal(Encoding.UTF8.GetString(fromCli.Response!.Body.ToArray()), Encoding.UTF8.GetString(sent.Exchanges[^1].Response!.Body.Content.ToArray()));
        Assert.Equal(built.Options.FollowRedirects, sent.Options.FollowRedirects);
        Assert.Equal(built.Options.KeepMethodOnRedirect, sent.Options.KeepMethodOnRedirect);
        Assert.Equal(built.Options.AllowInvalidCertificates, sent.Options.AllowInvalidCertificates);
        Assert.Equal(built.Options.TimeoutMs, sent.Options.TimeoutMs);
        Assert.Equal(built.Options.DecodeContent, sent.Options.DecodeContent);
        Assert.True(built.Options.DefaultHeaderNames.SetEquals(sent.Options.DefaultHeaderNames));
    }

    [AvaloniaFact]
    public async Task Ctrl_Shift_V_offers_the_curl_command_on_the_clipboard_and_Ctrl_Enter_opens_it_in_place_of_an_empty_tab()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var url = fixture.Server.Url("/echo");
        await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync($"curl -H 'X-From: clipboard' '{url}' | jq .");

        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => vm.PasteCurl is { Text.Length: > 0 }, because: "the clipboard's command in the panel");
        window.UpdateLayout();
        Frames.Keep(window.CaptureRenderedFrame(), "paste-curl-panel");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.PasteCurl is null, because: "the command to open");

        var tab = Assert.Single(vm.Tabs);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("GET", tab.Method);
        Assert.Equal(url, tab.Url);
        Assert.Equal(["Host", "User-Agent", "Accept", "X-From"], tab.Headers.Select(h => h.Name));
        Assert.Equal("A pasted curl command, read as bash or zsh reads it.", tab.Source);
        Assert.Equal("Only the first command is opened; '| jq .' after it isn't run.", tab.Notes);
        window.UpdateLayout();
        Frames.Keep(window.CaptureRenderedFrame(), "paste-curl-tab");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Text_on_the_clipboard_that_isnt_a_curl_command_is_left_there()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync("Authorization: Bearer secret-token");

        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => vm.PasteCurl is not null, because: "the panel");
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(5, Token);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal("", vm.PasteCurl!.Text);
        Assert.False(vm.PasteCurl.OpenCommand.CanExecute(null));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_command_that_cant_be_opened_keeps_the_panel_open_saying_why_until_it_is_fixed()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.OpenPasteCurlCommand.Execute(null);
        var panel = vm.PasteCurl!;

        panel.Text = $"curl -F 'file=@a.png' '{fixture.Server.Url("/echo")}'";
        await panel.OpenCommand.ExecuteAsync(null);

        Assert.Same(panel, vm.PasteCurl);
        Assert.StartsWith("-F isn't supported. Multipart forms aren't supported yet.", panel.Error, StringComparison.Ordinal);
        Assert.Single(vm.Tabs);
        window.UpdateLayout();
        Assert.True(window.Named<TextBlock>("PasteCurlError").IsEffectivelyVisible);
        Frames.Keep(window.CaptureRenderedFrame(), "paste-curl-refused");

        panel.Text = $"curl -d 'file=a.png' '{fixture.Server.Url("/echo")}'";
        await panel.OpenCommand.ExecuteAsync(null);

        Assert.Null(vm.PasteCurl);
        Assert.Equal("POST", vm.SelectedTab!.Method);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Escape_closes_the_panel_and_while_it_is_open_the_windows_shortcuts_are_its_own()
    {
        await using var vm = new MainWindowViewModel(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => vm.PasteCurl is not null, because: "the panel");
        window.UpdateLayout();
        await WaitUntilAsync(() => window.Named<TextBox>("PasteCurlText").IsFocused, because: "the keyboard in the command");

        window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
        Assert.Single(vm.Tabs);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.Null(vm.PasteCurl);
        Assert.Single(vm.Tabs);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_command_too_large_to_show_is_kept_out_of_the_text_box_and_its_body_sent_byte_for_byte()
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var body = "{\"items\":[" + string.Join(",", Enumerable.Repeat("\"柴犬\"", 40_000)) + "]}";
        var command = $"curl '{fixture.Server.Url("/echo")}' -H 'Content-Type: application/json' --data-raw '{body}'";
        vm.OpenPasteCurlCommand.Execute(null);
        window.UpdateLayout();
        var text = window.Named<TextBox>("PasteCurlText");
        text.Focus();
        await TopLevel.GetTopLevel(window)!.Clipboard!.SetTextAsync(command);

        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.PasteCurl!.HasKeptCommand, because: "the paste to be kept");

        Assert.Equal("", vm.PasteCurl!.Text);
        Assert.Equal("", text.Text);
        Assert.Contains("command, too large to show here", vm.PasteCurl.KeptDescription, StringComparison.Ordinal);
        // The text box went with the paste; the keyboard went to Open, so Ctrl+Enter still opens.
        await WaitUntilAsync(() => window.Named<Button>("PasteCurlOpen").IsFocused, because: "the keyboard on Open");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.PasteCurl is null, because: "the command to open");
        var tab = vm.SelectedTab!;
        Assert.True(tab.HasKeptBody);
        await tab.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");

        var sent = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!;
        Assert.Equal(Encoding.UTF8.GetBytes(body), sent.Request.Body.Content.ReadAll().ToArray());
        Assert.EndsWith("\r\n\r\n" + body, Encoding.UTF8.GetString(sent.Exchanges[^1].Response!.Body.Content.ToArray()), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_file_named_by_its_full_path_is_read_off_the_UI_thread_into_the_body()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "body.bin");
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        await File.WriteAllBytesAsync(path, png, Token);
        await using var vm = new MainWindowViewModel(Services());
        vm.OpenPasteCurlCommand.Execute(null);

        // Forward slashes, as Windows takes them too, so bash's backslash rules don't apply.
        vm.PasteCurl!.Text = $"curl --data-binary '@{path.Replace('\\', '/')}' -H 'Content-Type: image/png' '{fixture.Server.Url("/echo")}'";
        await vm.PasteCurl.OpenCommand.ExecuteAsync(null);

        var tab = vm.SelectedTab!;
        Assert.Equal(png, tab.KeptBody!.Bytes.ToArray());
        Assert.Contains("isn't UTF-8 text. It will be sent exactly as pasted", tab.KeptBody.Description, StringComparison.Ordinal);
    }

    /// <summary>As Chrome's "Copy as cURL (cmd)" escapes a value for Command Prompt: every character it treats specially behind a caret.</summary>
    private static string CmdEscape(string value)
    {
        var escaped = new StringBuilder();
        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || char.IsWhiteSpace(c) || "_-:=+~'/.,?;()*`".Contains(c, StringComparison.Ordinal)))
            {
                escaped.Append('^');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
