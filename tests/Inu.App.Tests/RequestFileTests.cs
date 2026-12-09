using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M9's New request, Rename, and Move in the collections sidebar (decision 95): each changes one
/// request file and no other, the sidebar shows the request where it now is, a new request opens
/// ready to send, open tabs follow a request that moved, and a refusal is said in the panel with
/// nothing changed.
/// </summary>
public sealed class RequestFileTests(ServerFixture fixture)
{
    /// <summary>A collection with two folders: users (with a folder header) and forms, and two requests in users.</summary>
    private static async Task<string> WriteCollectionAsync(string url)
    {
        var root = NewDirectory();
        var files = new Dictionary<string, string>
        {
            ["opencollection.yml"] = "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n",
            ["users/folder.yml"] = "info:\n  name: Users\n  type: folder\n  seq: 1\n\nrequest:\n  headers:\n    - name: X-Team\n      value: payments\n",
            ["forms/folder.yml"] = "info:\n  name: Forms\n  type: folder\n  seq: 2\n",
            ["users/get-user.yml"] = $"# kept as written\ninfo:\n  name: Get user\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}\n\nx-owner: someone\n",
            ["users/list-users.yml"] = $"info:\n  name: List users\n  type: http\n  seq: 2\n\nhttp:\n  method: GET\n  url: {url}?all=1\n",
        };
        foreach (var (path, text) in files)
        {
            var full = Path.Join(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        return root;
    }

    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllBytes);

    private static void AssertOnlyChanged(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after, params string[] changed)
    {
        foreach (var (file, bytes) in before.Where(b => !changed.Contains(b.Key)))
        {
            Assert.True(after.TryGetValue(file, out var now) && bytes.AsSpan().SequenceEqual(now), $"{file} changed or went");
        }

        Assert.Empty(after.Keys.Except(before.Keys).Except(changed));
    }

    private static async Task<MainWindowViewModel> StartedWithAsync(AppServices services, string root)
    {
        var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        await vm.Collections.OpenAsync(root);
        Assert.Null(vm.Collections.Error);
        return vm;
    }

    private static CollectionRowViewModel Row(MainWindowViewModel vm, string name)
    {
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder && !r.IsExpanded).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        return vm.Collections.Rows.Single(r => r.Name == name);
    }

