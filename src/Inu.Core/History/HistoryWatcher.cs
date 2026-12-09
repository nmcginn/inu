using Microsoft.Data.Sqlite;

namespace Inu.Core.History;

/// <summary>
/// Tells the GUI when history may have changed, so it reloads only then (PLAN §4.4, decision 11).
/// It keeps one read connection open and compares <c>PRAGMA data_version</c>, which SQLite changes
/// on that connection whenever any other connection, in this process or another, commits. One
/// query a second costs microseconds and, unlike a file watcher, behaves the same on every
/// platform and on redirected home folders.
/// </summary>
/// <remarks>
/// <para>
/// Settings live in the same database (decision 100), so a commit that changes
/// <c>data_version</c> may be a setting saved. The watcher then compares the newest entry and the
/// entry count too, and reports a change only when one of them moved: changing a setting never
/// reloads the history list.
/// </para>
/// <para>
/// Not thread-safe: one caller polls at a time. Every expected failure comes back as a value, and
/// the next poll starts again from a fresh connection.
/// </para>
/// </remarks>
public sealed class HistoryWatcher : IAsyncDisposable
{
    private readonly HistoryStore _store;
    private SqliteConnection? _connection;
    private long? _lastVersion;
    private (long NewestSeq, long Count)? _lastHistory;
    private bool _reportedFirst;
    private bool _disposed;

    internal HistoryWatcher(HistoryStore store) => _store = store;

    /// <summary>
    /// Whether the store may have changed since the previous poll. The first poll always says it
    /// has, so the caller loads once; so does the poll that first finds a store created since.
    /// </summary>
    public async Task<HistoryPollResult> PollAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            if (_connection is null)
            {
                _connection = await _store.OpenForReadAsync(cancellationToken).ConfigureAwait(false);
                if (_connection is null)
                {
                    // No history yet. The first poll still reports a change, so the caller shows
                    // the empty list instead of waiting.
                    return Report(changed: !_reportedFirst);
                }

                _lastVersion = await DataVersionAsync(_connection, cancellationToken).ConfigureAwait(false);
                _lastHistory = await HistoryShapeAsync(_connection, cancellationToken).ConfigureAwait(false);
                return Report(changed: true);
            }

            var version = await DataVersionAsync(_connection, cancellationToken).ConfigureAwait(false);
            var changed = false;
            if (version != _lastVersion)
            {
                _lastVersion = version;
                var history = await HistoryShapeAsync(_connection, cancellationToken).ConfigureAwait(false);
                changed = history != _lastHistory;
                _lastHistory = history;
            }

            return Report(changed || !_reportedFirst);
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            await CloseAsync().ConfigureAwait(false);
            return new HistoryPollResult(false, $"couldn't check history in '{_store.Directory}' for changes: {_store.Describe(e)}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await CloseAsync().ConfigureAwait(false);
    }

    private HistoryPollResult Report(bool changed)
    {
        _reportedFirst = true;
        return new HistoryPollResult(changed, null);
    }

    private async Task CloseAsync()
    {
        if (_connection is { } connection)
        {
            _connection = null;
            _lastVersion = null;
            _lastHistory = null;
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The newest entry's sequence number and the entry count: every save inserts an entry, and
    /// pruning deletes some, so history changed exactly when one of these did. Both are one row read.
    /// </summary>
    private static async Task<(long NewestSeq, long Count)> HistoryShapeAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT ifnull(max(seq), 0) FROM entries), entry_count FROM totals WHERE id = 1";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
    }

    private static async Task<long> DataVersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA data_version";
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }
}

/// <summary>One poll's answer: reload when <paramref name="Changed"/>; <paramref name="Error"/> says why the check failed.</summary>
public sealed record HistoryPollResult(bool Changed, string? Error)
{
    public bool Succeeded => Error is null;
}
