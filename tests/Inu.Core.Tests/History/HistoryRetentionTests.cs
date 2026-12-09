using Inu.Core.History;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>History is capped by entry count and total size, oldest first (PLAN §4.4).</summary>
public sealed class HistoryRetentionTests
{
    [Fact]
    public void The_default_caps_are_10000_entries_and_1_GB()
    {
        var options = new HistoryStoreOptions { Directory = "unused" };

        Assert.Equal(10_000, options.MaxEntries);
        Assert.Equal(1_000_000_000, options.MaxTotalBytes);
        Assert.Equal(256 * 1024, options.InlineBodyLimitBytes);
        Assert.Equal(8 * 1024 * 1024, options.TruncateBodiesOverBytes);
        Assert.False(options.KeepFullBodies);
    }

    [Fact]
    public async Task Past_the_entry_cap_the_oldest_entries_go_first()
    {
        var store = new HistoryStore(new HistoryStoreOptions { Directory = NewDirectory(), MaxEntries = 5 });
        var ids = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            ids.Add(await store.SaveAsync(Record(url: $"http://api.test/{i}", startedAt: DateTimeOffset.UnixEpoch.AddMinutes(i))));
        }

        var kept = await store.ListAsync(new HistoryFilter());

        Assert.Equal(ids[3..], kept.Select(e => e.Id));
    }

    [Fact]
    public async Task Oldest_means_earliest_started_even_when_saved_later()
    {
        var store = new HistoryStore(new HistoryStoreOptions { Directory = NewDirectory(), MaxEntries = 2 });

        var late = await store.SaveAsync(Record(startedAt: DateTimeOffset.UnixEpoch.AddMinutes(10)));
        var early = await store.SaveAsync(Record(startedAt: DateTimeOffset.UnixEpoch.AddMinutes(1)));
        var latest = await store.SaveAsync(Record(startedAt: DateTimeOffset.UnixEpoch.AddMinutes(20)));

        Assert.Equal([late, latest], (await store.ListAsync()).Select(e => e.Id));
        Assert.NotEqual(early, late);
    }

    [Fact]
    public async Task Past_the_size_cap_the_oldest_entries_and_their_body_files_go_first()
    {
        var directory = NewDirectory();
        // Room for about two 300 KB bodies.
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, MaxTotalBytes = 700 * 1024 });
        var ids = new List<string>();
        for (byte i = 0; i < 4; i++)
        {
            ids.Add(await store.SaveAsync(Record(responseBody: HistoryRoundTripTests.Filled(300 * 1024, i), startedAt: DateTimeOffset.UnixEpoch.AddMinutes(i))));
        }

        Assert.Equal(ids[2..], (await store.ListAsync()).Select(e => e.Id));
        Assert.Equal(2, BodyFiles(directory).Count);
        Assert.Null((await store.GetAsync(ids[0], Token)).Entry);
    }

    [Fact]
    public async Task A_body_shared_with_a_kept_entry_survives_pruning()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, MaxEntries = 1 });
        var shared = HistoryRoundTripTests.Filled(300 * 1024, 0x51);

        await store.SaveAsync(Record(responseBody: shared, startedAt: DateTimeOffset.UnixEpoch));
        var kept = await store.SaveAsync(Record(responseBody: shared, startedAt: DateTimeOffset.UnixEpoch.AddMinutes(1)));

        Assert.Single(BodyFiles(directory));
        Assert.Equal(shared, (await store.GetAsync(kept)).Exchanges[0].Response!.Body.Content.ToArray());
    }

    [Fact]
    public async Task The_newest_entry_is_kept_even_when_it_alone_is_over_the_size_cap()
    {
        var store = new HistoryStore(new HistoryStoreOptions { Directory = NewDirectory(), MaxTotalBytes = 1024 });

        await store.SaveAsync(Record(startedAt: DateTimeOffset.UnixEpoch));
        var big = await store.SaveAsync(Record(responseBody: HistoryRoundTripTests.Filled(50 * 1024, 1), startedAt: DateTimeOffset.UnixEpoch.AddMinutes(1)));

        Assert.Equal([big], (await store.ListAsync()).Select(e => e.Id));
    }

    [Fact]
    public async Task Inline_bodies_no_entry_uses_are_removed_with_the_entries()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, MaxEntries = 1 });
        for (byte i = 0; i < 20; i++)
        {
            await store.SaveAsync(Record(responseBody: HistoryRoundTripTests.Filled(1000, i), startedAt: DateTimeOffset.UnixEpoch.AddMinutes(i)));
        }

        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Join(directory, "history.db")};Pooling=False");
        await connection.OpenAsync(Token);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM blobs), (SELECT entry_count FROM totals), (SELECT stored_bytes FROM totals), (SELECT SUM(size_bytes) FROM blobs) + (SELECT SUM(record_bytes) FROM entries)";
        using var reader = await command.ExecuteReaderAsync(Token);
        await reader.ReadAsync(Token);

        Assert.Equal(1, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt64(1));
        // The running total the caps are checked against matches what is actually stored.
        Assert.Equal(reader.GetInt64(3), reader.GetInt64(2));
    }
}
