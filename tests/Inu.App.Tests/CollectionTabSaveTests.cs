using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M9's Save (decision 105): a collection tab edits the request as its file holds it, as Bruno
/// shows it, and Ctrl+S writes exactly that back to that file, changing nothing else, while what
/// the tab sends is still what Core prepares (decision 83).
/// </summary>
public sealed class CollectionTabSaveTests(ServerFixture fixture)
{
    /// <summary>A collection with a folder header, a JSON request with path and query parameters, and a GraphQL request.</summary>
    private static async Task<string> WriteCollectionAsync(string url)
    {
        var root = NewDirectory();
        var files = new Dictionary<string, string>
        {
            ["opencollection.yml"] = "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n",
            ["users/folder.yml"] = "info:\n  name: Users\n  type: folder\n  seq: 1\n\nrequest:\n  headers:\n    - name: X-Team\n      value: payments\n",
            ["users/update-user.yml"] = $$"""
                # kept as written
                info:
                  name: Update user
                  type: http
                  seq: 1

                http:
                  method: PUT
                  url: {{url}}/users/:id?notify=true
                  headers:
                    - name: Content-Type
                      value: application/json
                    - name: X-Trace
                      value: "on"
                      disabled: true
                  params:
                    - name: notify
                      value: "true"
                      type: query
                    - name: id
                      value: "42"
                      type: path
                  body:
                    type: json
                    data: |-
                      {
                        "name": "Ada"
                      }
                  auth: inherit

                runtime:
                  scripts:
                    - type: before-request
                      code: bru.setVar("x", 1);

                settings:
                  encodeUrl: true
                  timeout: 0
                  followRedirects: true
                  maxRedirects: 5
                  forwardAuthorizationHeader: true

                """.ReplaceLineEndings("\n"),
            ["me.yml"] = $$"""
                info:
                  name: Me
                  type: graphql
                  seq: 2

                graphql:
                  method: POST
                  url: {{url}}/graphql
                  body:
                    query: "{ me { id } }"
                    variables: "{}"

                """.ReplaceLineEndings("\n"),
        };
        foreach (var (path, text) in files)
        {
            var full = Path.Join(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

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

    /// <summary>Lets the tab's check for unsaved edits, which waits for the edit to finish, run.</summary>
    private static void Settle() => Dispatcher.UIThread.RunJobs();

    private static string Echoed(RequestTabViewModel tab) => Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);

    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllBytes);

    [AvaloniaFact]
    public async Task A_collection_tab_shows_the_file_s_URL_parameters_and_body_and_sends_what_its_folder_gives_it()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);

        var tab = await OpenAsync(vm, "Update user");

        Assert.True(tab.IsCollectionRequest);
        Assert.False(tab.ShowsAllHeaders);
        Assert.Equal(url + "/users/:id?notify=true", tab.Url);
        Assert.Equal(["notify=true query", "id=42 path"], tab.Params.Select(p => $"{p.Name}={p.Value} {p.KindLabel}"));
        Assert.Equal(["Content-Type", "X-Trace"], tab.Headers.Select(h => h.Name));
        Assert.Contains(tab.InheritedHeaders, h => h.Name == "X-Team" && h.From == "Users");
        Assert.DoesNotContain(tab.InheritedHeaders, h => h.Name == "Content-Type");
        Assert.Equal("{\n  \"name\": \"Ada\"\n}", tab.Body.Text);
        Assert.Contains("scripts", tab.Notes, StringComparison.Ordinal);
        Settle();
        Assert.False(tab.HasUnsavedChanges);
        Assert.False(tab.HasEdits);

