using System.Collections.Concurrent;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Testing;
using Microsoft.Data.Sqlite;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M33 (decision 148): a fetched schema is kept in the history database by the URL as written and
/// the environment, read back exactly as it was fetched, until it is fetched again or forgotten.
/// One that can't be read is forgotten with a note, never an exception, and a size cap drops the
/// oldest first.
/// </summary>
public sealed class GraphQLSchemaStoreTests
{
    private static readonly GraphQLSchemaKey Local = GraphQLSchemaKey.For("{{baseUrl}}/graphql", "/collections/shop", "local");
    private static readonly GraphQLSchemaKey Staging = GraphQLSchemaKey.For("{{baseUrl}}/graphql", "/collections/shop", "staging");
    private static readonly GraphQLSchemaKey Plain = GraphQLSchemaKey.Unscoped("http://127.0.0.1:4000/graphql");

    private static readonly DateTimeOffset FetchedAt = new(2026, 12, 13, 9, 30, 15, 250, TimeSpan.Zero);

    private static HistoryStoreOptions Options(string? directory = null) => new() { Directory = directory ?? NewDirectory() };

    /// <summary>A generated schema's answer, packed as a fetch packs it, and the schema read from it.</summary>
    private static (GraphQLCachedSchema Cached, byte[] Packed) Answer(int types = 5, string shownUrl = "http://127.0.0.1:4000/graphql", DateTimeOffset? at = null)
    {
        var packed = GraphQLSchemaStore.Pack(new MemoryStream(GeneratedIntrospection.Answer(types)));
        var schema = GraphQLSchemaStore.Unpack(packed).Schema!;
        return (new GraphQLCachedSchema(schema, shownUrl, at ?? FetchedAt), packed);
    }

