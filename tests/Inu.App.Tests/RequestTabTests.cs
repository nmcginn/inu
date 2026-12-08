using System.Diagnostics;
using System.Text;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.Http;
using Microsoft.AspNetCore.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>A request tab sends exactly what its rows and body say, and shows exactly what came back.</summary>
public sealed class RequestTabTests(ServerFixture fixture)
{
    private string Echo => fixture.Server.Url("/echo");

    [AvaloniaFact]
    public async Task A_new_tab_sends_curls_visible_defaults_and_nothing_else_the_same_head_the_CLI_sends()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;

        await tab.SendAsync();

        var expected = $"GET /echo HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\n\r\n";
        Assert.Equal(expected, EchoText(tab));
        Assert.Equal(StatusKind.Success, tab.Response!.Kind);
        Assert.Equal("HTTP/1.1 200 OK", tab.Response.StatusText);
    }

    [AvaloniaFact]
    public async Task A_GET_with_a_body_is_sent_as_written_with_its_length_following_the_body()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;
        tab.Body.Text = "{\"name\":\"shiba\",\r\n\"emoji\":\"🐕\"}";

        await tab.SendAsync();

        var bodyBytes = Encoding.UTF8.GetByteCount(tab.Body.Text);
        Assert.Equal(bodyBytes.ToString(System.Globalization.CultureInfo.InvariantCulture), tab.Headers.Single(h => h.Name == "Content-Length").Value);
        Assert.EndsWith($"Accept: */*\r\nContent-Length: {bodyBytes}\r\n\r\n{tab.Body.Text}", EchoText(tab), StringComparison.Ordinal);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", EchoText(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Duplicate_and_mixed_case_headers_go_out_in_row_order_and_disabled_or_blank_rows_do_not()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;
        tab.Headers.Clear();
        tab.Headers.Add(new HeaderRowViewModel("Host", "", auto: HeaderAuto.Host));
        tab.Headers.Add(new HeaderRowViewModel("x-TRACE", "one"));
        tab.Headers.Add(new HeaderRowViewModel("X-Skipped", "nope") { IsEnabled = false });
        tab.Headers.Add(new HeaderRowViewModel("", ""));
        tab.Headers.Add(new HeaderRowViewModel("X-Trace", "two"));
        tab.Url = Echo;

        await tab.SendAsync();

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nx-TRACE: one\r\nX-Trace: two\r\n\r\n", EchoText(tab));
    }

    [AvaloniaFact]
    public async Task Removing_a_default_header_removes_it_from_the_wire()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;
        tab.RemoveHeaderCommand.Execute(tab.Headers.Single(h => h.Name == "User-Agent"));

        await tab.SendAsync();

        Assert.DoesNotContain("User-Agent", EchoText(tab), StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Host_follows_the_URL_until_a_value_is_typed_and_then_the_typed_value_is_sent()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        var host = tab.Headers.Single(h => h.Name == "Host");

        tab.Url = "http://[::1]:8080/x";
        Assert.Equal("[::1]:8080", host.Value);
        tab.Url = Echo;
        Assert.Equal($"127.0.0.1:{fixture.Server.HttpPort}", host.Value);
        Assert.True(host.IsAuto);

        host.Value = "virtual.example";
        tab.Url = Echo + "?changed";
        await tab.SendAsync();

        Assert.False(host.IsAuto);
        Assert.Contains("\r\nHost: virtual.example\r\n", EchoText(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_typed_Content_Length_that_disagrees_with_the_body_is_refused_with_the_engines_reason()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;
        tab.Body.Text = "hello";
        tab.Headers.Single(h => h.Name == "Content-Length").Value = "99";

        await tab.SendAsync();

        Assert.Equal(StatusKind.Failed, tab.Response!.Kind);
        Assert.Equal("Not sent", tab.Response.StatusText);
        Assert.Contains("Content-Length says 99 bytes but the body is 5", tab.Response.ErrorMessage, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_header_with_a_value_and_no_name_is_caught_before_sending()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;
        tab.Headers.Add(new HeaderRowViewModel(" ", "orphan"));

        await tab.SendAsync();

        Assert.Null(tab.Response);
        Assert.Contains("'orphan' but no name", tab.RequestError, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task An_empty_URL_asks_for_one_and_sends_nothing()
    {
        await using var vm = new MainWindowViewModel(Services());

        await vm.SelectedTab!.SendAsync();

        Assert.Equal("Type a URL to send the request to.", vm.SelectedTab!.RequestError);
        Assert.Null(vm.SelectedTab.Response);
    }

    [AvaloniaFact]
    public async Task Unicode_in_the_path_and_query_and_a_custom_method_go_out_as_the_engine_writes_them()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Method = "PURGE";
        tab.Url = fixture.Server.Url("/echo?q=柴犬&x=1");

        await tab.SendAsync();

        Assert.StartsWith("PURGE /echo?q=%E6%9F%B4%E7%8A%AC&x=1 HTTP/1.1\r\n", EchoText(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_refused_connection_shows_what_failed_as_a_message_not_a_crash()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = $"http://127.0.0.1:{port}/";

        await tab.SendAsync();

        Assert.Equal(StatusKind.Failed, tab.Response!.Kind);
        Assert.Equal("Couldn't connect", tab.Response.StatusText);
        Assert.False(string.IsNullOrWhiteSpace(tab.Response.ErrorMessage));
        Assert.False(tab.Response.HasBody);
    }

    [AvaloniaFact]
    public async Task Cancelling_a_send_to_a_server_that_never_answers_returns_within_100_ms_and_says_so()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/never");

        var sending = tab.SendCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.IsSending, because: "the send to start");
        await Task.Delay(100, Token);
        var clock = Stopwatch.StartNew();
        tab.SendCancelCommand.Execute(null);
        await WaitUntilAsync(() => tab.Response is not null, because: "the cancelled send to come back");
        clock.Stop();
        await sending;

        Assert.True(clock.ElapsedMilliseconds < 100, $"cancelling took {clock.ElapsedMilliseconds} ms");
        Assert.Equal("Cancelled", tab.Response!.StatusText);
        Assert.True(tab.IsIdle);
    }

    [AvaloniaFact]
    public async Task The_timeout_option_ends_a_send_to_a_server_that_never_answers()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/never");
        tab.TimeoutSeconds = 0.2m;

        await tab.SendAsync();

        Assert.Equal("Timed out", tab.Response!.StatusText);
    }

    [AvaloniaFact]
    public async Task Following_redirects_records_each_hop_in_the_timing_table()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/redirect/302/2");
        tab.FollowRedirects = true;

        await tab.SendAsync();

        Assert.Equal("HTTP/1.1 200 OK", tab.Response!.StatusText);
        Assert.Equal(["Hop 1", "Hop 2", "Hop 3"], tab.Response.Timings.Where(t => t.Phase.StartsWith("Hop ", StringComparison.Ordinal) && t.Phase != "Hop total").Select(t => t.Phase));
        Assert.Equal("Total", tab.Response.Timings[^1].Phase);
    }

    [AvaloniaFact]
    public async Task Without_following_a_redirect_is_the_response()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/redirect/302/1");

        await tab.SendAsync();

        Assert.Equal(StatusKind.Redirect, tab.Response!.Kind);
        Assert.Contains(tab.Response.Headers, h => h.Name == "Location" && h.Value == "/echo");
    }

    [AvaloniaFact]
    public async Task The_response_pane_shows_headers_in_order_with_their_case_and_duplicates()
    {
        fixture.Server.Route("/tab-headers", context =>
        {
            context.Response.Headers.Append("x-first", "1");
            context.Response.Headers.Append("X-Dup", "a");
            context.Response.Headers.Append("X-Dup", "b");
            return Task.CompletedTask;
        });
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/tab-headers");

        await tab.SendAsync();

        var names = tab.Response!.Headers.Select(h => $"{h.Name}: {h.Value}").ToList();
        Assert.Contains("x-first: 1", names);
        Assert.Equal(["X-Dup: a", "X-Dup: b"], names.Where(n => n.StartsWith("X-Dup", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task The_body_editor_highlights_JSON_when_the_body_or_its_Content_Type_says_JSON()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        Assert.Null(tab.BodyHighlighting);

        tab.Body.Text = "  {\"a\": 1}";
        Assert.Equal("Json", tab.BodyHighlighting?.Name);

        tab.Body.Text = "a=1&b=2";
        Assert.Null(tab.BodyHighlighting);

        var contentType = new HeaderRowViewModel("Content-Type", "text/plain");
        tab.Headers.Add(contentType);
        Assert.Null(tab.BodyHighlighting);
        contentType.Value = "application/vnd.api+json";
        Assert.Equal("Json", tab.BodyHighlighting?.Name);
        contentType.IsEnabled = false;
        Assert.Null(tab.BodyHighlighting);
    }

    [AvaloniaFact]
    public async Task The_previous_response_is_hidden_while_a_new_send_is_on_its_way()
    {
        await using var vm = new MainWindowViewModel(Services());
        var tab = vm.SelectedTab!;
        tab.Url = Echo;
        await tab.SendAsync();
        Assert.True(tab.ShowResponse);

        tab.Url = fixture.Server.Url("/never");
        var sending = tab.SendCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.IsSending, because: "the send to start");
        Assert.False(tab.ShowResponse);
        Assert.False(tab.ShowPrompt);
        tab.SendCancelCommand.Execute(null);
        await sending;

        Assert.True(tab.ShowResponse);
        Assert.Equal("Cancelled", tab.Response!.StatusText);
    }

    private static string EchoText(RequestTabViewModel tab)
    {
        Assert.NotNull(tab.Response);
        Assert.True(tab.Response.HasBody, $"{tab.Response.StatusText}: {tab.Response.ErrorMessage} {tab.Response.BodyNotice}");
        return tab.Response.Body!.Text;
    }
}
