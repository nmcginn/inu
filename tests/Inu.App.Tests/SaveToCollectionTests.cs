using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using Microsoft.AspNetCore.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M9's "Save to collection" in the GUI (decision 94): a history entry, from the sidebar or a tab's
/// last send, into a folder of an open collection, through the same Core saver as <c>inu save</c>.
/// What the saved request sends is what the entry sent, secrets are variables in the file, every
/// difference and refusal is said in the panel, and nothing is written that wasn't asked for.
/// </summary>
public sealed class SaveToCollectionTests(ServerFixture fixture)
{
    /// <summary>A new collection with an empty folder, <c>api/</c>.</summary>
    private static string NewCollection(string folderHeaders = "")
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        File.WriteAllText(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n");
        if (folderHeaders.Length > 0)
        {
            File.WriteAllText(Path.Join(root, "api", "folder.yml"), "info:\n  name: API\n  type: folder\n\nrequest:\n  headers:\n" + folderHeaders);
        }

        return root;
    }

    private static string[] FilesIn(string root) =>
        [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    /// <summary>A window's view-model, started, with <paramref name="root"/> open in the sidebar.</summary>
    private static async Task<MainWindowViewModel> StartedWithAsync(AppServices services, string? root)
    {
        var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        if (root is not null)
        {
            await vm.Collections.OpenAsync(root);
            Assert.Null(vm.Collections.Error);
        }

        return vm;
    }

    /// <summary>Opens the panel on the tab's last send and waits for the entry to be read.</summary>
    private static async Task<SaveToCollectionViewModel> OpenPanelAsync(MainWindowViewModel vm, RequestTabViewModel tab)
    {
        Assert.True(tab.SaveToCollectionCommand.CanExecute(null), "the tab offers Save to collection");
        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = Assert.IsType<SaveToCollectionViewModel>(vm.SaveToCollection);
        await panel.Loading;
        return panel;
    }

    private static CollectionFolderChoice Folder(SaveToCollectionViewModel panel, string display) =>
        panel.Folders.Single(f => f.Display == display);

    /// <summary>What /echo receives when the saved request is opened from the sidebar and sent, as a user would.</summary>
    private static async Task<string> SendSavedAsync(MainWindowViewModel vm, string file)
    {
        var row = vm.Collections.Rows.Single(r => r.Item.Path == file);
        await vm.OpenCollectionRowCommand.ExecuteAsync(row);
        var tab = vm.SelectedTab!;
        Assert.Equal(file, tab.CollectionPath);
        await tab.SendAsync();
        Assert.Null(tab.RequestError);
        return Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);
    }

