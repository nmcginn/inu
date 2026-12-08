using System.Diagnostics;
using Inu.Core.History;
using Inu.Testing;
using Microsoft.Data.Sqlite;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// A store that can't be written is a value, never an exception (PLAN §4.4, docs/ARCHITECTURE.md
/// Errors): the request has already happened, and the caller only warns.
/// </summary>
public sealed class HistoryFailureTests
{
    [Fact]
    public async Task A_directory_that_cant_be_created_fails_the_save_with_a_message_naming_it()
    {
        // A regular file where a parent directory should be: unwritable for root too, unlike chmod.
        var parent = NewDirectory();
        Directory.CreateDirectory(parent);
        var blocker = Path.Combine(parent, "not-a-directory");
        await File.WriteAllTextAsync(blocker, "", Token);
        var directory = Path.Combine(blocker, "history");

        var saved = await Store(directory).SaveAsync(Record(), Token);

        Assert.False(saved.Saved);
        Assert.Null(saved.Id);
        Assert.StartsWith($"couldn't save to history in '{directory}': ", saved.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_disk_while_writing_a_body_file_fails_the_save_and_leaves_no_entry()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, FileSystem = new FullDiskFileSystem() });
        await store.SaveAsync(Record());

        var saved = await store.SaveAsync(Record(responseBody: HistoryRoundTripTests.Filled(300 * 1024, 7)), Token);

        Assert.False(saved.Saved);
        Assert.Contains("No space left on device", saved.Error, StringComparison.Ordinal);
        Assert.Single(await Store(directory).ListAsync());
        Assert.Empty(BodyFiles(directory));
    }

    [Fact]
    public async Task A_database_locked_past_the_timeout_fails_the_save_instead_of_waiting_forever()
    {
        var directory = NewDirectory();
        await Store(directory).SaveAsync(Record());
        var secrets = new InMemorySecretStore();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, BusyTimeoutMs = 200, Secrets = secrets });

        await using var holder = new SqliteConnection($"Data Source={Path.Join(directory, "history.db")};Pooling=False");
        await holder.OpenAsync(Token);
        await using var hold = holder.BeginTransaction(deferred: false);
        var clock = Stopwatch.StartNew();
        var saved = await store.SaveAsync(Record(headers: [new("Authorization", "Bearer x")]), Token);
        clock.Stop();

        Assert.False(saved.Saved);
        Assert.Contains("stayed locked by another process", saved.Error, StringComparison.Ordinal);
        // Microsoft.Data.Sqlite rounds its own retry budget up to whole seconds.
        Assert.True(clock.ElapsedMilliseconds < 5_000, $"Gave up after {clock.ElapsedMilliseconds} ms.");
        // The secret it stored before finding the lock is gone again.
        Assert.Empty(secrets.Contents);
    }

    [Fact]
    public async Task A_file_that_isnt_a_database_fails_saves_and_reads_with_advice()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Join(directory, "history.db"), new string('x', 4096), Token);
        var store = Store(directory);

        var saved = await store.SaveAsync(Record(), Token);
        var listed = await store.ListAsync(new HistoryFilter(), Token);

        Assert.Contains("isn't a readable history database", saved.Error, StringComparison.Ordinal);
        Assert.Contains("move it aside", saved.Error, StringComparison.Ordinal);
        Assert.False(listed.Succeeded);
        Assert.Contains("isn't a readable history database", listed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_written_by_a_newer_INU_is_left_alone()
    {
        var directory = NewDirectory();
        await Store(directory).SaveAsync(Record());
        await using (var connection = new SqliteConnection($"Data Source={Path.Join(directory, "history.db")};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            await command.ExecuteNonQueryAsync(Token);
        }

        var saved = await Store(directory).SaveAsync(Record(), Token);
        var listed = await Store(directory).ListAsync(new HistoryFilter(), Token);

        Assert.Contains("written by a newer version of INU", saved.Error, StringComparison.Ordinal);
        Assert.Contains("written by a newer version of INU", listed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_save_is_a_value_too()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var saved = await Store(NewDirectory()).SaveAsync(Record(responseBody: HistoryRoundTripTests.Filled(300 * 1024, 3)), cancelled.Token);

        Assert.False(saved.Saved);
        Assert.Contains("was cancelled", saved.Error, StringComparison.Ordinal);
    }
}