        await tab.SendAsync();
        Assert.StartsWith("PUT /echo/users/42?notify=true HTTP/1.1\r\n", Echoed(tab), StringComparison.Ordinal);
        Assert.Contains("\r\nX-Team: payments\r\nContent-Type: application/json\r\nContent-Length: 19\r\n\r\n{\n  \"name\": \"Ada\"\n}", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Save_writes_every_edit_into_the_request_s_own_file_and_nothing_else_and_the_tab_stays_as_it_is()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Update user");
        var before = Snapshot(root);

        tab.Method = "PATCH";
        tab.Url = url + "/users/:id/roles/:role?notify=true&dry=1";
        tab.Params.Single(p => p.Name == "role").Value = "admin";
        tab.Headers.Single(h => h.Name == "X-Trace").IsEnabled = true;
        tab.Headers.Add(new HeaderRowViewModel("X-Added", "yes"));
        tab.Body.Insert(tab.Body.TextLength - 2, ",\n  \"admin\": true");
        tab.TimeoutSeconds = 2.5m;
        Settle();
        Assert.True(tab.HasUnsavedChanges);
        Assert.True(tab.HasEdits);
        Assert.Equal(["notify=true", "dry=1", "id=42", "role=admin"], tab.Params.Select(p => $"{p.Name}={p.Value}"));

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Null(tab.SaveError);
        Settle();
        Assert.False(tab.HasUnsavedChanges);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("PATCH", vm.Collections.Rows.Single(r => r.Name == "Update user").Method);
        var after = Snapshot(root);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before.Keys.Where(k => k != "users/update-user.yml"), k => Assert.Equal(before[k], after[k]));
        var text = Encoding.UTF8.GetString(after["users/update-user.yml"]);
        Assert.StartsWith("# kept as written\n", text, StringComparison.Ordinal);
        Assert.Contains("  method: PATCH\n  url: " + url + "/users/:id/roles/:role?notify=true&dry=1\n", text, StringComparison.Ordinal);
        Assert.Contains("    - name: X-Trace\n      value: \"on\"\n    - name: X-Added\n      value: yes\n", text, StringComparison.Ordinal);
        Assert.Contains("    - name: dry\n      value: \"1\"\n      type: query\n", text, StringComparison.Ordinal);
        Assert.Contains("    - name: role\n      value: admin\n      type: path\n", text, StringComparison.Ordinal);
        Assert.Contains("        \"admin\": true\n", text, StringComparison.Ordinal);
        Assert.Contains("  timeout: 2500\n", text, StringComparison.Ordinal);
        Assert.Contains("      code: bru.setVar(\"x\", 1);\n", text, StringComparison.Ordinal);

        // What it sends is what the file now says, and what it sent before saving.
        await tab.SendAsync();
        var sent = Echoed(tab);
        Assert.StartsWith("PATCH /echo/users/42/roles/admin?notify=true&dry=1 HTTP/1.1\r\n", sent, StringComparison.Ordinal);
        Assert.Contains("\r\nX-Team: payments\r\nContent-Type: application/json\r\nX-Trace: on\r\nX-Added: yes\r\n", sent, StringComparison.Ordinal);

