using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.GraphQL;
using Inu.Testing;
using Microsoft.Data.Sqlite;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M33 in the window (decision 148): a fetched schema is still there after INU restarts, with when
/// it was fetched, until it's fetched again or forgotten. It's read only when a tab asks for it,
/// off the UI thread, and one that can't be read is forgotten with a note, never stopping the tab.
/// </summary>
public sealed class GraphQLKeptSchemaTests(ServerFixture fixture)
{
    private static async Task<MainWindowViewModel> StartedAsync(AppServices services)
    {
        var vm = new MainWindowViewModel(services with { CollectionPollInterval = TimeSpan.FromHours(1) });
        await vm.StartAsync();
        return vm;
    }

    /// <summary>A plain GraphQL tab (M30) sending to <paramref name="url"/>.</summary>
    private static RequestTabViewModel PlainTab(MainWindowViewModel vm, string url)
    {
        vm.NewGraphQLTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.Url = url;
        return tab;
    }

    /// <summary>Waits for the store to hold a schema under <paramref name="key"/> that <paramref name="condition"/> takes: it's kept off the UI thread.</summary>
    private static async Task KeptAsync(AppServices services, GraphQLSchemaKey key, Func<GraphQLCachedSchema, bool> condition, string because)
    {
        var store = new GraphQLSchemaStore(services.History!);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while ((await store.GetAsync(key, Token)).Schema is not { } kept || !condition(kept))
        {
            Assert.True(clock.ElapsedMilliseconds < 10_000, $"Timed out waiting for {because}.");
            await Task.Delay(10, Token);
        }
    }

    private static Task<TimeSpan> SchemaShownAsync(RequestTabViewModel tab) =>
        WaitUntilAsync(() => tab.QuerySchema is not null, because: $"the kept schema; the tab says: {tab.SchemaStatus} {tab.SchemaMessage}");

    /// <summary>Every file under <paramref name="root"/>, by path, with its bytes.</summary>
    private static Dictionary<string, string> Files(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(File.ReadAllBytes(f)), StringComparer.Ordinal);

    [AvaloniaFact]
    public async Task A_collection_tabs_schema_fetched_before_a_restart_is_there_after_it_without_asking_and_the_collection_is_untouched()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        var services = Services();
        var root = await GraphQLTabTests.ShopAsync(endpoint);
        var types = 0;
        await using (var first = await GraphQLTabTests.StartedWithAsync(services, root))
        {
            var users = await GraphQLTabTests.OpenAsync(first, "Users");
            Assert.Equal("Fetch schema", users.FetchSchemaLabel);
            Assert.False(users.CanForgetSchema);
            await users.FetchSchemaCommand.ExecuteAsync(null);
            Assert.NotNull(users.QuerySchema);
            Assert.Null(users.SchemaMessage);
            types = users.QuerySchema.Types.Count();
            // Kept off the UI thread: wait for the row before closing.
            await KeptAsync(services, GraphQLSchemaKey.For(users.Url, root, "local"), k => true, "the schema to be kept");
        }

        var before = Files(root);
        await using var second = await GraphQLTabTests.StartedWithAsync(services, root);
        var again = await GraphQLTabTests.OpenAsync(second, "Users");
        await SchemaShownAsync(again);

        Assert.Equal(1, endpoint.Count);
        Assert.Equal(types, again.QuerySchema!.Types.Count());
        // M32's Docs pane documents the kept schema without a fetch.
        Assert.Same(again.QuerySchema, again.Docs.Schema);
        Assert.Matches(@"^Schema from http://127\.0\.0\.1:\d+/graphql/[0-9a-f]+, fetched just now \(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\): \d+ types\.$", again.SchemaStatus);
        Assert.Equal("Fetch schema again", again.FetchSchemaLabel);
        Assert.True(again.CanForgetSchema);
        Assert.Null(again.SchemaMessage);
        await WaitUntilAsync(() => again.QueryProblems.Count == 1, because: "the query checked against the kept schema");
        Assert.Equal("2:29 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?", again.QueryProblems.Single().ToString());

        // Another environment is another key, kept or not.
        again.SelectedEnvironment = again.Environments.Single(e => e.Name == "staging");
        Assert.Null(again.QuerySchema);
        await Task.Delay(100, Token);
        Assert.Null(again.QuerySchema);

