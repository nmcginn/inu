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
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M12b: New request offers HTTP or GraphQL, as Bruno's New Request names them. A GraphQL request
/// is written as Bruno writes a new one, in YAML and in <c>.bru</c>, and opens in the query editor
/// with nothing to save; its schema, its query, sending it, and saving it work as they do for a
/// GraphQL request Bruno made.
/// </summary>
public sealed class NewGraphQLRequestTests(ServerFixture fixture)
{
    private const string Query = "query Users {\n  users(first: 2) { id name }\n}";

    /// <summary>
    /// A collection with an Api folder whose Bearer auth a new request inherits, and a <c>local</c>
    /// environment whose <c>baseUrl</c> is the fixture endpoint's directory; in YAML or <c>.bru</c>.
    /// </summary>
    private static async Task<string> ShopAsync(GraphQLFixtureServer endpoint, bool bru)
    {
        var baseUrl = endpoint.Url[..endpoint.Url.LastIndexOf('/')];
        var files = bru
            ? new Dictionary<string, string>
            {
                ["bruno.json"] = "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n",
                ["environments/local.bru"] = $"vars {{\n  baseUrl: {baseUrl}\n  token: right\n}}\n",
                ["api/folder.bru"] = "meta {\n  name: Api\n}\n\nauth {\n  mode: bearer\n}\n\nauth:bearer {\n  token: {{token}}\n}\n",
            }
            : new Dictionary<string, string>
            {
                ["opencollection.yml"] = "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n",
                ["environments/local.yml"] = $"name: local\nvariables:\n  - name: baseUrl\n    value: \"{baseUrl}\"\n  - name: token\n    value: right\n",
                ["api/folder.yml"] = "info:\n  name: Api\n  type: folder\n\nrequest:\n  auth:\n    type: bearer\n    token: \"{{token}}\"\n",
            };
        var root = NewDirectory();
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
        return vm;
    }

    private static CollectionRowViewModel Row(MainWindowViewModel vm, string name) => vm.Collections.Rows.Single(r => r.Name == name);

