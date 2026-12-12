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
/// M11d (decision 135): a collection tab's Auth chooses none, inherit, Basic, Bearer, or API key
/// and edits its fields, marking undefined variables; Save writes it as Bruno writes it, and what
/// the tab sends is what <c>inu run</c> sends for the saved file. Any other mode is shown, kept as
/// written, and left alone by Save.
/// </summary>
public sealed class CollectionAuthEditTests(ServerFixture fixture)
{
    /// <summary>A collection with a folder whose API key its request inherits, in YAML or <c>.bru</c>.</summary>
    private async Task<string> WriteCollectionAsync(bool bru)
    {
        var directory = NewDirectory();
        async Task Write(string path, string text)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        var echo = fixture.Server.Url("/echo");
        if (bru)
        {
            await Write("bruno.json", "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n");
            await Write("collection.bru", "vars:pre-request {\n  token: t-1\n  key: k-1\n}\n");
            await Write("api/folder.bru", "meta {\n  name: API\n}\n\nauth {\n  mode: apikey\n}\n\nauth:apikey {\n  key: X-Folder-Key\n  value: {{key}}\n  placement: header\n}\n");
            await Write("api/get.bru", $"meta {{\n  name: Get\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {echo}\n  body: none\n  auth: inherit\n}}\n\nsettings {{\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n}}\n");
            return directory;
        }

        await Write("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n\nrequest:\n  variables:\n    - name: token\n      value: t-1\n    - name: key\n      value: k-1\n");
        await Write("api/folder.yml", "info:\n  name: API\n  type: folder\n\nrequest:\n  auth:\n    type: apikey\n    key: X-Folder-Key\n    value: \"{{key}}\"\n    placement: header\n");
        await Write("api/get.yml", $"info:\n  name: Get\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: \"{echo}\"\n  auth: inherit\n\nsettings:\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n  forwardAuthorizationHeader: true\n");
        return directory;
    }

    private static async Task<MainWindowViewModel> StartedWithAsync(AppServices services, string root)
    {
        var vm = new MainWindowViewModel(services with { CollectionPollInterval = TimeSpan.FromHours(1) });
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

    private static byte[] Echoed(RequestTabViewModel tab) => tab.Response!.Snapshot.Body.ReadAll().ToArray();

    private static TextBox Shown(Window window, string name) =>
        window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name && t.IsEffectivelyVisible);

    private static string[] Marked(TextBox box) => [.. ReferenceMarks.MarksOf(box).Select(m => box.Text!.Substring(m.Start, m.Length))];

    /// <summary><c>inu run</c>'s path for the file as it is on disk (RunCommand): prepared by CollectionRun and sent by the engine.</summary>
    private static async Task<byte[]> RunAsync(AppServices services, string file)
    {
        var read = await services.Settings!.ReadAsync(Token);
        var run = await CollectionRun.PrepareAsync(file, null, new VariableSources { Stored = read.Settings.Variables, ProcessEnvironment = services.Environment }, services.CollectionFiles, Token);
        Assert.Null(run.Error);
        using var direct = await services.Engine.SendAsync(run.Request!.ToRequestSpec(), run.Request.Options, Token);
        return direct.Response!.Body.ReadAll().ToArray();
    }

    /// <summary>A mode chosen in the tab, with its fields typed in as a person would.</summary>
    private sealed record Choice(string Mode, Action<RequestTabViewModel> Type, string Sends, string Yaml, string Bru);