    public static TheoryData<string, string, string[], string?> Sends => new()
    {
        { "a plain GET", "GET", [], null },
        { "duplicate and mixed-case headers", "GET", ["x-dup: 1", "X-DUP: 2", "X-Mixed-Case: yes"], null },
        { "a GET with a body", "GET", ["Content-Type: text/plain"], "q=shiba\r\n" },
        { "a JSON body", "POST", ["Content-Type: application/json"], "{\n  \"name\": \"柴犬\"\n}\n" },
        { "a form body", "POST", ["Content-Type: application/x-www-form-urlencoded"], "user=ada&next=%2Fhome+page" },
        { "a custom method", "PURGE", ["Accept: application/json"], null },

        // A default unticked: the saved request goes without it, as omitHeaders says (decision 122).
        { "no User-Agent", "GET", ["-User-Agent"], null },
        { "neither User-Agent nor Accept, with a JSON body", "POST", ["-User-Agent", "-Accept", "Content-Type: application/json"], "{\"ok\":true}" },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Sends))]
    public async Task A_tab_s_last_send_saved_into_a_collection_sends_exactly_what_was_sent(string what, string method, string[] headers, string? body)
    {
        var root = NewCollection();
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = vm.SelectedTab!;
        tab.Method = method;
        tab.Url = fixture.Server.Url("/echo?名前=犬&q=ユーザー");
        foreach (var header in headers)
        {
            if (header.StartsWith('-'))
            {
                tab.Headers.Single(h => h.Name == header[1..]).IsEnabled = false;
                continue;
            }

            var colon = header.IndexOf(':', StringComparison.Ordinal);
            var row = new HeaderRowViewModel(header[..colon], header[(colon + 2)..]);
            if (row.Name == "Accept")
            {
                tab.Headers.Single(h => h.Name == "Accept").Value = row.Value;
                continue;
            }

            // Where curl puts a -H header: after its defaults, before Content-Length.
            tab.Headers.Insert(tab.Headers.Count - 1, row);
        }

        tab.Body.Text = body ?? "";
        await tab.SendAsync();
        var sent = Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

        var panel = await OpenPanelAsync(vm, tab);
        Assert.Null(panel.EditedNote);
        panel.SelectedFolder = Folder(panel, "Saved › api");
        panel.Name = "Saved request";
        await panel.SaveCommand.ExecuteAsync(null);

        var file = Path.Join(root, "api", "Saved request.yml");
        Assert.True(panel.Error is null, $"{what}: {panel.Error}");
        Assert.Equal(file, panel.SavedFile);
        Assert.True(panel.Notes.Count == 0, $"{what}: nothing should differ, but: {string.Join(" | ", panel.Notes)}");
        Assert.Equal("Saved as api/Saved request.yml in Saved. Nothing about it differs from the request that was sent.", panel.SavedText);

        // The sidebar shows the new request, selected; opened and sent from there, it's the same request.
        Assert.Equal(file, vm.Collections.SelectedRow?.Item.Path);
        panel.CloseCommand.Execute(null);
        Assert.Null(vm.SaveToCollection);
        Assert.Equal(sent, await SendSavedAsync(vm, file));
        var unticked = headers.Where(h => h.StartsWith('-')).Select(h => "    - " + h[1..] + "\n");
        Assert.EndsWith(string.Concat(unticked), await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
        Assert.Equal(unticked.Any(), (await File.ReadAllTextAsync(file, Token)).Contains("  omitHeaders:\n", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task An_entry_saved_from_the_sidebar_writes_the_file_inu_save_writes_with_the_same_notes()
    {
        var services = Services();
        var root = NewCollection("    - name: X-Team\n      value: payments\n");
        var cliRoot = NewCollection("    - name: X-Team\n      value: payments\n");
        var url = fixture.Server.Url("/echo");
        var record = new HistoryRecord
        {
            Request = new RequestSpec("POST", url, [new("Host", new Uri(url).Authority), new("X-Tight", "1") { Separator = ":" }, new("Content-Length", "3")], "a=1"u8.ToArray()),
            Options = SendOptions.Default with { FollowRedirects = true, KeepMethodOnRedirect = true, AllowInvalidCertificates = true },
            Result = new SendResult(SendOutcome.ConnectFailed, [], "refused"),
            StartedAt = DateTimeOffset.UnixEpoch,
            Source = HistorySource.Cli,
        };
        var id = (await Store(services).SaveAsync(record, Token)).Id!;
        await using var vm = await StartedWithAsync(services, root);
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry in the sidebar");

        vm.SaveEntryToCollectionCommand.Execute(vm.History.Items[0]);
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        Assert.Equal($"POST {url}", panel.What);
        Assert.StartsWith($"History entry {id}, sent from the CLI on ", panel.Origin, StringComparison.Ordinal);
        Assert.Null(panel.EditedNote);
        panel.SelectedFolder = Folder(panel, "Saved › API");
        panel.Name = "Differs";
        await panel.SaveCommand.ExecuteAsync(null);

        // Core's saver, as inu save calls it, into an identical collection.
        var got = await Store(services).GetAsync(id, Token);
        using var entry = got.Entry!;
        var direct = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(cliRoot, "api"), "Differs", new Core.Storage.PhysicalFileSystem(), Token);

        Assert.Equal(
            await File.ReadAllBytesAsync(direct.FilePath!, Token),
            await File.ReadAllBytesAsync(panel.SavedFile!, Token));
        Assert.Equal(direct.Notes, panel.Notes);
        Assert.Contains(panel.Notes, n => n.Contains("X-Team", StringComparison.Ordinal));
        Assert.Contains(panel.Notes, n => n.Contains("invalid TLS certificate", StringComparison.Ordinal));
        Assert.Equal("Saved as api/Differs.yml in Saved.", panel.SavedText);
    }

    [AvaloniaFact]
    public async Task Secret_headers_are_saved_as_variables_and_the_panel_says_which_to_set_without_their_values()
    {
        var root = NewCollection();
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.Headers.Insert(3, new HeaderRowViewModel("Authorization", "Bearer s3cr3t-t0k3n"));
        tab.Headers.Insert(4, new HeaderRowViewModel("Cookie", "session=hunter2"));
        await tab.SendAsync();

        var panel = await OpenPanelAsync(vm, tab);
        panel.SelectedFolder = Folder(panel, "Saved › api");
        panel.Name = "Secret";
        await panel.SaveCommand.ExecuteAsync(null);

        var text = await File.ReadAllTextAsync(Path.Join(root, "api", "Secret.yml"), Token);
        var shown = string.Join("\n", [.. panel.Notes, panel.SavedText ?? "", panel.What ?? ""]);
        foreach (var secret in new[] { "s3cr3t-t0k3n", "hunter2" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, shown, StringComparison.Ordinal);
        }

        Assert.Contains("value: \"{{authorization}}\"", text, StringComparison.Ordinal);
        Assert.Contains("value: \"{{cookie}}\"", text, StringComparison.Ordinal);
        Assert.Equal(
            [
                "Authorization is saved as {{authorization}}, not its value. Set authorization in an environment to send it.",
                "Cookie is saved as {{cookie}}, not its value. Set cookie in an environment to send it.",
            ],
            panel.Notes);
    }

    [AvaloniaFact]
    public async Task A_tab_offers_it_only_once_history_has_its_send_and_never_on_a_collection_s_own_request()
    {
        var root = NewCollection();
        await File.WriteAllTextAsync(Path.Join(root, "api", "one.yml"), "info:\n  name: One\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: http://api.test/1\n", Token);
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = vm.SelectedTab!;
        Assert.True(tab.OffersSaveToCollection);
        Assert.False(tab.SaveToCollectionCommand.CanExecute(null));
        Assert.StartsWith("Send the request first", tab.SaveToCollectionHint, StringComparison.Ordinal);

        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        Assert.NotNull(tab.EntryId);
        Assert.True(tab.SaveToCollectionCommand.CanExecute(null));
        Assert.Equal(vm.History.Items.Count > 0 ? vm.History.Items[0].Id : tab.EntryId, tab.EntryId);

        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "api"));
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "One"));
        var collectionTab = vm.SelectedTab!;
        Assert.NotSame(tab, collectionTab);
        Assert.False(collectionTab.OffersSaveToCollection);
        collectionTab.Url = fixture.Server.Url("/echo");
        await collectionTab.SendAsync();
        Assert.False(collectionTab.SaveToCollectionCommand.CanExecute(null));
        await vm.SaveToCollectionAsync(collectionTab);
        Assert.Null(vm.SaveToCollection);
    }

    [AvaloniaFact]
    public async Task A_tab_edited_since_its_send_says_the_edits_are_not_saved_and_saves_what_was_sent()
    {
        var root = NewCollection();
        var services = Services();
        await using var vm = await StartedWithAsync(services, root);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo?sent");
        await tab.SendAsync();
        tab.Url = fixture.Server.Url("/echo?edited");

        var panel = await OpenPanelAsync(vm, tab);
        Assert.StartsWith("This saves the request as it was sent on ", panel.EditedNote, StringComparison.Ordinal);
        Assert.EndsWith("The tab has changed since, and those changes aren't saved: send it first to save them.", panel.EditedNote, StringComparison.Ordinal);
        Assert.Equal($"GET {fixture.Server.Url("/echo?sent")}", panel.What);
        panel.SelectedFolder = Folder(panel, "Saved");
        await panel.SaveCommand.ExecuteAsync(null);
        panel.CloseCommand.Execute(null);

        Assert.Contains("/echo?sent", await File.ReadAllTextAsync(panel.SavedFile!, Token), StringComparison.Ordinal);

        // Sent again, the tab saves its new send, and says nothing about edits.
        await tab.SendAsync();
        var again = await OpenPanelAsync(vm, tab);
        Assert.Null(again.EditedNote);
        Assert.Equal($"GET {fixture.Server.Url("/echo?edited")}", again.What);

        // Options are part of what's sent too.
        again.CloseCommand.Execute(null);
        tab.FollowRedirects = !tab.FollowRedirects;
        var options = await OpenPanelAsync(vm, tab);
        Assert.NotNull(options.EditedNote);
        options.CloseCommand.Execute(null);

        // A tab opened from history and left alone is the entry itself.
        await vm.OpenHistoryIdAsync(tab.EntryId!);
        Assert.NotSame(tab, vm.SelectedTab);
        var reopened = await OpenPanelAsync(vm, vm.SelectedTab!);
        Assert.Null(reopened.EditedNote);
    }

    [AvaloniaFact]
    public async Task The_suggested_name_is_the_method_and_last_path_segment_and_never_one_the_folder_has()
    {
        var root = NewCollection();
        await File.WriteAllTextAsync(Path.Join(root, "api", "GET users.yml"), "info:\n  name: Users\n  type: http\n\nhttp:\n  method: GET\n  url: http://api.test/users\n", Token);
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = vm.SelectedTab!;
        fixture.Server.Route("/users", context => context.Response.WriteAsync("[]"));
        tab.Url = fixture.Server.Url("/users?page=2");
        await tab.SendAsync();

        var panel = await OpenPanelAsync(vm, tab);
        panel.SelectedFolder = Folder(panel, "Saved");
        Assert.Equal("GET users", panel.Name);
        Assert.Equal("Saved as GET users.yml in Saved.", panel.FileHint);
        panel.SelectedFolder = Folder(panel, "Saved › api");
        Assert.Equal("GET users 2", panel.Name);

        // Once typed, a name stays when the folder changes.
        panel.Name = "List users";
        panel.SelectedFolder = Folder(panel, "Saved");
        Assert.Equal("List users", panel.Name);
    }

    [AvaloniaFact]
    public async Task A_name_that_can_t_be_a_file_everywhere_is_refused_as_typed_and_a_taken_one_when_saving()
    {
        var root = NewCollection();
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        var panel = await OpenPanelAsync(vm, tab);
        panel.SelectedFolder = Folder(panel, "Saved › api");

        foreach (var (name, problem) in new[]
        {
            ("users/list", "'users/list' can't be a file name everywhere INU runs. Choose a name without < > : \" / \\ | ? * or control characters."),
            ("name.", "'name.' ends with a dot or a space, which Windows takes off file names. Choose a name without one."),
            ("CON", "'CON' is a device name on Windows and can't be a file there. Choose another name."),
            ("folder", "a request can't be called 'folder': Bruno reads folder.yml as the folder's or collection's own settings. Choose another name."),
        })
        {
            panel.Name = name;
            Assert.Equal(problem, panel.NameProblem);
            Assert.Null(panel.FileHint);
            Assert.False(panel.SaveCommand.CanExecute(null), $"Save with '{name}'");
        }

        // Empty is no problem to report yet, but nothing to save either.
        panel.Name = "  ";
        Assert.Null(panel.NameProblem);
        Assert.False(panel.SaveCommand.CanExecute(null));

        // A .yml typed on the end is the same name.
        panel.Name = "Once.yml";
        Assert.Equal("Saved as api/Once.yml in Saved.", panel.FileHint);
        await File.WriteAllTextAsync(Path.Join(root, "api", "Once.yml"), "already here\n", Token);
        await panel.SaveCommand.ExecuteAsync(null);

        Assert.Equal($"{Path.Join(root, "api", "Once.yml")} already exists, and saving never replaces a request. Choose another name.", panel.Error);
        Assert.True(panel.IsEditing);
        Assert.Equal("already here\n", await File.ReadAllTextAsync(Path.Join(root, "api", "Once.yml"), Token));

        panel.Name = "Twice";
        await panel.SaveCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        Assert.True(panel.IsSaved);
        Assert.Equal(["api/Once.yml", "api/Twice.yml", "opencollection.yml"], FilesIn(root));
    }

    [AvaloniaFact]
    public async Task A_body_that_isn_t_text_is_saved_under_data_and_sends_the_same_bytes_from_the_sidebar()
    {
        var services = Services();
        var root = NewCollection();
        var url = fixture.Server.Url("/echo");
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF];
        var request = new RequestSpec("POST", url, [new("Host", new Uri(url).Authority), new("User-Agent", RequestDefaults.UserAgent), new("Accept", "*/*"), new("Content-Type", "image/png"), new("Content-Length", "10")], png);
        using var sent = await services.Engine!.SendAsync(request, SendOptions.Default, Token);
        var echoed = sent.Response!.Body.ToArray();
        var binary = await Store(services).SaveAsync(
            new HistoryRecord { Request = request, Options = SendOptions.Default, Result = sent, StartedAt = DateTimeOffset.UnixEpoch, Source = HistorySource.Cli },
            Token);
        await using var vm = await StartedWithAsync(services, root);
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry");

        vm.SaveEntryToCollectionCommand.Execute(vm.History.Items.Single(i => i.Id == binary.Id));
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        panel.SelectedFolder = Folder(panel, "Saved › api");
        panel.Name = "Avatar";
        await panel.SaveCommand.ExecuteAsync(null);

        Assert.True(panel.Error is null, panel.Error);
        Assert.Equal(["Its body isn't UTF-8 text, so its 10 bytes are saved as data/Avatar.png, from the collection's root, and the request sends that file."], panel.Notes);
        Assert.Equal(["api/Avatar.yml", "data/Avatar.png", "opencollection.yml"], FilesIn(root));
        var file = Path.Join(root, "api", "Avatar.yml");
        Assert.Equal(file, vm.Collections.SelectedRow?.Item.Path);
        panel.CloseCommand.Execute(null);

        var row = vm.Collections.Rows.Single(r => r.Item.Path == file);
        await vm.OpenCollectionRowCommand.ExecuteAsync(row);
        var tab = vm.SelectedTab!;
        await tab.SendAsync();
        Assert.Null(tab.RequestError);
        Assert.Equal(echoed, tab.Response!.Snapshot.Body.ReadAll().ToArray());
    }

    [AvaloniaFact]
    public async Task A_body_history_cut_is_refused_in_the_panel_and_nothing_is_written()
    {
        var services = Services();
        var root = NewCollection();
        var url = fixture.Server.Url("/echo");
        var cut = await Store(services).SaveAsync(
            new HistoryRecord
            {
                Request = new RequestSpec("POST", url, [], new byte[(8 * 1024 * 1024) + 1]),
                Options = SendOptions.Default,
                Result = new SendResult(SendOutcome.ConnectFailed, [], "refused"),
                StartedAt = DateTimeOffset.UnixEpoch.AddSeconds(1),
                Source = HistorySource.Cli,
            },
            Token);
        await using var vm = await StartedWithAsync(services, root);
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry");

        vm.SaveEntryToCollectionCommand.Execute(vm.History.Items.Single(i => i.Id == cut.Id));
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        await panel.SaveCommand.ExecuteAsync(null);
        Assert.Contains("history kept only its first 8 MB", panel.Error, StringComparison.Ordinal);
        Assert.Contains("'Keep history bodies over 8 MB whole'", panel.Error, StringComparison.Ordinal);
        panel.CloseCommand.Execute(null);

        Assert.Equal(["opencollection.yml"], FilesIn(root));
    }

    [AvaloniaFact]
    public async Task With_no_collection_open_it_says_so_and_one_opened_from_the_panel_is_offered()
    {
        var root = NewCollection();
        var picker = new CollectionTests.FakeFolderPicker(root);
        await using var vm = await StartedWithAsync(Services() with { Folders = picker }, root: null);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();

        var panel = await OpenPanelAsync(vm, tab);
        Assert.True(panel.HasNoCollections);
        Assert.Null(panel.SelectedFolder);
        Assert.False(panel.SaveCommand.CanExecute(null));

        await panel.OpenCollectionCommand.ExecuteAsync(null);

        Assert.Equal(1, picker.Asked);
        Assert.False(panel.HasNoCollections);
        Assert.Equal(["Saved", "Saved › api"], panel.Folders.Select(f => f.Display));
        Assert.Equal("Saved", panel.SelectedFolder!.Display);
        Assert.True(panel.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task The_folder_chosen_in_the_sidebar_is_offered_first()
    {
        var root = NewCollection();
        Directory.CreateDirectory(Path.Join(root, "api", "admin"));
        await using var vm = await StartedWithAsync(Services(), root);
        vm.Collections.Toggle(vm.Collections.Rows.Single(r => r.Name == "api"));
        vm.Collections.SelectedRow = vm.Collections.Rows.Single(r => r.Name == "admin");
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();

        var panel = await OpenPanelAsync(vm, tab);

        Assert.Equal(["Saved", "Saved › api", "Saved › api › admin"], panel.Folders.Select(f => f.Display));
        Assert.Equal("Saved › api › admin", panel.SelectedFolder!.Display);
        Assert.Equal("Saved as api/admin/GET echo.yml in Saved.", panel.FileHint);
    }

    [AvaloniaFact]
    public async Task A_full_disk_is_said_in_the_panel_and_leaves_nothing_behind()
    {
        var root = NewCollection();
        await using var vm = await StartedWithAsync(Services() with { CollectionFiles = new FullDiskFileSystem() }, root);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        var panel = await OpenPanelAsync(vm, tab);
        panel.SelectedFolder = Folder(panel, "Saved › api");

        await panel.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith($"couldn't write {Path.Join(root, "api", "GET echo.yml")}: ", panel.Error, StringComparison.Ordinal);
        Assert.True(panel.IsEditing);
        Assert.Equal(["opencollection.yml"], FilesIn(root));
    }

    [AvaloniaFact]
    public async Task An_entry_history_no_longer_has_is_said_and_can_t_be_saved()
    {
        var root = NewCollection();
        await using var vm = await StartedWithAsync(Services(), root);

        // A row the sidebar listed before retention pruned its entry.
        var item = new HistoryItemViewModel("0123abcd", "GET", "http://api.test/gone", "200", StatusKind.Success, "now", "CLI", "");
        vm.SaveEntryToCollectionCommand.Execute(item);
        var panel = vm.SaveToCollection!;
        await panel.Loading;

        Assert.Equal($"History entry {item.Id} is no longer in history, so there's nothing to save. It may have been pruned to keep history within its limits.", panel.Error);
        Assert.False(panel.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task In_the_window_Ctrl_S_opens_it_on_the_name_Enter_saves_and_Escape_or_Enter_closes()
    {
        var root = NewCollection();
        await using var vm = await StartedWithAsync(Services(), root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.Named<Button>("SaveToCollectionButton").IsEffectivelyEnabled);

        // Escape closes it without writing anything.
        window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
        await vm.SaveToCollection!.Loading;
        await WaitUntilAsync(() => window.Named<TextBox>("SaveName").IsFocused, because: "the name to take the focus");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(vm.SaveToCollection);
        Assert.False(window.Named<Panel>("SaveToCollectionOverlay").IsVisible);

        window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        var name = window.Named<TextBox>("SaveName");
        await WaitUntilAsync(() => name.IsFocused && name.SelectedText == "GET echo", because: "the suggested name, selected");

        // While it's open, Ctrl+Enter doesn't send the tab under it.
        var entries = vm.History.Items.Count;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.False(tab.IsSending);

        window.KeyTextInput("Echo it");
        Assert.Equal("Echo it", panel.Name);
        panel.SelectedFolder = Folder(panel, "Saved › api");
        Dispatcher.UIThread.RunJobs();
        Assert.True(name.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitUntilAsync(() => panel.IsSaved, because: "the save");
        Assert.True(File.Exists(Path.Join(root, "api", "Echo it.yml")));
        await WaitUntilAsync(() => window.Named<Button>("SaveDone").IsFocused, because: "Done to take the focus");
        Assert.Equal("Saved as api/Echo it.yml in Saved. Nothing about it differs from the request that was sent.", window.Named<TextBlock>("SavedText").Text);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "save-to-collection-saved");
        }

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Null(vm.SaveToCollection);
        Assert.Equal(entries, vm.History.Items.Count);
        Assert.Equal(Path.Join(root, "api", "Echo it.yml"), vm.Collections.SelectedRow?.Item.Path);
        window.Close();
    }

    [AvaloniaFact]
    public async Task In_the_history_list_its_menu_and_Ctrl_S_save_the_entry_selected_there()
    {
        var root = NewCollection();
        var services = Services();
        await Store(services).SaveAsync(HistorySidebarTests.Record(fixture.Server.Url("/echo?from=cli")), Token);
        await using var vm = await StartedWithAsync(services, root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the entry");
        var list = window.Named<ListBox>("HistoryList");
        vm.History.SelectedItem = vm.History.Items[0];
        Dispatcher.UIThread.RunJobs();

        // A right-click on the row opens the list's menu; its item saves the row selected.
        var row = list.ContainerFromItem(vm.History.Items[0])!;
        var at = Avalonia.VisualExtensions.TranslatePoint(row, new Avalonia.Point(20, 10), window)!.Value;
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var menu = list.ContextMenu!;
        Assert.True(menu.IsOpen, "the menu opens on a right-click");
        var item = menu.Items.OfType<MenuItem>().Single(m => m.Name == "SaveEntryToCollection");
        Assert.Equal("Save to collection…", item.Header);
        Assert.Equal(new KeyGesture(Key.S, KeyModifiers.Control), item.InputGesture);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        // A click raised this way skips the pointer handling that closes the menu behind it.
        menu.Close();
        Dispatcher.UIThread.RunJobs();
        await vm.SaveToCollection!.Loading;
        Assert.Equal($"GET {fixture.Server.Url("/echo?from=cli")}", vm.SaveToCollection.What);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(vm.SaveToCollection);

        // The tab under it has sent nothing, so Ctrl+S in the list is the list's entry.
        Assert.True(list.ContainerFromItem(vm.History.Items[0])!.Focus());
        window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        Assert.Equal($"GET {fixture.Server.Url("/echo?from=cli")}", panel.What);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "save-to-collection-open");
        }

        window.Close();
    }
}