    private static async Task ExecuteAsync(GraphQLSchemaStore store, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<long> RowsAsync(GraphQLSchemaStore store)
    {
        await using var connection = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM graphql_schemas";
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    [Fact]
    public async Task A_kept_schema_is_read_back_by_a_later_run_with_where_and_when_it_was_fetched()
    {
        var options = Options();
        var (cached, packed) = Answer(types: 40);
        Assert.Null(await new GraphQLSchemaStore(options).SaveAsync(Local, cached, packed, Token));

        // A later run: a new store over the same database.
        var read = await new GraphQLSchemaStore(options).GetAsync(Local, Token);

        Assert.Null(read.Note);
        var kept = read.Schema!;
        Assert.Equal(("http://127.0.0.1:4000/graphql", FetchedAt), (kept.Endpoint, kept.FetchedAt));
        Assert.Equal(cached.Schema.Types.Select(t => t.Name), kept.Schema.Types.Select(t => t.Name));
        var type = kept.Schema.Type(GeneratedIntrospection.Name(7))!;
        static IEnumerable<string> Shape(GraphQLNamedType t) =>
            t.Fields.Select(f => $"{f.Name}({string.Join(", ", f.Arguments.Select(a => $"{a.Name}: {a.Type} = {a.DefaultValue}"))}): {f.Type} {f.Description} {f.IsDeprecated} {f.DeprecationReason}");
        Assert.Equal(Shape(cached.Schema.Type(GeneratedIntrospection.Name(7))!), Shape(type));
        Assert.Contains("field2(first: Int = 10): String Field 2 of Generated7. False ", Shape(type));
        Assert.Equal("Generated type 7, with **12** fields and a link to the next.", type.Description);
        Assert.Equal("Use `id`.", type.Field("field11")!.DeprecationReason);
    }

    [Fact]
    public async Task Schemas_are_kept_by_endpoint_and_environment_and_fetching_again_replaces_one()
    {
        var store = new GraphQLSchemaStore(Options());
        var (first, firstPacked) = Answer(types: 3);
        var (second, secondPacked) = Answer(types: 6, at: FetchedAt.AddDays(1));
        Assert.Null(await store.SaveAsync(Local, first, firstPacked, Token));
        Assert.Null(await store.SaveAsync(Plain, first, firstPacked, Token));

        Assert.Null((await store.GetAsync(Staging, Token)).Schema);
        Assert.Null((await store.GetAsync(GraphQLSchemaKey.For("{{baseUrl}}/graphql", "/collections/other", "local"), Token)).Schema);
        Assert.Null((await store.GetAsync(GraphQLSchemaKey.For("{{baseUrl}}/v2/graphql", "/collections/shop", "local"), Token)).Schema);
        // A plain tab's key never meets a collection's, even for the same text.
        Assert.Null((await store.GetAsync(GraphQLSchemaKey.Unscoped("{{baseUrl}}/graphql"), Token)).Schema);

        Assert.Null(await store.SaveAsync(Local, second, secondPacked, Token));
        var again = (await store.GetAsync(Local, Token)).Schema!;
        Assert.Equal(FetchedAt.AddDays(1), again.FetchedAt);
        Assert.Equal(6 + 5, again.Schema.Types.Count());
        Assert.Equal(FetchedAt, (await store.GetAsync(Plain, Token)).Schema!.FetchedAt);
        Assert.Equal(2, await RowsAsync(store));
    }

    [Fact]
    public async Task Forgetting_drops_only_that_schema_and_with_nothing_kept_nothing_is_made()
    {
        var directory = NewDirectory();
        var store = new GraphQLSchemaStore(Options(directory));

        // No database yet: reading and forgetting make nothing.
        Assert.Equal(new GraphQLStoredSchemaRead(null, null), await store.GetAsync(Local, Token));
        Assert.Null(await store.ForgetAsync(Local, Token));
        Assert.False(Directory.Exists(directory));

        // A database with history and no schemas yet: still nothing, and no table made.
        await Store(directory).SaveAsync(Record());
        Assert.Equal(new GraphQLStoredSchemaRead(null, null), await store.GetAsync(Local, Token));
        Assert.Null(await store.ForgetAsync(Local, Token));

        var (cached, packed) = Answer();
        Assert.Null(await store.SaveAsync(Local, cached, packed, Token));
        Assert.Null(await store.SaveAsync(Staging, cached, packed, Token));
        Assert.Null(await store.ForgetAsync(Local, Token));
        Assert.Null(await store.ForgetAsync(Local, Token));

        Assert.Equal(new GraphQLStoredSchemaRead(null, null), await new GraphQLSchemaStore(Options(directory)).GetAsync(Local, Token));
        Assert.NotNull((await store.GetAsync(Staging, Token)).Schema);
        // History is untouched.
        Assert.Single(await Store(directory).ListAsync());
    }

    public static TheoryData<string, string> Unreadable => new()
    {
        { "newer", "because it was kept by a newer version of INU" },
        { "garbage", "because it's damaged or cut short" },
        { "truncated", "because it's damaged or cut short" },
        { "not-a-schema", "because it isn't a schema INU can read" },
        { "text-answer", "because it's damaged" },
        { "empty-answer", "because it's damaged or cut short" },
        { "time-out-of-range", "because it's damaged" },
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task A_kept_schema_that_cant_be_read_is_forgotten_with_a_note_never_an_exception(string damage, string because)
    {
        var store = new GraphQLSchemaStore(Options());
        var (cached, packed) = Answer();
        Assert.Null(await store.SaveAsync(Local, cached, packed, Token));
        Assert.Null(await store.SaveAsync(Staging, cached, packed, Token));
        var key = new[] { ("$e", (object)Local.Endpoint), ("$v", Local.Environment) };
        const string Where = " WHERE endpoint = $e AND environment = $v";
        switch (damage)
        {
            case "newer":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET format = 2" + Where, key);
                break;
            case "garbage":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = randomblob(4096)" + Where, key);
                break;
            case "truncated":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = $a" + Where, [.. key, ("$a", packed[..(packed.Length / 2)])]);
                break;
            case "not-a-schema":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = $a" + Where, [.. key, ("$a", GraphQLSchemaStore.Pack(new MemoryStream("""{"errors":[{"message":"no"}]}"""u8.ToArray()), Token))]);
                break;
            case "text-answer":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = 'hello'" + Where, key);
                break;
            case "empty-answer":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = x''" + Where, key);
                break;
            case "time-out-of-range":
                await ExecuteAsync(store, "UPDATE graphql_schemas SET fetched_at_ms = 9223372036854775807" + Where, key);
                break;
        }

        var read = await new GraphQLSchemaStore(Options(Path.GetDirectoryName(store.DatabasePath))).GetAsync(Local, Token);

        Assert.Null(read.Schema);
        Assert.Equal($"The schema INU kept for this endpoint couldn't be read, {because}, so INU forgot it. Fetch schema asks for it again.", read.Note);
        // Forgotten: asked again, there's nothing and nothing to say; the other key is untouched.
        Assert.Equal(new GraphQLStoredSchemaRead(null, null), await store.GetAsync(Local, Token));
        Assert.Equal(1, await RowsAsync(store));
        Assert.NotNull((await store.GetAsync(Staging, Token)).Schema);
    }

    [Fact]
    public async Task Over_the_size_cap_the_oldest_fetched_are_dropped_first_never_the_one_just_kept()
    {
        var (cached, packed) = Answer(types: 30);
        var store = new GraphQLSchemaStore(Options(), maxStoredBytes: packed.Length * 3);
        var keys = Enumerable.Range(0, 4).Select(i => GraphQLSchemaKey.Unscoped($"http://127.0.0.1:4000/{i}")).ToList();

        // Fetched out of the order they're saved in: the oldest fetch goes first, not the first save.
        Assert.Null(await store.SaveAsync(keys[0], cached with { FetchedAt = FetchedAt.AddHours(2) }, packed, Token));
        Assert.Null(await store.SaveAsync(keys[1], cached with { FetchedAt = FetchedAt }, packed, Token));
        Assert.Null(await store.SaveAsync(keys[2], cached with { FetchedAt = FetchedAt.AddHours(1) }, packed, Token));
        Assert.Equal(3, await RowsAsync(store));

        Assert.Null(await store.SaveAsync(keys[3], cached with { FetchedAt = FetchedAt.AddHours(3) }, packed, Token));
        Assert.Equal(3, await RowsAsync(store));
        Assert.Null((await store.GetAsync(keys[1], Token)).Schema);
        foreach (var key in new[] { keys[0], keys[2], keys[3] })
        {
            Assert.NotNull((await store.GetAsync(key, Token)).Schema);
        }

        // A schema kept with a clock set back is still the one just kept, so it stays.
        Assert.Null(await store.SaveAsync(keys[1], cached with { FetchedAt = FetchedAt.AddYears(-1) }, packed, Token));
        Assert.NotNull((await store.GetAsync(keys[1], Token)).Schema);
        Assert.Null((await store.GetAsync(keys[2], Token)).Schema);
        Assert.Equal(3, await RowsAsync(store));
    }

    [Fact]
    public async Task Recovering_a_damaged_row_never_drops_a_schema_kept_under_its_key_since_it_was_read()
    {
        var store = new GraphQLSchemaStore(Options());
        var (cached, packed) = Answer();
        Assert.Null(await store.SaveAsync(Local, cached, packed, Token));
        await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = randomblob(64)");

        // The damaged row is read; then, before it's dropped, a fetch keeps a good one under the same key.
        var (damaged, note) = await store.ReadRowAsync(Local, Token);
        Assert.Null(note);
        var fresh = cached with { FetchedAt = FetchedAt.AddMinutes(5) };
        Assert.Null(await store.SaveAsync(Local, fresh, packed, Token));
        Assert.Null(await store.ForgetIfUnchangedAsync(damaged!, Token));

        Assert.Equal(FetchedAt.AddMinutes(5), (await store.GetAsync(Local, Token)).Schema!.FetchedAt);

        // Unchanged, it goes.
        await ExecuteAsync(store, "UPDATE graphql_schemas SET answer = randomblob(64)");
        var (again, _) = await store.ReadRowAsync(Local, Token);
        Assert.Null(await store.ForgetIfUnchangedAsync(again!, Token));
        Assert.Equal(0, await RowsAsync(store));
    }

    [Fact]
    public async Task A_replacement_too_large_to_keep_drops_the_one_kept_before_it()
    {
        var (small, smallPacked) = Answer(types: 2);
        var (large, largePacked) = Answer(types: 400);
        var store = new GraphQLSchemaStore(Options(), maxStoredBytes: largePacked.Length - 1);
        Assert.Null(await store.SaveAsync(Local, small, smallPacked, Token));
        Assert.Null(await store.SaveAsync(Staging, small, smallPacked, Token));

        var refused = await store.SaveAsync(Local, large, largePacked, Token);

        Assert.StartsWith("INU keeps schemas up to ", refused, StringComparison.Ordinal);
        // After a restart the tab mustn't find the older schema it had replaced.
        Assert.Equal(new GraphQLStoredSchemaRead(null, null), await store.GetAsync(Local, Token));
        Assert.NotNull((await store.GetAsync(Staging, Token)).Schema);
    }

    [Fact]
    public async Task Once_one_schema_is_dropped_for_the_cap_every_older_one_is_too()
    {
        // Newest to oldest, 6,000, 5,000, and 1,000 bytes against a 10,000-byte cap: the 1,000-byte
        // one would fit once the 5,000 went, but it's older, so it goes as well.
        var (cached, _) = Answer();
        var store = new GraphQLSchemaStore(Options(), maxStoredBytes: 10_000);
        var oldest = GraphQLSchemaKey.Unscoped("http://127.0.0.1:4000/oldest");
        var middle = GraphQLSchemaKey.Unscoped("http://127.0.0.1:4000/middle");
        var newest = GraphQLSchemaKey.Unscoped("http://127.0.0.1:4000/newest");
        Assert.Null(await store.SaveAsync(oldest, cached with { FetchedAt = FetchedAt }, new byte[1_000], Token));
        Assert.Null(await store.SaveAsync(middle, cached with { FetchedAt = FetchedAt.AddHours(1) }, new byte[5_000], Token));
        Assert.Equal(2, await RowsAsync(store));

        Assert.Null(await store.SaveAsync(newest, cached with { FetchedAt = FetchedAt.AddHours(2) }, new byte[6_000], Token));

        Assert.Equal(1, await RowsAsync(store));
        var (kept, _) = await store.ReadRowAsync(newest, Token);
        Assert.NotNull(kept);
    }

    [Fact]
    public async Task A_schema_larger_than_the_cap_alone_isnt_kept_says_so_and_drops_nothing()
    {
        var (small, smallPacked) = Answer(types: 2);
        var (large, largePacked) = Answer(types: 400);
        var store = new GraphQLSchemaStore(Options(), maxStoredBytes: largePacked.Length - 1);
        Assert.Null(await store.SaveAsync(Local, small, smallPacked, Token));

        var refused = await store.SaveAsync(Staging, large, largePacked, Token);

        Assert.NotNull(refused);
        Assert.Matches(@"^INU keeps schemas up to [\d.]+ KB in all, and this one is [\d.]+ KB packed, so it isn't kept after INU closes\. Fetch schema asks for it again then\.$", refused);
        Assert.NotNull((await store.GetAsync(Local, Token)).Schema);
        Assert.Null((await store.GetAsync(Staging, Token)).Schema);
    }

    [Fact]
    public async Task A_schema_the_GitHub_public_schemas_size_packs_about_tenfold_and_reads_back_whole()
    {
        var answer = GeneratedIntrospection.Answer(1_000);
        var packed = GraphQLSchemaStore.Pack(new MemoryStream(answer), Token);
        var schema = GraphQLSchemaStore.Unpack(packed).Schema!;
        var store = new GraphQLSchemaStore(Options());

        Assert.Null(await store.SaveAsync(Plain, new GraphQLCachedSchema(schema, Plain.Endpoint, FetchedAt), packed, Token));
        var read = (await store.GetAsync(Plain, Token)).Schema!;

        Assert.Equal(1_000 + 5, read.Schema.Types.Count());
        Assert.True(packed.Length * 8 < answer.Length, $"{answer.Length} bytes packed to {packed.Length}");
        Assert.True(GraphQLSchemaStore.DefaultMaxStoredBytes > packed.Length * 20, "the default cap holds twenty of them");
    }

    [Fact]
    public async Task An_unwritable_directory_or_a_database_that_isnt_one_is_a_message_not_an_exception()
    {
        var file = Path.Combine(NewDirectory(), "not-a-directory");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "", Token);
        var (cached, packed) = Answer();

        var saved = await new GraphQLSchemaStore(Options(file)).SaveAsync(Local, cached, packed, Token);
        Assert.StartsWith("INU couldn't keep the schema in ", saved, StringComparison.Ordinal);
        Assert.Contains(", so it isn't kept after INU closes: ", saved, StringComparison.Ordinal);

        var directory = Directory.CreateDirectory(NewDirectory()).FullName;
        var store = new GraphQLSchemaStore(Options(directory));
        await File.WriteAllTextAsync(store.DatabasePath, new string('x', 4096), Token);
        var read = await store.GetAsync(Local, Token);
        Assert.Null(read.Schema);
        Assert.StartsWith($"INU couldn't read the schemas it keeps in '{store.DatabasePath}': ", read.Note, StringComparison.Ordinal);
        Assert.StartsWith($"INU couldn't forget the schema it keeps in '{store.DatabasePath}', so it will be back after INU restarts: ", await store.ForgetAsync(Local, Token), StringComparison.Ordinal);
        Assert.StartsWith("INU couldn't keep the schema in ", await store.SaveAsync(Local, cached, packed, Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task History_writing_while_schemas_are_kept_in_the_same_database_loses_neither()
    {
        var directory = NewDirectory();
        var history = Store(directory);
        var store = new GraphQLSchemaStore(Options(directory));
        var (cached, packed) = Answer(types: 20);

        var writes = Task.Run(async () =>
        {
            for (var i = 0; i < 150; i++)
            {
                var saved = await history.SaveAsync(Record($"http://api.test/{i}"), Token);
                Assert.True(saved.Saved, saved.Error);
            }
        }, Token);
        var keeps = Task.Run(async () =>
        {
            for (var i = 0; i < 60; i++)
            {
                Assert.Null(await store.SaveAsync(GraphQLSchemaKey.Unscoped($"http://api.test/graphql/{i}"), cached, packed, Token));
            }
        }, Token);
        await Task.WhenAll(writes, keeps);

        Assert.Equal(150, (await history.ListAsync()).Count);
        Assert.Equal(60, await RowsAsync(store));
        Assert.NotNull((await store.GetAsync(GraphQLSchemaKey.Unscoped("http://api.test/graphql/59"), Token)).Schema);
    }

    /// <summary>A store that counts what it's asked, over a real one, and can hold a read until told.</summary>
    private sealed class CountingStore(IGraphQLSchemaStore inner) : IGraphQLSchemaStore
    {
        public ConcurrentQueue<string> Calls { get; } = new();

        public TaskCompletionSource? HoldReads { get; set; }

        public async Task<GraphQLStoredSchemaRead> GetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"get {key.Endpoint}");
            if (NoteAtOnce is { } note)
            {
                return new GraphQLStoredSchemaRead(null, note);
            }

            var read = await inner.GetAsync(key, cancellationToken);
            if (HoldReads is { } hold)
            {
                await hold.Task;
            }

            return read;
        }

        /// <summary>Held saves wait for this before writing; a forget doesn't.</summary>
        public TaskCompletionSource? HoldSaves { get; set; }

        /// <summary>Every read comes back with this note at once, without touching the store.</summary>
        public string? NoteAtOnce { get; init; }

        public async Task<string?> SaveAsync(GraphQLSchemaKey key, GraphQLCachedSchema schema, ReadOnlyMemory<byte> packedAnswer, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"save {key.Endpoint}");
            if (HoldSaves is { } hold)
            {
                await hold.Task;
            }

            var saved = await inner.SaveAsync(key, schema, packedAnswer, cancellationToken);
            Calls.Enqueue($"saved {key.Endpoint}");
            return saved;
        }

        public async Task<string?> ForgetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"forget {key.Endpoint}");
            var forgot = await inner.ForgetAsync(key, cancellationToken);
            Calls.Enqueue($"forgot {key.Endpoint}");
            return forgot;
        }
    }

    [Fact]
    public async Task A_fetch_of_another_key_while_a_kept_schema_is_read_doesnt_lose_it()
    {
        var options = Options();
        var (old, packed) = Answer();
        Assert.Null(await new GraphQLSchemaStore(options).SaveAsync(Plain, old, packed, Token));
        var store = new CountingStore(new GraphQLSchemaStore(options)) { HoldReads = new TaskCompletionSource() };
        var cache = new GraphQLSchemaCache(store);

        var reading = cache.ReadAsync(Plain);
        var (other, otherPacked) = Answer(at: FetchedAt.AddDays(1));
        Assert.Null(await cache.KeepAsync(Local, other, otherPacked, Token));
        Assert.Null(await cache.ForgetAsync(Staging, Token));
        store.HoldReads.SetResult();

        Assert.Null(await reading);
        Assert.Equal(FetchedAt, cache.Get(Plain)!.FetchedAt);
        Assert.Same(other, cache.Get(Local));
    }

    [Fact]
    public async Task A_forget_asked_for_after_a_save_reaches_the_store_after_it()
    {
        var options = Options();
        var store = new CountingStore(new GraphQLSchemaStore(options)) { HoldSaves = new TaskCompletionSource() };
        var cache = new GraphQLSchemaCache(store);
        var (cached, packed) = Answer();

        // The save is held; the forget, asked for after it, would otherwise finish first.
        var saving = cache.KeepAsync(Plain, cached, packed, Token);
        var forgetting = cache.ForgetAsync(Plain, Token);
        var written = cache.WhenWrittenAsync();
        await Task.Delay(100, Token);
        Assert.False(forgetting.IsCompleted);
        Assert.False(written.IsCompleted);
        store.HoldSaves.SetResult();

        Assert.Null(await saving);
        Assert.Null(await forgetting);
        await written;
        Assert.Equal(["save " + Plain.Endpoint, "saved " + Plain.Endpoint, "forget " + Plain.Endpoint, "forgot " + Plain.Endpoint], store.Calls);
        Assert.Null((await new GraphQLSchemaStore(options).GetAsync(Plain, Token)).Schema);
        Assert.Null(cache.Get(Plain));
    }

    [Fact]
    public async Task Two_fetches_of_one_key_are_kept_in_the_order_they_were_fetched()
    {
        var options = Options();
        var store = new CountingStore(new GraphQLSchemaStore(options)) { HoldSaves = new TaskCompletionSource() };
        var cache = new GraphQLSchemaCache(store);
        var (first, packed) = Answer(at: FetchedAt);
        var second = first with { FetchedAt = FetchedAt.AddHours(1) };

        var keeping = Task.WhenAll(cache.KeepAsync(Plain, first, packed, Token), cache.KeepAsync(Plain, second, packed, Token));
        store.HoldSaves.SetResult();
        await keeping;

        Assert.Same(second, cache.Get(Plain));
        Assert.Equal(FetchedAt.AddHours(1), (await new GraphQLSchemaStore(options).GetAsync(Plain, Token)).Schema!.FetchedAt);
    }

    [Fact]
    public async Task A_failed_read_is_asked_again_however_fast_it_fails()
    {
        // A read that fails at once could once finish before it was recorded, and stay recorded as done.
        for (var i = 0; i < 200; i++)
        {
            var store = new CountingStore(new GraphQLSchemaStore(Options())) { NoteAtOnce = "the store is locked" };
            var cache = new GraphQLSchemaCache(store);
            Assert.Equal("the store is locked", await cache.ReadAsync(Plain));
            Assert.Equal("the store is locked", await cache.ReadAsync(Plain));
            Assert.Equal(2, store.Calls.Count);
        }
    }

    [Fact]
    public async Task The_cache_reads_a_kept_schema_once_however_many_ask_and_never_before_asked()
    {
        var options = Options();
        var (cached, packed) = Answer();
        Assert.Null(await new GraphQLSchemaStore(options).SaveAsync(Plain, cached, packed, Token));
        var store = new CountingStore(new GraphQLSchemaStore(options));
        var cache = new GraphQLSchemaCache(store);

        Assert.True(cache.KeepsSchemas);
        Assert.Null(cache.Get(Plain));
        Assert.Empty(store.Calls);

        var reads = await Task.WhenAll(cache.ReadAsync(Plain), cache.ReadAsync(Plain), cache.ReadAsync(Plain));
        Assert.All(reads, Assert.Null);
        Assert.Equal(FetchedAt, cache.Get(Plain)!.FetchedAt);
        Assert.Null(await cache.ReadAsync(Plain));
        Assert.Null(await cache.ReadAsync(Local));
        Assert.Null(await cache.ReadAsync(Local));
        Assert.Null(cache.Get(Local));
        Assert.Equal(["get " + Plain.Endpoint, "get " + Local.Endpoint], store.Calls);
    }

    [Fact]
    public async Task A_fetch_or_a_forget_while_the_kept_schema_is_still_being_read_wins()
    {
        var options = Options();
        var (old, packed) = Answer();
        var kept = new GraphQLSchemaStore(options);
        Assert.Null(await kept.SaveAsync(Plain, old, packed, Token));
        Assert.Null(await kept.SaveAsync(Local, old, packed, Token));
        var store = new CountingStore(new GraphQLSchemaStore(options)) { HoldReads = new TaskCompletionSource() };
        var cache = new GraphQLSchemaCache(store);

        // A fetch lands while the old one is read: the fetched one stays.
        var reading = cache.ReadAsync(Plain);
        var (fresh, freshPacked) = Answer(at: FetchedAt.AddDays(3));
        Assert.Null(await cache.KeepAsync(Plain, fresh, freshPacked, Token));
        // A forget lands while the old one is read: it stays forgotten.
        var readingLocal = cache.ReadAsync(Local);
        Assert.Null(await cache.ForgetAsync(Local, Token));
        store.HoldReads.SetResult();
        await reading;
        await readingLocal;

        Assert.Same(fresh, cache.Get(Plain));
        Assert.Null(cache.Get(Local));
        Assert.Null(await cache.ReadAsync(Local));
        Assert.Equal(FetchedAt.AddDays(3), (await kept.GetAsync(Plain, Token)).Schema!.FetchedAt);
        Assert.Null((await kept.GetAsync(Local, Token)).Schema);
    }

    [Fact]
    public async Task A_read_that_came_with_a_note_is_asked_again_next_time()
    {
        var directory = Directory.CreateDirectory(NewDirectory()).FullName;
        var inner = new GraphQLSchemaStore(Options(directory));
        await File.WriteAllTextAsync(inner.DatabasePath, new string('x', 4096), Token);
        var store = new CountingStore(inner);
        var cache = new GraphQLSchemaCache(store);

        Assert.NotNull(await cache.ReadAsync(Plain));
        File.Delete(inner.DatabasePath);
        Assert.Null(await cache.ReadAsync(Plain));
        Assert.Equal(2, store.Calls.Count);
    }

    [Fact]
    public async Task Without_a_store_the_cache_keeps_schemas_for_this_run_only()
    {
        var cache = new GraphQLSchemaCache();
        var (cached, packed) = Answer();

        Assert.False(cache.KeepsSchemas);
        Assert.Null(await cache.KeepAsync(Plain, cached, packed, Token));
        Assert.Same(cached, cache.Get(Plain));
        Assert.Null(await cache.ReadAsync(Local));
        Assert.Null(await cache.ForgetAsync(Plain, Token));
        Assert.Null(cache.Get(Plain));
    }
}