    private static readonly Choice[] Choices =
    [
        new("bearer", t => t.AuthToken = "{{token}}", "\r\nAuthorization: Bearer t-1\r\n",
            "  auth:\n    type: bearer\n    token: \"{{token}}\"\n",
            "  auth: bearer\n}\n\nauth:bearer {\n  token: {{token}}\n}\n"),
        new("basic", t => (t.AuthUsername, t.AuthPassword) = ("admin", "{{token}}"), "\r\nAuthorization: Basic YWRtaW46dC0x\r\n",
            "  auth:\n    type: basic\n    username: admin\n    password: \"{{token}}\"\n",
            "  auth: basic\n}\n\nauth:basic {\n  username: admin\n  password: {{token}}\n}\n"),
        new("apikey", t => (t.AuthKey, t.AuthValue, t.SelectedApiKeyPlacement) = ("api_key", "{{key}}", t.ApiKeyPlacements.Single(p => p.Label == "Query params")), "GET /echo?api_key=k-1 HTTP/1.1\r\n",
            "  auth:\n    type: apikey\n    key: api_key\n    value: \"{{key}}\"\n    placement: query\n",
            "  auth: apikey\n}\n\nauth:apikey {\n  key: api_key\n  value: {{key}}\n  placement: queryparams\n}\n"),
        new("none", _ => { }, "\r\nAccept: */*\r\n\r\n", "  url: \"{0}\"\n\nsettings:", "  auth: none\n}\n\nsettings {"),
        new("inherit", _ => { }, "\r\nX-Folder-Key: k-1\r\n", "  auth: inherit\n", "  auth: inherit\n}\n"),
    ];

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_auth_chosen_in_a_tab_is_sent_saved_as_Bruno_writes_it_and_sent_then_exactly_as_inu_run_sends_the_saved_file(bool bru)
    {
        var root = await WriteCollectionAsync(bru);
        var file = Path.Combine(root, "api", bru ? "get.bru" : "get.yml");
        var services = Services();
        await using var vm = await StartedWithAsync(services, root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, "Get");
        Settle(window);
        window.Named<TabItem>("AuthTab").IsSelected = true;
        Settle(window);

        Assert.Equal(["Basic Auth", "Bearer Token", "API Key", "Inherit", "No Auth"], tab.AuthModes.Select(m => m.Label));
        Assert.Equal("inherit", tab.SelectedAuthMode!.Mode);
        Assert.Equal("Uses the API key auth set on the folder 'API'.", window.Named<TextBlock>("InheritedAuthText").Text);
        Assert.True(window.Named<TextBlock>("InheritedAuthText").IsEffectivelyVisible);

        foreach (var choice in Choices)
        {
            tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == choice.Mode);
            choice.Type(tab);
            Settle(window);
            Assert.True(tab.HasUnsavedChanges, $"{choice.Mode}: the tab differs from its file");

            await tab.SendAsync();
            Assert.Null(tab.RequestError);
            var sent = Echoed(tab);
            Assert.Contains(choice.Sends, Encoding.UTF8.GetString(sent), StringComparison.Ordinal);

            Assert.True(await tab.SaveEditsAsync(), tab.SaveError);
            Settle(window);
            Assert.False(tab.HasUnsavedChanges, $"{choice.Mode}: nothing is left to save");
            var text = await File.ReadAllTextAsync(file, Token);
            Assert.Contains((bru ? choice.Bru : choice.Yaml).Replace("{0}", fixture.Server.Url("/echo"), StringComparison.Ordinal), text, StringComparison.Ordinal);

            // What the tab sent is what inu run sends for the file now, byte for byte.
            Assert.Equal(Encoding.UTF8.GetString(sent), Encoding.UTF8.GetString(await RunAsync(services, file)));
        }