        // Nothing was written into the collection's files, then or now.
        Assert.Equal(before, Files(root));
        Assert.DoesNotContain(before.Keys, p => p.Contains("schema", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task A_plain_tabs_schema_is_kept_by_its_url_and_says_how_long_ago_it_was_fetched()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 13, 9, 30, 0, TimeSpan.Zero)) { Zone = TimeZoneInfo.CreateCustomTimeZone("plus-nine", TimeSpan.FromHours(9), "plus-nine", "plus-nine") };
        var services = Services() with { Time = clock };
        await using (var first = await StartedAsync(services))
        {
            var tab = PlainTab(first, endpoint.Url);
            await tab.FetchSchemaCommand.ExecuteAsync(null);
            Assert.StartsWith($"Schema from {endpoint.Url}, fetched just now (2026-12-13 18:30:00): ", tab.SchemaStatus, StringComparison.Ordinal);
            await KeptAsync(services, GraphQLSchemaKey.Unscoped(endpoint.Url), k => true, "the schema to be kept");
        }

        clock.Advance(TimeSpan.FromDays(2) + TimeSpan.FromHours(3));
        await using var second = await StartedAsync(services);
        var other = PlainTab(second, endpoint.Url + "/v2");
        await Task.Delay(100, Token);
        Assert.Null(other.QuerySchema);
        Assert.StartsWith("No schema yet", other.SchemaStatus, StringComparison.Ordinal);

        // Typing the URL it was fetched with finds it.
        other.Url = endpoint.Url;
        await SchemaShownAsync(other);
        Assert.StartsWith($"Schema from {endpoint.Url}, fetched 2 days ago (2026-12-13 18:30:00): ", other.SchemaStatus, StringComparison.Ordinal);
        Assert.Equal(1, endpoint.Count);

