using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Storage;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M8 in the window: open a Bruno collection, browse its tree, and send its requests exactly as
/// INU's Core prepares them, with the files INU can't read shown where they are, and the open
/// collections back after a restart.
/// </summary>
public sealed class CollectionTests(ServerFixture fixture)
{
    public static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures", "bruno");

    /// <summary>Answers the folder dialog with a fixed folder, or as if cancelled; counts the times it was asked.</summary>
    public sealed class FakeFolderPicker(string? answer) : IFolderPicker
    {
        public int Asked { get; private set; }

        public Task<string?> PickAsync(string title)
        {
            Asked++;
            return Task.FromResult(answer);
        }
    }

    private static AppServices WithFolder(string? folder, string? directory = null) => Services(directory) with { Folders = new FakeFolderPicker(folder) };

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

    private static string[] Shown(CollectionsViewModel collections) =>
        [.. collections.Rows.Select(r => $"{new string(' ', r.Depth * 2)}{r.Glyph}{(r.Method.Length > 0 ? r.Method + " " : "")}{r.Name}".TrimEnd())];

    [AvaloniaFact]
    public async Task Opening_a_collection_lists_its_top_level_and_a_folder_expands_and_collapses_in_place()
    {
        await using var vm = new MainWindowViewModel(WithFolder(Path.Combine(Fixtures, "orders-api")));
        await vm.StartAsync();
        Assert.True(vm.Collections.IsEmpty);

        await vm.Collections.PickCommand.ExecuteAsync(null);

        Assert.Null(vm.Collections.Error);
        Assert.False(vm.Collections.IsEmpty);
        Assert.Equal(["▾Orders API", "  ▸Users", "  ▸Forms", "  ▸graphql", "  ▸realtime", "  GET Health"], Shown(vm.Collections));

        var users = vm.Collections.Rows[1];
        await vm.OpenCollectionRowCommand.ExecuteAsync(users);
        Assert.Equal(["▾Orders API", "  ▾Users", "    GET Get user", "    POST Create user", "    DELETE Delete user", "  ▸Forms", "  ▸graphql", "  ▸realtime", "  GET Health"], Shown(vm.Collections));

        vm.Collections.SetExpanded(vm.Collections.Rows[0], false);
        Assert.Equal(["▸Orders API"], Shown(vm.Collections));

        // Expanding again brings back what was expanded inside it.
        vm.Collections.SetExpanded(vm.Collections.Rows[0], true);
        Assert.Equal("  ▾Users", Shown(vm.Collections)[1]);
        Assert.Equal(9, vm.Collections.Rows.Count);
    }