        // Back where it started, the file is as it was written (Bruno's other blocks went with the mode).
        Assert.DoesNotContain("auth:", (await File.ReadAllTextAsync(file, Token)).Replace("auth: inherit", "", StringComparison.Ordinal), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_fields_show_by_mode_mark_undefined_variables_and_hide_secrets_until_asked()
    {
        var root = await WriteCollectionAsync(bru: false);
        await using var vm = await StartedWithAsync(Services(), root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, "Get");
        Settle(window);
        window.Named<TabItem>("AuthTab").IsSelected = true;

        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "basic");
        tab.AuthUsername = "{{user}}";
        tab.AuthPassword = "{{token}}-{{missing}}";
        Settle(window);
        Assert.Equal(["{{user}}"], Marked(Shown(window, "AuthUsernameBox")));
        Assert.Equal(["{{missing}}"], Marked(Shown(window, "AuthPasswordBox")));
        Assert.False(Shown(window, "AuthPasswordBox").RevealPassword);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), t => t.Name is "AuthTokenBox" or "AuthKeyBox" && t.IsEffectivelyVisible);

        // The read-only rows show the header the tab's auth sends, as edited.
        Assert.Equal("Basic base64({{user}}:{{token}}-{{missing}})", tab.InheritedHeaders.Single(h => h.IsAuth).Value);

        window.Named<CheckBox>("RevealAuthSecretsBox").IsChecked = true;
        Settle(window);
        Assert.True(Shown(window, "AuthPasswordBox").RevealPassword);

        // Another mode starts empty, an API key in a header, as Bruno's pane starts it; the file's mode comes back as the file has it.
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "apikey");
        Settle(window);
        Assert.Equal(("", "", "header"), (tab.AuthKey, tab.AuthValue, tab.SelectedApiKeyPlacement!.Placement));
        tab.AuthKey = "X-{{missing}}";
        Settle(window);
        Assert.Equal(["{{missing}}"], Marked(Shown(window, "AuthKeyBox")));
        Assert.True(window.Named<ComboBox>("ApiKeyPlacementBox").IsEffectivelyVisible);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-auth-editor");
        }

        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "inherit");
        Settle(window);
        Assert.False(tab.HasUnsavedChanges);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_mode_INU_doesn_t_edit_is_shown_kept_as_written_and_left_alone_by_Save()
    {
        var root = Directory.CreateDirectory(NewDirectory()).FullName;
        var oauth = "auth:oauth2 {\n  grant_type: client_credentials\n  access_token_url: http://127.0.0.1:1/token\n  client_id: inu\n  token_placement: header\n}\n";
        await File.WriteAllTextAsync(Path.Combine(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n", Token);
        var file = Path.Combine(root, "purge.bru");
        await File.WriteAllTextAsync(file, $"meta {{\n  name: Purge\n  type: http\n  seq: 1\n}}\n\nhttp {{\n  method: purge\n  url: http://h/cache\n  body: none\n  auth: oauth2\n}}\n\n{oauth}", Token);
        await using var vm = await StartedWithAsync(Services(), root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, "Purge");
        Settle(window);
        window.Named<TabItem>("AuthTab").IsSelected = true;
        Settle(window);

        Assert.Equal("OAuth 2.0", tab.SelectedAuthMode!.Label);
        Assert.Equal(["Basic Auth", "Bearer Token", "API Key", "Inherit", "No Auth", "OAuth 2.0"], tab.AuthModes.Select(m => m.Label));
        Assert.StartsWith("OAuth 2.0 is kept as the file has it", window.Named<TextBlock>("KeptAuthText").Text, StringComparison.Ordinal);
        Assert.False(tab.HasUnsavedChanges);

        // Another part edited and saved: the auth's blocks are as written.
        tab.Url = "http://h/cache/all";
        Assert.True(await tab.SaveEditsAsync(), tab.SaveError);
        Assert.EndsWith("  url: http://h/cache/all\n  body: none\n  auth: oauth2\n}\n\n" + oauth, await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);

        // Choosing another mode and back to it is no edit.
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "bearer");
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "oauth2");
        Settle(window);
        Assert.False(tab.HasUnsavedChanges);

        // Replaced and saved, as Bruno replaces it: the mode it had leaves the list.
        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "bearer");
        tab.AuthToken = "abc";
        Assert.True(await tab.SaveEditsAsync(), tab.SaveError);
        Settle(window);
        Assert.EndsWith("  auth: bearer\n}\n\nauth:bearer {\n  token: abc\n}\n", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
        Assert.Equal(["Basic Auth", "Bearer Token", "API Key", "Inherit", "No Auth"], tab.AuthModes.Select(m => m.Label));
        Assert.Equal("bearer", tab.SelectedAuthMode!.Mode);
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_auth_field_a_bru_file_can_t_hold_is_refused_at_Save_and_the_tab_keeps_it()
    {
        var root = await WriteCollectionAsync(bru: true);
        var file = Path.Combine(root, "api", "get.bru");
        var before = await File.ReadAllTextAsync(file, Token);
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = await OpenAsync(vm, "Get");

        tab.SelectedAuthMode = tab.AuthModes.Single(m => m.Mode == "bearer");
        tab.AuthToken = " padded ";

        Assert.False(await tab.SaveEditsAsync());
        Assert.Contains("can't keep spaces at the start or end of the Bearer Token's token", tab.SaveError, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(file, Token));
        Assert.Equal(" padded ", tab.AuthToken);
    }
}
