using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M11's first slice in the window (decision 130): a collection tab sends the request's Basic,
/// Bearer, or API key auth, its own or inherited, and shows it: the header among the read-only rows
/// above the request's own, saying where it comes from; a key in the query in the tab's notes.
/// </summary>
public sealed class CollectionAuthTabTests(ServerFixture fixture)
{
    private static async Task<string> WriteCollectionAsync(params (string Path, string Text)[] files)
    {
        var directory = NewDirectory();
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        return directory;
    }

    private static async Task<MainWindowViewModel> StartedWithAsync(string root)
    {
        var vm = new MainWindowViewModel(Services() with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        await vm.Collections.OpenAsync(root);
        Assert.Null(vm.Collections.Error);
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        return vm;
    }

    private static async Task<RequestTabViewModel> OpenAsync(MainWindowViewModel vm, string name)
    {
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
        return vm.SelectedTab!;
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static string Echoed(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    private static string Request(string name, int seq, string url, string auth, string headers = "") =>
        $"info:\n  name: {name}\n  type: http\n  seq: {seq}\n\nhttp:\n  method: GET\n  url: \"{url}\"\n{headers}  auth:{(auth.StartsWith('\n') ? auth : " " + auth)}\n";

    [AvaloniaFact]
    public async Task A_tab_shows_the_inherited_API_key_header_where_it_comes_from_and_sends_it_and_a_key_in_the_query_is_named_in_its_notes()
    {
        var echo = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n\nrequest:\n  headers:\n    - name: x-api-key\n      value: from-collection\n  variables:\n    - name: key\n      value: k-123\n"),
            ("api/folder.yml", "info:\n  name: API\n  type: folder\n\nrequest:\n  auth:\n    type: apikey\n    key: X-Api-Key\n    value: \"{{key}}\"\n    placement: header\n"),
            ("api/header.yml", Request("Keyed", 1, echo, "inherit", "  headers:\n    - name: X-Own\n      value: \"1\"\n")),
            ("query.yml", Request("Queried", 2, echo + "?a=1", "\n    type: apikey\n    key: api_key\n    value: \"{{key}}\"\n    placement: query")));
        await using var vm = await StartedWithAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();

        var keyed = await OpenAsync(vm, "Keyed");
        Settle(window);

        Assert.Equal("Also sent: Host, User-Agent, Accept, X-Api-Key (API key auth, API), Content-Length", window.Named<TextBlock>("InheritedSummary").Text);
        window.Named<Expander>("InheritedExpander").IsExpanded = true;
        Settle(window);
        var rows = window.Named<ItemsControl>("InheritedRows").Items.OfType<InheritedHeader>().ToList();
        Assert.True(rows.Single(h => h.Name == "x-api-key").Replaced, "the collection's header of the same name is shown replaced");
        var auth = rows.Single(h => h.IsAuth);
        Assert.Equal(("X-Api-Key", "{{key}}", "API key auth, API"), (auth.Name, auth.Value, auth.From));
        var hint = (string?)InheritedHintConverter.Instance.Convert(auth, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("The request's auth adds this (API key auth, API)", hint, StringComparison.Ordinal);
        var struck = window.Named<ItemsControl>("InheritedRows").GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.TextDecorations is { Count: > 0 }).Select(t => t.Text).ToList();
        Assert.Equal(["x-api-key", "from-collection"], struck);
        Assert.Null(keyed.Notes);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-auth");
        }

        await keyed.SendAsync();
        Assert.Null(keyed.RequestError);
        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: {Core.Http.RequestDefaults.UserAgent}\r\nAccept: */*\r\nX-Api-Key: k-123\r\nX-Own: 1\r\n\r\n",
            Echoed(keyed));

        var queried = await OpenAsync(vm, "Queried");
        Settle(window);
        Assert.Equal("Its API key auth adds api_key to the URL's query when it's sent, as Bruno does.", queried.Notes);
        Assert.Equal(queried.Notes, window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RequestNotes" && t.IsEffectivelyVisible).Text);
        Assert.DoesNotContain(queried.InheritedHeaders, h => h.IsAuth);
        Assert.Equal(echo + "?a=1", queried.Url);

        await queried.SendAsync();
        Assert.StartsWith("GET /echo?a=1&api_key=k-123 HTTP/1.1\r\n", Echoed(queried), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_tab_edited_to_send_an_Authorization_header_of_its_own_still_sends_the_auth_s_and_says_so()
    {
        var root = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
            ("basic.yml", Request("Basic", 1, fixture.Server.Url("/echo"), "\n    type: basic\n    username: admin\n    password: s3cret")));
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Basic");
        Assert.Equal("Basic YWRtaW46czNjcmV0", tab.InheritedHeaders.Single(h => h.IsAuth).Value);

        tab.Headers.Add(new HeaderRowViewModel("authorization", "Token mine"));
        await tab.SendAsync();

        Assert.Contains("\r\nAccept: */*\r\nAuthorization: Basic YWRtaW46czNjcmV0\r\n\r\n", Echoed(tab), StringComparison.Ordinal);
        Assert.DoesNotContain("Token mine", Echoed(tab), StringComparison.Ordinal);
        Assert.Equal("Its Basic auth sends Authorization in place of the request's own Authorization header, as Bruno does.", tab.Notes);
    }
}