    private static string Echoed(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    [AvaloniaFact]
    public async Task A_new_request_is_Bruno_s_new_file_last_in_its_folder_selected_in_the_sidebar_and_open_ready_to_send()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(Services(), root);
        var before = Snapshot(root);

        vm.NewRequestCommand.Execute(Row(vm, "Get user"));
        var panel = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        Assert.Equal("New request", panel.Heading);
        Assert.Equal("In Shop › Users", panel.Where);
        Assert.Equal("GET", panel.Method);
        panel.Method = "POST";
        panel.Url = url + "?q=柴犬";
        panel.Name = "Create: user";
        Assert.Equal("Create- user", panel.FileName);
        Assert.Equal("Saved as users/Create- user.yml in Shop.", panel.FileHint);
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Null(panel.Error);
        Assert.Null(vm.RequestFile);
        var file = Path.Join(root, "users", "Create- user.yml");
        AssertOnlyChanged(before, Snapshot(root), "users/Create- user.yml");
        Assert.Contains("  seq: 3\n", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
        Assert.Equal(file, vm.Collections.SelectedRow?.Item.Path);
        Assert.Equal("Create: user", vm.Collections.SelectedRow?.Name);

        // Open in a tab, as Bruno opens a new request: the folder's header, the URL, and it sends.
        var tab = vm.SelectedTab!;
        Assert.Equal(file, tab.CollectionPath);
        Assert.Equal("Create: user", tab.Title);
        Assert.Equal("POST", tab.Method);
        Assert.Contains(tab.InheritedHeaders, h => h.Name == "X-Team" && h.Value == "payments" && h.From == "Users");
        await tab.SendAsync();
        Assert.StartsWith("POST /echo?q=", Echoed(tab), StringComparison.Ordinal);
        Assert.Contains("\r\nX-Team: payments\r\n", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Renaming_a_request_changes_only_its_file_the_file_name_follows_the_name_until_typed_and_its_tab_follows()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(Services(), root);
        await vm.OpenCollectionRowCommand.ExecuteAsync(Row(vm, "Get user"));
        var tab = vm.SelectedTab!;
        var before = Snapshot(root);

        vm.RenameRequestCommand.Execute(Row(vm, "Get user"));
        var panel = vm.RequestFile!;
        Assert.Equal("Rename request", panel.Heading);
        Assert.Equal("Get user: users/get-user.yml in Shop", panel.Where);
        Assert.Equal("Get user", panel.Name);
        Assert.Equal("get-user", panel.FileName);

        panel.Name = "Fetch user";
        Assert.Equal("Fetch user", panel.FileName);
        panel.FileName = "fetch-user";
        panel.Name = "Fetch a user";
        Assert.Equal("fetch-user", panel.FileName);
        Assert.Equal("Saved as users/fetch-user.yml in Shop.", panel.FileHint);
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Null(vm.RequestFile);
        var after = Snapshot(root);
        AssertOnlyChanged(before, after, "users/get-user.yml", "users/fetch-user.yml");
        Assert.False(after.ContainsKey("users/get-user.yml"));
        Assert.Equal(
            Encoding.UTF8.GetString(before["users/get-user.yml"]).Replace("name: Get user", "name: Fetch a user", StringComparison.Ordinal),
            Encoding.UTF8.GetString(after["users/fetch-user.yml"]));

        var file = Path.Join(root, "users", "fetch-user.yml");
        Assert.Equal(file, vm.Collections.SelectedRow?.Item.Path);
        Assert.Equal(file, tab.CollectionPath);
        Assert.Equal("Fetch a user", tab.Title);
        Assert.Equal("Shop › Users › fetch-user.yml", tab.Source);

        // Opening it from the sidebar finds the tab it's already in.
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.SelectedRow);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Single(vm.Tabs);
    }

    [AvaloniaFact]
    public async Task A_name_that_can_t_be_a_file_is_said_as_typed_and_one_taken_when_renaming_leaves_everything_as_it_was()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(Services(), root);
        var before = Snapshot(root);

        vm.RenameRequestCommand.Execute(Row(vm, "Get user"));
        var panel = vm.RequestFile!;
        panel.Name = "two\tparts";
        Assert.Equal("a request's name is one line, without tabs, line breaks, or other control characters.", panel.NameProblem);
        Assert.False(panel.CommitCommand.CanExecute(null));
        panel.Name = "Users?";
        Assert.Null(panel.NameProblem);
        Assert.Equal("Users-", panel.FileName);
        panel.FileName = "CON";
        Assert.Equal("'CON' is a device name on Windows and can't be a file there. Choose another name.", panel.NameProblem);
        Assert.Null(panel.FileHint);

        panel.FileName = "List-Users";
        Assert.Null(panel.NameProblem);
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Same(panel, vm.RequestFile);
        Assert.Equal("Users already has list-users.yml, which Windows and macOS would take for the same file as List-Users.yml. Choose another file name.", panel.Error);
        AssertOnlyChanged(before, Snapshot(root));

        panel.CloseCommand.Execute(null);
        Assert.Null(vm.RequestFile);
    }

    [AvaloniaFact]
    public async Task A_moved_request_goes_last_in_the_other_folder_and_its_tabs_follow_it_showing_that_folder_s_headers_and_keeping_their_edits()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(Services(), root);
        await vm.OpenCollectionRowCommand.ExecuteAsync(Row(vm, "Get user"));
        var untouched = vm.SelectedTab!;
        Assert.Contains(untouched.InheritedHeaders, h => h.Name == "X-Team");
        await vm.OpenCollectionRowCommand.ExecuteAsync(Row(vm, "List users"));
        var edited = vm.SelectedTab!;
        edited.Url += "&edited=1";
        var before = Snapshot(root);

