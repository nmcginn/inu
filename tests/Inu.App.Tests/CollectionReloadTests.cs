using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Storage;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M9's reload on external change (PLAN §4.7, decision 96): when a collection's files change
/// outside INU (Bruno, an editor, git), the sidebar shows the change, a tab that hasn't been
/// edited is opened again from its file keeping its response, and a tab with edits is never
/// overwritten: it says what changed and offers to reload or keep them.
/// </summary>
public sealed class CollectionReloadTests(ServerFixture fixture)
{
    /// <summary>A collection with a folder header, two requests in users, and one at the root.</summary>
    private static async Task<string> WriteCollectionAsync(string url)
    {
        var root = NewDirectory();
        await WriteAsync(root, "opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n");
        await WriteAsync(root, "users/folder.yml", "info:\n  name: Users\n  type: folder\n  seq: 1\n\nrequest:\n  headers:\n    - name: X-Team\n      value: payments\n");
        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "v1"));
        await WriteAsync(root, "users/list-users.yml", $"info:\n  name: List users\n  type: http\n  seq: 2\n\nhttp:\n  method: GET\n  url: {url}?all=1\n");
        await WriteAsync(root, "health.yml", $"info:\n  name: Health\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}?health\n");
        return root;
    }

    private static string GetUser(string url, string name, string version) =>
        $"info:\n  name: {name}\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}\n  headers:\n    - name: X-Version\n      value: {version}\n";

    /// <summary>Writes a file as another program would, its time moved on so even a same-size rewrite has a new stamp.</summary>
    private static async Task WriteAsync(string root, string relative, string text)
    {
        var path = Path.Join(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UtcNow.AddMinutes(-1);
        await File.WriteAllTextAsync(path, text, Token);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(2));
    }

    /// <summary>
    /// <see cref="WriteAsync"/> without yielding to the dispatcher, for a test that must not let a
    /// queued check run between the write and its next step.
    /// </summary>
    private static void WriteWithoutYielding(string root, string relative, string text)
    {
        var path = Path.Join(root, relative);
        var before = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(2));
    }

    /// <summary>The window, with checking left to the test: the timer is too slow to fire on its own.</summary>
    private static async Task<MainWindowViewModel> StartedWithAsync(string root, AppServices? services = null)
    {
        var vm = new MainWindowViewModel(services ?? Services() with { CollectionPollInterval = TimeSpan.FromHours(1) });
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

    /// <summary>The value the tab shows it sends for a header: one of its own rows, or one its folder or collection gives it (decision 105).</summary>
    private static string? Header(RequestTabViewModel tab, string name) =>
        tab.Headers.SingleOrDefault(h => h.Name == name)?.Value ?? tab.InheritedHeaders.SingleOrDefault(h => h.Name == name && h.Enabled && !h.Replaced)?.Value;

    [AvaloniaFact]
    public async Task A_request_changed_outside_INU_reloads_its_untouched_tab_and_the_tab_sends_what_the_file_now_says()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");

        await WriteAsync(root, "users/get-user.yml", GetUser(url + "?v=2", "Fetch user", "v2"));
        await vm.Collections.CheckForChangesAsync();

        Assert.Equal(1, vm.Collections.ChangesTakenIn);
        Assert.Contains(vm.Collections.Rows, r => r.Name == "Fetch user");
        Assert.DoesNotContain(vm.Collections.Rows, r => r.Name == "Get user");
        var reloaded = vm.SelectedTab!;
        Assert.NotSame(tab, reloaded);
        Assert.Single(vm.Tabs);
        Assert.Equal("Fetch user", reloaded.Title);
        Assert.Equal("v2", Header(reloaded, "X-Version"));
        Assert.Equal("payments", Header(reloaded, "X-Team"));
        Assert.Equal("Reloaded, because get-user.yml changed outside INU.", reloaded.FileChange);
        Assert.False(reloaded.OffersReload);
        Assert.Equal("Dismiss", reloaded.DismissLabel);

        await reloaded.SendAsync();
        Assert.StartsWith("GET /echo?v=2 HTTP/1.1\r\n", Echoed(reloaded), StringComparison.Ordinal);
        Assert.Contains("\r\nX-Version: v2\r\n", Echoed(reloaded), StringComparison.Ordinal);

        reloaded.DismissFileChangeCommand.Execute(null);
        Assert.False(reloaded.HasFileChange);
    }

    [AvaloniaFact]
    public async Task A_reloaded_tab_keeps_the_response_it_was_showing()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");
        await tab.SendAsync();
        var response = tab.Response!;

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "v2"));
        await vm.Collections.CheckForChangesAsync();

        var reloaded = vm.SelectedTab!;
        Assert.NotSame(tab, reloaded);
        Assert.Equal("v2", Header(reloaded, "X-Version"));
        Assert.Same(response, reloaded.Response);
        Assert.Null(tab.Response);

        // Still readable: handing it over didn't close what it holds.
        Assert.Contains("\r\nX-Version: v1\r\n", Echoed(reloaded), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_tab_with_edits_is_never_overwritten_it_says_what_changed_and_reloads_only_when_asked()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");
        tab.Headers.Single(h => h.Name == "X-Version").Value = "mine";
        await tab.SendAsync();
        var response = tab.Response!;

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "theirs"));
        await vm.Collections.CheckForChangesAsync();

        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("mine", Header(tab, "X-Version"));
        Assert.Equal("Changed outside INU since this tab opened: get-user.yml. This tab has edits: reload it from the file and lose them, or keep them.", tab.FileChange);
        Assert.True(tab.OffersReload);
        Assert.Equal("Keep my edits", tab.DismissLabel);
        Assert.True(tab.ReloadFromFileCommand.CanExecute(null));

        await tab.ReloadFromFileCommand.ExecuteAsync(null);

        var reloaded = vm.SelectedTab!;
        Assert.NotSame(tab, reloaded);
        Assert.Equal("theirs", Header(reloaded, "X-Version"));
        Assert.Same(response, reloaded.Response);
        Assert.False(reloaded.HasFileChange);
    }

    [AvaloniaFact]
    public async Task Keeping_edits_isn_t_asked_again_for_the_same_change_but_is_for_the_next()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");
        tab.Url = url + "?mine";

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "v2"));
        await vm.Collections.CheckForChangesAsync();
        tab.DismissFileChangeCommand.Execute(null);
        Assert.False(tab.HasFileChange);

        // Another file in the collection changes: this request's file still says what was kept over.
        await WriteAsync(root, "health.yml", $"info:\n  name: Health check\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}?health\n");
        await vm.Collections.CheckForChangesAsync();
        Assert.Equal(2, vm.Collections.ChangesTakenIn);
        Assert.False(tab.HasFileChange);
        Assert.Equal(url + "?mine", tab.Url);

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "v3"));
        await vm.Collections.CheckForChangesAsync();
        Assert.True(tab.OffersReload);
        Assert.Equal(url + "?mine", tab.Url);
    }

    [AvaloniaFact]
    public async Task A_folder_header_changed_outside_INU_updates_every_tab_under_the_folder_in_place_edited_or_not_and_no_other()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var get = await OpenAsync(vm, "Get user");
        var list = await OpenAsync(vm, "List users");
        list.Headers.Add(new HeaderRowViewModel("X-Mine", "1"));
        var health = await OpenAsync(vm, "Health");

        await WriteAsync(root, "users/folder.yml", "info:\n  name: Users\n  type: folder\n  seq: 1\n\nrequest:\n  headers:\n    - name: X-Team\n      value: billing\n");
        await vm.Collections.CheckForChangesAsync();

        // What the folder gives a request is shown above its own rows (decision 105), so the tabs
        // take it where they are, and the edited one keeps its edits with nothing to ask.
        Assert.Equal([get, list, health], vm.Tabs);
        Assert.False(health.HasFileChange);
        Assert.Equal("billing", Header(get, "X-Team"));
        Assert.Equal("Reloaded, because the folder.yml of Users changed outside INU.", get.FileChange);
        Assert.Equal("billing", Header(list, "X-Team"));
        Assert.Equal("1", Header(list, "X-Mine"));
        Assert.False(list.OffersReload);
        Assert.Equal("The folder.yml of Users changed outside INU. What it gives this request is up to date above, and this tab's edits are kept.", list.FileChange);
        Assert.Same(health, vm.SelectedTab);

        await list.SendAsync();
        Assert.Contains("\r\nX-Team: billing\r\nX-Mine: 1\r\n", Echoed(list), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_change_that_sends_the_same_only_renames_the_tab_and_reloads_nothing()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");
        tab.Url = url + "?edited";

        // Renamed, with a comment added: nothing it sends changed, so the edits needn't be in question.
        await WriteAsync(root, "users/get-user.yml", "# a note\n" + GetUser(url, "Get a user", "v1"));
        await vm.Collections.CheckForChangesAsync();

        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("Get a user", tab.Title);
        Assert.Equal(url + "?edited", tab.Url);
        Assert.False(tab.HasFileChange);
    }

    [AvaloniaFact]
    public async Task A_request_deleted_outside_INU_keeps_its_tab_says_so_and_is_taken_up_again_when_it_comes_back()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");
        var path = Path.Join(root, "users", "get-user.yml");
        var text = await File.ReadAllTextAsync(path, Token);

        File.Delete(path);
        await vm.Collections.CheckForChangesAsync();

        Assert.DoesNotContain(vm.Collections.Rows, r => r.Name == "Get user");
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("get-user.yml was deleted or moved outside INU. This tab keeps the request as it is, and takes the file up again if it comes back.", tab.FileChange);
        Assert.False(tab.OffersReload);
        await tab.SendAsync();
        Assert.Contains("\r\nX-Version: v1\r\n", Echoed(tab), StringComparison.Ordinal);

        // A git checkout brings it back, changed: the tab, unedited, takes it up.
        await WriteAsync(root, "users/get-user.yml", text.Replace("value: v1", "value: v9", StringComparison.Ordinal));
        await vm.Collections.CheckForChangesAsync();
        Assert.Equal("v9", Header(vm.SelectedTab!, "X-Version"));
        Assert.Equal("Reloaded, because get-user.yml changed outside INU.", vm.SelectedTab!.FileChange);
    }

    [AvaloniaFact]
    public async Task A_request_that_can_t_be_read_any_more_keeps_its_tab_and_says_where_the_file_is_wrong()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");

        await WriteAsync(root, "users/get-user.yml", "info:\n  name: [unclosed\n");
        await vm.Collections.CheckForChangesAsync();

        Assert.Same(tab, vm.SelectedTab);
        Assert.StartsWith("get-user.yml changed outside INU and can't be read now (get-user.yml, line ", tab.FileChange, StringComparison.Ordinal);
        Assert.EndsWith("This tab keeps the request as it is.", tab.FileChange, StringComparison.Ordinal);
        Assert.Contains(vm.Collections.Rows, r => r.IsBroken && r.Name == "get-user.yml");
        Assert.Equal("v1", Header(tab, "X-Version"));
    }

    [AvaloniaFact]
    public async Task A_tab_that_is_sending_isn_t_replaced_and_can_reload_once_the_send_is_done()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await WriteAsync(root, "users/get-user.yml", GetUser(fixture.Server.Url("/never"), "Get user", "v1"));
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");
        var sending = tab.SendCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.IsSending, because: "the send to start");

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "v2"));
        await vm.Collections.CheckForChangesAsync();

        Assert.Same(tab, vm.SelectedTab);
        Assert.True(tab.IsSending);
        Assert.Equal("Changed outside INU while this request was sending: get-user.yml. Reload it from the file once the send is done, or keep what the tab has.", tab.FileChange);
        Assert.False(tab.ReloadFromFileCommand.CanExecute(null));

        tab.SendCancelCommand.Execute(null);
        await sending;
        Assert.True(tab.ReloadFromFileCommand.CanExecute(null));
        await tab.ReloadFromFileCommand.ExecuteAsync(null);
        Assert.Equal("v2", Header(vm.SelectedTab!, "X-Version"));
        Assert.StartsWith(url, vm.SelectedTab!.Url, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_sidebar_keeps_its_selection_expanded_folders_and_unchanged_rows_when_another_request_changes()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var selected = vm.Collections.Rows.Single(r => r.Name == "List users");
        vm.Collections.SelectedRow = selected;
        var before = vm.Collections.Rows.ToList();

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Fetch user", "v1"));
        await WriteAsync(root, "users/remove-user.yml", $"info:\n  name: Remove user\n  type: http\n  seq: 3\n\nhttp:\n  method: DELETE\n  url: {url}\n");
        await vm.Collections.CheckForChangesAsync();

        Assert.Equal(["Shop", "▾ Users", "Fetch user", "List users", "Remove user", "Health"], vm.Collections.Rows.Select(r => r.Kind == CollectionRowKind.Folder ? $"{r.Glyph} {r.Name}" : r.Name));
        Assert.Same(selected, vm.Collections.SelectedRow);
        Assert.Same(before[0], vm.Collections.Rows[0]);
        Assert.Same(before[1], vm.Collections.Rows[1]);
        Assert.Same(before[^1], vm.Collections.Rows[^1]);

        // The rows kept point at the new read: opening one opens what the file says now.
        var reread = vm.Collections.Open.Single();
        Assert.All(vm.Collections.Rows, r => Assert.Same(reread, r.Collection));
        Assert.Same(reread.FindItem(selected.Item.Path), selected.Item);
    }

    [AvaloniaFact]
    public async Task INU_s_own_changes_are_never_taken_for_changes_made_outside_it()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Get user");

        // While INU is changing the collection, a check doesn't look: what it would find is INU's.
        using (vm.Collections.PauseWatching())
        {
            await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "paused"));
            await vm.Collections.CheckForChangesAsync();
            Assert.Equal(0, vm.Collections.ChangesTakenIn);
        }

        // A rename through INU reads the collection again itself; the next check finds nothing new.
        vm.RenameRequestCommand.Execute(vm.Collections.Rows.Single(r => r.Name == "Health"));
        var panel = vm.RequestFile!;
        panel.Name = "Health check";
        await panel.CommitCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        await vm.Collections.CheckForChangesAsync();
        Assert.Equal(0, vm.Collections.ChangesTakenIn);
        Assert.Contains(vm.Collections.Rows, r => r.Name == "Health check");
        Assert.Same(tab, vm.Tabs[0]);
        Assert.False(tab.HasFileChange);
    }

    [AvaloniaFact]
    public async Task A_collection_that_can_t_be_read_again_keeps_its_rows_says_why_and_recovers_when_fixed()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var rows = vm.Collections.Rows.Count;

        await WriteAsync(root, "opencollection.yml", "opencollection: 1.0.0\ninfo: [\n");
        await vm.Collections.CheckForChangesAsync();

        Assert.Equal(rows, vm.Collections.Rows.Count);
        Assert.StartsWith("Shop changed outside INU and can't be read now. Couldn't open the collection: opencollection.yml, line ", vm.Collections.Error, StringComparison.Ordinal);
        Assert.EndsWith("The sidebar shows it as it was last read; INU reads it again when it changes.", vm.Collections.Error, StringComparison.Ordinal);
        Assert.Equal(0, vm.Collections.ChangesTakenIn);

        await WriteAsync(root, "opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop (fixed)\n");
        await vm.Collections.CheckForChangesAsync();

        Assert.Null(vm.Collections.Error);
        Assert.Equal(1, vm.Collections.ChangesTakenIn);
        Assert.Equal("Shop (fixed)", vm.Collections.Rows[0].Name);
    }

    [AvaloniaFact]
    public async Task The_window_checks_on_its_own_while_it_is_visible_and_not_while_it_is_minimised()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root, Services() with { CollectionPollInterval = TimeSpan.FromMilliseconds(20) });

        await WriteAsync(root, "health.yml", $"info:\n  name: Health 2\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}\n");
        await WaitUntilAsync(() => vm.Collections.ChangesTakenIn == 1, because: "the timer's check");

        // The window is minimised with ticks still queued behind the UI thread and a check part
        // way through: neither takes in what changed (the race macOS's runner found). Nothing
        // here yields to the dispatcher before SetActive(false), or a queued tick would rightly
        // take the change in while the window is still visible.
        Thread.Sleep(100);
        WriteWithoutYielding(root, "health.yml", $"info:\n  name: Health 3\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}\n");
        var inFlight = vm.Collections.CheckForChangesAsync();
        vm.Collections.SetActive(false);
        await inFlight;
        var waited = DateTime.UtcNow;
        await WaitUntilAsync(() => DateTime.UtcNow - waited > TimeSpan.FromMilliseconds(300), because: "several ticks to pass");
        Assert.Equal(1, vm.Collections.ChangesTakenIn);

        vm.Collections.SetActive(true);
        await WaitUntilAsync(() => vm.Collections.ChangesTakenIn == 2, because: "the check on becoming visible");
        Assert.Contains(vm.Collections.Rows, r => r.Name == "Health 3");
    }

    [AvaloniaFact]
    public async Task Asking_for_a_check_while_one_is_running_checks_again_once_it_finishes()
    {
        // The race behind release (osx-x64) on 0e6a037: showing the window checks on its own, and
        // that check listed the files just before the test wrote one, so the test's own check,
        // asked for while it ran, was dropped and the change waited for the next tick.
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        using var files = new HeldFileSystem();
        await using var vm = await StartedWithAsync(root, Services() with { CollectionPollInterval = TimeSpan.FromHours(1), CollectionFiles = files });

        files.HoldNextListingOf(Path.Join(root, "users"));
        var running = vm.Collections.CheckForChangesAsync();
        await WaitUntilAsync(() => files.IsHolding, because: "the running check to list the files");
        WriteWithoutYielding(root, "users/get-user.yml", GetUser(url, "Get user", "v2"));
        var asked = vm.Collections.CheckForChangesAsync();
        Assert.False(asked.IsCompleted);
        files.Release();
        await asked;
        await running;

        Assert.Equal(1, vm.Collections.ChangesTakenIn);
    }

    [AvaloniaFact]
    public async Task Minimising_the_window_drops_a_check_asked_for_while_another_was_running()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        using var files = new HeldFileSystem();
        await using var vm = await StartedWithAsync(root, Services() with { CollectionPollInterval = TimeSpan.FromHours(1), CollectionFiles = files });

        files.HoldNextListingOf(Path.Join(root, "users"));
        var running = vm.Collections.CheckForChangesAsync();
        await WaitUntilAsync(() => files.IsHolding, because: "the running check to list the files");
        WriteWithoutYielding(root, "users/get-user.yml", GetUser(url, "Get user", "v2"));
        var asked = vm.Collections.CheckForChangesAsync();
        vm.Collections.SetActive(false);
        files.Release();
        await asked;
        await running;
        Assert.Equal(0, vm.Collections.ChangesTakenIn);

        vm.Collections.SetActive(true);
        await WaitUntilAsync(() => vm.Collections.ChangesTakenIn == 1, because: "the check on becoming visible");
    }

    [AvaloniaFact]
    public async Task The_tab_shows_what_changed_with_reload_and_keep_buttons_and_reload_works_from_the_button()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 750 };
        window.Show();
        var tab = await OpenAsync(vm, "Get user");
        tab.Url = url + "?mine";
        await WaitUntilAsync(() => true);

        await WriteAsync(root, "users/get-user.yml", GetUser(url, "Get user", "v2"));
        await vm.Collections.CheckForChangesAsync();
        await WaitUntilAsync(() => window.Named<Border>("FileChangeBar").IsVisible, because: "the notice to show");

        Assert.Equal(tab.FileChange, window.Named<TextBlock>("FileChangeText").Text);
        var reload = window.Named<Button>("ReloadFromFileButton");
        Assert.True(reload.IsVisible);
        Assert.Equal("Keep my edits", window.Named<Button>("DismissFileChangeButton").Content);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "file-changed-outside-inu");
        }

        reload.Command!.Execute(null);
        await WaitUntilAsync(() => vm.SelectedTab != tab, because: "the reload");
        Assert.Equal("v2", Header(vm.SelectedTab!, "X-Version"));
        window.Close();
    }

    /// <summary>
    /// The real disk, able to hold one check just after it has listed a folder, so a test can
    /// change a file the check has already looked at while the check is still running.
    /// </summary>
    private sealed class HeldFileSystem : IFileSystem, IDisposable
    {
        private readonly PhysicalFileSystem _disk = new();
        private readonly ManualResetEventSlim _released = new(true);
        private string? _held;
        private volatile bool _holding;

        public bool IsHolding => _holding;

        /// <summary>Holds the next listing of <paramref name="directory"/>, after it has been read, until <see cref="Release"/>.</summary>
        public void HoldNextListingOf(string directory)
        {
            _released.Reset();
            Volatile.Write(ref _held, Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
        }

        public void Release() => _released.Set();

        public void Dispose()
        {
            _released.Set();
            _released.Dispose();
        }

        public IReadOnlyList<FileStamp> ListFileStamps(string directory)
        {
            var listing = _disk.ListFileStamps(directory);
            var held = Volatile.Read(ref _held);
            if (held is not null
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), held, StringComparison.Ordinal)
                && Interlocked.CompareExchange(ref _held, null, held) == held)
            {
                _holding = true;
                _released.Wait(TimeSpan.FromSeconds(30));
                _holding = false;
            }

            return listing;
        }

        public void CreateDirectory(string path) => _disk.CreateDirectory(path);

        public bool FileExists(string path) => _disk.FileExists(path);

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
            _disk.WriteAllBytesAsync(path, bytes, cancellationToken);

        public Stream CreateFile(string path) => _disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => _disk.ReadAllBytesAsync(path, cancellationToken);

        public IReadableFile OpenRead(string path) => _disk.OpenRead(path);

        public ITemporaryFile CreateTemporaryFile(string directory) => _disk.CreateTemporaryFile(directory);

        public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

        public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

        public void Move(string source, string destination) => _disk.Move(source, destination);

        public void Replace(string source, string destination) => _disk.Replace(source, destination);

        public void DeleteFile(string path) => _disk.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);
    }
}
