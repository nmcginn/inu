using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Inu.App.ViewModels;
using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M15 and M23 in the window (decisions 118, 121): a <c>.bru</c> collection opens, browses, sends,
/// and is written as a YAML one is; files Bruno can't read are rows with their line; and a change
/// outside INU reaches the sidebar and the tabs.
/// </summary>
public sealed class BruCollectionTests(ServerFixture fixture)
{
    private static readonly string Fixtures = CollectionTests.Fixtures;

    private static string[] Shown(CollectionsViewModel collections) =>
        [.. collections.Rows.Select(r => $"{new string(' ', r.Depth * 2)}{r.Glyph}{(r.Method.Length > 0 ? r.Method + " " : "")}{r.Name}".TrimEnd())];

    /// <summary>Writes a file as another program would, its time moved on so even a same-size rewrite has a new stamp.</summary>
    private static async Task WriteAsync(string root, string relative, string text)
    {
        var path = Path.Join(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UtcNow.AddMinutes(-1);
        await File.WriteAllTextAsync(path, text, Token);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(2));
    }

    private static string Create(string url, string version) =>
        $"meta {{\n  name: Create a shiba\n  type: http\n  seq: 1\n}}\n\nput {{\n  url: {url}\n  body: json\n  auth: bearer\n}}\n\n"
        + $"headers {{\n  X-Dup: 1\n  x-dup: 2\n  X-Version: {version}\n  ~X-Off: no\n}}\n\nauth:bearer {{\n  token: t\n}}\n\n"
        + "body:json {\n  {\n    \"name\": \"柴犬\"\n  }\n}\n\nsettings {\n  encodeUrl: true\n  timeout: 3000\n  followRedirects: false\n}\n";

