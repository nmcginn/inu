using System.Text;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Storage;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M15 in the window (decision 118): a <c>.bru</c> collection opens, browses, and sends as a YAML
/// one does; files Bruno can't read are rows with their line; a change outside INU reaches the
/// sidebar and the tabs; and nothing in the window offers to write one of its files.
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
        Assert.Contains("Bearer token auth", tab.Notes, StringComparison.Ordinal);
        Assert.False(tab.FollowRedirects);
        Assert.Equal(3m, tab.TimeoutSeconds);
        Assert.Equal(["X-Dup", "x-dup", "X-Version", "X-Off"], tab.Headers.Select(h => h.Name));
        Assert.False(tab.Headers.Single(h => h.Name == "X-Off").IsEnabled);
        Assert.Equal(
            ["Host from INU", "User-Agent from INU", "Accept from INU", "X-From-Collection from Echo (replaced)", "x-from-collection from API", "Content-Length from INU", "Content-Type from INU"],
            tab.InheritedHeaders.Select(h => $"{h.Name} from {h.From}{(h.Replaced ? " (replaced)" : "")}"));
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
        Assert.Contains("\r\nx-from-collection: folder wins\r\nX-Dup: 1\r\nx-dup: 2\r\nX-Version: v1\r\nContent-Length: 22\r\nContent-Type: application/json\r\n\r\n{\n  \"name\": \"柴犬\"\n}", Echoed(tab), StringComparison.Ordinal);
        Assert.DoesNotContain("X-Off", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_bru_tab_can_be_edited_and_sent_but_not_saved_and_the_sidebar_offers_no_file_changes()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Create a shiba");
        var before = await File.ReadAllTextAsync(Path.Join(root, "api", "create.bru"), Token);

        Assert.Equal(BruFormat.ReadOnlyReason, tab.SaveHint);
        Assert.False(tab.SaveCommand.CanExecute(null));
        tab.Url = url + "?edited=1";
        await tab.SendAsync();

        Assert.StartsWith("PUT /echo?edited=1 ", Echoed(tab), StringComparison.Ordinal);
        Assert.True(tab.HasUnsavedChanges);
        Assert.Contains("doesn't save .bru files", tab.UnsavedHint, StringComparison.Ordinal);
        Assert.False(tab.SaveCommand.CanExecute(null));
        Assert.Equal(before, await File.ReadAllTextAsync(Path.Join(root, "api", "create.bru"), Token));

        var request = vm.Collections.Rows.Single(r => r.Name == "Create a shiba");
        var folder = vm.Collections.Rows.Single(r => r.Name == "API");
        Assert.False(vm.NewRequestCommand.CanExecute(folder));
        Assert.False(vm.RenameRequestCommand.CanExecute(request));
        Assert.False(vm.MoveRequestCommand.CanExecute(request));

        // A YAML collection open beside it still offers them.
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api"));
        Assert.True(vm.RenameRequestCommand.CanExecute(vm.Collections.Rows.Single(r => r.Name == "Health" && r.Collection.FormatName == "OpenCollection YAML")));
    }

    [AvaloniaFact]
    public async Task Save_to_collection_offers_only_collections_INU_can_write_and_says_why_when_a_bru_one_is_opened()
    {
        await using var vm = new MainWindowViewModel(Services() with { Folders = new CollectionTests.FakeFolderPicker(Path.Combine(Fixtures, "bru-orders-api")) });
        await vm.StartAsync();
        await vm.Collections.OpenAsync(Path.Combine(Fixtures, "orders-api"));
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();

        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = Assert.IsType<SaveToCollectionViewModel>(vm.SaveToCollection);
        await panel.Loading;
        await panel.OpenCollectionCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Collections.Open.Count);
        Assert.All(panel.Folders, f => Assert.Equal("OpenCollection YAML", f.Collection.FormatName));
        Assert.Equal($"Orders API is a .bru collection. {BruFormat.ReadOnlyReason}", panel.Error);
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
