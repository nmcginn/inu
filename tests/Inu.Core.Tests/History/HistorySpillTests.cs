using System.Globalization;
using System.Text;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// M19 (decision 69): a response body that arrived in a temporary file is saved to history as an
/// in-memory one was (the 8 MB cut, <c>KeepFullBodies</c>, decision 49), copied a part at a time;
/// and a stored body over 8 MB is read back from its file rather than loaded.
/// </summary>
public sealed class HistorySpillTests
{
    private const int EightMegabytes = 8 * 1024 * 1024;

    [Fact]
    public async Task A_spilled_body_over_8_MB_is_kept_to_its_first_8_MB_exactly_as_an_in_memory_one_is()
    {
        var bytes = Pattern((12 * 1024 * 1024) + 5);
        var inMemory = Store(NewDirectory());
        var spilledDirectory = NewDirectory();
        var spilled = Store(spilledDirectory);
        using var body = await SpilledBody.OfAsync(bytes, Path.Join(NewDirectory(), "tmp"));

        var memoryId = await inMemory.SaveAsync(Record(responseBody: bytes));
        var spilledId = await spilled.SaveAsync(WithResponseBody(Record(), body));
        using var fromMemory = await inMemory.GetAsync(memoryId);
        using var fromFile = await spilled.GetAsync(spilledId);
        var a = fromMemory.Exchanges[0].Response!.Body;
        var b = fromFile.Exchanges[0].Response!.Body;

        Assert.True(b.Truncated);
        Assert.Equal(bytes.Length, b.OriginalSizeBytes);
        Assert.Equal(EightMegabytes, b.Content.Length);
        Assert.Equal(a.Content.ToArray(), b.Content.ToArray());
        Assert.True(bytes.AsSpan(0, EightMegabytes).SequenceEqual(b.Content.ReadAll().Span));
        Assert.Equal(EightMegabytes, new FileInfo(Assert.Single(BodyFiles(spilledDirectory))).Length);
        // Exactly 8 MB is read back into memory, as before; only a larger body stays in its file.
        Assert.False(b.Content.IsInFile);
        Assert.Equal(bytes.Length, Assert.Single(await spilled.ListAsync()).ResponseBodySizeBytes);
    }

    [Fact]
    public async Task Opting_in_keeps_a_spilled_body_whole_and_reads_it_back_from_its_file()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, KeepFullBodies = true });
        var bytes = Pattern((20 * 1024 * 1024) + 3);
        using var body = await SpilledBody.OfAsync(bytes, Path.Join(NewDirectory(), "tmp"));

        var id = await store.SaveAsync(WithResponseBody(Record(), body));
        using var entry = await store.GetAsync(id);
        var stored = entry.Exchanges[0].Response!.Body;

        Assert.True(stored.IsComplete);
        Assert.True(stored.Content.IsInFile);
        Assert.Equal(bytes.Length, stored.Content.Length);
        Assert.True(bytes.AsSpan().SequenceEqual(stored.Content.ReadAll().Span));
        Assert.Equal(bytes.Length, new FileInfo(Assert.Single(BodyFiles(directory))).Length);
    }

    [Fact]
    public async Task A_spilled_body_under_the_cut_is_stored_and_read_back_like_any_other()
    {
        var directory = NewDirectory();
        var store = Store(directory);
        var bytes = Pattern(3 * 1024 * 1024);
        using var body = await SpilledBody.OfAsync(bytes, Path.Join(NewDirectory(), "tmp"));

        var id = await store.SaveAsync(WithResponseBody(Record(), body));
        using var entry = await store.GetAsync(id);

        Assert.True(entry.Exchanges[0].Response!.Body.IsComplete);
        Assert.False(entry.Exchanges[0].Response!.Body.Content.IsInFile);
        Assert.Equal(bytes, entry.Exchanges[0].Response!.Body.Content.ToArray());
    }

    [Fact]
    public async Task The_same_spilled_body_saved_twice_shares_one_file_by_hash()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, KeepFullBodies = true });
        var bytes = Pattern(9 * 1024 * 1024);
        using var first = await SpilledBody.OfAsync(bytes, Path.Join(NewDirectory(), "tmp"));

        await store.SaveAsync(WithResponseBody(Record(), first));
        await store.SaveAsync(Record(responseBody: bytes));

        Assert.Single(BodyFiles(directory));
    }

    [Fact]
    public async Task An_entry_read_from_its_file_stays_readable_after_another_store_prunes_it()
    {
        var directory = NewDirectory();
        var options = new HistoryStoreOptions { Directory = directory, KeepFullBodies = true, MaxEntries = 1 };
        var store = new HistoryStore(options);
        var bytes = Pattern(9 * 1024 * 1024);
        var id = await store.SaveAsync(Record(responseBody: bytes));
        using var entry = await store.GetAsync(id);

        // Another process saves, and the one-entry cap prunes the open entry and deletes its body file.
        await new HistoryStore(options).SaveAsync(Record(url: "http://api.test/other"));

        Assert.Empty(BodyFiles(directory));
        Assert.True(bytes.AsSpan().SequenceEqual(entry.Exchanges[0].Response!.Body.Content.ReadAll().Span));
    }

    [Fact]
    public async Task Disposing_an_entry_closes_the_body_files_it_holds_open()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, KeepFullBodies = true });
        var id = await store.SaveAsync(Record(responseBody: Pattern(9 * 1024 * 1024)));

        var entry = await store.GetAsync(id);
        var body = entry.Exchanges[0].Response!.Body.Content;
        entry.Dispose();

        Assert.Throws<ObjectDisposedException>(() => body.ReadPrefix(1));
    }

    [Fact]
    public async Task A_missing_body_file_over_8_MB_reads_back_as_missing_not_a_failure()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, KeepFullBodies = true });
        var id = await store.SaveAsync(Record(responseBody: Pattern(9 * 1024 * 1024)));
        File.Delete(Assert.Single(BodyFiles(directory)));

        using var entry = await store.GetAsync(id);

        Assert.True(entry.Exchanges[0].Response!.Body.Missing);
        Assert.True(entry.Exchanges[0].Response!.Body.Content.IsEmpty);
    }

    [Fact]
    public async Task Saving_a_spilled_body_to_a_full_disk_fails_with_a_message_and_leaves_no_half_file()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, FileSystem = new FullDiskFileSystem() });
        using var body = await SpilledBody.OfAsync(Pattern(9 * 1024 * 1024), Path.Join(NewDirectory(), "tmp"));

        var saved = await store.SaveAsync(WithResponseBody(Record(), body), Token);

        Assert.False(saved.Saved);
        Assert.Contains("No space left on device", saved.Error, StringComparison.Ordinal);
        Assert.Empty(BodyFiles(directory));
    }

    private static HistoryRecord WithResponseBody(HistoryRecord record, MessageBody body)
    {
        var exchange = record.Result.Exchanges[0];
        var response = exchange.Response! with
        {
            Body = body,
            EncodedSizeBytes = body.Length,
            Headers = [new("Content-Type", "application/octet-stream"), new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture))],
        };
        return record with { Result = record.Result with { Exchanges = [exchange with { Response = response }] } };
    }

    private static byte[] Pattern(int size)
    {
        var bytes = new byte[size];
        var line = Encoding.ASCII.GetBytes("history keeps what the engine spilled, byte for byte\n");
        for (var i = 0; i < size; i++)
        {
            bytes[i] = (byte)(line[i % line.Length] ^ (i / 4096));
        }

        return bytes;
    }
}