    /// <summary>A .bru collection with a header from collection.bru, one replacing it from the folder's folder.bru, and a request that sends to /echo.</summary>
    private static async Task<string> WriteCollectionAsync(string url)
    {
        var root = NewDirectory();
        await WriteAsync(root, "bruno.json", "{\n  \"version\": \"1\",\n  \"name\": \"Echo\",\n  \"type\": \"collection\"\n}\n");
        await WriteAsync(root, "collection.bru", "headers {\n  X-From-Collection: c\n}\n");
        await WriteAsync(root, "api/folder.bru", "meta {\n  name: API\n}\n\nheaders {\n  x-from-collection: folder wins\n}\n");
        await WriteAsync(root, "api/create.bru", Create(url, "v1"));
        return root;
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

    private static string Echoed(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    [AvaloniaFact]
    public async Task A_bru_collection_lists_the_same_tree_as_its_YAML_twin()
    {
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();

        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "bru-orders-api"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "Users"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "realtime"));
        var bru = Shown(vm.Collections);
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "Users" && r.Collection.FormatName == "OpenCollection YAML"));
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "realtime" && r.Collection.FormatName == "OpenCollection YAML"));

        Assert.Null(vm.Collections.Error);
        Assert.Equal(
            ["▾Orders API", "  ▾Users", "    GET Get user", "    POST Create user", "    DELETE Delete user", "  ▸Forms", "  ▸graphql", "  ▾realtime", "    WS Ticker", "    gRPC Orders stream", "  GET Health"],
            bru);
        Assert.Equal(bru, Shown(vm.Collections)[bru.Length..]);
    }

    [AvaloniaFact]
    public async Task A_bru_request_opens_as_its_file_holds_it_and_sends_exactly_what_Core_prepared()
    {
        var url = fixture.Server.Url("/echo?tag=柴犬");
        var root = await WriteCollectionAsync(url);
        var services = Services();
        await using var vm = await StartedWithAsync(root);

        var tab = await OpenAsync(vm, "Create a shiba");

        Assert.Equal("Echo › API › create.bru", tab.Source);
        // Decision 130: the request's Bearer auth is sent, so there's nothing to say about it.
        Assert.Null(tab.Notes);
        Assert.False(tab.FollowRedirects);
        Assert.Equal(3m, tab.TimeoutSeconds);
        Assert.Equal(["X-Dup", "x-dup", "X-Version", "X-Off"], tab.Headers.Select(h => h.Name));
        Assert.False(tab.Headers.Single(h => h.Name == "X-Off").IsEnabled);
        Assert.Equal(
            ["Host from INU", "User-Agent from INU", "Accept from INU", "X-From-Collection from Echo (replaced)", "x-from-collection from API", "Authorization from Bearer token auth", "Content-Length from INU", "Content-Type from INU"],
            tab.InheritedHeaders.Select(h => $"{h.Name} from {h.From}{(h.Replaced ? " (replaced)" : "")}"));
        Assert.Equal("Bearer t", tab.InheritedHeaders.Single(h => h.IsAuth).Value);
        Assert.Equal("JSON", tab.SelectedBodyKind!.Label);
        Assert.Equal("{\n  \"name\": \"柴犬\"\n}", tab.Body.Text);
        Assert.False(tab.HasUnsavedChanges);

        var row = vm.Collections.Rows.Single(r => r.Name == "Create a shiba");
        var prepared = (await CollectionRequestPreparer.PrepareAsync(row.Collection, (CollectionRequest)row.Item, new PhysicalFileSystem(), Token)).Request!;
        var direct = await services.Engine.SendAsync(prepared.ToRequestSpec(), prepared.Options, Token);
        await tab.SendAsync();

        Assert.Null(tab.RequestError);
        Assert.Equal(Encoding.UTF8.GetString(direct.Response!.Body.ReadAll().Span), Echoed(tab));
        Assert.StartsWith("PUT /echo?tag=", Echoed(tab), StringComparison.Ordinal);
        Assert.Contains("\r\nx-from-collection: folder wins\r\nX-Dup: 1\r\nx-dup: 2\r\nX-Version: v1\r\nAuthorization: Bearer t\r\nContent-Length: 22\r\nContent-Type: application/json\r\n\r\n{\n  \"name\": \"柴犬\"\n}", Echoed(tab), StringComparison.Ordinal);
        Assert.DoesNotContain("X-Off", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_bru_tab_saves_its_edits_into_its_file_changing_only_what_was_edited_and_then_has_nothing_left_to_save()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Create a shiba");
        var file = Path.Join(root, "api", "create.bru");
        var original = await File.ReadAllTextAsync(file, Token);

        Assert.Equal("Save these edits to create.bru (Ctrl+S, or Cmd+S on macOS). Invalid certificates (-k) are this tab's only, and aren't saved.", tab.SaveHint);
        Assert.True(tab.SaveCommand.CanExecute(null));

        // A query parameter and a path parameter, which the tab lists query first and the file keeps in a block each.
        tab.Url = url + "/:id?edited=1";
        tab.Params.Single(p => p.Name == "id").Value = "7";
        Dispatcher.UIThread.RunJobs();
        Assert.True(tab.HasUnsavedChanges);
        await tab.SaveCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(tab.SaveError);
        Assert.False(tab.HasUnsavedChanges);
        Assert.Equal(
            original
                .Replace($"  url: {url}\n", $"  url: {url}/:id?edited=1\n", StringComparison.Ordinal)
                .Replace("headers {", "params:query {\n  edited: 1\n}\n\nparams:path {\n  id: 7\n}\n\nheaders {", StringComparison.Ordinal),
            await File.ReadAllTextAsync(file, Token));

        await tab.SendAsync();
        Assert.StartsWith("PUT /echo/7?edited=1 ", Echoed(tab), StringComparison.Ordinal);

        // What a .bru file can't hold is said, and the file stays as it was.
        var saved = await File.ReadAllTextAsync(file, Token);
        tab.Method = "Put";
        Dispatcher.UIThread.RunJobs();
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Equal("a .bru file keeps the method in one case: Bruno writes it in lower case and sends it in upper case, so 'Put' can't be saved as typed. Use PUT.", tab.SaveError);
        Assert.Equal(saved, await File.ReadAllTextAsync(file, Token));
    }

    [AvaloniaFact]
    public async Task The_sidebar_creates_renames_and_moves_bru_requests_each_as_one_bru_file()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Create a shiba");
        Assert.True(vm.NewRequestCommand.CanExecute(vm.Collections.Rows.Single(r => r.Name == "API")));

        vm.RenameRequestCommand.Execute(vm.Collections.Rows.Single(r => r.Name == "Create a shiba"));
        var rename = vm.RequestFile!;
        rename.Name = "Create a dog";
        Assert.Equal("Saved as api/Create a dog.bru in Echo.", rename.FileHint);
        await rename.CommitCommand.ExecuteAsync(null);

        var renamed = Path.Join(root, "api", "Create a dog.bru");
        Assert.Null(vm.RequestFile);
        Assert.False(File.Exists(Path.Join(root, "api", "create.bru")));
        Assert.Equal(Create(fixture.Server.Url("/echo"), "v1").Replace("name: Create a shiba", "name: Create a dog", StringComparison.Ordinal), await File.ReadAllTextAsync(renamed, Token));
        Assert.Equal(renamed, tab.CollectionPath);

        vm.MoveRequestCommand.Execute(vm.Collections.Rows.Single(r => r.Name == "Create a dog"));
        var move = vm.RequestFile!;
        move.SelectedFolder = move.Folders.Single(f => f.Folder.Path == root);
        await move.CommitCommand.ExecuteAsync(null);

        var moved = Path.Join(root, "Create a dog.bru");
        Assert.True(File.Exists(moved));
        Assert.Equal(moved, tab.CollectionPath);

        vm.NewRequestCommand.Execute(vm.Collections.Rows.Single(r => r.Name == "API"));
        var create = vm.RequestFile!;
        create.Name = "Health";
        create.Url = "http://localhost/health";
        Assert.Equal("Saved as api/Health.bru in Echo.", create.FileHint);
        await create.CommitCommand.ExecuteAsync(null);
        Assert.StartsWith("meta {\n  name: Health\n  type: http\n  seq: 1\n}\n\nget {\n  url: http://localhost/health\n  body: none\n  auth: inherit\n}\n", await File.ReadAllTextAsync(Path.Join(root, "api", "Health.bru"), Token), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Save_to_collection_offers_a_bru_collection_s_folders_and_saves_a_bru_file_into_one()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(root);
        var tab = vm.Tabs[0];
        tab.Url = fixture.Server.Url("/echo?q=柴犬");
        await tab.SendAsync();

        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = Assert.IsType<SaveToCollectionViewModel>(vm.SaveToCollection);
        await panel.Loading;
        panel.SelectedFolder = panel.Folders.Single(f => f.Display == "Echo › API");
        panel.Name = "Search.bru";
        Assert.Equal("Saved as api/Search.bru in Echo.", panel.FileHint);
        panel.Name = "folder";
        Assert.Equal("a request can't be called 'folder': Bruno reads folder.bru as the folder's or collection's own settings. Choose another name.", panel.NameProblem);
        panel.Name = "Search";
        await panel.SaveCommand.ExecuteAsync(null);

        var file = Path.Join(root, "api", "Search.bru");
        Assert.Null(panel.Error);
        Assert.Equal(file, panel.SavedFile);
        Assert.StartsWith("meta {\n  name: Search\n  type: http\n  seq: 2\n}\n\nget {\n  url: " + fixture.Server.Url("/echo?q=柴犬") + "\n", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
        Assert.Equal(file, vm.Collections.SelectedRow?.Item.Path);
    }

    [AvaloniaFact]
    public async Task Bru_files_Bruno_cannot_read_are_rows_with_their_line_and_a_broken_bruno_json_is_an_error()
    {
        await using var vm = new MainWindowViewModel(Services());
        await vm.StartAsync();

        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "bru-broken"));
        var unknown = vm.Collections.Rows.Single(r => r.Name == "unknown-block.bru");
        Assert.True(unknown.IsBroken);
        Assert.StartsWith("Line 11, column 1: 'x-team' isn't a block Bruno reads", unknown.Error, StringComparison.Ordinal);
        Assert.Contains(vm.Collections.Rows, r => r.Name == "Good");

        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "bru-broken-root"));
        Assert.StartsWith("Couldn't open the collection: bruno.json, line 5, column 1:", vm.Collections.Error, StringComparison.Ordinal);
        Assert.Single(vm.Collections.Open);
    }

    [AvaloniaFact]
    public async Task A_bru_request_or_folder_bru_changed_outside_INU_reaches_its_tab_as_a_YAML_change_does()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        await OpenAsync(vm, "Create a shiba");

        await WriteAsync(root, "api/create.bru", Create(url, "v2"));
        await vm.Collections.CheckForChangesAsync();

        var reloaded = vm.SelectedTab!;
        Assert.Equal("Reloaded, because create.bru changed outside INU.", reloaded.FileChange);
        Assert.Equal("v2", reloaded.Headers.Single(h => h.Name == "X-Version").Value);

        reloaded.Headers.Add(new HeaderRowViewModel("X-Mine", "1"));
        await WriteAsync(root, "api/folder.bru", "meta {\n  name: API\n}\n\nheaders {\n  x-from-collection: changed\n}\n");
        await vm.Collections.CheckForChangesAsync();

        Assert.Equal("The folder.bru of API changed outside INU. What it gives this request is up to date above, and this tab's edits are kept.", vm.SelectedTab!.FileChange);
        Assert.Equal("changed", vm.SelectedTab.InheritedHeaders.Single(h => h.Name == "x-from-collection").Value);
        Assert.Equal("1", vm.SelectedTab.Headers.Single(h => h.Name == "X-Mine").Value);
    }
}
