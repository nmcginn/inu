using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.GraphQL;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M12 in the window (PLAN §4.8, decision 137): a GraphQL request's query editor colours GraphQL,
/// fetches the schema only when asked (with the request's own URL, headers, and auth, against the
/// in-process Hot Chocolate fixture), shares it by endpoint and environment, underlines and lists
/// the query's problems as it's typed, and completes at the caret.
/// </summary>
public sealed class GraphQLTabTests(ServerFixture fixture)
{
    private const string Query = "query Users($first: Int) {\n  users(first: $first) { id nam }\n}";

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

    /// <summary>Two GraphQL requests to the fixture's endpoint through <c>{{baseUrl}}</c>, with the folder's Bearer auth, and a second environment pointing elsewhere.</summary>
    internal static Task<string> ShopAsync(GraphQLFixtureServer endpoint, string auth = "  auth:\n    type: bearer\n    token: \"{{token}}\"\n") => WriteCollectionAsync(
        ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n"),
        ("environments/local.yml", $"name: local\nvariables:\n  - name: baseUrl\n    value: \"{endpoint.Url[..endpoint.Url.LastIndexOf('/')]}\"\n  - name: token\n    value: right\n"),
        ("environments/staging.yml", "name: staging\nvariables:\n  - name: baseUrl\n    value: \"http://staging.invalid/graphql\"\n  - name: token\n    value: other\n"),
        ("api/folder.yml", $"info:\n  name: Api\n  type: folder\n\nrequest:\n{auth}"),
        ("api/users.yml", $"info:\n  name: Users\n  type: graphql\n  seq: 1\n\ngraphql:\n  method: POST\n  url: \"{{{{baseUrl}}}}/{endpoint.Path[(endpoint.Path.LastIndexOf('/') + 1)..]}\"\n  body:\n    query: |-\n      {Query.Replace("\n", "\n      ", StringComparison.Ordinal)}\n  auth: inherit\n"),
        ("api/me.yml", $"info:\n  name: Me\n  type: graphql\n  seq: 2\n\ngraphql:\n  method: POST\n  url: \"{{{{baseUrl}}}}/{endpoint.Path[(endpoint.Path.LastIndexOf('/') + 1)..]}\"\n  body:\n    query: \"{{ me {{ id }} }}\"\n  auth: inherit\n"));

    internal static async Task<MainWindowViewModel> StartedWithAsync(AppServices services, string root, string? environment = "local")
    {
        var vm = new MainWindowViewModel(services with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        await vm.Collections.OpenAsync(root);
        Assert.Null(vm.Collections.Error);
        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        if (environment is not null)
        {
            var tab = await OpenAsync(vm, "Me");
            await WaitUntilAsync(() => tab.Environments.Count > 1, because: "the environments");
            tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == environment);
            // Closing checks for unsaved edits off the UI thread first.
            vm.CloseTabCommand.Execute(tab);
            await WaitUntilAsync(() => !vm.Tabs.Contains(tab), because: "the tab to close");
        }

        return vm;
    }

