using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Core.Http;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M31: a GraphQL request stays GraphQL in history. An entry whose body is a GraphQL request body
/// opens in the query editor whatever sent it, the sidebar marks it and calls it by its operation,
/// sending it unedited sends the stored bytes, and saving it into a collection writes a GraphQL
/// request. Nothing is told by its URL.
/// </summary>
public sealed class GraphQLHistoryTests(ServerFixture fixture)
{
    /// <summary>Spaced as a person or another client might write it, variables first, Unicode escaped, and an operation named.</summary>
    private const string Awkward = """
        { "variables" : { "id" : "\u72ac", "n": [1,  2] },
          "query":"query GetUser($id: ID!) {\n  user(id: $id) { name }\n}" ,
          "operationName" : "GetUser" }
        """;

    private const string AwkwardQuery = "query GetUser($id: ID!) {\n  user(id: $id) { name }\n}";

    /// <summary>
    /// <see cref="Awkward"/> saved into a collection: its query and its variables as they were sent,
    /// written as the writers write a GraphQL request, the defaults left out as for any saved entry.
    /// </summary>
    private static NewHttpRequest SavedAwkward(string url) => new()
    {
        Name = "Get user",
        Kind = CollectionRequestKind.GraphQL,
        Seq = 1,
        Method = "POST",
        Url = url,
        Body = new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = AwkwardQuery, GraphQLVariables = "{ \"id\" : \"\\u72ac\", \"n\": [1,  2] }" },
        EncodeUrl = false,
        TimeoutMs = 0,
        FollowRedirects = false,
        MaxRedirects = SendOptions.Default.MaxRedirects,
    };

    private static async Task<MainWindowViewModel> StartedAsync(AppServices services)
    {
        var vm = new MainWindowViewModel(services with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        return vm;
    }

    private static string Echoed(RequestTabViewModel tab)
    {
        Assert.True(tab.RequestError is null, tab.RequestError);
        return Encoding.UTF8.GetString(tab.Response!.Snapshot.Body.ReadAll().Span);
    }

    private static string BodyOf(string echoed) => echoed[(echoed.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];

    /// <summary>
    /// Sends <paramref name="body"/> to the echo fixture and saves it as <c>inu send</c> or <c>inu run</c>
    /// saves a send: from the CLI, with its headers as given. The entry's id, and what the server received.
    /// </summary>
    private async Task<(string Id, string Echoed)> SendFromTheCliAsync(AppServices services, string path, byte[] body, params HttpHeader[] headers)
    {
        var url = fixture.Server.Url(path);
        // Content-Length before the caller's headers, as a GraphQL tab and inu send -d put it.
        List<HttpHeader> sent = [new("Host", $"127.0.0.1:{fixture.Server.HttpPort}"), new("User-Agent", RequestDefaults.UserAgent), new("Accept", "*/*")];
        if (body.Length > 0)
        {
            sent.Add(new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture)));
        }

        sent.AddRange(headers);

        var request = new RequestSpec("POST", url, sent, body);
        var options = SendOptions.Default with { DefaultHeaderNames = new HashSet<string>(["Host", "User-Agent", "Accept", "Content-Length"], StringComparer.OrdinalIgnoreCase) };
        var result = await services.Engine.SendAsync(request, options, Token);
        Assert.True(result.Succeeded, result.ErrorMessage);
        var saved = await Store(services).SaveAsync(
            new HistoryRecord { Request = request, Options = options, Result = result, StartedAt = DateTimeOffset.UtcNow, Source = HistorySource.Cli },
            Token);
        return (saved.Id!, Encoding.UTF8.GetString(result.Response!.Body.ToArray()));
    }

    private static async Task<RequestTabViewModel> OpenAsync(MainWindowViewModel vm, string id)
    {
        await WaitUntilAsync(() => vm.History.Items.Any(i => i.Id == id), because: $"entry {id} in the sidebar");
        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items.Single(i => i.Id == id));
        var tab = vm.SelectedTab!;
        Assert.Equal(id, tab.HistoryId);
        return tab;
    }

    [AvaloniaFact]
    public async Task A_GraphQL_body_opens_in_the_query_editor_whatever_sent_it()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var url = fixture.Server.Url("/echo/graphql");

        // A collection's GraphQL request, sent from its tab.
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n", Token);
        var file = Path.Join(root, "api", "Orders.yml");
        await File.WriteAllTextAsync(file, OpenCollectionWriter.HttpRequest(new NewHttpRequest
        {
            Name = "Orders",
            Kind = CollectionRequestKind.GraphQL,
            Seq = 1,
            Method = "POST",
            Url = url,
            Body = new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = "query Orders { orders { id } }", GraphQLVariables = "" },
        }), Token);
        await vm.Collections.OpenAsync(root, save: false);
        vm.Collections.SetExpanded(vm.Collections.Rows.Single(r => r.Name == "api"), true);
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Item.Path == file));
        await vm.SelectedTab!.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 1, because: "the collection request's send");
        var fromCollection = vm.History.Items[0].Id;

        // An M30 tab.
        vm.NewGraphQLTabCommand.Execute(null);
        var plain = vm.SelectedTab!;
        plain.Url = url;
        plain.GraphQLQuery.Text = "mutation AddOrder($sku: String) { addOrder(sku: $sku) { id } }";
        plain.GraphQLVariables.Text = "{ \"sku\": \"柴\" }";
        await plain.SendAsync();
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the GraphQL tab's send");
        var fromTab = vm.History.Items[0].Id;

        // inu run sends what the collection tab sent; inu send -d sends the body as typed, with -d's Content-Type.
        var (fromRun, _) = await SendFromTheCliAsync(services, "/echo/graphql", GraphQLRequestBody.Build("query Orders { orders { id } }", "")!, new HttpHeader("Content-Type", "application/json"));
        var (fromSend, _) = await SendFromTheCliAsync(services, "/echo/graphql", Encoding.UTF8.GetBytes("{\"query\":\"{ me { id } }\"}"), new HttpHeader("Content-Type", "application/x-www-form-urlencoded"));

        foreach (var (id, query, variables, label) in new[]
        {
            (fromCollection, "query Orders { orders { id } }", "{}", "query Orders"),
            (fromTab, "mutation AddOrder($sku: String) { addOrder(sku: $sku) { id } }", "{\n  \"sku\": \"柴\"\n}", "mutation AddOrder"),
            (fromRun, "query Orders { orders { id } }", "{}", "query Orders"),
            (fromSend, "{ me { id } }", "", url),
        })
        {
            var tab = await OpenAsync(vm, id);
            Assert.False(tab.IsCollectionRequest);
            Assert.True(tab.ShowsGraphQLBody, id);
            Assert.Equal(CollectionBodyKind.GraphQL, tab.SelectedBodyKind?.Kind);
            Assert.Equal(query, tab.GraphQLQuery.Text);
            Assert.Equal(variables, tab.GraphQLVariables.Text);
            Assert.Null(tab.BodySwitchNote);

            var row = vm.History.Items.Single(i => i.Id == id);
            Assert.True(row.IsGraphQL);
            Assert.Equal("GQL", row.Badge);
            Assert.Equal(label, row.Label);
            Assert.Equal("POST", row.Method);
            Assert.Equal(url, row.Url);
            Assert.StartsWith(label == url ? "GraphQL\nPOST " : $"GraphQL {label}\nPOST ", row.ToolTip, StringComparison.Ordinal);
        }

        // As a GraphQL tab, it checks its query against a schema fetched for its URL, as M30's tabs do.
        Assert.StartsWith("No schema yet", vm.SelectedTab!.SchemaStatus, StringComparison.Ordinal);
        // -d's Content-Type was sent, so it stays as sent: nothing is added or changed.
        Assert.Equal(["Host", "User-Agent", "Accept", "Content-Length", "Content-Type"], vm.SelectedTab.Headers.Select(h => h.Name));
        Assert.Equal("application/x-www-form-urlencoded", vm.SelectedTab.Headers[4].Value);
    }

    [AvaloniaFact]
    public async Task In_the_window_a_GraphQL_row_reads_GQL_and_its_operation_and_opens_on_its_query()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        await SendFromTheCliAsync(services, "/echo/users", Encoding.UTF8.GetBytes("{\"name\":\"shiba\"}"), new HttpHeader("Content-Type", "application/json"));
        var (id, _) = await SendFromTheCliAsync(services, "/echo/graphql", Encoding.UTF8.GetBytes(Awkward), new HttpHeader("Content-Type", "application/json"));
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "both entries in the sidebar");
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var list = window.Named<ListBox>("HistoryList");
        string[] Row(int index) => [.. list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<TextBlock>().Take(2).Select(t => t.Text ?? "")];
        Assert.Equal(["GQL", "query GetUser"], Row(0));
        Assert.Equal(["POST", fixture.Server.Url("/echo/users")], Row(1));

        await vm.OpenEntryCommand.ExecuteAsync(vm.History.Items[0]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, vm.SelectedTab));
        view.Named<TabItem>("BodyTab").IsSelected = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(id, vm.SelectedTab!.HistoryId);
        Assert.Equal("GraphQL", view.Named<ComboBox>("BodyKindBox").SelectionBoxItem?.ToString());
        Assert.True(view.Named<TextBlock>("BodySwitchNoteText").IsEffectivelyVisible);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "graphql-history");
        }

        window.Close();
    }

    public static TheoryData<string, byte[]> NotGraphQL => new()
    {
        { "JSON with other names, sent to a GraphQL URL", Encoding.UTF8.GetBytes("{\"name\":\"shiba\"}") },
        { "a query that isn't a string", Encoding.UTF8.GetBytes("{\"query\":1}") },
        { "a name GraphQL bodies don't have", Encoding.UTF8.GetBytes("{\"query\":\"{ me }\",\"extensions\":{}}") },
        { "variables that aren't an object", Encoding.UTF8.GetBytes("{\"query\":\"{ me }\",\"variables\":\"{}\"}") },
        { "a query as plain text", Encoding.UTF8.GetBytes("query { me }") },
        { "Shift_JIS bytes", [0x7B, 0x22, 0x71, 0x75, 0x65, 0x72, 0x79, 0x22, 0x3A, 0x22, 0x8C, 0xA2, 0x22, 0x7D] },
        { "no body", [] },
    };

    [AvaloniaTheory]
    [MemberData(nameof(NotGraphQL))]
    public async Task Anything_else_opens_as_text_even_sent_to_a_GraphQL_URL_and_isn_t_marked(string what, byte[] body)
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var (id, echoed) = await SendFromTheCliAsync(services, "/echo/graphql", body, new HttpHeader("Content-Type", "application/json"));

        var tab = await OpenAsync(vm, id);

        Assert.True(tab.ShowsTextBody, what);
        Assert.False(tab.ShowsGraphQLBody, what);
        Assert.Null(tab.BodySwitchNote);
        var row = vm.History.Items.Single(i => i.Id == id);
        Assert.False(row.IsGraphQL, what);
        Assert.Equal(("POST", fixture.Server.Url("/echo/graphql")), (row.Badge, row.Label));
        Assert.DoesNotContain("GraphQL", row.ToolTip, StringComparison.Ordinal);
        await tab.SendAsync();
        Assert.Equal(BodyOf(echoed), BodyOf(Echoed(tab)));
    }

    [AvaloniaFact]
    public async Task Re_sending_an_unedited_GraphQL_entry_sends_the_stored_body_byte_for_byte_and_an_edited_one_builds_its_body()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var stored = Encoding.UTF8.GetBytes(Awkward);
        var (id, original) = await SendFromTheCliAsync(services, "/echo/graphql", stored, new HttpHeader("content-type", "application/json"), new HttpHeader("X-Dup", "1"), new HttpHeader("x-dup", "2"));

        var tab = await OpenAsync(vm, id);

        // The editors show it read: the query unescaped, the variables indented. The JSON's own
        // escapes are its tokens' bytes, which the formatter copies.
        Assert.True(tab.ShowsGraphQLBody);
        Assert.Equal(AwkwardQuery, tab.GraphQLQuery.Text);
        Assert.Equal("{\n  \"id\": \"\\u72ac\",\n  \"n\": [\n    1,\n    2\n  ]\n}", tab.GraphQLVariables.Text);
        Assert.Equal("The body names its operation (GetUser), and is sent as it is until the query or variables are edited. Then it's built without the name, as Bruno builds one: if the query has more than one operation the server needs it, so edit the body as Text instead.", tab.BodySwitchNote);
        Assert.Equal("query GetUser", vm.History.Items.Single(i => i.Id == id).Label);
        await WaitUntilAsync(() => tab.Headers.Single(h => h.Name == "Content-Length").Value == stored.Length.ToString(CultureInfo.InvariantCulture), because: "Content-Length to follow the body that will be sent");

        // Unedited: exactly what the CLI sent, head and body.
        await tab.SendAsync();
        Assert.Equal(original, Echoed(tab));
        Assert.Equal(Awkward, BodyOf(Echoed(tab)));
        await WaitUntilAsync(() => vm.History.Items.Count == 2, because: "the re-send in history");
        var resent = (await Store(services).GetAsync(vm.History.Items[0].Id, Token)).Entry!;
        Assert.Equal(stored, resent.Request.Body.Content.ToArray());
        Assert.Equal("query GetUser", vm.History.Items[0].Label);

        // Switched to text and back, unedited: the stored body, and still sent as it was.
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.Text);
        await tab.BodySwitching;
        Assert.Equal(Awkward, tab.Body.Text);
        tab.SelectedBodyKind = tab.BodyKinds.Single(k => k.Kind == CollectionBodyKind.GraphQL);
        await tab.BodySwitching;
        Dispatcher.UIThread.RunJobs();
        await tab.SendAsync();
        Assert.Equal(Awkward, BodyOf(Echoed(tab)));

        // Edited: the body the query and variables build, as M30 builds it, with Content-Length following.
        tab.GraphQLQuery.Text = AwkwardQuery.Replace("name", "name email", StringComparison.Ordinal);
        var built = Encoding.UTF8.GetString(GraphQLRequestBody.Build(tab.GraphQLQuery.Text, tab.GraphQLVariables.Text)!);
        Assert.Equal("{\"query\":\"query GetUser($id: ID!) {\\n  user(id: $id) { name email }\\n}\",\"variables\":{\"id\":\"犬\",\"n\":[1,2]}}", built);
        await WaitUntilAsync(() => tab.Headers.Single(h => h.Name == "Content-Length").Value == Encoding.UTF8.GetByteCount(built).ToString(CultureInfo.InvariantCulture), because: "Content-Length to follow the edit");
        await tab.SendAsync();
        Assert.Equal(built, BodyOf(Echoed(tab)));
        Assert.Contains("\r\ncontent-type: application/json\r\nX-Dup: 1\r\nx-dup: 2\r\n", Echoed(tab), StringComparison.Ordinal);

        // An edit undone is still an edit: what's sent is built, never a guess at the original.
        tab.GraphQLQuery.UndoStack.Undo();
        Assert.Equal(AwkwardQuery, tab.GraphQLQuery.Text);
        await tab.SendAsync();
        Assert.Equal(Encoding.UTF8.GetString(GraphQLRequestBody.Build(AwkwardQuery, tab.GraphQLVariables.Text)!), BodyOf(Echoed(tab)));
    }

    [AvaloniaFact]
    public async Task A_GraphQL_body_too_large_for_the_editors_opens_as_text_and_says_so()
    {
        var services = Services();
        await using var vm = await StartedAsync(services);
        var longLine = "{ " + string.Concat(Enumerable.Range(0, 1_000).Select(i => $"f{i} ")) + "}";
        var body = Encoding.UTF8.GetBytes("{\"query\":\"" + longLine + "\"}");
        var (id, echoed) = await SendFromTheCliAsync(services, "/echo/graphql", body, new HttpHeader("Content-Type", "application/json"));

        var tab = await OpenAsync(vm, id);

        Assert.True(tab.ShowsTextBody);
        Assert.Equal("This entry's body is a GraphQL request, but its query or variables are too large to edit here, so it opens as text, sent exactly as before.", tab.BodySwitchNote);
        // The sidebar marks the body for what it is.
        Assert.True(vm.History.Items.Single(i => i.Id == id).IsGraphQL);
        await tab.SendAsync();
        Assert.Equal(BodyOf(echoed), BodyOf(Echoed(tab)));
    }

    [AvaloniaFact]
    public async Task A_body_over_the_editor_s_limit_or_cut_by_history_is_never_told_and_opens_as_text()
    {
        var services = Services(history: o => o with { TruncateBodiesOverBytes = 3 * 1024 * 1024 });
        await using var vm = await StartedAsync(services);
        // A GraphQL body over 2 MB: kept as bytes, as any body that large is.
        var large = GraphQLRequestBody.Build("{ me }", "{\"pad\":\"" + new string('x', RequestTabViewModel.EditableBodyLimitBytes) + "\"}")!;
        var (largeId, _) = await SendFromTheCliAsync(services, "/echo/graphql", large, new HttpHeader("Content-Type", "application/json"));
        // Over history's cut, so only its start is kept.
        var cut = GraphQLRequestBody.Build("{ me }", "{\"pad\":\"" + new string('y', 4 * 1024 * 1024) + "\"}")!;
        var (cutId, _) = await SendFromTheCliAsync(services, "/echo/graphql", cut, new HttpHeader("Content-Type", "application/json"));

        foreach (var id in new[] { largeId, cutId })
        {
            var tab = await OpenAsync(vm, id);
            Assert.True(tab.ShowsTextBody);
            Assert.True(tab.HasKeptBody);
            Assert.Null(tab.BodySwitchNote);
            Assert.False(vm.History.Items.Single(i => i.Id == id).IsGraphQL);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_to_collection_from_the_sidebar_writes_a_GraphQL_request_with_the_query_and_variables_sent(bool bru)
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        await File.WriteAllTextAsync(
            bru ? Path.Join(root, "bruno.json") : Path.Join(root, "opencollection.yml"),
            bru ? "{\n  \"version\": \"1\",\n  \"name\": \"Saved\",\n  \"type\": \"collection\"\n}\n" : "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n",
            Token);
        var services = Services();
        await using var vm = await StartedAsync(services);
        await vm.Collections.OpenAsync(root, save: false);
        var (id, original) = await SendFromTheCliAsync(services, "/echo/graphql", Encoding.UTF8.GetBytes(Awkward), new HttpHeader("Content-Type", "application/json"));
        await WaitUntilAsync(() => vm.History.Items.Any(i => i.Id == id), because: "the entry in the sidebar");

        vm.SaveEntryToCollectionCommand.Execute(vm.History.Items.Single(i => i.Id == id));
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        panel.SelectedFolder = panel.Folders.Single(f => f.Display == "Saved › api");
        panel.Name = "Get user";
        await panel.SaveCommand.ExecuteAsync(null);

        Assert.Null(panel.Error);
        Assert.Equal(
            ["It's saved as a GraphQL request, which Bruno sends as {\"query\": …, \"variables\": …} with no operationName. The body sent named its query's only operation (GetUser), so the server runs the same one, but the bytes differ."],
            panel.Notes);
        var file = Path.Join(root, "api", "Get user" + (bru ? ".bru" : ".yml"));
        var expected = SavedAwkward(fixture.Server.Url("/echo/graphql"));
        Assert.Equal(bru ? BruWriter.HttpRequest(expected) : OpenCollectionWriter.HttpRequest(expected), await File.ReadAllTextAsync(file, Token));
        panel.CloseCommand.Execute(null);

        // Opened and sent, it's the same query and variables, as Bruno builds the body.
        await vm.OpenCollectionRowCommand.ExecuteAsync(vm.Collections.Rows.Single(r => r.Item.Path == file));
        var saved = vm.SelectedTab!;
        Assert.True(saved.ShowsGraphQLBody);
        await saved.SendAsync();
        var parts = GraphQLRequestBody.Read(Encoding.UTF8.GetBytes(BodyOf(Echoed(saved))))!;
        Assert.Equal((AwkwardQuery, "{\"id\":\"犬\",\"n\":[1,2]}", (string?)null), (parts.Query, parts.Variables, parts.OperationName));
        Assert.Equal(GraphQLRequestBody.Read(Encoding.UTF8.GetBytes(Awkward))!.Query, parts.Query);
        Assert.Contains("\r\nContent-Type: application/json\r\n", original, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Save_to_collection_from_an_unedited_history_tab_writes_the_same_GraphQL_request()
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n", Token);
        var services = Services();
        await using var vm = await StartedAsync(services);
        await vm.Collections.OpenAsync(root, save: false);
        var (id, _) = await SendFromTheCliAsync(services, "/echo/graphql", Encoding.UTF8.GetBytes(Awkward), new HttpHeader("Content-Type", "application/json"));
        var tab = await OpenAsync(vm, id);

        await tab.SaveToCollectionCommand.ExecuteAsync(null);
        var panel = vm.SaveToCollection!;
        await panel.Loading;
        panel.SelectedFolder = panel.Folders.Single(f => f.Display == "Saved › api");
        panel.Name = "Get user";
        await panel.SaveCommand.ExecuteAsync(null);

        Assert.Null(panel.Error);
        Assert.Equal(
            OpenCollectionWriter.HttpRequest(SavedAwkward(fixture.Server.Url("/echo/graphql"))),
            await File.ReadAllTextAsync(Path.Join(root, "api", "Get user.yml"), Token));
    }
}
