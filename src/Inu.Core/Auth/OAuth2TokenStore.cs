using Inu.Core.History;
using Microsoft.Data.Sqlite;

namespace Inu.Core.Auth;

/// <summary>A kept token, or why the cache couldn't be read (then there is none).</summary>
public sealed record OAuth2CacheRead(OAuth2Token? Token, string? Error);

/// <summary>Where OAuth 2.0 tokens are kept between sends, so both front ends reuse one token (decision 133).</summary>
public interface IOAuth2TokenCache
{
    /// <summary>The token kept under <paramref name="key"/>, expired or not; <c>null</c> when none is.</summary>
    Task<OAuth2CacheRead> GetAsync(OAuth2TokenKey key, CancellationToken cancellationToken);

    /// <summary>Keeps <paramref name="token"/> in place of any under <paramref name="key"/>. Returns why it couldn't, or <c>null</c>.</summary>
    Task<string?> SaveAsync(OAuth2TokenKey key, OAuth2Token token, CancellationToken cancellationToken);

    /// <summary>Drops the token kept under <paramref name="key"/>, if any, so the next send asks again. Returns why it couldn't, or <c>null</c>.</summary>
    Task<string?> ForgetAsync(OAuth2TokenKey key, CancellationToken cancellationToken);
}

/// <summary>
/// The token cache in the history database (decision 133): an <c>oauth2_tokens</c> table beside
/// <c>settings</c>, one row per token URL, client id, and scope, made by the first save with
/// <c>IF NOT EXISTS</c>, so the schema version stays 1 as it did for settings (decision 109).
/// Tokens are kept as received, like history's requests (decision 51), and never anywhere else.
/// A save drops every other token that has expired and can't be refreshed; history's retention
/// never touches the table. Expected failures are values.
/// </summary>
public sealed class OAuth2TokenStore : IOAuth2TokenCache
{
    private const string CreateTable =
        """
        CREATE TABLE IF NOT EXISTS oauth2_tokens (
            token_url TEXT NOT NULL,
            client_id TEXT NOT NULL,
            scope TEXT NOT NULL,
            access_token TEXT NOT NULL,
            refresh_token TEXT,
            obtained_at_ms INTEGER NOT NULL,
            expires_at_ms INTEGER,
            PRIMARY KEY (token_url, client_id, scope)
        ) WITHOUT ROWID;
        """;

    private const string Upsert =
        """
        INSERT INTO oauth2_tokens (token_url, client_id, scope, access_token, refresh_token, obtained_at_ms, expires_at_ms)
        VALUES ($url, $client, $scope, $access, $refresh, $obtained, $expires)
        ON CONFLICT (token_url, client_id, scope) DO UPDATE SET
            access_token = excluded.access_token, refresh_token = excluded.refresh_token,
            obtained_at_ms = excluded.obtained_at_ms, expires_at_ms = excluded.expires_at_ms
        """;

    private readonly HistoryStore _history;
    private readonly TimeProvider _time;

    public OAuth2TokenStore(HistoryStoreOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _history = new HistoryStore(options);
        _time = time;
    }

    /// <summary>The database the tokens are in: history's.</summary>
    public string DatabasePath => _history.DatabasePath;

    public async Task<OAuth2CacheRead> GetAsync(OAuth2TokenKey key, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _history.OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            if (connection is null)
            {
                return new OAuth2CacheRead(null, null);
            }

            if (!await HasTableAsync(connection, cancellationToken).ConfigureAwait(false))
            {
                return new OAuth2CacheRead(null, null);
            }

            await using var select = connection.CreateCommand();
            select.CommandText =
                "SELECT access_token, refresh_token, obtained_at_ms, expires_at_ms FROM oauth2_tokens WHERE token_url = $url AND client_id = $client AND scope = $scope";
            AddKey(select, key);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new OAuth2CacheRead(null, null);
            }

            var refresh = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(1);
            DateTimeOffset? expires = await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3));
            return new OAuth2CacheRead(new OAuth2Token(reader.GetString(0), refresh, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)), expires), null);
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return new OAuth2CacheRead(null, $"couldn't read the OAuth 2.0 tokens INU keeps in '{DatabasePath}': {_history.Describe(e)}");
        }
    }

    public async Task<string?> SaveAsync(OAuth2TokenKey key, OAuth2Token token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        try
        {
            await using var connection = await _history.OpenForWriteAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction(deferred: false);
            await using (var create = Command(connection, transaction, CreateTable))
            {
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var upsert = Command(connection, transaction, Upsert))
            {
                AddKey(upsert, key);
                upsert.Parameters.AddWithValue("$access", token.AccessToken);
                upsert.Parameters.AddWithValue("$refresh", (object?)token.RefreshToken ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$obtained", token.ObtainedAt.ToUnixTimeMilliseconds());
                upsert.Parameters.AddWithValue("$expires", token.ExpiresAt is { } expires ? expires.ToUnixTimeMilliseconds() : DBNull.Value);
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Kept until they expire: a token that has, with nothing to refresh it, is of no use.
            await using (var prune = Command(connection, transaction, "DELETE FROM oauth2_tokens WHERE expires_at_ms < $now AND refresh_token IS NULL"))
            {
                prune.Parameters.AddWithValue("$now", _time.GetUtcNow().ToUnixTimeMilliseconds());
                await prune.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return $"couldn't keep the OAuth 2.0 token in '{DatabasePath}', so the next send asks for another: {_history.Describe(e)}";
        }
    }

    public async Task<string?> ForgetAsync(OAuth2TokenKey key, CancellationToken cancellationToken)
    {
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
            delete.CommandText = "DELETE FROM oauth2_tokens WHERE token_url = $url AND client_id = $client AND scope = $scope";
            AddKey(delete, key);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return $"couldn't forget the OAuth 2.0 token kept in '{DatabasePath}': {_history.Describe(e)}";
        }
    }

    private static async Task<bool> HasTableAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'oauth2_tokens'";
        return (long)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! > 0;
    }

    private static void AddKey(SqliteCommand command, OAuth2TokenKey key)
    {
        command.Parameters.AddWithValue("$url", key.TokenUrl);
        command.Parameters.AddWithValue("$client", key.ClientId);
        command.Parameters.AddWithValue("$scope", key.Scope);
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}

/// <summary>Token caches for when INU may not keep one: none at all, or one it reads and never writes.</summary>
public static class OAuth2TokenCaches
{
    /// <summary>Keeps nothing, so every send asks for a token: for a CLI with no history directory.</summary>
    public static IOAuth2TokenCache None { get; } = new ReadOnlyCache(null);

    /// <summary>Reads <paramref name="cache"/> and keeps nothing in it: for <c>INU_NO_HISTORY</c>, which writes nothing to the database.</summary>
    public static IOAuth2TokenCache ReadOnly(IOAuth2TokenCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        return new ReadOnlyCache(cache);
    }

    private sealed class ReadOnlyCache(IOAuth2TokenCache? inner) : IOAuth2TokenCache
    {
        public Task<OAuth2CacheRead> GetAsync(OAuth2TokenKey key, CancellationToken cancellationToken) =>
            inner?.GetAsync(key, cancellationToken) ?? Task.FromResult(new OAuth2CacheRead(null, null));

        public Task<string?> SaveAsync(OAuth2TokenKey key, OAuth2Token token, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<string?> ForgetAsync(OAuth2TokenKey key, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
