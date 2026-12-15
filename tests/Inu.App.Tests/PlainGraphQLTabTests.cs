using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Curl;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M30: a GraphQL tab without a collection. New tab offers HTTP or GraphQL; any tab that isn't a
/// collection's switches its body between text and GraphQL, keeping its URL, headers, and both
/// bodies; a GraphQL tab has M12's query editor, schema, checks, and completion, and sends exactly
/// the bytes a collection's GraphQL request sends for the same query, with its Content-Type a row
/// the user sees; and Save to collection writes it as a GraphQL request.
/// </summary>
public sealed class PlainGraphQLTabTests(ServerFixture fixture)
{
    private const string Query = "query Users($first: Int) {\n  users(first: $first) { id name }\n}";

    private static async Task<MainWindowViewModel> StartedAsync(AppServices? services = null)
    {
        var vm = new MainWindowViewModel((services ?? Services()) with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        return vm;
    }

    private static string[] HeaderNames(RequestTabViewModel tab) => [.. tab.Headers.Select(h => h.Name)];

    private static BodyKindOption Kind(RequestTabViewModel tab, CollectionBodyKind kind) => tab.BodyKinds.Single(k => k.Kind == kind);

    /// <summary>Switches the tab's body to <paramref name="kind"/>, as the body type list does, and waits for the switch's work off the UI thread.</summary>
    private static async Task SwitchAsync(RequestTabViewModel tab, CollectionBodyKind kind)
    {
        tab.SelectedBodyKind = Kind(tab, kind);
        await tab.BodySwitching;
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>What the echo fixture received, exactly: the request as it arrived on the socket.</summary>
    private static string Echoed(RequestTabViewModel tab)
    {
        Assert.True(tab.RequestError is null, tab.RequestError);
        return Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);
    }

    private static string BodyOf(string echoed) => echoed[(echoed.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];

    private static async Task<string> WriteCollectionAsync(params (string Path, string Text)[] files)
    {
        var root = NewDirectory();
        foreach (var (path, text) in files)
        {
            var full = Path.Join(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        return root;
    }

    [AvaloniaFact]
    public async Task New_tab_s_GraphQL_choice_opens_with_POST_the_query_editor_and_a_Content_Type_row_while_Ctrl_T_s_tab_stays_HTTP()
    {
        await using var vm = await StartedAsync();

        vm.NewGraphQLTabCommand.Execute(null);
        var graphql = vm.SelectedTab!;
        Assert.Equal("POST", graphql.Method);
        Assert.True(graphql.ShowsGraphQLBody);
        Assert.False(graphql.ShowsTextBody);
        Assert.True(graphql.ShowsBodyKinds);
        Assert.Equal(["Text", "GraphQL"], graphql.BodyKinds.Select(k => k.Label));
        Assert.Equal(CollectionBodyKind.GraphQL, graphql.SelectedBodyKind?.Kind);
        Assert.True(graphql.StartsInQuery);
        Assert.Equal("New GraphQL request", graphql.Title);
        graphql.Url = "http://api.test/graphql";
        Assert.Equal("POST api.test/graphql", graphql.Title);
        graphql.Url = "";
        // curl's visible defaults, then the Content-Type a collection's GraphQL request sends, as rows.
        Assert.Equal(["Host", "User-Agent", "Accept", "Content-Length", "Content-Type"], HeaderNames(graphql));
        Assert.Equal("application/json", graphql.Headers[^1].Value);
        Assert.False(graphql.Headers[^1].IsAuto);
        Assert.StartsWith("No schema yet", graphql.SchemaStatus, StringComparison.Ordinal);

        vm.NewTabCommand.Execute(null);
        var http = vm.SelectedTab!;
        Assert.NotSame(graphql, http);
        Assert.Equal("GET", http.Method);
        Assert.True(http.ShowsTextBody);
        Assert.False(http.ShowsGraphQLBody);
        Assert.Equal(CollectionBodyKind.Text, http.SelectedBodyKind?.Kind);
        Assert.Equal(["Host", "User-Agent", "Accept", "Content-Length"], HeaderNames(http));
        Assert.Equal("New request", http.Title);
    }

    [AvaloniaFact]
    public async Task In_the_window_Ctrl_Shift_G_and_the_New_tab_list_open_a_GraphQL_tab_with_the_caret_in_its_query_and_Ctrl_T_an_HTTP_one()
    {
        await using var vm = await StartedAsync();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var before = vm.Tabs.Count;

        window.KeyPressQwerty(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var tab = vm.SelectedTab!;
        Assert.Equal(before + 1, vm.Tabs.Count);
        Assert.True(tab.ShowsGraphQLBody);
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        var editor = view.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor");
        Assert.True(view.Named<TabItem>("BodyTab").IsSelected);
        await WaitUntilAsync(() => editor.TextArea.IsKeyboardFocusWithin, because: "the caret to go into the query");
        window.KeyTextInput("{ me }");
        Assert.Equal("{ me }", tab.GraphQLQuery.Text);
        Assert.True(view.Named<ComboBox>("BodyKindBox").IsEffectivelyVisible);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "graphql-tab");
        }

        window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before + 2, vm.Tabs.Count);
        Assert.True(vm.SelectedTab!.ShowsTextBody);

        // By mouse: the New tab button's list names both, with their keys.
        var split = window.Named<SplitButton>("NewTabButton");
        split.Flyout!.ShowAt(split);
        Dispatcher.UIThread.RunJobs();
        var items = ((MenuFlyout)split.Flyout!).Items.OfType<MenuItem>().ToList();
        Assert.Equal(["New _HTTP tab", "New _GraphQL tab"], items.Select(i => i.Header as string));
        Assert.Equal("Ctrl+T", items[0].InputGesture?.ToString());
        Assert.Equal("Ctrl+Shift+G", items[1].InputGesture?.ToString());
        items[1].Command!.Execute(null);
        split.Flyout.Hide();
        Assert.Equal(before + 3, vm.Tabs.Count);
        Assert.True(vm.SelectedTab!.ShowsGraphQLBody);
        split.Command!.Execute(null);
        Assert.Equal(before + 4, vm.Tabs.Count);
        Assert.True(vm.SelectedTab!.ShowsTextBody);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_body_type_list_switches_a_tab_by_keyboard()
    {
        await using var vm = await StartedAsync();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        var tab = vm.SelectedTab!;
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        view.Named<TabItem>("BodyTab").IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var box = view.Named<ComboBox>("BodyKindBox");
        Assert.True(box.IsEffectivelyVisible);
        Assert.True(box.Focus());

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        await tab.BodySwitching;
        Dispatcher.UIThread.RunJobs();
        Assert.True(tab.ShowsGraphQLBody);
        Assert.True(view.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor").IsEffectivelyVisible);

        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        await tab.BodySwitching;
        Dispatcher.UIThread.RunJobs();
        Assert.True(tab.ShowsTextBody);
        Assert.True(view.Named<TextEditor>("BodyEditor").IsEffectivelyVisible);
        window.Close();
    }

    public static TheoryData<string, string, string> SameQueries => new()
    {
        { "a query and its variables", Query, "{\n  \"first\": 2\n}" },
        { "no variables", "{ me { id } }", "" },
        { "Unicode in the query and the variables", "query 犬($名前: String) {\n  search(text: \"ünï ✓ 🐕\") { id }\n}", "{ \"名前\": \"柴犬\" }" },
        { "variables and no query yet", "", "{ \"first\": 2 }" },
    };

    [AvaloniaTheory]
    [MemberData(nameof(SameQueries))]
    public async Task A_GraphQL_tab_sends_the_same_bytes_as_a_collection_s_GraphQL_request_with_the_same_query(string what, string query, string variables)
    {
        var url = fixture.Server.Url("/echo/graphql");
        var block = (string name, string text) => text.Length == 0 ? "" : $"    {name}: |-\n      {text.Replace("\n", "\n      ", StringComparison.Ordinal)}\n";
        var body = query.Length + variables.Length == 0 ? "" : "  body:\n" + block("query", query) + block("variables", variables);
        var root = await WriteCollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
            ("users.yml", $"info:\n  name: Users\n  type: graphql\n  seq: 1\n\ngraphql:\n  method: POST\n  url: \"{url}\"\n{body}"));
        await using var vm = await StartedAsync();
        await vm.Collections.OpenAsync(root);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Users"));
        var collectionTab = vm.SelectedTab!;
        Assert.Equal(query, collectionTab.GraphQLQuery.Text);
        await collectionTab.SendAsync();

        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = url;
        tab.GraphQLQuery.Text = query;
        tab.GraphQLVariables.Text = variables;
        await tab.SendAsync();

        var sent = Echoed(tab);
        Assert.True(Echoed(collectionTab) == sent, $"{what}: the collection's request sent\n{Echoed(collectionTab)}\nand the tab sent\n{sent}");
        Assert.Equal(Encoding.UTF8.GetString(GraphQLRequestBody.Build(query, variables)!), BodyOf(sent));
        Assert.StartsWith("POST /echo/graphql HTTP/1.1\r\n", sent, StringComparison.Ordinal);
        Assert.EndsWith($"\r\nContent-Length: {Encoding.UTF8.GetByteCount(BodyOf(sent))}\r\nContent-Type: application/json\r\n\r\n" + BodyOf(sent), sent, StringComparison.Ordinal);
        // Once the size is worked out, the row shows what was sent.
        await WaitUntilAsync(() => tab.Headers.Single(h => h.Name == "Content-Length").Value == Encoding.UTF8.GetByteCount(BodyOf(sent)).ToString(System.Globalization.CultureInfo.InvariantCulture), because: "the Content-Length row to follow the query");
    }

    [AvaloniaFact]
    public async Task The_Content_Type_row_is_the_user_s_to_change_or_take_out_and_nothing_else_is_added()
    {
        await using var vm = await StartedAsync();
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.GraphQLQuery.Text = "{ me }";

        tab.Headers.Single(h => h.Name == "Content-Type").Value = "application/graphql-response+json";
        await tab.SendAsync();
        Assert.Contains("\r\nContent-Type: application/graphql-response+json\r\n\r\n", Echoed(tab), StringComparison.Ordinal);

        tab.RemoveHeaderCommand.Execute(tab.Headers.Single(h => h.Name == "Content-Type"));
        tab.Headers.Single(h => h.Name == "Accept").IsEnabled = false;
        await tab.SendAsync();
        var sent = Echoed(tab);
        Assert.DoesNotContain("Content-Type", sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Accept", sent, StringComparison.OrdinalIgnoreCase);
        const string Body = "{\"query\":\"{ me }\",\"variables\":{}}";
        Assert.Equal($"POST /echo HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nContent-Length: {Body.Length}\r\n\r\n{Body}", sent);
    }

    [AvaloniaFact]
    public async Task A_GET_GraphQL_tab_sends_its_body_as_written()
    {
        await using var vm = await StartedAsync();
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Method = "GET";
        tab.Url = fixture.Server.Url("/echo");
        tab.GraphQLQuery.Text = "{ me { id } }";

        await tab.SendAsync();

        var sent = Echoed(tab);
        Assert.StartsWith("GET /echo HTTP/1.1\r\n", sent, StringComparison.Ordinal);
        const string Body = "{\"query\":\"{ me { id } }\",\"variables\":{}}";
        Assert.EndsWith($"\r\nContent-Length: {Body.Length}\r\nContent-Type: application/json\r\n\r\n{Body}", sent, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task An_empty_query_is_sent_as_written()
    {
        await using var vm = await StartedAsync();
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");

        await tab.SendAsync();

        const string Body = "{\"query\":\"\",\"variables\":{}}";
        Assert.EndsWith($"\r\nContent-Length: {Body.Length}\r\nContent-Type: application/json\r\n\r\n{Body}", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Variables_that_aren_t_JSON_are_said_before_sending_and_nothing_is_sent()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.GraphQLQuery.Text = Query;
        tab.GraphQLVariables.Text = "{ first: 2 }";

        await tab.SendAsync();

        Assert.Equal("The GraphQL variables aren't valid JSON, so there's no body to send. Fix them, or clear them to send none.", tab.RequestError);
        Assert.Null(tab.Response);
        await WaitUntilAsync(() => tab.Headers.Single(h => h.Name == "Content-Length").Value.Length == 0, because: "the length row to say it has no body to measure");
        await Task.Delay(200, Token);
        Assert.Empty((await Store(services).ListAsync(new HistoryFilter(), Token)).Entries);

        // Comments are taken out, as Bruno takes them out.
        tab.GraphQLVariables.Text = "{\n  // how many\n  \"first\": 2\n}";
        await tab.SendAsync();
        Assert.EndsWith("\"variables\":{\"first\":2}}", Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Text_that_is_a_GraphQL_body_opens_in_the_editors_and_switching_back_unedited_gives_the_text_back_as_it_was()
    {
        await using var vm = await StartedAsync();
        var tab = vm.SelectedTab!;
        tab.Method = "PUT";
        tab.Url = fixture.Server.Url("/echo");
        var auth = new HeaderRowViewModel("Authorization", "Bearer abc");
        tab.Headers.Insert(3, auth);
        var text = "{\"variables\": {\"first\": 2, \"名前\": \"柴犬\"},\n \"query\": \"query Users($first: Int) {\\n  users(first: $first) { id name }\\n}\", \"operationName\": null}";
        tab.Body.Text = text;

        await SwitchAsync(tab, CollectionBodyKind.GraphQL);

        Assert.True(tab.ShowsGraphQLBody);
        Assert.Equal(Query, tab.GraphQLQuery.Text);
        Assert.Equal("{\n  \"first\": 2,\n  \"名前\": \"柴犬\"\n}", tab.GraphQLVariables.Text);
        Assert.Null(tab.BodySwitchNote);
        Assert.Equal("PUT", tab.Method);
        Assert.Equal(fixture.Server.Url("/echo"), tab.Url);
        Assert.Equal(["Host", "User-Agent", "Accept", "Authorization", "Content-Length", "Content-Type"], HeaderNames(tab));
        Assert.Same(auth, tab.Headers[3]);

        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.True(tab.ShowsTextBody);
        Assert.Equal(text, tab.Body.Text);
        Assert.Equal(["Host", "User-Agent", "Accept", "Authorization", "Content-Length"], HeaderNames(tab));
        await tab.SendAsync();
        Assert.EndsWith("\r\n\r\n" + text, Echoed(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task An_edited_query_switched_back_to_text_becomes_the_body_GraphQL_sent_byte_for_byte()
    {
        await using var vm = await StartedAsync();
        var tab = vm.SelectedTab!;
        tab.Method = "POST";
        tab.Url = fixture.Server.Url("/echo");
        tab.Headers.Add(new HeaderRowViewModel("Content-Type", "application/json"));
        tab.Body.Text = "{\"query\":\"{ me { id } }\"}";
        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        // A Content-Type row was there, so none was added.
        Assert.Single(tab.Headers, h => h.Name == "Content-Type");

        tab.GraphQLQuery.Text = "{ me { id name } }";
        tab.GraphQLVariables.Text = "{ \"x\": [1, 2] }";
        await tab.SendAsync();
        var asGraphQL = BodyOf(Echoed(tab));

        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.Equal("{\"query\":\"{ me { id name } }\",\"variables\":{\"x\":[1,2]}}", tab.Body.Text);
        Assert.Equal(asGraphQL, tab.Body.Text);
        Assert.Single(tab.Headers, h => h.Name == "Content-Type");
        await tab.SendAsync();
        Assert.Equal(asGraphQL, BodyOf(Echoed(tab)));

        // And back again: the same query, and nothing to rewrite.
        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        Assert.Equal("{ me { id name } }", tab.GraphQLQuery.Text);
        Assert.Equal("{\n  \"x\": [\n    1,\n    2\n  ]\n}", tab.GraphQLVariables.Text);
        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.Equal(asGraphQL, tab.Body.Text);
    }

    [AvaloniaFact]
    public async Task Text_that_isn_t_GraphQL_is_kept_and_offered_back_and_the_query_is_kept_too()
    {
        await using var vm = await StartedAsync();
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.Body.Text = "{\"name\": \"shiba\"}";

        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        Assert.Equal("", tab.GraphQLQuery.Text);
        Assert.Equal("The text body isn't a GraphQL request body ({\"query\": …}), so the query starts from what was here before. The text body is kept as it is: switch back to Text to send it.", tab.BodySwitchNote);
        tab.GraphQLQuery.Text = "{ me }";

        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.Null(tab.BodySwitchNote);
        Assert.Equal("{\"name\": \"shiba\"}", tab.Body.Text);

        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        Assert.Equal("{ me }", tab.GraphQLQuery.Text);
        Assert.Equal("{\"name\": \"shiba\"}", tab.Body.Text);
    }

    [AvaloniaFact]
    public async Task Switching_a_new_GraphQL_tab_to_text_shows_the_body_it_sends_and_variables_that_aren_t_JSON_keep_the_text_as_it_was()
    {
        await using var vm = await StartedAsync();
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.GraphQLQuery.Text = "{ me }";
        tab.GraphQLVariables.Text = "not json";

        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.Equal("", tab.Body.Text);
        Assert.Equal("The GraphQL variables aren't valid JSON, so the text body is the one from before. The query and variables are kept: switch back to GraphQL for them.", tab.BodySwitchNote);
        // INU's own Content-Type row, unchanged, went with the switch.
        Assert.Equal(["Host", "User-Agent", "Accept", "Content-Length"], HeaderNames(tab));

        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        Assert.Equal("not json", tab.GraphQLVariables.Text);
        Assert.Equal(["Host", "User-Agent", "Accept", "Content-Length", "Content-Type"], HeaderNames(tab));
        tab.GraphQLVariables.Text = "";
        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.Equal("{\"query\":\"{ me }\",\"variables\":{}}", tab.Body.Text);
    }

    [AvaloniaFact]
    public async Task An_operation_name_in_the_text_is_said_and_a_query_too_large_to_edit_stays_in_the_text()
    {
        await using var vm = await StartedAsync();
        var tab = vm.SelectedTab!;
        tab.Body.Text = "{\"query\":\"query A { a } query B { b }\",\"operationName\":\"B\"}";
        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        Assert.Equal("query A { a } query B { b }", tab.GraphQLQuery.Text);
        Assert.Equal("The body names its operation (B), and is sent as it is until the query or variables are edited. Then it's built without the name, as Bruno builds one: if the query has more than one operation the server needs it, so edit the body as Text instead.", tab.BodySwitchNote);
        // Unedited, the body is sent as written, its operation name included (M31).
        tab.Url = fixture.Server.Url("/echo");
        await tab.SendAsync();
        Assert.Equal("{\"query\":\"query A { a } query B { b }\",\"operationName\":\"B\"}", BodyOf(Echoed(tab)));
        await SwitchAsync(tab, CollectionBodyKind.Text);
        Assert.Equal("{\"query\":\"query A { a } query B { b }\",\"operationName\":\"B\"}", tab.Body.Text);

        // A query with a line too long to edit, in a body kept as bytes.
        vm.NewTabCommand.Execute(null);
        var large = vm.SelectedTab!;
        var longLine = "{ " + string.Concat(Enumerable.Range(0, 1_000).Select(i => $"f{i} ")) + "}";
        var body = "{\"query\":\"" + longLine + "\"}";
        Assert.True(large.KeepIfTooLargeToEdit(body, 0, 0));
        await SwitchAsync(large, CollectionBodyKind.GraphQL);
        Assert.Equal("", large.GraphQLQuery.Text);
        Assert.StartsWith("The text body is a GraphQL request, but its query is too large to edit here (", large.BodySwitchNote, StringComparison.Ordinal);
        await SwitchAsync(large, CollectionBodyKind.Text);
        Assert.Equal(body, Encoding.UTF8.GetString(large.KeptBody!.Bytes.Span));
    }

    [AvaloniaFact]
    public async Task A_history_tab_and_a_pasted_curl_command_switch_to_GraphQL_too()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var url = fixture.Server.Url("/echo");
        var command = $"curl -X POST '{url}' -H 'Content-Type: application/json' -H 'X-Team: shop' -d '{{\"query\":\"{{ me {{ id }} }}\"}}'";
        var pasted = await CurlPaste.ReadAsync(command, null, new Core.Storage.PhysicalFileSystem(), Token);
        var tab = await RequestTabViewModel.FromCurlAsync(vm, pasted);
        await SwitchAsync(tab, CollectionBodyKind.GraphQL);
        Assert.Equal("{ me { id } }", tab.GraphQLQuery.Text);
        tab.GraphQLQuery.Text = "{ me { id name } }";
        await tab.SendAsync();
        Assert.Contains("\r\nX-Team: shop\r\n", Echoed(tab), StringComparison.Ordinal);
        Assert.EndsWith("{\"query\":\"{ me { id name } }\",\"variables\":{}}", Echoed(tab), StringComparison.Ordinal);

        // From history: the entry just saved opens as GraphQL (M31), and switches to text and back.
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        var fromHistory = vm.SelectedTab!;
        Assert.Equal(vm.History.Items[0].Id, fromHistory.HistoryId);
        Assert.True(fromHistory.ShowsGraphQLBody);
        Assert.Equal("{ me { id name } }", fromHistory.GraphQLQuery.Text);
        Assert.Equal("{}", fromHistory.GraphQLVariables.Text);
        await SwitchAsync(fromHistory, CollectionBodyKind.Text);
        Assert.Equal("{\"query\":\"{ me { id name } }\",\"variables\":{}}", fromHistory.Body.Text);
        await SwitchAsync(fromHistory, CollectionBodyKind.GraphQL);
        Assert.Equal("{ me { id name } }", fromHistory.GraphQLQuery.Text);
    }

    [AvaloniaFact]
    public async Task Opening_from_history_doesn_t_replace_a_GraphQL_tab()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var http = vm.SelectedTab!;
        http.Url = fixture.Server.Url("/echo");
        await http.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the send in history");

        vm.NewGraphQLTabCommand.Execute(null);
        var graphql = vm.SelectedTab!;
        var count = vm.Tabs.Count;
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        Assert.Equal(count + 1, vm.Tabs.Count);
        Assert.Contains(graphql, vm.Tabs);
    }

    [AvaloniaFact]
    public async Task A_GraphQL_tab_fetches_its_schema_with_its_url_and_headers_and_checks_and_completes_against_it()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        var services = Services();
        await using var vm = await StartedAsync(services);
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = endpoint.Url;
        tab.Headers.Insert(3, new HeaderRowViewModel("Authorization", "Bearer right"));
        // Even an empty query, and variables that aren't JSON, leave Fetch schema to ask.
        tab.GraphQLVariables.Text = "{";
        Assert.True(tab.FetchSchemaCommand.CanExecute(null));

        await tab.FetchSchemaCommand.ExecuteAsync(null);

        Assert.Null(tab.SchemaMessage);
        Assert.NotNull(tab.QuerySchema);
        Assert.Matches(@"^Schema from http://127\.0\.0\.1:\d+/graphql/[0-9a-f]+, fetched just now \(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\): \d+ types\.$", tab.SchemaStatus);
        var asked = Assert.Single(endpoint.Requests);
        var length = GraphQLIntrospection.Body.Length;
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nAuthorization: Bearer right\r\nContent-Length: {length}\r\nContent-Type: application/json\r\n\r\n"
                + Encoding.UTF8.GetString(GraphQLIntrospection.Body.Span),
            asked);

        tab.GraphQLQuery.Text = "query Users($first: Int) {\n  users(first: $first) { id nam }\n}";
        await WaitUntilAsync(() => tab.QueryProblems.Select(p => p.ToString()).SequenceEqual(["2:29 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?"]), because: "the query checked against the schema");
        var completion = await tab.CompleteQueryAsync(tab.GraphQLQuery.Text.IndexOf("nam ", StringComparison.Ordinal) + 3);
        Assert.Equal(["name", "__typename", "username"], completion.Items.Select(i => i.Label));

        // Another plain tab to the same URL shares it; another URL is another schema.
        vm.NewGraphQLTabCommand.Execute(null);
        var other = vm.SelectedTab!;
        other.Url = endpoint.Url;
        Assert.Same(tab.QuerySchema, other.QuerySchema);
        other.Url = endpoint.Url + "/v2";
        Assert.Null(other.QuerySchema);
        Assert.Equal(1, endpoint.Count);

        // Asking for the schema isn't sending the request.
        await Task.Delay(200, Token);
        Assert.Empty((await Store(services).ListAsync(new HistoryFilter(), Token)).Entries);
    }

    [AvaloniaFact]
    public async Task A_text_tab_switched_to_GraphQL_takes_a_schema_another_tab_fetched_for_its_url()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedAsync();
        vm.NewGraphQLTabCommand.Execute(null);
        var graphql = vm.SelectedTab!;
        graphql.Url = endpoint.Url;
        await graphql.FetchSchemaCommand.ExecuteAsync(null);
        Assert.NotNull(graphql.QuerySchema);

        vm.NewTabCommand.Execute(null);
        var text = vm.SelectedTab!;
        text.Url = endpoint.Url;
        Assert.Null(text.QuerySchema);
        await SwitchAsync(text, CollectionBodyKind.GraphQL);
        Assert.Same(graphql.QuerySchema, text.QuerySchema);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_to_collection_from_a_GraphQL_tab_writes_a_GraphQL_request_that_sends_what_was_sent(bool bru)
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        if (bru)
        {
            await File.WriteAllTextAsync(Path.Join(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Saved\",\n  \"type\": \"collection\"\n}\n", Token);
        }
        else
        {
            await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n", Token);
        }

        await using var vm = await StartedAsync();
        await vm.Collections.OpenAsync(root);
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        var url = fixture.Server.Url("/echo/graphql");
        tab.Url = url;
        tab.GraphQLQuery.Text = "query 犬($first: Int) {\n  users(first: $first) { id name }\n}";
        tab.GraphQLVariables.Text = "{\n  \"first\": 2\n}";
        await tab.SendAsync();
        var sent = Echoed(tab);

        Assert.True(tab.SaveToCollectionCommand.CanExecute(null));
        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = Assert.IsType<SaveToCollectionViewModel>(vm.SaveToCollection);
        await panel.Loading;
        Assert.Null(panel.EditedNote);
        panel.SelectedFolder = panel.Folders.Single(f => f.Display == "Saved › api");
        panel.Name = "Users";
        await panel.SaveCommand.ExecuteAsync(null);
        Assert.Null(panel.Error);
        Assert.True(panel.Notes.Count == 0, string.Join(" | ", panel.Notes));

        // As the writer writes a GraphQL request with this query, which M12b's New request writes too.
        var request = new NewHttpRequest
        {
            Name = "Users",
            Kind = CollectionRequestKind.GraphQL,
            Seq = 1,
            Method = "POST",
            Url = url,
            Body = new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = tab.GraphQLQuery.Text, GraphQLVariables = tab.GraphQLVariables.Text },
            EncodeUrl = false,
            TimeoutMs = 0,
            FollowRedirects = false,
            MaxRedirects = SendOptions.Default.MaxRedirects,
        };
        var file = Path.Join(root, "api", "Users" + (bru ? ".bru" : ".yml"));
        Assert.Equal(bru ? BruWriter.HttpRequest(request) : OpenCollectionWriter.HttpRequest(request), await File.ReadAllTextAsync(file, Token));
        panel.CloseCommand.Execute(null);

        // Opened from the sidebar, it's a GraphQL request, and sends what the tab sent.
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Item.Path == file));
        var saved = vm.SelectedTab!;
        Assert.True(saved.IsCollectionRequest);
        Assert.True(saved.ShowsGraphQLBody);
        Assert.Equal("GQL", vm.Collections.Rows.Single(r => r.Item.Path == file).Method);
        await saved.SendAsync();
        Assert.Equal(sent, Echoed(saved));
    }

    [AvaloniaFact]
    public async Task Save_to_collection_after_editing_the_query_saves_the_query_that_was_sent()
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n", Token);
        await using var vm = await StartedAsync();
        await vm.Collections.OpenAsync(root);
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/echo");
        tab.GraphQLQuery.Text = "{ me { id } }";
        tab.GraphQLVariables.Text = "{\"a\": 1}";
        await tab.SendAsync();
        tab.GraphQLQuery.Text = "{ me { id name } }";

        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        Assert.NotNull(panel.EditedNote);
        panel.SelectedFolder = panel.Folders.Single(f => f.Display == "Saved › api");
        panel.Name = "Me";
        await panel.SaveCommand.ExecuteAsync(null);

        Assert.Null(panel.Error);
        Assert.True(panel.Notes.Count == 0, string.Join(" | ", panel.Notes));
        var file = Path.Join(root, "api", "Me.yml");
        Assert.StartsWith("info:\n  name: Me\n  type: graphql\n", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
        panel.CloseCommand.Execute(null);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Item.Path == file));
        Assert.Equal("{ me { id } }", vm.SelectedTab!.GraphQLQuery.Text);
        Assert.Equal("{\"a\":1}", vm.SelectedTab.GraphQLVariables.Text);
    }

    [AvaloniaFact]
    public async Task A_collection_s_HTTP_request_offers_its_own_body_types_not_GraphQL()
    {
        await using var vm = await StartedAsync();
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, "orders-api"), save: false);
        vm.Collections.SetExpanded(vm.Collections.Rows.Single(r => r.Name == "Users"), true);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Create user"));
        var tab = vm.SelectedTab!;
        Assert.True(tab.ShowsBodyKinds);
        Assert.DoesNotContain(tab.BodyKinds, k => k.Kind == CollectionBodyKind.GraphQL);
        Assert.Equal(CollectionBodyKind.Json, tab.SelectedBodyKind?.Kind);
        Assert.True(tab.ShowsTextBody);
    }
}