        // Opened again from the file, it is the same request.
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.DoesNotContain(tab, vm.Tabs);
        var reopened = await OpenAsync(vm, "Update user");
        Assert.Equal(tab.Url, reopened.Url);
        Assert.Equal(tab.Body.Text, reopened.Body.Text);
        Assert.Equal(2.5m, reopened.TimeoutSeconds);
        Settle();
        Assert.False(reopened.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task The_parameters_table_and_the_URL_follow_each_other_as_in_Bruno()
    {
        var root = await WriteCollectionAsync(fixture.Server.Url("/echo"));
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Update user");
        var head = tab.Url[..tab.Url.IndexOf('?', StringComparison.Ordinal)];

        tab.Params.Single(p => p.Name == "notify").Value = "false";
        Assert.Equal(head + "?notify=false", tab.Url);

        tab.Params.Single(p => p.Name == "notify").IsEnabled = false;
        Assert.Equal(head, tab.Url);
        Assert.Contains(tab.Params, p => p.Name == "notify" && !p.IsEnabled);

        tab.AddParamCommand.Execute(null);
        tab.Params[^1].Name = "page";
        tab.Params[^1].Value = "2";
        Assert.Equal(head + "?page=2", tab.Url);

        // A path parameter is the URL's :name: it goes when the URL loses it, and can't be removed on its own.
        var id = tab.Params.Single(p => p.Name == "id");
        tab.RemoveParamCommand.Execute(id);
        Assert.Contains(id, tab.Params);
        tab.Url = tab.Url.Replace("/:id", "", StringComparison.Ordinal);
        Assert.DoesNotContain(tab.Params, p => p.IsPath);
    }

    [AvaloniaFact]
    public async Task Changing_the_body_type_shows_its_own_editor_and_the_Content_Type_INU_adds_and_saves_as_Bruno_writes_it()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Update user");
        tab.Headers.Remove(tab.Headers.Single(h => h.Name == "Content-Type"));
        Assert.Equal("application/json", tab.InheritedHeaders.Single(h => h.Name == "Content-Type").Value);

        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.FormUrlEncoded);
        Assert.True(tab.ShowsFormBody);
        Assert.False(tab.ShowsTextBody);
        Assert.Equal("application/x-www-form-urlencoded", tab.InheritedHeaders.Single(h => h.Name == "Content-Type").Value);
        tab.AddFormFieldCommand.Execute(null);
        tab.FormFields[0].Name = "name";
        tab.FormFields[0].Value = "Ada Lovelace";
        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Null(tab.SaveError);
        var text = await File.ReadAllTextAsync(Path.Join(root, "users", "update-user.yml"), Token);
        Assert.Contains("  body:\n    type: form-urlencoded\n    data:\n      - name: name\n        value: Ada Lovelace\n  auth: inherit\n", text, StringComparison.Ordinal);
        await tab.SendAsync();
        Assert.EndsWith("\r\nContent-Length: 17\r\nContent-Type: application/x-www-form-urlencoded\r\n\r\nname=Ada+Lovelace", Echoed(tab), StringComparison.Ordinal);

        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.None);
        Assert.True(tab.ShowsNoBody);
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.DoesNotContain("body:", await File.ReadAllTextAsync(Path.Join(root, "users", "update-user.yml"), Token), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_GraphQL_request_edits_its_query_and_variables_and_saves_them_in_place()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Me");
        Assert.False(tab.ShowsBodyKinds);
        Assert.True(tab.ShowsGraphQLBody);
        Assert.Equal("{ me { id } }", tab.GraphQLQuery.Text);

        tab.GraphQLQuery.Text = "query Me($n: Int) { me(n: $n) { id } }";
        tab.GraphQLVariables.Text = "{ \"n\": 2 }";
        Settle();
        Assert.True(tab.HasUnsavedChanges);
        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Null(tab.SaveError);
        var text = await File.ReadAllTextAsync(Path.Join(root, "me.yml"), Token);
        Assert.Contains("    query: \"query Me($n: Int) { me(n: $n) { id } }\"\n    variables: '{ \"n\": 2 }'\n", text, StringComparison.Ordinal);
        await tab.SendAsync();
        Assert.EndsWith("\r\n\r\n{\"query\":\"query Me($n: Int) { me(n: $n) { id } }\",\"variables\":{\"n\":2}}", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Save_never_overwrites_a_file_changed_outside_INU_it_offers_to_reload_and_keeping_the_edits_saves_them()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var tab = await OpenAsync(vm, "Update user");
        tab.Method = "POST";
        var path = Path.Join(root, "users", "update-user.yml");
        var theirs = (await File.ReadAllTextAsync(path, Token)).Replace("value: application/json", "value: application/json; charset=utf-8", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, theirs, Token);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Contains("has changed on disk since INU read it", tab.SaveError, StringComparison.Ordinal);
        Assert.Equal(theirs, await File.ReadAllTextAsync(path, Token));
        Assert.True(tab.OffersReload);
        Assert.Equal("POST", tab.Method);

        // Keep my edits: the tab is compared with their file from now on, and Save writes the tab over it.
        tab.DismissFileChangeCommand.Execute(null);
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Null(tab.SaveError);
        var saved = await File.ReadAllTextAsync(path, Token);
        Assert.Contains("  method: POST\n", saved, StringComparison.Ordinal);
        Assert.Contains("value: application/json\n", saved, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_history_tab_keeps_every_header_a_row_and_offers_Save_to_collection_not_Save()
    {
        await using var vm = await StartedWithAsync(await WriteCollectionAsync(fixture.Server.Url("/echo")));
        var tab = vm.SelectedTab!;

        Assert.False(tab.IsCollectionRequest);
        Assert.True(tab.ShowsAllHeaders);
        Assert.True(tab.ShowsTextBody);
        Assert.True(tab.OffersSaveToCollection);
        Assert.False(tab.SaveCommand.CanExecute(null));
        Assert.Equal(["Host", "User-Agent", "Accept", "Content-Length"], tab.Headers.Select(h => h.Name));
    }

    [AvaloniaFact]
    public async Task In_the_window_Ctrl_S_saves_a_collection_tab_and_the_tab_shows_its_inherited_headers_parameters_and_unsaved_mark()
    {
        var url = fixture.Server.Url("/echo");
        var root = await WriteCollectionAsync(url);
        await using var vm = await StartedWithAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, "Update user");
        tab.Headers.Single(h => h.Name == "Content-Type").Value = "application/json; charset=utf-8";
        Settle();

        Assert.True(window.Named<Button>("SaveButton").IsVisible);
        Assert.False(window.Named<Button>("SaveToCollectionButton").IsVisible);
        // Folded away, the list still names every header sent with the request's own; unfolded, it shows them.
        Assert.Equal("Also sent: Host, User-Agent, Accept, X-Team (Users), Content-Length", window.Named<TextBlock>("InheritedSummary").Text);
        window.Named<Expander>("InheritedExpander").IsExpanded = true;
        Settle();
        Assert.True(window.Named<ItemsControl>("InheritedRows").IsEffectivelyVisible);
        Assert.Contains(window.Named<ItemsControl>("InheritedRows").Items.OfType<InheritedHeader>(), h => h.Name == "X-Team");
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-inherited");
        }

        window.Named<Expander>("InheritedExpander").IsExpanded = false;
        Settle();
        Assert.True(tab.HasUnsavedChanges);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-headers");
        }

        window.Named<TabItem>("ParamsTab").IsSelected = true;
        Settle();
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-params");
        }

        window.Named<TabItem>("BodyTab").IsSelected = true;
        Settle();
        Assert.True(window.Named<ComboBox>("BodyKindBox").IsEffectivelyVisible);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-body");
        }

        var modifiers = Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPressQwerty(PhysicalKey.S, modifiers);
        await WaitUntilAsync(() => !tab.IsSaving && !tab.HasUnsavedChanges, because: "Ctrl+S to save the tab");

        Assert.Null(tab.SaveError);
        Assert.Contains("      value: application/json; charset=utf-8\n", await File.ReadAllTextAsync(Path.Join(root, "users", "update-user.yml"), Token), StringComparison.Ordinal);
        Assert.Null(vm.SaveToCollection);
    }

    [AvaloniaFact]
    public async Task A_request_whose_omitHeaders_leaves_out_INUs_defaults_shows_them_struck_through_sends_without_them_and_Save_keeps_the_setting()
    {
        var url = fixture.Server.Url("/echo");
        var root = NewDirectory();
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n", Token);
        var settings = "settings:\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n  forwardAuthorizationHeader: true\n  omitHeaders:\n    - User-Agent\n    - Accept\n";
        await File.WriteAllTextAsync(Path.Join(root, "bare.yml"), $"info:\n  name: Bare\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: {url}/bare\n  auth: none\n\n{settings}", Token);
        await using var vm = await StartedWithAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        var tab = await OpenAsync(vm, "Bare");
        Settle();

        Assert.Equal("Also sent: Host, Content-Length", window.Named<TextBlock>("InheritedSummary").Text);
        Assert.Contains("User-Agent and Accept aren't sent: the request's omitHeaders setting leaves them out", tab.Notes, StringComparison.Ordinal);
        Assert.True(window.Named<TextBlock>("RequestNotes").IsEffectivelyVisible);
        window.Named<Expander>("InheritedExpander").IsExpanded = true;
        Settle();
        var struck = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window.Named<ItemsControl>("InheritedRows")).OfType<TextBlock>()
            .Where(t => t.TextDecorations is { Count: > 0 }).Select(t => t.Text).ToList();
        Assert.Equal(["User-Agent", RequestDefaultsUserAgent, "Accept", "*/*"], struck);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "collection-tab-omit-headers");
        }

        await tab.SendAsync();
        Assert.Equal($"GET /echo/bare HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\n\r\n", Echoed(tab));

        // A User-Agent of the request's own is sent, as Bruno sends a header it was given; Save keeps the setting as written.
        tab.Headers.Add(new HeaderRowViewModel("User-Agent", "mine"));
        tab.TimeoutSeconds = 3;
        Settle();
        Assert.Equal("Also sent: Host, Content-Length", window.Named<TextBlock>("InheritedSummary").Text);
        Assert.DoesNotContain(tab.InheritedHeaders, h => h.Name == "User-Agent");
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Null(tab.SaveError);
        var text = await File.ReadAllTextAsync(Path.Join(root, "bare.yml"), Token);
        Assert.EndsWith(settings.Replace("timeout: 0", "timeout: 3000", StringComparison.Ordinal), text, StringComparison.Ordinal);

        await tab.SendAsync();
        Assert.Equal($"GET /echo/bare HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: mine\r\n\r\n", Echoed(tab));
        Assert.StartsWith("Accept isn't sent: the request's omitHeaders setting leaves it out", tab.Notes, StringComparison.Ordinal);
    }

    private static string RequestDefaultsUserAgent => Inu.Core.Http.RequestDefaults.UserAgent;
}
