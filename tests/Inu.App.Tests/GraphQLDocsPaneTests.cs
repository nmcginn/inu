using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.GraphQL;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M32 in the window: a GraphQL tab's schema documentation pane, shown and hidden by mouse and
/// keyboard, starting at the schema's roots, following type links and rows with Back and Forward,
/// searching as typed, opened at the name under the caret by F1 and Ctrl+click, and opening a web
/// link from a description only when it's clicked.
/// </summary>
public sealed class GraphQLDocsPaneTests(ServerFixture fixture)
{
    private const string Query = "query Users($role: Role) {\n  users(filter: { role: ADMIN }, first: 2) { id name username }\n}";

    /// <summary>A window with a GraphQL tab sending <paramref name="query"/> to <paramref name="endpoint"/>, its Body on screen.</summary>
    private sealed class Shown(MainWindowViewModel vm, MainWindow window, RequestTabViewModel tab) : IAsyncDisposable
    {
        public MainWindowViewModel Vm { get; } = vm;

        public MainWindow Window { get; } = window;

        public RequestTabViewModel Tab { get; } = tab;

        public GraphQLDocsViewModel Docs => Tab.Docs;

        public RequestTabView View => Window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, Tab));

        public TextEditor Editor => View.Named<TextEditor>("GraphQLQueryEditor");

        public ListBox List => View.Named<ListBox>("DocsList");

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Vm.DisposeAsync();
        }
    }

    private static async Task<Shown> ShowAsync(GraphQLFixtureServer endpoint, string query = Query, bool fetch = true, AppServices? services = null, ThemeVariant? theme = null)
    {
        var vm = new MainWindowViewModel((services ?? Services()) with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        if (theme is not null)
        {
            window.RequestedThemeVariant = theme;
        }

        window.Show();
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = endpoint.Url;
        tab.GraphQLQuery.Text = query;
        Settle(window);
        if (fetch)
        {
            await tab.FetchSchemaCommand.ExecuteAsync(null);
            Assert.NotNull(tab.QuerySchema);
        }

        Settle(window);
        return new Shown(vm, window, tab);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits for the pane to show <paramref name="title"/>, built.</summary>
    private static async Task PageAsync(Shown shown, string title)
    {
        await WaitUntilAsync(() => shown.Docs is { IsBuilding: false, Rows.Count: > 0 } docs && docs.Title == title, because: $"the docs to show {title}; they show {shown.Docs.Title}");
        Settle(shown.Window);
    }

    /// <summary>Waits for the pane to be at exactly <paramref name="location"/>, built: a title alone can be the page before.</summary>
    private static async Task AtAsync(Shown shown, GraphQLDocsLocation location)
    {
        await WaitUntilAsync(() => shown.Docs is { IsBuilding: false, Rows.Count: > 0 } docs && docs.Location == location, because: $"the docs to be at {location} ({location.Item}); they're at {shown.Docs.Location} ({shown.Docs.Location.Item})");
        Settle(shown.Window);
    }

    private static string[] Rows(Shown shown) => [.. shown.Docs.Rows.Select(r => r.Text)];

    private static string? Selected(Shown shown) => (shown.List.SelectedItem as GraphQLDocsRow)?.Text;

    /// <summary>A real click, at <paramref name="point"/> in <paramref name="visual"/>.</summary>
    private static void Click(Shown shown, Visual visual, Point point, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var at = visual.TranslatePoint(point, shown.Window) ?? throw new Xunit.Sdk.XunitException("The control isn't in the window.");
        shown.Window.MouseDown(at, MouseButton.Left, modifiers);
        shown.Window.MouseUp(at, MouseButton.Left, modifiers);
        Settle(shown.Window);
    }

    private static void Click(Shown shown, Control control) => Click(shown, control, new Point(control.Bounds.Width / 2, control.Bounds.Height / 2));

    /// <summary>A real click on the first span reading <paramref name="text"/> in the row reading <paramref name="row"/>.</summary>
    private static void ClickSpan(Shown shown, string row, string text)
    {
        var index = shown.Docs.Rows.ToList().FindIndex(r => r.Text == row);
        Assert.True(index >= 0, $"a row reads {row}");
        shown.List.ScrollIntoView(index);
        Settle(shown.Window);
        var view = shown.List.GetVisualDescendants().OfType<GraphQLDocsRowView>().Single(v => v.Row?.Text == row);
        var spans = view.Row!.Spans;
        var start = 0;
        foreach (var span in spans)
        {
            if (span.Text == text)
            {
                break;
            }

            start += span.Text.Length;
        }

        var bounds = view.TextLayout.HitTestTextPosition(start + (text.Length / 2));
        Click(shown, view, bounds.Center);
    }

    /// <summary>A click in the query at <paramref name="offset"/>, with <paramref name="modifiers"/>.</summary>
    private static void ClickQuery(Shown shown, int offset, RawInputModifiers modifiers)
    {
        var editor = shown.Editor;
        var textView = editor.TextArea.TextView;
        var location = editor.Document.GetLocation(offset);
        var point = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineMiddle) - textView.ScrollOffset;
        Click(shown, textView, new Point(point.X + 1, point.Y), modifiers);
    }

    [AvaloniaFact]
    public async Task Without_a_schema_the_pane_says_so_and_its_Fetch_schema_fills_it_at_the_schemas_roots()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint, fetch: false);

        Click(shown, shown.View.Named<Avalonia.Controls.Primitives.ToggleButton>("DocsToggle"));
        Assert.True(shown.Docs.IsOpen);
        Assert.True(shown.View.Named<StackPanel>("DocsNoSchemaPanel").IsEffectivelyVisible);
        Assert.False(shown.List.IsEffectivelyVisible);
        Assert.Equal(0, endpoint.Count);

        Click(shown, shown.View.Named<Button>("DocsFetchSchemaButton"));
        await WaitUntilAsync(() => shown.Tab.QuerySchema is not null, because: "the schema");
        await PageAsync(shown, "Schema");
        Assert.False(shown.View.Named<StackPanel>("DocsNoSchemaPanel").IsEffectivelyVisible);
        Assert.Equal(["Schema 14 types", "Root types", "query: Query", "mutation: Mutation", "All types (14)"], Rows(shown)[..5]);
        Assert.Equal(1, endpoint.Count);

        // The toggle hides it again, and its column goes with it.
        Click(shown, shown.View.Named<Avalonia.Controls.Primitives.ToggleButton>("DocsToggle"));
        Assert.False(shown.Docs.IsOpen);
        Assert.False(shown.View.Named<GraphQLDocsView>("DocsPane").IsVisible);
        Assert.Equal(0, shown.View.Named<Grid>("GraphQLArea").ColumnDefinitions[2].ActualWidth);
    }

    [AvaloniaFact]
    public async Task Ctrl_Shift_D_shows_the_pane_with_the_keyboard_in_its_search_and_Escape_hides_it_back_to_the_query()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        shown.Editor.TextArea.Focus();
        Settle(shown.Window);

        shown.Window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Shift);
        Settle(shown.Window);
        Assert.True(shown.Docs.IsOpen);
        await PageAsync(shown, "Schema");
        Assert.True(shown.View.Named<TextBox>("DocsSearchBox").IsFocused);
        Assert.True(shown.View.Named<Grid>("GraphQLArea").ColumnDefinitions[2].ActualWidth >= 200);

        // Typing searches; Escape clears the search first, then hides the pane.
        shown.Window.KeyTextInput("role");
        await PageAsync(shown, "Search");
        shown.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await PageAsync(shown, "Schema");
        shown.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle(shown.Window);
        Assert.False(shown.Docs.IsOpen);
        Assert.True(shown.Editor.TextArea.IsFocused);

        // And Ctrl+Shift+D from the query shows it again, then hides it.
        shown.Window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Shift);
        Settle(shown.Window);
        Assert.True(shown.Docs.IsOpen);
        shown.Window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Shift);
        Settle(shown.Window);
        Assert.False(shown.Docs.IsOpen);
        Assert.True(shown.Editor.TextArea.IsFocused);
    }

    [AvaloniaFact]
    public async Task Type_links_and_rows_go_to_their_pages_with_Back_and_Forward_by_key_button_and_mouse()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        shown.Docs.IsOpen = true;
        await PageAsync(shown, "Schema");
        Assert.False(shown.Docs.CanGoBack);

        // A type's name, clicked, is its page.
        ClickSpan(shown, "query: Query", "Query");
        await PageAsync(shown, "Query");
        Assert.Equal(["type Query", "Fields (5)", "me: User", "The signed-in user.", "user(id: ID!): User"], Rows(shown)[..5]);

        // A row, chosen with the keyboard and Enter, is its own page: a field's.
        var users = Rows(shown).ToList().IndexOf("users(filter: UserFilter, first: Int = 20, active: Boolean): [User!]!");
        shown.List.SelectedIndex = users;
        Settle(shown.Window);
        shown.List.ContainerFromIndex(users)!.Focus(NavigationMethod.Directional);
        Settle(shown.Window);
        Assert.Equal("users(filter: UserFilter, first: Int = 20, active: Boolean): [User!]!", Selected(shown));
        Assert.True(shown.List.IsKeyboardFocusWithin, $"focus is on {TopLevel.GetTopLevel(shown.List)?.FocusManager?.GetFocusedElement()}");
        shown.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await PageAsync(shown, "Query.users");
        Assert.Equal(["Query.users", "Type", "[User!]!", "Arguments (3)", "filter: UserFilter", "first: Int = 20", "active: Boolean"], Rows(shown));
        // The keyboard stays in the list, on the new page's first row, so Down and Enter go on from there.
        await WaitUntilAsync(() => shown.List.IsKeyboardFocusWithin, because: "the keyboard to stay in the list");

        // Its type's link, in the signature, goes on.
        ClickSpan(shown, "[User!]!", "User");
        await PageAsync(shown, "User");

        // Alt+Left and Alt+Right, from the query too.
        shown.Editor.TextArea.Focus();
        shown.Window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await PageAsync(shown, "Query.users");
        shown.Window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await PageAsync(shown, "Query");
        shown.Window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        await PageAsync(shown, "Query.users");
        Assert.Equal("Back to Query", shown.Docs.BackHint);
        Assert.Equal("Forward to User", shown.Docs.ForwardHint);

        // The buttons, and the mouse's own back button.
        Click(shown, shown.View.Named<Button>("DocsForwardButton"));
        await PageAsync(shown, "User");
        Assert.False(shown.Docs.CanGoForward);
        Click(shown, shown.View.Named<Button>("DocsBackButton"));
        await PageAsync(shown, "Query.users");
        var list = shown.List.TranslatePoint(new Point(20, 20), shown.Window)!.Value;
        shown.Window.MouseDown(list, MouseButton.XButton1);
        shown.Window.MouseUp(list, MouseButton.XButton1);
        await PageAsync(shown, "Query");

        // The title goes back to the schema's roots.
        Click(shown, shown.View.Named<Button>("DocsTitle"));
        await PageAsync(shown, "Schema");
    }

    [AvaloniaFact]
    public async Task F1_and_Ctrl_click_in_the_query_open_the_pane_at_the_name_there_with_its_row_picked_out()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        var editor = shown.Editor;
        editor.TextArea.Focus();

        // F1 on a field.
        editor.CaretOffset = Query.IndexOf("users(", StringComparison.Ordinal) + 2;
        shown.Window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        await PageAsync(shown, "Query.users");
        Assert.True(shown.Docs.IsOpen);
        Assert.Null(Selected(shown));
        // The keyboard stays in the query, as GraphiQL leaves it.
        Assert.True(editor.TextArea.IsFocused);

        // On an argument: the field's page, at the argument.
        editor.CaretOffset = Query.IndexOf("first: 2", StringComparison.Ordinal);
        shown.Window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        await AtAsync(shown, GraphQLDocsLocation.Field("Query", "users", "first"));
        await WaitUntilAsync(() => Selected(shown) == "first: Int = 20", because: "the argument's row");

        // Ctrl+click on an enum value: its enum's page, at the value; the click doesn't move the caret.
        var caret = editor.CaretOffset;
        ClickQuery(shown, Query.IndexOf("ADMIN", StringComparison.Ordinal) + 2, RawInputModifiers.Control);
        await AtAsync(shown, GraphQLDocsLocation.Type("Role", "ADMIN"));
        await WaitUntilAsync(() => Selected(shown) == "ADMIN", because: "the value's row");
        Assert.Equal(caret, editor.CaretOffset);

        // Ctrl+click on a variable's type, and on a deprecated field.
        ClickQuery(shown, Query.IndexOf("Role)", StringComparison.Ordinal) + 1, RawInputModifiers.Control);
        await AtAsync(shown, GraphQLDocsLocation.Type("Role"));
        ClickQuery(shown, Query.IndexOf("username", StringComparison.Ordinal) + 1, RawInputModifiers.Control);
        await PageAsync(shown, "User.username");
        Assert.Equal(["User.username", "Deprecated: Use name.", "Type", "String", "Arguments (0)", "None."], Rows(shown));

        // On nothing the schema documents, the pane stays where it was and says why.
        editor.CaretOffset = Query.IndexOf("{ id", StringComparison.Ordinal);
        shown.Window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        await WaitUntilAsync(() => shown.Docs.HasNote, because: "the note");
        Assert.Equal("User.username", shown.Docs.Title);
        Assert.StartsWith("There's nothing under the caret the schema documents", shown.Docs.Note, StringComparison.Ordinal);

        // Back goes through every place F1 and Ctrl+click went.
        shown.Docs.BackCommand.Execute(null);
        await AtAsync(shown, GraphQLDocsLocation.Type("Role"));
        Assert.Null(shown.Docs.Note);
    }

    [AvaloniaFact]
    public async Task Of_two_quick_F1s_the_later_wins_however_their_lookups_finish()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        var longQuery = Query + "\n" + string.Join("\n", Enumerable.Range(0, 20_000).Select(i => $"# padding {i}"));
        shown.Tab.GraphQLQuery.Text = longQuery;

        // Each looks up its name on the thread pool; the earlier may well finish last.
        for (var round = 0; round < 20; round++)
        {
            var first = shown.Tab.ShowDocsAtAsync(longQuery.IndexOf("ADMIN", StringComparison.Ordinal));
            var second = shown.Tab.ShowDocsAtAsync(longQuery.IndexOf("username", StringComparison.Ordinal));
            await Task.WhenAll(first, second);
            Assert.Equal(GraphQLDocsLocation.Field("User", "username"), shown.Docs.Location);
            shown.Docs.HomeCommand.Execute(null);
        }
    }

    [AvaloniaFact]
    public async Task F1_without_a_schema_opens_the_pane_offering_Fetch_schema()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint, fetch: false);
        shown.Editor.TextArea.Focus();
        shown.Editor.CaretOffset = Query.IndexOf("users", StringComparison.Ordinal);
        shown.Window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        await WaitUntilAsync(() => shown.Docs.IsOpen, because: "the pane");
        Settle(shown.Window);
        Assert.True(shown.View.Named<Button>("DocsFetchSchemaButton").IsEffectivelyVisible);
        Assert.Equal(0, endpoint.Count);
    }

    [AvaloniaFact]
    public async Task Search_lists_matches_by_type_as_typed_and_Back_returns_to_the_results()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        shown.Docs.IsOpen = true;
        await PageAsync(shown, "Schema");

        var search = shown.View.Named<TextBox>("DocsSearchBox");
        search.Focus();
        shown.Window.KeyTextInput("us");
        await WaitUntilAsync(() => !shown.Docs.IsBuilding && Rows(shown).Contains("User type"), because: "the search for us");
        shown.Window.KeyTextInput("er");
        await WaitUntilAsync(() => !shown.Docs.IsBuilding && Rows(shown).Length == 10, because: "the search for user");
        Assert.Equal(["User type", "username", "UserFilter input", "CreateUserInput input", "Mutation type", "createUser", "deleteUser", "Query type", "user", "users"], Rows(shown));

        // Down goes from the search box into the results, and Enter follows one.
        shown.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Settle(shown.Window);
        Assert.Equal("User type", Selected(shown));
        Assert.True(shown.List.IsKeyboardFocusWithin);
        shown.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Settle(shown.Window);
        Assert.Equal("username", Selected(shown));
        shown.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await PageAsync(shown, "User.username");
        shown.Docs.BackCommand.Execute(null);
        await PageAsync(shown, "Search");

        ClickSpan(shown, "createUser", "createUser");
        await PageAsync(shown, "Mutation.createUser");
        Assert.Equal("", search.Text);

        shown.Docs.BackCommand.Execute(null);
        await PageAsync(shown, "Search");
        Assert.Equal("user", search.Text);
        Assert.Contains("createUser", Rows(shown));
    }

    [AvaloniaFact]
    public async Task Deprecated_fields_and_values_are_struck_through_with_their_reason()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        shown.Docs.ShowAt(GraphQLDocsLocation.Type("Role"));
        await PageAsync(shown, "Role");

        var guest = shown.List.GetVisualDescendants().OfType<GraphQLDocsRowView>().Single(v => v.Row?.Text == "GUEST");
        Assert.Equal(Avalonia.Media.TextDecorationLocation.Strikethrough, ((Run)guest.Inlines![0]).TextDecorations![0].Location);
        Assert.Contains(shown.List.GetVisualDescendants().OfType<GraphQLDocsRowView>(), v => v.Row?.Text == "Deprecated: No longer used.");
        var viewer = shown.List.GetVisualDescendants().OfType<GraphQLDocsRowView>().Single(v => v.Row?.Text == "VIEWER");
        Assert.Null(((Run)viewer.Inlines![0]).TextDecorations);
    }

    [AvaloniaFact]
    public async Task A_web_link_in_a_description_opens_in_the_browser_only_when_clicked()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { Answer = LargeSchema.Introspection(40) };
        var browser = new RecordingBrowser();
        await using var shown = await ShowAsync(endpoint, services: Services() with { WebBrowser = browser });
        shown.Docs.ShowAt(GraphQLDocsLocation.Type("Repository0"));
        await PageAsync(shown, "Repository0");
        var description = "A Repository0, number 0.\n\nIts fields are generated; see the guide.";
        Assert.Contains(description, Rows(shown));
        Assert.Empty(browser.Opened);

        ClickSpan(shown, description, "the guide");
        await WaitUntilAsync(() => browser.Opened.Count == 1, because: "the link to open");
        Assert.Equal("https://docs.example.test/types/0", browser.Opened[0].OriginalString);
        // Clicking the description's plain text opens nothing.
        ClickSpan(shown, description, "A Repository0, number 0.\n\nIts fields are ");
        Assert.Single(browser.Opened);
        // Nor does anything that isn't a web address, however it gets here.
        await shown.Docs.OpenLinkAsync("javascript:alert(1)");
        await shown.Docs.OpenLinkAsync("file:///etc/passwd");
        Assert.Single(browser.Opened);
        // Following a link isn't sending anything: the endpoint was asked once, for the schema.
        Assert.Equal(1, endpoint.Count);
    }

    [AvaloniaFact]
    public async Task A_thousand_type_schemas_page_builds_only_the_rows_on_screen()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { Answer = LargeSchema.Introspection(1_000) };
        await using var shown = await ShowAsync(endpoint);
        shown.Docs.IsOpen = true;
        await PageAsync(shown, "Schema");

        Assert.True(shown.Docs.Rows.Count > 1_000);
        var realised = shown.List.GetRealizedContainers().Count();
        Assert.InRange(realised, 1, 100);

        // A type far down the list, by search, then by Back to the roots, scrolled to the end.
        shown.Docs.SearchText = "Workflow49";
        await PageAsync(shown, "Search");
        Assert.Equal("Workflow49 type", Rows(shown)[0]);
        shown.Docs.SearchText = "";
        await PageAsync(shown, "Schema");
        shown.List.ScrollIntoView(shown.Docs.Rows.Count - 1);
        Settle(shown.Window);
        Assert.InRange(shown.List.GetRealizedContainers().Count(), 1, 100);
    }

    [AvaloniaFact]
    public async Task A_page_the_schema_no_longer_has_says_so_after_the_schema_changes()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint);
        shown.Docs.ShowAt(GraphQLDocsLocation.Field("User", "posts"));
        await PageAsync(shown, "User.posts");

        endpoint.Answer = LargeSchema.Introspection(40);
        await shown.Tab.FetchSchemaCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => Rows(shown) is [_, var note, ..] && note.StartsWith("The schema has no field", StringComparison.Ordinal), because: "the page to say it's gone");
        Assert.Equal("User.posts", shown.Docs.Title);
        ClickSpan(shown, "Schema", "Schema");
        await PageAsync(shown, "Schema");
        Assert.Contains("subscription: Subscription", Rows(shown));
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task The_pane_draws_in_each_theme(string name)
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var shown = await ShowAsync(endpoint, theme: name == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        shown.Docs.ShowAt(GraphQLDocsLocation.Type("User", "posts"));
        await PageAsync(shown, "User");
        await WaitUntilAsync(() => Selected(shown) == "posts(first: Int = 10, after: String): [Post!]!", because: "the field's row");

        var posts = shown.List.GetVisualDescendants().OfType<GraphQLDocsRowView>().Single(v => v.Row?.Text.StartsWith("posts(", StringComparison.Ordinal) == true);
        var link = posts.Inlines!.OfType<Run>().Single(r => r.Text == "Post");
        Assert.True(posts.TryFindResource("InuGraphQLType", posts.ActualThemeVariant, out var type));
        Assert.Equal(type, link.Foreground);
        Frames.Keep(shown.Window.CaptureRenderedFrame(), $"graphql-docs-{name.ToLowerInvariant()}");
    }

    private sealed class RecordingBrowser : IWebBrowser
    {
        public List<Uri> Opened { get; } = [];

        public Task OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.CompletedTask;
        }
    }
}