        vm.MoveRequestCommand.Execute(Row(vm, "Get user"));
        var panel = vm.RequestFile!;
        Assert.Equal("Move request", panel.Heading);
        Assert.Equal(["Shop", "Shop › Forms"], panel.Folders.Select(f => f.Display));
        panel.SelectedFolder = panel.Folders[1];
        Assert.Equal("Moves to forms/get-user.yml, last in Forms.", panel.FileHint);
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Null(vm.RequestFile);
        var after = Snapshot(root);
        AssertOnlyChanged(before, after, "users/get-user.yml", "forms/get-user.yml");
        Assert.Equal(before["users/get-user.yml"], after["forms/get-user.yml"]);
        Assert.Equal(Path.Join(root, "forms", "get-user.yml"), vm.Collections.SelectedRow?.Item.Path);

        // The tab follows the file, and what the new folder gives it shows above its own rows (decision 105).
        var followed = vm.Tabs.Single(t => t.Title == "Get user");
        Assert.Same(untouched, followed);
        Assert.Equal(Path.Join(root, "forms", "get-user.yml"), followed.CollectionPath);
        Assert.DoesNotContain(followed.InheritedHeaders, h => h.Name == "X-Team");
        Assert.Equal("Shop › Forms › get-user.yml", followed.Source);
        Assert.False(followed.HasEdits);
        Assert.Same(edited, vm.SelectedTab);

        // An edited tab keeps its edits, and sends what its new folder gives it; Save writes them into the moved file.
        vm.MoveRequestCommand.Execute(Row(vm, "List users"));
        panel = vm.RequestFile!;
        panel.SelectedFolder = panel.Folders.Single(f => f.Display == "Shop › Forms");
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Same(edited, vm.SelectedTab);
        Assert.EndsWith("&edited=1", edited.Url, StringComparison.Ordinal);
        Assert.Equal(Path.Join(root, "forms", "list-users.yml"), edited.CollectionPath);
        Assert.DoesNotContain(edited.InheritedHeaders, h => h.Name == "X-Team");
        Assert.True(edited.HasEdits);
        await edited.SendAsync();
        Assert.DoesNotContain("X-Team", Echoed(edited), StringComparison.Ordinal);
        Assert.Contains("&edited=1 HTTP/1.1", Echoed(edited), StringComparison.Ordinal);
        await edited.SaveCommand.ExecuteAsync(null);
        Assert.Null(edited.SaveError);
        Assert.Contains("&edited=1", await File.ReadAllTextAsync(Path.Join(root, "forms", "list-users.yml"), Token), StringComparison.Ordinal);
        Assert.Contains("  seq: 2\n", await File.ReadAllTextAsync(Path.Join(root, "forms", "list-users.yml"), Token), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_request_changed_on_disk_since_it_was_read_is_left_alone_and_the_next_try_works_on_what_is_there_now()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(Services(), root);
        vm.RenameRequestCommand.Execute(Row(vm, "Get user"));
        var panel = vm.RequestFile!;
        var path = Path.Join(root, "users", "get-user.yml");
        await File.AppendAllTextAsync(path, "docs: edited in Bruno\n", Token);
        var changed = await File.ReadAllBytesAsync(path, Token);
        panel.Name = "Renamed";

        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Equal("get-user.yml has changed on disk since INU read it, so INU left it alone. The collection has been read again, so you can try once more.", panel.Error);
        Assert.Equal(changed, await File.ReadAllBytesAsync(path, Token));

        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Null(vm.RequestFile);
        var text = await File.ReadAllTextAsync(Path.Join(root, "users", "Renamed.yml"), Token);
        Assert.Contains("name: Renamed\n", text, StringComparison.Ordinal);
        Assert.EndsWith("docs: edited in Bruno\n", text, StringComparison.Ordinal);

        // A request deleted meanwhile: said, and nothing left to try.
        vm.RenameRequestCommand.Execute(Row(vm, "List users"));
        panel = vm.RequestFile!;
        File.Delete(Path.Join(root, "users", "list-users.yml"));
        panel.Name = "Gone";
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.EndsWith("it was moved or deleted outside INU. That request isn't in the collection any more.", panel.Error, StringComparison.Ordinal);
        Assert.False(panel.CommitCommand.CanExecute(null));
        Assert.False(File.Exists(Path.Join(root, "users", "Gone.yml")));
    }

