using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Inu.Core.History;
using Microsoft.Data.Sqlite;

namespace Inu.Core.GraphQL;

/// <summary>
/// A schema kept from an earlier run, or none, and a note for the tab when there was one that
/// couldn't be read (it has been forgotten) or the store itself couldn't be read.
/// </summary>
public sealed record GraphQLStoredSchemaRead(GraphQLCachedSchema? Schema, string? Note);

/// <summary>Where fetched schemas are kept between runs of INU (M33), by the key the cache uses.</summary>
public interface IGraphQLSchemaStore
{
    /// <summary>
    /// The schema kept under <paramref name="key"/>, read from its introspection answer. One that
    /// can't be read (written by a newer INU, damaged, or cut short) is forgotten, and the note says
    /// so. Never throws for any of that.
    /// </summary>
    Task<GraphQLStoredSchemaRead> GetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Keeps <paramref name="schema"/>, whose introspection answer packed by <see cref="GraphQLSchemaStore.Pack"/>
    /// is <paramref name="packedAnswer"/>, in place of any under <paramref name="key"/>, dropping the
    /// oldest others to stay under the size cap. Returns why it couldn't, or <c>null</c>.
    /// </summary>
    Task<string?> SaveAsync(GraphQLSchemaKey key, GraphQLCachedSchema schema, ReadOnlyMemory<byte> packedAnswer, CancellationToken cancellationToken);

    /// <summary>Drops the schema kept under <paramref name="key"/>, if any. Returns why it couldn't, or <c>null</c>.</summary>
    Task<string?> ForgetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken);
}

/// <summary>
/// Fetched schemas in the history database (M33, decision 148): a <c>graphql_schemas</c> table
/// beside <c>settings</c> and <c>oauth2_tokens</c>, made by the first save with <c>IF NOT EXISTS</c>,
/// so the schema version stays 1 (decisions 109, 133). One row per endpoint as written and
/// environment, the key the in-memory cache uses (decision 137), holding the server's
/// introspection answer as received, deflated, so a schema read back is read exactly as it was the
/// day it was fetched. Never written into a collection's files. History's retention never touches
/// the table; its own cap drops the oldest fetched first. Expected failures are values.
/// </summary>
public sealed class GraphQLSchemaStore : IGraphQLSchemaStore
{
    /// <summary>
    /// The most packed answer bytes kept, all schemas together. An introspection answer deflates
    /// about tenfold, so this holds dozens of schemas the size of GitHub's public one.
    /// </summary>
    public const long DefaultMaxStoredBytes = 32L * 1024 * 1024;

    /// <summary>
    /// How <c>answer</c> is written: 1 is the answer's bytes as received, through zlib. A row with
    /// a format this INU doesn't know was kept by a newer one.
    /// </summary>
    internal const int Format = 1;

    private const string CreateTable =
        """
        CREATE TABLE IF NOT EXISTS graphql_schemas (
            id INTEGER PRIMARY KEY,
            endpoint TEXT NOT NULL,
            environment TEXT NOT NULL,
            shown_url TEXT NOT NULL,
            fetched_at_ms INTEGER NOT NULL,
            format INTEGER NOT NULL,
            answer_bytes INTEGER NOT NULL,
            answer BLOB NOT NULL,
            UNIQUE (endpoint, environment)
        );
        """;

    private const string Upsert =
        """
        INSERT INTO graphql_schemas (endpoint, environment, shown_url, fetched_at_ms, format, answer_bytes, answer)
        VALUES ($endpoint, $environment, $shown, $fetched, $format, $bytes, $answer)
        ON CONFLICT (endpoint, environment) DO UPDATE SET
            shown_url = excluded.shown_url, fetched_at_ms = excluded.fetched_at_ms, format = excluded.format,
            answer_bytes = excluded.answer_bytes, answer = excluded.answer
        """;

    private readonly HistoryStore _history;