        // Fetching again replaces it, here and in what's kept.
        await other.FetchSchemaCommand.ExecuteAsync(null);
        Assert.StartsWith($"Schema from {endpoint.Url}, fetched just now (2026-12-15 21:30:00): ", other.SchemaStatus, StringComparison.Ordinal);
        await KeptAsync(services, GraphQLSchemaKey.Unscoped(endpoint.Url), k => k.FetchedAt == clock.GetUtcNow(), "the new fetch to be kept");
        Assert.Equal(2, endpoint.Count);
    }

    [AvaloniaFact]
    public async Task Forget_schema_drops_it_for_every_tab_sending_there_and_after_a_restart_without_sending_anything()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        var services = Services();
        var root = await GraphQLTabTests.ShopAsync(endpoint);
        await using (var first = await GraphQLTabTests.StartedWithAsync(services, root))
        {
            var users = await GraphQLTabTests.OpenAsync(first, "Users");
            await users.FetchSchemaCommand.ExecuteAsync(null);
            var me = await GraphQLTabTests.OpenAsync(first, "Me");
            Assert.Same(users.QuerySchema, me.QuerySchema);
            var key = GraphQLSchemaKey.For(users.Url, root, "local");
            await KeptAsync(services, key, k => true, "the schema to be kept");

            await me.ForgetSchemaCommand.ExecuteAsync(null);

            Assert.Null(me.QuerySchema);
            Assert.Null(me.SchemaMessage);
            Assert.StartsWith("No schema yet", me.SchemaStatus, StringComparison.Ordinal);
            Assert.Equal("Fetch schema", me.FetchSchemaLabel);
            Assert.True(me.Docs.HasNoSchema);
            Assert.False(me.CanForgetSchema);
            first.SelectedTab = users;
            Assert.Null(users.QuerySchema);
            Assert.Null((await new GraphQLSchemaStore(services.History!).GetAsync(key, Token)).Schema);
            await WaitUntilAsync(() => users.QueryProblems.Count == 0, because: "the query checked for its syntax alone");
        }

        await using var second = await GraphQLTabTests.StartedWithAsync(services, root);
        var again = await GraphQLTabTests.OpenAsync(second, "Users");
        await Task.Delay(200, Token);
        Assert.Null(again.QuerySchema);
        Assert.Null(again.SchemaMessage);
        Assert.Equal(1, endpoint.Count);
    }

    [AvaloniaFact]
    public async Task A_kept_schema_that_cant_be_read_is_forgotten_with_a_note_and_the_tab_works_as_without_one()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var services = Services();
        var store = new GraphQLSchemaStore(services.History!);
        var key = GraphQLSchemaKey.Unscoped(endpoint.Url);
        var packed = GraphQLSchemaStore.Pack(new MemoryStream(GeneratedIntrospection.Answer(3)));
        var schema = GraphQLSchema.FromIntrospection(System.Text.Json.JsonDocument.Parse(GeneratedIntrospection.Answer(3)).RootElement).Schema!;
        Assert.Null(await store.SaveAsync(key, new GraphQLCachedSchema(schema, endpoint.Url, DateTimeOffset.UtcNow), packed, Token));
        await using (var connection = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var cut = connection.CreateCommand();
            cut.CommandText = "UPDATE graphql_schemas SET answer = substr(answer, 1, 40)";
            await cut.ExecuteNonQueryAsync(Token);
        }

        await using var vm = await StartedAsync(services);
        var tab = PlainTab(vm, endpoint.Url);
        await WaitUntilAsync(() => tab.SchemaMessage is not null, because: "the note");

        Assert.Equal("The schema INU kept for this endpoint couldn't be read, because it's damaged or cut short, so INU forgot it. Fetch schema asks for it again.", tab.SchemaMessage);
        Assert.Null(tab.QuerySchema);
        Assert.StartsWith("No schema yet", tab.SchemaStatus, StringComparison.Ordinal);
        Assert.Null((await store.GetAsync(key, Token)).Schema);
        tab.GraphQLQuery.Text = "{ me { id } ";
        await WaitUntilAsync(() => tab.QueryProblems.Count == 1, because: "the syntax still checked");

        // Fetch schema asks again, and clears the note.
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Assert.NotNull(tab.QuerySchema);
        Assert.Null(tab.SchemaMessage);
        Assert.Equal(1, endpoint.Count);
    }

    /// <summary>Counts what the window asks of the store; can refuse to keep anything.</summary>
    private sealed class CountingStore(IGraphQLSchemaStore inner) : IGraphQLSchemaStore
    {
        public ConcurrentQueue<string> Calls { get; } = new();

        public string? SaveFailure { get; init; }

        /// <summary>Held saves wait for this before writing.</summary>
        public TaskCompletionSource? HoldSaves { get; init; }

        public Task<GraphQLStoredSchemaRead> GetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
        {
            Calls.Enqueue("get " + key.Endpoint);
            return inner.GetAsync(key, cancellationToken);
        }

        public Task<string?> SaveAsync(GraphQLSchemaKey key, GraphQLCachedSchema schema, ReadOnlyMemory<byte> packedAnswer, CancellationToken cancellationToken)
        {
            Calls.Enqueue("save " + key.Endpoint);
            return SaveFailure is { } failure ? Task.FromResult<string?>(failure) : HeldAsync();

            async Task<string?> HeldAsync()
            {
                if (HoldSaves is { } hold)
                {
                    await hold.Task;
                }

                return await inner.SaveAsync(key, schema, packedAnswer, cancellationToken);
            }
        }

        public Task<string?> ForgetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
        {
            Calls.Enqueue("forget " + key.Endpoint);
            return inner.ForgetAsync(key, cancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task Starting_INU_reads_no_schema_and_a_tab_reads_only_its_own_when_it_shows_GraphQL()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server) { RequiredAuthorization = "Bearer right" };
        var services = Services();
        var root = await GraphQLTabTests.ShopAsync(endpoint);
        await using (var first = await GraphQLTabTests.StartedWithAsync(services, root))
        {
            var users = await GraphQLTabTests.OpenAsync(first, "Users");
            await users.FetchSchemaCommand.ExecuteAsync(null);
            await KeptAsync(services, GraphQLSchemaKey.For(users.Url, root, "local"), k => true, "the schema to be kept");
        }

        var store = new CountingStore(new GraphQLSchemaStore(services.History!));
        await using var vm = await StartedAsync(services with { GraphQLSchemas = store });
        await vm.Collections.OpenAsync(root);
        vm.NewTabCommand.Execute(null);
        vm.SelectedTab!.Url = endpoint.Url;
        await Task.Delay(200, Token);
        Assert.Empty(store.Calls);

        foreach (var folder in vm.Collections.Rows.Where(r => r.Kind == CollectionRowKind.Folder).ToList())
        {
            vm.Collections.SetExpanded(folder, true);
        }

        var tab = await GraphQLTabTests.OpenAsync(vm, "Users");
        if (tab.SelectedEnvironment?.Name != "local")
        {
            tab.SelectedEnvironment = tab.Environments.Single(e => e.Name == "local");
        }

        await SchemaShownAsync(tab);
        Assert.Contains("get {{baseUrl}}/" + endpoint.Path[(endpoint.Path.LastIndexOf('/') + 1)..], store.Calls);
        Assert.All(store.Calls, c => Assert.StartsWith("get ", c, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Closing_INU_waits_for_a_fetched_schema_to_be_kept()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var services = Services();
        var store = new CountingStore(new GraphQLSchemaStore(services.History!)) { HoldSaves = new TaskCompletionSource() };
        var vm = await StartedAsync(services with { GraphQLSchemas = store });
        var tab = PlainTab(vm, endpoint.Url);
        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Assert.NotNull(tab.QuerySchema);

        var closing = vm.DisposeAsync().AsTask();
        await Task.Delay(200, Token);
        Assert.False(closing.IsCompleted);
        store.HoldSaves.SetResult();
        await closing;

        Assert.NotNull((await new GraphQLSchemaStore(services.History!).GetAsync(GraphQLSchemaKey.Unscoped(endpoint.Url), Token)).Schema);
    }

    [AvaloniaFact]
    public async Task A_note_about_one_endpoints_schema_goes_when_the_tab_sends_elsewhere()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var services = Services();
        var store = new GraphQLSchemaStore(services.History!);
        var packed = GraphQLSchemaStore.Pack(new MemoryStream(GeneratedIntrospection.Answer(3)), Token);
        using var json = System.Text.Json.JsonDocument.Parse(GeneratedIntrospection.Answer(3));
        var schema = GraphQLSchema.FromIntrospection(json.RootElement).Schema!;
        Assert.Null(await store.SaveAsync(GraphQLSchemaKey.Unscoped(endpoint.Url), new GraphQLCachedSchema(schema, endpoint.Url, DateTimeOffset.UtcNow), packed, Token));
        Assert.Null(await store.SaveAsync(GraphQLSchemaKey.Unscoped(endpoint.Url + "/v2"), new GraphQLCachedSchema(schema, endpoint.Url + "/v2", DateTimeOffset.UtcNow), packed, Token));
        await using (var connection = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var cut = connection.CreateCommand();
            cut.CommandText = "UPDATE graphql_schemas SET answer = x'00' WHERE endpoint = $e";
            cut.Parameters.AddWithValue("$e", endpoint.Url);
            await cut.ExecuteNonQueryAsync(Token);
        }

        await using var vm = await StartedAsync(services);
        var tab = PlainTab(vm, endpoint.Url);
        await WaitUntilAsync(() => tab.SchemaMessage is not null, because: "the note");
        Assert.StartsWith("The schema INU kept for this endpoint couldn't be read", tab.SchemaMessage, StringComparison.Ordinal);

        tab.Url = endpoint.Url + "/v2";
        Assert.Null(tab.SchemaMessage);
        await SchemaShownAsync(tab);
        Assert.Null(tab.SchemaMessage);
    }

    [AvaloniaFact]
    public async Task A_schema_that_cant_be_kept_is_still_used_and_the_tab_says_it_wont_outlast_INU()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        var services = Services();
        const string Failure = "INU couldn't keep the schema in '/nowhere/history.db', so it isn't kept after INU closes: the disk is full.";
        var store = new CountingStore(new GraphQLSchemaStore(services.History!)) { SaveFailure = Failure };
        await using var vm = await StartedAsync(services with { GraphQLSchemas = store });
        var tab = PlainTab(vm, endpoint.Url);

        await tab.FetchSchemaCommand.ExecuteAsync(null);

        Assert.NotNull(tab.QuerySchema);
        await WaitUntilAsync(() => tab.SchemaMessage is not null, because: "the note that it isn't kept");
        Assert.Equal(Failure, tab.SchemaMessage);
        Assert.NotNull(tab.QuerySchema);
    }

    [AvaloniaFact]
    public async Task Forget_schema_sits_beside_Fetch_schema_again_once_there_is_a_schema()
    {
        var endpoint = new GraphQLFixtureServer(fixture.Server);
        await using var vm = await StartedAsync(Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var tab = PlainTab(vm, endpoint.Url);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var view = window.GetVisualDescendants().OfType<RequestTabView>().Single(v => ReferenceEquals(v.DataContext, tab));
        view.Named<TabItem>("BodyTab").IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var fetch = view.Named<Button>("FetchSchemaButton");
        var forget = view.Named<Button>("ForgetSchemaButton");
        Assert.Equal("Fetch schema", fetch.Content);
        Assert.False(forget.IsVisible);

        await tab.FetchSchemaCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal("Fetch schema again", fetch.Content);
        Assert.True(forget.IsEffectivelyVisible);

        forget.Command!.Execute(null);
        await WaitUntilAsync(() => tab.QuerySchema is null, because: "the schema to be forgotten");
        Dispatcher.UIThread.RunJobs();
        Assert.False(forget.IsVisible);
        Assert.Equal("Fetch schema", fetch.Content);
        window.Close();
    }
}