    [AvaloniaFact]
    public async Task A_full_disk_is_said_in_the_panel_and_the_request_stays_where_and_as_it_was()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(Services() with { CollectionFiles = new FullDiskFileSystem() }, root);
        var before = Snapshot(root);

        vm.RenameRequestCommand.Execute(Row(vm, "Get user"));
        var panel = vm.RequestFile!;
        panel.Name = "Renamed";
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.StartsWith("couldn't write ", panel.Error, StringComparison.Ordinal);
        Assert.Contains("No space left on device", panel.Error, StringComparison.Ordinal);
        Assert.EndsWith("The request is as it was.", panel.Error, StringComparison.Ordinal);
        AssertOnlyChanged(before, Snapshot(root));
    }

    [AvaloniaFact]
    public async Task In_the_window_the_menu_offers_each_for_what_s_selected_F2_renames_and_Ctrl_Enter_sends_nothing_under_the_panel()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(Services(), root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        window.Named<TabControl>("Sidebar").SelectedItem = window.Named<TabItem>("CollectionsTab");
        Dispatcher.UIThread.RunJobs();
        var list = window.Named<ListBox>("CollectionList");
        var menu = list.ContextMenu!;
        MenuItem Item(string name) => menu.Items.OfType<MenuItem>().Single(m => m.Name == name);

        // A right-click selects the row and opens the menu: on a folder, a new request can go in
        // it; only a request can be renamed or moved.
        void RightClick(CollectionRowViewModel row)
        {
            Dispatcher.UIThread.RunJobs();
            var at = Avalonia.VisualExtensions.TranslatePoint(list.ContainerFromItem(row)!, new Avalonia.Point(40, 8), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.True(menu.IsOpen, "the menu opens on a right-click");
            Assert.Same(row, vm.Collections.SelectedRow);
        }

        var users = Row(vm, "Users");
        RightClick(users);
        Assert.True(Item("NewRequestItem").IsEffectivelyEnabled);
        Assert.False(Item("RenameRequestItem").IsEffectivelyEnabled);
        Assert.False(Item("MoveRequestItem").IsEffectivelyEnabled);
        Assert.Equal(new KeyGesture(Key.F2), Item("RenameRequestItem").InputGesture);
        menu.Close();

        var row = Row(vm, "Get user");
        RightClick(row);
        Assert.True(Item("RenameRequestItem").IsEffectivelyEnabled);
        Assert.True(Item("MoveRequestItem").IsEffectivelyEnabled);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-menu");
        }

        menu.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(list.ContainerFromItem(row)!.Focus());
        window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        var panel = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        Assert.True(window.Named<Panel>("RequestFileOverlay").IsVisible);
        var name = window.Named<TextBox>("RequestFileName");
        await WaitUntilAsync(() => name.IsFocused && name.SelectedText == "Get user", because: "the name, selected");

        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.False(tab.IsSending);
        Assert.Null(tab.Response);

        window.KeyTextInput("Fetch user");
        Assert.Equal("Fetch user", panel.Name);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "rename-request");
        }

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await panel.Working;
        Assert.Null(vm.RequestFile);
        Assert.False(window.Named<Panel>("RequestFileOverlay").IsVisible);
        Assert.True(File.Exists(Path.Join(root, "users", "Fetch user.yml")));
        Assert.Equal("Fetch user", vm.Collections.SelectedRow?.Name);

        // Escape closes without changing anything.
        vm.MoveRequestCommand.Execute(vm.Collections.SelectedRow);
        Dispatcher.UIThread.RunJobs();
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "move-request");
        }

        await WaitUntilAsync(() => window.Named<ComboBox>("RequestFileFolder").IsFocused, because: "the folder to take the focus");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(vm.RequestFile);
        Assert.True(File.Exists(Path.Join(root, "users", "Fetch user.yml")));
        window.Close();
    }
}