    public GraphQLSchemaStore(HistoryStoreOptions options, long maxStoredBytes = DefaultMaxStoredBytes)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStoredBytes);
        _history = new HistoryStore(options);
        MaxStoredBytes = maxStoredBytes;
    }

    /// <summary>The database the schemas are in: history's.</summary>
    public string DatabasePath => _history.DatabasePath;

    public long MaxStoredBytes { get; }

    /// <summary>
    /// An introspection answer as it is kept: its bytes as received, through zlib. Done while the
    /// answer is read, off the UI thread, so only the packed bytes wait for the store.
    /// </summary>
    public static byte[] Pack(Stream answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            answer.CopyTo(zlib);
        }

        return packed.ToArray();
    }

    public async Task<GraphQLStoredSchemaRead> GetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        string? shownUrl;
        long fetchedAtMs;
        long format;
        byte[]? answer;
        try
        {
            await using var connection = await _history.OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            if (connection is null || !await HasTableAsync(connection, cancellationToken).ConfigureAwait(false))
            {
                return new GraphQLStoredSchemaRead(null, null);
            }

            await using var select = connection.CreateCommand();
            select.CommandText = "SELECT shown_url, fetched_at_ms, format, answer FROM graphql_schemas WHERE endpoint = $endpoint AND environment = $environment";
            AddKey(select, key);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new GraphQLStoredSchemaRead(null, null);
            }

            // Read as whatever each cell holds, so a damaged row is told apart from a store that fails.
            shownUrl = reader.GetValue(0) as string;
            fetchedAtMs = reader.GetValue(1) is long ms ? ms : long.MinValue;
            format = reader.GetValue(2) is long f ? f : 0;
            answer = reader.GetValue(3) as byte[];
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return new GraphQLStoredSchemaRead(null, $"INU couldn't read the schemas it keeps in '{DatabasePath}': {_history.Describe(e)}");
        }

        if (format > Format)
        {
            return new GraphQLStoredSchemaRead(null, await ForgottenAsync(key, "it was kept by a newer version of INU", cancellationToken).ConfigureAwait(false));
        }

        var fetchedInRange = fetchedAtMs >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && fetchedAtMs <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
        if (format != Format || shownUrl is null || answer is null || !fetchedInRange)
        {
            return new GraphQLStoredSchemaRead(null, await ForgottenAsync(key, "it's damaged", cancellationToken).ConfigureAwait(false));
        }

        var read = Unpack(answer);
        if (read.Schema is not { } schema)
        {
            return new GraphQLStoredSchemaRead(null, await ForgottenAsync(key, read.Error!, cancellationToken).ConfigureAwait(false));
        }

        return new GraphQLStoredSchemaRead(new GraphQLCachedSchema(schema, shownUrl, DateTimeOffset.FromUnixTimeMilliseconds(fetchedAtMs)), null);
    }

    public async Task<string?> SaveAsync(GraphQLSchemaKey key, GraphQLCachedSchema schema, ReadOnlyMemory<byte> packedAnswer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(schema);
        if (packedAnswer.Length > MaxStoredBytes)
        {
            return $"INU keeps schemas up to {Size(MaxStoredBytes)} in all, and this one is {Size(packedAnswer.Length)} packed, so it isn't kept after INU closes. Fetch schema asks for it again then.";
        }

        try
        {
            await using var connection = await _history.OpenForWriteAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction(deferred: false);
            await using (var create = Command(connection, transaction, CreateTable))
            {
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            long id;
            await using (var upsert = Command(connection, transaction, Upsert + " RETURNING id"))
            {
                AddKey(upsert, key);
                upsert.Parameters.AddWithValue("$shown", schema.Endpoint);
                upsert.Parameters.AddWithValue("$fetched", schema.FetchedAt.ToUnixTimeMilliseconds());
                upsert.Parameters.AddWithValue("$format", Format);
                upsert.Parameters.AddWithValue("$bytes", packedAnswer.Length);
                upsert.Parameters.Add("$answer", SqliteType.Blob).Value = packedAnswer.ToArray();
                id = (long)(await upsert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }

            await DropOldestOverCapAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return $"INU couldn't keep the schema in '{DatabasePath}', so it isn't kept after INU closes: {_history.Describe(e)}";
        }
    }

    public async Task<string?> ForgetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        try
        {
            // The read connection can write, and never makes a database or a table that isn't there:
            // with neither, nothing is kept, so there's nothing to forget.
            await using var connection = await _history.OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            if (connection is null || !await HasTableAsync(connection, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            await using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM graphql_schemas WHERE endpoint = $endpoint AND environment = $environment";
            AddKey(delete, key);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return $"INU couldn't forget the schema it keeps in '{DatabasePath}', so it will be back after INU restarts: {_history.Describe(e)}";
        }
    }

    /// <summary>The schema in a packed answer, or why there's none: a stream that doesn't inflate, isn't JSON, or isn't a schema.</summary>
    internal static GraphQLSchemaResult Unpack(byte[] packed)
    {
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(packed, writable: false), CompressionMode.Decompress);
            using var json = JsonDocument.Parse(zlib, new JsonDocumentOptions { MaxDepth = 256 });
            var read = GraphQLSchema.FromIntrospection(json.RootElement);
            return read.Schema is null ? new GraphQLSchemaResult(null, "it isn't a schema INU can read") : read;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or EndOfStreamException)
        {
            // A zlib stream cut short reads as a JSON document cut short; a damaged one as bad data.
            return new GraphQLSchemaResult(null, "it's damaged or cut short");
        }
    }

    /// <summary>Drops the oldest fetched schemas, never the one just kept, until what's kept is under the cap.</summary>
    private async Task DropOldestOverCapAsync(SqliteConnection connection, SqliteTransaction transaction, long kept, CancellationToken cancellationToken)
    {
        var rows = new List<(long Id, long Bytes)>();
        await using (var select = Command(connection, transaction, "SELECT id, answer_bytes FROM graphql_schemas ORDER BY id = $kept DESC, fetched_at_ms DESC, id DESC"))
        {
            select.Parameters.AddWithValue("$kept", kept);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((reader.GetInt64(0), reader.GetInt64(1)));
            }
        }

        long total = 0;
        foreach (var (id, bytes) in rows)
        {
            total += bytes;
            if (total <= MaxStoredBytes || id == kept)
            {
                continue;
            }

            await using var delete = Command(connection, transaction, "DELETE FROM graphql_schemas WHERE id = $id");
            delete.Parameters.AddWithValue("$id", id);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            total -= bytes;
        }
    }

    /// <summary>Forgets a kept schema that can't be read, and says so: a sentence for the tab, whether or not the row could be dropped.</summary>
    private async Task<string> ForgottenAsync(GraphQLSchemaKey key, string why, CancellationToken cancellationToken)
    {
        var dropped = await ForgetAsync(key, cancellationToken).ConfigureAwait(false);
        var note = $"The schema INU kept for this endpoint couldn't be read, because {why}, so INU forgot it. Fetch schema asks for it again.";
        return dropped is null ? note : $"{note} ({dropped})";
    }

    private static string Size(long bytes) => bytes >= 1024 * 1024
        ? $"{(bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture)} MB"
        : $"{(bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)} KB";

    private static async Task<bool> HasTableAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'graphql_schemas'";
        return (long)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! > 0;
    }

    private static void AddKey(SqliteCommand command, GraphQLSchemaKey key)
    {
        command.Parameters.AddWithValue("$endpoint", key.Endpoint);
        command.Parameters.AddWithValue("$environment", key.Environment);
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}