    internal static async Task<RequestTabViewModel> OpenAsync(MainWindowViewModel vm, string name)
    {
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == name));
        var tab = vm.SelectedTab!;
        await WaitUntilAsync(() => tab.SelectedEnvironment is not null, because: "the tab's environment");
        return tab;
    }

    /// <summary>The query editor showing <paramref name="tab"/>'s query.</summary>
    private static TextEditor QueryEditor(Window window, RequestTabViewModel tab) =>
        window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor" && ReferenceEquals(e.DataContext, tab));

    /// <summary>The selected request's Body tab, where the query editor is, laid out.</summary>
    private static void ShowBody(Window window)
    {
        var tab = ((MainWindowViewModel)window.DataContext!).SelectedTab;
        window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab)).Named<TabItem>("BodyTab").IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static Task<TimeSpan> ProblemsAsync(RequestTabViewModel tab, params string[] expected) =>
        WaitUntilAsync(() => tab.QueryProblems.Select(p => p.ToString()).SequenceEqual(expected), because: $"the problems to be: {string.Join(" | ", expected)}; they are {string.Join(" | ", tab.QueryProblems)}");

    [AvaloniaFact]
    public async Task Without_a_schema_the_tab_says_how_to_get_one_and_checks_only_the_querys_own_rules()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var tab = await OpenAsync(vm, "Users");

        Assert.True(tab.ShowsGraphQLBody);
        Assert.StartsWith("No schema yet: Fetch schema asks the endpoint for one", tab.SchemaStatus, StringComparison.Ordinal);
        Assert.Null(tab.QuerySchema);
        await ProblemsAsync(tab);

        tab.GraphQLQuery.Text = "{ users(first: $n) { id } ";
        await ProblemsAsync(tab, "1:26 Expected a field or '...', found the end of the query.");
        tab.GraphQLQuery.Text = "{ users(first: $n) { id } }";
        await ProblemsAsync(tab, "1:16 Variable \"$n\" is not defined.");

        // Nothing was asked of the endpoint.
        Assert.Equal(0, endpoint.Count);
    }

    [AvaloniaFact]
    public async Task Fetch_schema_asks_with_the_requests_url_headers_and_auth_and_the_query_is_checked_against_it()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        var services = Services();
        await using var vm = await StartedWithAsync(services, await ShopAsync(endpoint));
        var tab = await OpenAsync(vm, "Users");
        var historyBefore = vm.History.Items.Count;

        await tab.FetchSchemaCommand.ExecuteAsync(null);

        Assert.Null(tab.SchemaMessage);
        Assert.NotNull(tab.QuerySchema);
        Assert.Matches(@"^Schema from http://127\.0\.0\.1:\d+/graphql/[0-9a-f]+, fetched just now \(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\): \d+ types\.$", tab.SchemaStatus);
        var asked = Assert.Single(endpoint.Requests);
        Assert.StartsWith($"POST {endpoint.Path} HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Server.HttpPort}\r\nUser-Agent: {Core.Http.RequestDefaults.UserAgent}\r\nAccept: */*\r\nAuthorization: Bearer right\r\nContent-Type: application/json\r\n", asked, StringComparison.Ordinal);
        Assert.EndsWith("\r\n\r\n" + Encoding.UTF8.GetString(GraphQLIntrospection.Body.Span), asked, StringComparison.Ordinal);

        await ProblemsAsync(tab, "2:29 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?");

        // Asking for the schema isn't sending the request: history has nothing new.
        await Task.Delay(300, Token);
        vm.History.PollNow();
        await Task.Delay(100, Token);
        Assert.Equal(historyBefore, vm.History.Items.Count);
    }

    [AvaloniaFact]
    public async Task The_schema_is_shared_by_endpoint_and_environment_and_follows_the_url_and_the_environment()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var users = await OpenAsync(vm, "Users");
        await users.FetchSchemaCommand.ExecuteAsync(null);
        var schema = users.QuerySchema;
        Assert.NotNull(schema);

        // Another request to the same endpoint, in the same environment, has it without asking.
        var me = await OpenAsync(vm, "Me");
        Assert.Same(schema, me.QuerySchema);
        Assert.Equal(1, endpoint.Count);

        // Another environment is another schema, until it's fetched there.
        me.SelectedEnvironment = me.Environments.Single(e => e.Name == "staging");
        Assert.Null(me.QuerySchema);
        me.SelectedEnvironment = me.Environments.Single(e => e.Name == "local");
        Assert.Same(schema, me.QuerySchema);

        // Another URL is another endpoint; typing the URL back finds it again.
        var url = me.Url;
        me.Url = url + "/v2";
        Assert.Null(me.QuerySchema);
        Assert.StartsWith("No schema yet", me.SchemaStatus, StringComparison.Ordinal);
        me.Url = url;
        Assert.Same(schema, me.QuerySchema);
    }

    [AvaloniaFact]
    public async Task A_collection_requests_docs_open_at_the_caret_and_follow_its_environments_schema()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var tab = await OpenAsync(vm, "Users");
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Assert.Same(tab.QuerySchema, tab.Docs.Schema);

        // M32: F1 on a field of the collection's request, as in any GraphQL tab.
        await tab.ShowDocsAtAsync(Query.IndexOf("users(", StringComparison.Ordinal) + 1);
        Assert.True(tab.Docs.IsOpen);
        Assert.Equal(GraphQLDocsLocation.Field("Query", "users"), tab.Docs.Location);
        await WaitUntilAsync(() => tab.Docs is { IsBuilding: false, Rows.Count: > 0 }, because: "the field's page");
        Assert.Equal("Query.users", tab.Docs.Rows[0].Text);

        // Another environment has no schema yet: the pane says so, and offers Fetch schema.
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "staging");
        Assert.True(tab.Docs.HasNoSchema);
        Assert.Empty(tab.Docs.Rows);
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        await WaitUntilAsync(() => tab.Docs is { IsBuilding: false, Rows.Count: > 0 }, because: "the page again");
        Assert.Equal("Query.users", tab.Docs.Rows[0].Text);
    }

    [AvaloniaFact]
    public async Task A_tab_coming_back_to_the_front_takes_a_schema_another_tab_fetched_meanwhile()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var me = await OpenAsync(vm, "Me");
        Assert.Null(me.QuerySchema);
        var users = await OpenAsync(vm, "Users");
        await users.FetchSchemaCommand.ExecuteAsync(null);

        vm.SelectedTab = me;
        Assert.Same(users.QuerySchema, me.QuerySchema);
        Assert.Equal(1, endpoint.Count);
    }

    [AvaloniaFact]
    public async Task A_schema_request_turned_away_says_why_and_keeps_checking_the_syntax()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer someone-else" };
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var tab = await OpenAsync(vm, "Users");

        await tab.FetchSchemaCommand.ExecuteAsync(null);

        Assert.Null(tab.QuerySchema);
        Assert.True(tab.HasSchemaMessage);
        Assert.StartsWith($"Fetching the schema from {endpoint.Url} failed: it answered 401 Unauthorized", tab.SchemaMessage, StringComparison.Ordinal);
        Assert.EndsWith("check them, or its environment.", tab.SchemaMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("right", tab.SchemaMessage, StringComparison.Ordinal);
        await ProblemsAsync(tab);
    }

    [AvaloniaFact]
    public async Task Cancelling_a_schema_request_the_server_never_answers_stops_it_at_once_without_an_error()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var root = await ShopAsync(endpoint);
        await using var vm = await StartedWithAsync(Services(), root);
        var tab = await OpenAsync(vm, "Users");
        tab.Url = fixture.Server.Url("/never");

        var fetching = tab.FetchSchemaCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tab.IsFetchingSchema);
        await Task.Delay(100, Token);
        var cancelled = System.Diagnostics.Stopwatch.StartNew();
        tab.FetchSchemaCancelCommand.Execute(null);
        await fetching;

        Timings.Check(CiBudgets.Cancel, cancelled.Elapsed);
        Assert.False(tab.IsFetchingSchema);
        Assert.Null(tab.SchemaMessage);
        Assert.Null(tab.QuerySchema);
    }

    [AvaloniaFact]
    public async Task An_oauth2_auth_gets_its_token_before_the_schema_is_asked_for()
    {
        var tokens = new FakeTokenEndpoint(fixture.Server);
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer tok-1" };
        var auth = $"  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: \"{tokens.Url}\"\n    credentials:\n      clientId: shop\n      clientSecret: s3cr3t\n      placement: body\n    tokenConfig:\n      placement:\n        header: Bearer\n";
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint, auth));
        var tab = await OpenAsync(vm, "Users");

        await tab.FetchSchemaCommand.ExecuteAsync(null);

        Assert.Null(tab.SchemaMessage);
        Assert.NotNull(tab.QuerySchema);
        Assert.Equal(1, tokens.Count);
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", endpoint.Requests.Single(), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task An_api_key_in_the_query_goes_with_the_schema_request_and_the_status_leaves_its_value_out()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var auth = "  auth:\n    type: apikey\n    key: api_key\n    value: s3cr3t-key\n    placement: query\n";
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint, auth));
        var tab = await OpenAsync(vm, "Users");

        await tab.FetchSchemaCommand.ExecuteAsync(null);

        Assert.Null(tab.SchemaMessage);
        Assert.StartsWith($"POST {endpoint.Path}?api_key=s3cr3t-key HTTP/1.1\r\n", endpoint.Requests.Single(), StringComparison.Ordinal);
        Assert.StartsWith($"Schema from {endpoint.Url}?api_key=<redacted>, fetched ", tab.SchemaStatus, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_editor_underlines_each_problem_and_a_click_on_one_in_the_list_goes_to_it()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        var tab = await OpenAsync(vm, "Users");
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        await ProblemsAsync(tab, "2:29 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?");
        ShowBody(window);

        var editor = QueryEditor(window, tab);
        Assert.Same(tab.QueryProblems, GraphQLEditor.GetProblems(editor));
        Frames.Keep(window.CaptureRenderedFrame(), "graphql-underline");
        var list = window.Named<ItemsControl>("QueryProblemsList");
        Assert.True(list.IsEffectivelyVisible);
        var button = list.GetRealizedContainers().Select(c => c as ContentPresenter).Select(p => p?.Child as Button).Single();
        Assert.Equal("2:29 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?", button!.Content!.ToString());

        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Query.IndexOf("nam ", StringComparison.Ordinal), editor.CaretOffset);
        Assert.Equal("nam", editor.SelectedText);

        Frames.Keep(window.CaptureRenderedFrame(), "graphql-problems");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_space_opens_the_schemas_suggestions_at_the_caret_and_choosing_one_writes_it_in()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        var tab = await OpenAsync(vm, "Users");
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        ShowBody(window);
        var editor = QueryEditor(window, tab);

        editor.Focus();
        editor.CaretOffset = Query.IndexOf("nam ", StringComparison.Ordinal) + 3;
        await GraphQLEditor.CompleteAsync(editor);
        Dispatcher.UIThread.RunJobs();

        var open = GraphQLEditor.OpenCompletion(editor);
        Assert.NotNull(open);
        Assert.Equal(["name", "__typename", "username"], open.CompletionList.CompletionData.Select(d => d.Text));
        Assert.Equal("name", open.CompletionList.SelectedItem?.Text);
        Assert.Equal("name: String!", open.CompletionList.SelectedItem!.Description);
        Frames.Keep(window.CaptureRenderedFrame(), "graphql-completion");

        open.CompletionList.RequestInsertion(EventArgs.Empty);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Query.Replace("nam ", "name ", StringComparison.Ordinal), tab.GraphQLQuery.Text);
        Assert.Null(GraphQLEditor.OpenCompletion(editor));
        await ProblemsAsync(tab);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Typing_a_word_a_dollar_or_a_spread_opens_the_suggestions_by_itself()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        var tab = await OpenAsync(vm, "Me");
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        ShowBody(window);
        var editor = QueryEditor(window, tab);
        tab.GraphQLQuery.Text = "{ me {  } }";
        ShowBody(window);
        Assert.Same(tab.GraphQLQuery, editor.Document);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 7;

        window.KeyTextInput("p");
        Assert.Equal("{ me { p } }", tab.GraphQLQuery.Text);
        await WaitUntilAsync(() => GraphQLEditor.OpenCompletion(editor) is not null, because: "the list to open as a word begins");
        Assert.Equal(["posts", "__typename"], GraphQLEditor.OpenCompletion(editor)!.CompletionList.CompletionData.Select(d => d.Text));
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(GraphQLEditor.OpenCompletion(editor));

        // Inside a word nothing opens: only where one begins.
        window.KeyTextInput("o");
        await Task.Delay(100, Token);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(GraphQLEditor.OpenCompletion(editor));

        // A '$' where a value goes: the operation's variables.
        tab.GraphQLQuery.Text = "query Q($n: Int) { me { posts(first: ) { id } } }";
        editor.CaretOffset = tab.GraphQLQuery.Text.IndexOf(": )", StringComparison.Ordinal) + 2;
        window.KeyTextInput("$");
        await WaitUntilAsync(() => GraphQLEditor.OpenCompletion(editor) is not null, because: "the list to open after '$'");
        Assert.Equal(["n"], GraphQLEditor.OpenCompletion(editor)!.CompletionList.CompletionData.Select(d => d.Text));
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        // The third '.' of a spread: the fragments that can go here, and 'on'.
        tab.GraphQLQuery.Text = "{ me { .. } }\nfragment F on User { id }";
        editor.CaretOffset = 9;
        window.KeyTextInput(".");
        await WaitUntilAsync(() => GraphQLEditor.OpenCompletion(editor) is not null, because: "the list to open after '...'");
        Assert.Equal(["F", "on"], GraphQLEditor.OpenCompletion(editor)!.CompletionList.CompletionData.Select(d => d.Text));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Completion_without_a_schema_offers_what_the_query_itself_says()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(Services(), await ShopAsync(endpoint));
        var tab = await OpenAsync(vm, "Users");

        var completion = await tab.CompleteQueryAsync(Query.IndexOf("$first)", StringComparison.Ordinal) + 1);
        Assert.Equal(["first"], completion.Items.Select(i => i.Label));
        Assert.Equal("Int", completion.Items[0].Detail);
        Assert.Empty((await tab.CompleteQueryAsync(Query.IndexOf("nam ", StringComparison.Ordinal) + 3)).Items);
        Assert.Equal(0, endpoint.Count);
    }

    [AvaloniaTheory]
    [InlineData("orders-api")]
    [InlineData("bru-orders-api")]
    public async Task A_fixture_collections_graphql_request_opens_in_the_query_editor_in_either_format(string collection)
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        await vm.Collections.OpenAsync(Path.Combine(CollectionTests.Fixtures, collection), save: false);
        vm.Collections.SetExpanded(vm.Collections.Rows.Single(r => r.Name == "graphql"), true);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Name == "Me"));
        var tab = vm.SelectedTab!;

        Assert.True(tab.ShowsGraphQLBody);
        Assert.StartsWith("query Me($first: Int)", tab.GraphQLQuery.Text, StringComparison.Ordinal);
        Assert.StartsWith("No schema yet", tab.SchemaStatus, StringComparison.Ordinal);
        await ProblemsAsync(tab);
        var completion = await tab.CompleteQueryAsync(tab.GraphQLQuery.Text.IndexOf("$first)", StringComparison.Ordinal) + 1);
        Assert.Equal(["first"], completion.Items.Select(i => i.Label));
        Assert.False(tab.HasUnsavedChanges);
    }

    [Theory]
    [InlineData("query Users($first: Int) {", "Keyword:query Variable:$first Type:Int")]
    [InlineData("  users(first: $first, role: ADMIN) @include(if: true) {", "Argument:first Variable:$first Argument:role Directive:@include Argument:if Keyword:true")]
    [InlineData("  ... on Post { title } # a comment", "Keyword:on Type:Post Comment:# a comment")]
    [InlineData("  search(text: \"ünï\", n: 1.5, m: -2) { id }", "Argument:text String:\"ünï\" Argument:n Number:1.5 Argument:m Number:-2")]
    [InlineData("query Q($ids: [ID!]!) {", "Keyword:query Variable:$ids Type:ID")]
    [InlineData("fragment Parts on User {", "Keyword:fragment Keyword:on Type:User")]
    [InlineData("  a(s: \"\"\"block", "Argument:s String:\"\"\"block")]
    public void A_line_of_graphql_is_coloured_by_what_each_part_is(string line, string expected)
    {
        Assert.Equal(expected, string.Join(' ', GraphQLColorizer.Colors(line).Select(c => $"{c.Color}:{line.Substring(c.Start, c.Length)}")));
    }
}