    /// <summary>What Bruno writes for the request the tests create, in the collection's format.</summary>
    private static string Bruno(bool bru, string url, CollectionBody body)
    {
        var request = new NewHttpRequest
        {
            Name = "Users: first two",
            Kind = CollectionRequestKind.GraphQL,
            Seq = 1,
            Method = "POST",
            Url = url,
            Body = body,
            EncodeUrl = true,
            FollowRedirects = true,
            MaxRedirects = 5,
            InheritAuth = true,
        };
        return bru ? BruWriter.HttpRequest(request) : OpenCollectionWriter.HttpRequest(request);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_GraphQL_request_is_Bruno_s_file_and_opens_in_the_query_editor_where_its_schema_query_send_and_save_work(bool bru)
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        var root = await ShopAsync(endpoint, bru);
        var extension = bru ? ".bru" : ".yml";
        await using var vm = await StartedWithAsync(root);

        vm.NewRequestCommand.Execute(Row(vm, "Api"));
        var panel = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        Assert.True(panel.IsHttp);
        Assert.Equal("GET", panel.Method);
        panel.IsGraphQL = true;
        Assert.False(panel.IsHttp);
        Assert.Equal("POST", panel.Method);
        Assert.Equal("{{baseUrl}}/graphql (optional)", panel.UrlPlaceholder);
        var url = "{{baseUrl}}/" + endpoint.Path[(endpoint.Path.LastIndexOf('/') + 1)..];
        panel.Url = url;
        panel.Name = "Users: first two";
        Assert.Equal($"Saved as api/Users- first two{extension} in Shop.", panel.FileHint);
        await panel.CommitCommand.ExecuteAsync(null);

        Assert.Null(panel.Error);
        Assert.Null(vm.RequestFile);
        var file = Path.Join(root, "api", "Users- first two" + extension);
        Assert.Equal(Bruno(bru, url, CollectionBody.None), await File.ReadAllTextAsync(file, Token));
        Assert.Equal(file, vm.Collections.SelectedRow?.Item.Path);
        Assert.Equal("GQL", vm.Collections.SelectedRow?.Method);

        // Open in the query editor, with nothing to save.
        var tab = vm.SelectedTab!;
        Assert.Equal(file, tab.CollectionPath);
        Assert.True(tab.ShowsGraphQLBody);
        Assert.False(tab.ShowsBodyKinds);
        Assert.Equal("", tab.GraphQLQuery.Text);
        Assert.Equal("POST", tab.Method);
        await WaitUntilAsync(() => tab.Environments.Count > 1, because: "the environments");
        tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
        Assert.False(tab.HasUnsavedChanges);
        Assert.False(await tab.HasUnsavedEditsAsync());

        // The schema, with the folder's auth; the query checked against it; and sent.
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Assert.Null(tab.SchemaMessage);
        Assert.NotNull(tab.QuerySchema);
        tab.GraphQLQuery.Text = Query.Replace("name", "nam", StringComparison.Ordinal);
        await WaitUntilAsync(() => tab.QueryProblems.Select(p => p.ToString()).SequenceEqual(["2:24 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?"]), because: "the misspelt field to be found");
        tab.GraphQLQuery.Text = Query;
        await WaitUntilAsync(() => tab.QueryProblems.Count == 0, because: "the query to check clean");
        await tab.SendAsync();
        Assert.Equal("HTTP/1.1 200 OK", tab.Response!.Snapshot.StatusText);
        Assert.Contains("\"users\"", Encoding.UTF8.GetString(tab.Response.Snapshot.Body.ReadAll().Span), StringComparison.Ordinal);
        Assert.EndsWith("\r\n\r\n{\"query\":\"query Users {\\n  users(first: 2) { id name }\\n}\",\"variables\":{}}", endpoint.Requests[^1], StringComparison.Ordinal);

        // Saved, the file is what Bruno writes for that query; and the tab has nothing left to save.
        await WaitUntilAsync(() => tab.HasUnsavedChanges, because: "the typed query to show as unsaved");
        Assert.True(await tab.SaveEditsAsync(), tab.SaveError);
        Assert.Equal(Bruno(bru, url, new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = Query }), await File.ReadAllTextAsync(file, Token));
        await WaitUntilAsync(() => !tab.HasUnsavedChanges, because: "the saved tab to have nothing left to save");
    }

    [AvaloniaFact]
    public async Task Choosing_GraphQL_makes_the_method_POST_and_HTTP_makes_it_GET_but_a_typed_method_is_kept()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedWithAsync(await ShopAsync(endpoint, bru: false));

        vm.NewRequestCommand.Execute(Row(vm, "Api"));
        var panel = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        panel.IsGraphQL = true;
        panel.IsHttp = true;
        Assert.Equal("GET", panel.Method);
        Assert.Equal("{{baseUrl}}/users (optional)", panel.UrlPlaceholder);

        panel.Method = "PUT";
        panel.IsGraphQL = true;
        Assert.Equal("PUT", panel.Method);
        panel.IsHttp = true;
        Assert.Equal("PUT", panel.Method);

        // A typed GET or POST in another case is still the one the choice set.
        panel.Method = "get";
        panel.IsGraphQL = true;
        Assert.Equal("POST", panel.Method);
    }

    [AvaloniaFact]
    public async Task An_HTTP_request_made_after_a_GraphQL_one_is_HTTP()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var root = await ShopAsync(endpoint, bru: false);
        await using var vm = await StartedWithAsync(root);

        vm.NewRequestCommand.Execute(Row(vm, "Api"));
        var graphql = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        graphql.IsGraphQL = true;
        graphql.Name = "Query";
        await graphql.CommitCommand.ExecuteAsync(null);

        // Each panel starts at HTTP, as Bruno's dialog does.
        vm.NewRequestCommand.Execute(Row(vm, "Api"));
        var http = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        Assert.True(http.IsHttp);
        http.Name = "Health";
        await http.CommitCommand.ExecuteAsync(null);

        Assert.StartsWith("info:\n  name: Query\n  type: graphql\n", await File.ReadAllTextAsync(Path.Join(root, "api", "Query.yml"), Token), StringComparison.Ordinal);
        Assert.StartsWith("info:\n  name: Health\n  type: http\n  seq: 2\n\nhttp:\n  method: GET\n", await File.ReadAllTextAsync(Path.Join(root, "api", "Health.yml"), Token), StringComparison.Ordinal);
        Assert.False(vm.SelectedTab!.ShowsGraphQLBody);
        Assert.True(vm.SelectedTab.ShowsBodyKinds);
    }

    [AvaloniaFact]
    public async Task In_the_window_Alt_G_chooses_GraphQL_Enter_creates_it_and_the_query_editor_shows()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var root = await ShopAsync(endpoint, bru: false);
        await using var vm = await StartedWithAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
        window.Show();
        window.Named<TabControl>("Sidebar").SelectedItem = window.Named<TabItem>("CollectionsTab");
        vm.Collections.SelectedRow = Row(vm, "Api");
        Dispatcher.UIThread.RunJobs();

        window.Named<Button>("NewRequestButton").Command!.Execute(null);
        var panel = Assert.IsType<RequestFileViewModel>(vm.RequestFile);
        Dispatcher.UIThread.RunJobs();
        var url = window.Named<TextBox>("RequestFileUrl");
        await WaitUntilAsync(() => url.IsFocused, because: "the URL to take the focus");
        Assert.True(window.Named<RadioButton>("RequestFileHttp").IsChecked);

        window.KeyPressQwerty(PhysicalKey.G, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsGraphQL);
        Assert.True(window.Named<RadioButton>("RequestFileGraphQL").IsChecked);
        Assert.False(window.Named<RadioButton>("RequestFileHttp").IsChecked);
        Assert.Equal("POST", panel.Method);
        Assert.Equal("{{baseUrl}}/graphql (optional)", url.PlaceholderText);

        window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsHttp);
        Assert.Equal("GET", panel.Method);
        window.KeyPressQwerty(PhysicalKey.G, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();

        Assert.True(window.Named<TextBox>("RequestFileName").Focus());
        window.KeyTextInput("Users");
        Dispatcher.UIThread.RunJobs();
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "new-graphql-request");
        }

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await panel.Working;
        Assert.Null(vm.RequestFile);
        Assert.True(File.Exists(Path.Join(root, "api", "Users.yml")));

        // The new tab opens on its Body, the query editor, with the caret in it: typing goes into the query.
        var tab = vm.SelectedTab!;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "GraphQLQueryEditor" && ReferenceEquals(e.DataContext, tab));
        Assert.True(view.Named<TabItem>("BodyTab").IsSelected);
        Assert.True(editor.IsEffectivelyVisible);
        await WaitUntilAsync(() => editor.TextArea.IsFocused, because: "the caret to be in the query editor");
        Assert.False(tab.StartsInQuery);
        window.KeyTextInput("{ me { id } }");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("{ me { id } }", tab.GraphQLQuery.Text);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "new-graphql-request-tab");
        }

        window.Close();
    }
}