    [AvaloniaFact]
    public async Task A_request_opens_in_a_tab_as_its_file_holds_it_with_what_INU_and_its_folders_add_shown_above_and_sends_exactly_what_Core_prepared()
    {
        var url = fixture.Server.Url("/echo?tag=柴犬");
        var directory = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Echo\n\nrequest:\n  headers:\n    - name: X-From-Collection\n      value: c\n"),
            ("api/folder.yml", "info:\n  name: API\n  type: folder\n\nrequest:\n  headers:\n    - name: x-from-collection\n      value: folder wins\n"),
            ("api/create.yml", $"info:\n  name: Create a shiba\n  type: http\n  seq: 1\n\nhttp:\n  method: PUT\n  url: \"{url}\"\n  headers:\n    - name: X-Dup\n      value: \"1\"\n    - name: x-dup\n      value: \"2\"\n    - name: X-Off\n      value: \"no\"\n      disabled: true\n  body:\n    type: json\n    data: |-\n      {{\n        \"name\": \"柴犬\"\n      }}\n  auth:\n    type: bearer\n    token: t\n\nsettings:\n  followRedirects: false\n  timeout: 3000\n"));
        var services = WithFolder(directory);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await vm.Collections.OpenAsync(directory);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows[1]);
        var request = vm.Collections.Rows.Single(r => r.Name == "Create a shiba");

        await vm.OpenCollectionRowCommand.ExecuteAsync(request);

        var tab = Assert.Single(vm.Tabs);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("Create a shiba", tab.Title);
        Assert.Equal("Echo › API › create.yml", tab.Source);
        // Decision 130: the request's Bearer auth is sent, so there's nothing to say about it.
        Assert.Null(tab.Notes);
        Assert.False(tab.FollowRedirects);
        Assert.Equal(3m, tab.TimeoutSeconds);
        // Decision 105: the request's own headers are its rows, and what INU, the collection, and
        // the folder add is shown above them, read-only, the collection's marked as replaced.
        Assert.Equal(["X-Dup", "x-dup", "X-Off"], tab.Headers.Select(h => h.Name));
        Assert.False(tab.Headers.Single(h => h.Name == "X-Off").IsEnabled);
        Assert.All(tab.Headers, h => Assert.Equal(HeaderAuto.None, h.Auto));
        Assert.Equal(
            ["Host from INU", "User-Agent from INU", "Accept from INU", "X-From-Collection from Echo (replaced)", "x-from-collection from API", "Authorization from Bearer token auth", "Content-Length from INU", "Content-Type from INU"],
            tab.InheritedHeaders.Select(h => $"{h.Name} from {h.From}{(h.Replaced ? " (replaced)" : "")}"));
        Assert.Equal(new Uri(url).Authority, tab.InheritedHeaders[0].Value);
        Assert.Equal("Bearer t", tab.InheritedHeaders.Single(h => h.IsAuth).Value);
        Assert.Contains("Authorization (Bearer token auth)", tab.InheritedSummary, StringComparison.Ordinal);
        Assert.Equal("application/json", tab.InheritedHeaders[^1].Value);
        Assert.Equal("JSON", tab.SelectedBodyKind!.Label);
        Assert.Equal("{\n  \"name\": \"柴犬\"\n}", tab.Body.Text);
        Assert.False(tab.HasUnsavedChanges);

        // What the tab sends is byte for byte what Core prepared, sent straight through the engine.
        var prepared = (await CollectionRequestPreparer.PrepareAsync(vm.Collections.Open[0], (CollectionRequest)request.Item, new PhysicalFileSystem(), Token)).Request!;
        var direct = await services.Engine.SendAsync(prepared.ToRequestSpec(), prepared.Options, Token);
        await tab.SendAsync();

        Assert.Null(tab.RequestError);
        var sent = Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);
        Assert.Equal(Encoding.UTF8.GetString(direct.Response!.Body.ReadAll().Span), sent);
        Assert.StartsWith("PUT /echo?tag=", sent, StringComparison.Ordinal);
        Assert.Contains("\r\nx-from-collection: folder wins\r\nX-Dup: 1\r\nx-dup: 2\r\nAuthorization: Bearer t\r\nContent-Length: 22\r\nContent-Type: application/json\r\n\r\n{\n  \"name\": \"柴犬\"\n}", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Off", sent, StringComparison.Ordinal);

        // Choosing it again selects the tab it's already in.
        vm.NewTabCommand.Execute(null);
        await vm.OpenCollectionRowCommand.ExecuteAsync(request);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal(2, vm.Tabs.Count);
    }

    [AvaloniaFact]
    public async Task A_collection_tab_sends_its_variables_filled_in_as_inu_run_does_and_names_what_nothing_sets()
    {
        // M10 (decision 123): the tab and inu run prepare through the same Core code. With no
        // environment to choose in the window yet, the request's, folders', and collection's variables apply.
        var directory = await WriteCollectionAsync(
            ("opencollection.yml", $"opencollection: 1.0.0\n\ninfo:\n  name: Vars\n\nrequest:\n  variables:\n    - name: base\n      value: \"{fixture.Server.Url("/echo")}\"\n    - name: who\n      value: collection\n"),
            ("api/folder.yml", "info:\n  name: API\n  type: folder\n\nrequest:\n  variables:\n    - name: who\n      value: folder\n"),
            ("api/get.yml", "info:\n  name: Get\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{{base}}/{{who}}/{{id}}?q={{missing}}\"\n  headers:\n    - name: X-Id\n      value: \"{{id}}\"\n\nruntime:\n  variables:\n    - name: id\n      value: \"7\"\n"));
        var services = WithFolder(directory);
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await vm.Collections.OpenAsync(directory);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows[1]);
        var request = vm.Collections.Rows.Single(r => r.Name == "Get");
        await vm.OpenCollectionRowCommand.ExecuteAsync(request);
        var tab = Assert.Single(vm.Tabs);

        var prepared = (await CollectionRequestPreparer.PrepareAsync(vm.Collections.Open[0], (CollectionRequest)request.Item, new PhysicalFileSystem(), Token)).Request!;
        var direct = await services.Engine.SendAsync(prepared.ToRequestSpec(), prepared.Options, Token);
        await tab.SendAsync();

        Assert.Null(tab.RequestError);
        var sent = Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);
        Assert.Equal(Encoding.UTF8.GetString(direct.Response!.Body.ReadAll().Span), sent);
        Assert.StartsWith("GET /echo/folder/7?q={{missing}} HTTP/1.1\r\n", sent, StringComparison.Ordinal);
        Assert.Contains("\r\nX-Id: 7\r\n", sent, StringComparison.Ordinal);
        Assert.Contains("{{missing}} isn't set in the request, its folders, the collection, or INU's global variables", tab.Notes, StringComparison.Ordinal);

        // The tab still shows the request as its file holds it, references and all (decision 105).
        Assert.Equal("{{base}}/{{who}}/{{id}}?q={{missing}}", tab.Url);
    }

    [AvaloniaFact]
    public async Task A_multipart_request_opens_but_says_why_its_body_cannot_be_sent_until_another_type_replaces_it()
    {
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "Forms"));

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Upload avatar"));
        var tab = vm.SelectedTab!;
        await tab.SendCommand.ExecuteAsync(null);

        Assert.True(tab.ShowsFixedBody);
        Assert.Contains("multipart form", tab.FixedBodyDescription, StringComparison.Ordinal);
        Assert.Contains("multipart form", tab.RequestError, StringComparison.Ordinal);
        Assert.Null(tab.Response);
    }

    [AvaloniaFact]
    public async Task A_file_body_says_which_file_it_sends_and_a_WebSocket_request_says_INU_does_not_send_it()
    {
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "Forms"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "realtime"));

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Upload raw"));
        var raw = vm.SelectedTab!;
        Assert.True(raw.ShowsFixedBody);
        Assert.Contains("Sends the file forms/data/avatar.bin as image/png", raw.FixedBodyDescription, StringComparison.Ordinal);
        Assert.Equal("image/png", raw.InheritedHeaders.Single(h => h.Name == "Content-Type").Value);
        Assert.True(raw.TryBuildContent(out var content, out _));
        Assert.Equal(((CollectionRequest)vm.Collections.Rows.Single(r => r.Name == "Upload raw").Item).Body, content.Body);

        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Ticker"));
        Assert.Contains("a WebSocket request", vm.OpenError, StringComparison.Ordinal);
        Assert.Same(raw, vm.SelectedTab);
        Assert.Equal("WS", vm.Collections.Rows.Single(r => r.Name == "Ticker").Method);
    }

    [AvaloniaFact]
    public async Task Files_that_cannot_be_read_are_rows_with_their_line_and_a_broken_collection_file_is_an_error()
    {
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();

        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "broken"));
        var tabs = vm.Collections.Rows.Single(r => r.Name == "tab-indent.yml");
        Assert.True(tabs.IsBroken);
        Assert.Equal("!", tabs.Glyph);
        Assert.StartsWith("Line 3, column 1: A tab indents this line.", tabs.Error, StringComparison.Ordinal);
        await vm.OpenCollectionRowCommand.ExecuteAsync(tabs);
        Assert.Single(vm.Tabs);

        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "broken-root"));
        Assert.StartsWith("Couldn't open the collection: opencollection.yml, line 4, column 4:", vm.Collections.Error, StringComparison.Ordinal);
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api", "users"));
        Assert.Contains("isn't a Bruno collection", vm.Collections.Error, StringComparison.Ordinal);
        Assert.Single(vm.Collections.Open);
    }

    [AvaloniaFact]
    public async Task Open_collections_are_saved_and_open_again_at_the_next_start_and_a_missing_one_says_why()
    {
        var directory = NewDirectory();
        var moved = await WriteCollectionAsync(("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: Moved\n"));
        await using (var first = new MainWindowViewModel(Services(directory)))
        {
            await first.StartAsync();
            await first.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api"));
            await first.Collections.OpenAsync(moved);
            await first.Collections.OpenAsync(Path.Combine(Fixtures, "hand-edited"));
            first.Collections.CloseCommand.Execute(first.Collections.Rows.Single(r => r.Name == "Hand edited"));
            await first.Settings.Saving;
        }

        Directory.Delete(moved, recursive: true);
        await using var second = new MainWindowViewModel(Services(directory));
        await second.StartAsync();
        await second.RestoringCollections;

        Assert.Equal(["Orders API"], second.Collections.Open.Select(c => c.Name));
        Assert.Contains("isn't a Bruno collection", second.Collections.Error, StringComparison.Ordinal);
        await second.Settings.Saving;
        Assert.Equal([Path.Combine(Fixtures, "orders-api")], second.Settings.OpenCollections);
    }

    [AvaloniaFact]
    public async Task Opening_a_collection_again_reads_it_again_in_the_same_place()
    {
        var directory = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: Changing\n"),
            ("one.yml", "info:\n  name: One\n  type: http\nhttp:\n  url: http://api.test/1\n"));
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();
        await vm.Collections.OpenAsync(directory);
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "hand-edited"));
        await File.WriteAllTextAsync(Path.Combine(directory, "two.yml"), "info:\n  name: Two\n  type: http\n  seq: 2\nhttp:\n  url: http://api.test/2\n", Token);

        await vm.Collections.OpenAsync(directory + Path.DirectorySeparatorChar);

        Assert.Equal(["Changing", "Hand edited"], vm.Collections.Open.Select(c => c.Name));
        Assert.Equal(["▾Changing", "  GET One", "  GET Two", "▾Hand edited"], Shown(vm.Collections).Take(4));
    }

    [AvaloniaFact]
    public async Task In_the_window_Ctrl_O_opens_a_collection_and_the_keyboard_walks_and_opens_its_tree()
    {
        var picker = new FakeFolderPicker(Path.Combine(Fixtures, "orders-api"));
        await using var vm = new MainWindowViewModel(Services() with { Folders = picker });
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await vm.StartAsync();

        window.KeyPressQwerty(PhysicalKey.O, RawInputModifiers.Control);
        await WaitUntilAsync(() => vm.Collections.Rows.Count > 0, because: "the collection to open");
        Assert.Equal(1, picker.Asked);
        Assert.Same(window.Named<TabItem>("CollectionsTab"), window.Named<TabControl>("Sidebar").SelectedItem);

        var list = window.Named<ListBox>("CollectionList");
        vm.Collections.SelectedRow = vm.Collections.Rows.Single(r => r.Name == "Users");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(list.ContainerFromItem(vm.Collections.SelectedRow)!.Focus(), "the row takes the focus");
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Assert.True(vm.Collections.SelectedRow!.IsExpanded);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(list.IsKeyboardFocusWithin, "expanding a folder keeps the focus in the list");
        vm.Collections.SelectedRow = vm.Collections.Rows.Single(r => r.Name == "Get user");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitUntilAsync(() => vm.SelectedTab?.RequestName == "Get user", because: "the request to open");
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Assert.Equal("Users", vm.Collections.SelectedRow!.Name);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Assert.False(vm.Collections.SelectedRow!.IsExpanded);

        await WaitUntilAsync(() => window.Named<TextBlock>("RequestSource").IsEffectivelyVisible, because: "the tab's source line");
        Assert.Equal("Orders API › Users › get-user.yml", window.Named<TextBlock>("RequestSource").Text);
        // The Users folder's Bearer token is sent (decision 130): its {{token}}, which no environment sets, is what's said.
        Assert.Contains("{{token}} isn't set", vm.SelectedTab!.Notes ?? "", StringComparison.Ordinal);
        Assert.Contains(vm.SelectedTab!.InheritedHeaders, h => h is { IsAuth: true, Value: "Bearer {{token}}", From: "Bearer token auth, Users" });
        using var frame = window.CaptureRenderedFrame();
        Frames.Keep(frame, "collections-sidebar");
        window.Close();
    }
}
