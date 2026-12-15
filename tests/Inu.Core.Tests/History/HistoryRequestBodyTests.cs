using System.Text;
using Inu.Core.History;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// M31's store: a listing can say where each request body is kept, and the bodies a front end
/// wants to tell apart are read by hash in one go, the large and the uninteresting passed over
/// without being read whole.
/// </summary>
public sealed class HistoryRequestBodyTests
{
    private static readonly byte[] GraphQL = "{\"query\":\"{ me { id } }\"}"u8.ToArray();

    private static bool StartsWithBrace(ReadOnlySpan<byte> start) => start.Length > 0 && start[0] == (byte)'{';

    [Fact]
    public async Task A_listing_asked_for_request_bodies_says_where_each_is_kept_and_its_size_and_one_without_says_nothing()
    {
        var store = Store(NewDirectory());
        await store.SaveAsync(Record(url: "http://api.test/none"));
        await store.SaveAsync(Record(url: "http://api.test/graphql", method: "POST", requestBody: GraphQL));
        await store.SaveAsync(Record(url: "http://api.test/again", method: "POST", requestBody: GraphQL));

        var listed = await store.ListAsync(new HistoryFilter { WithRequestBody = true });

        Assert.Null(listed[0].RequestBody);
        var body = listed[1].RequestBody!;
        Assert.Equal((GraphQL.LongLength, false), (body.OriginalSizeBytes, body.Truncated));
        // The same bytes are kept once, under one hash.
        Assert.Equal(body, listed[2].RequestBody);
        Assert.All(await store.ListAsync(), e => Assert.Null(e.RequestBody));
    }

    [Fact]
    public async Task A_body_history_cut_is_listed_as_cut()
    {
        var store = new HistoryStore(new HistoryStoreOptions { Directory = NewDirectory(), TruncateBodiesOverBytes = 1024 });
        var large = Encoding.UTF8.GetBytes("{\"query\":\"" + new string('a', 4_000) + "\"}");
        await store.SaveAsync(Record(method: "POST", requestBody: large));

        var body = (await store.ListAsync(new HistoryFilter { WithRequestBody = true }))[0].RequestBody!;

        Assert.Equal((large.LongLength, true), (body.OriginalSizeBytes, body.Truncated));
    }

    [Fact]
    public async Task Bodies_are_read_by_hash_when_they_are_small_enough_and_their_start_is_worth_reading()
    {
        var store = Store(NewDirectory());
        var notJson = "plain text"u8.ToArray();
        var twoKilobytes = Encoding.UTF8.GetBytes("{\"query\":\"" + new string('b', 2_000) + "\"}");
        // Over the 256 KB kept in the database, so in a file beside it.
        var inFile = Encoding.UTF8.GetBytes("{\"query\":\"" + new string('c', 300_000) + "\"}");
        var inFileNotJson = Encoding.UTF8.GetBytes(new string('d', 300_000));
        foreach (var body in new[] { GraphQL, notJson, twoKilobytes, inFile, inFileNotJson })
        {
            await store.SaveAsync(Record(method: "POST", requestBody: body));
        }

        var hashes = (await store.ListAsync(new HistoryFilter { WithRequestBody = true })).Select(e => e.RequestBody!.Hash).ToList();
        var starts = new List<int>();
        bool Test(ReadOnlySpan<byte> start)
        {
            starts.Add(start.Length);
            return StartsWithBrace(start);
        }

        var read = await store.ReadBodiesAsync([.. hashes, "0000", "nothing-like-a-hash"], maxSizeBytes: 400_000, startBytes: 16, Test, Token);

        Assert.True(read.Succeeded, read.Error);
        Assert.Equal(new[] { hashes[0], hashes[2], hashes[3] }.Order(StringComparer.Ordinal), read.Bodies.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(GraphQL, read.Bodies[hashes[0]].ToArray());
        Assert.Equal(twoKilobytes, read.Bodies[hashes[2]].ToArray());
        Assert.Equal(inFile, read.Bodies[hashes[3]].ToArray());
        // Only each body's start was tested, never the whole of it.
        Assert.Equal(5, starts.Count);
        Assert.All(starts, length => Assert.InRange(length, 1, 16));

        var small = await store.ReadBodiesAsync(hashes, maxSizeBytes: 1_000, startBytes: 16, StartsWithBrace, Token);
        Assert.Equal([hashes[0]], small.Bodies.Keys);
        Assert.Empty((await store.ReadBodiesAsync([], 1_000, 16, StartsWithBrace, Token)).Bodies);
    }

    [Fact]
    public async Task A_store_that_doesn_t_exist_yet_has_no_bodies_and_one_whose_body_file_is_gone_leaves_it_out()
    {
        var directory = NewDirectory();
        Assert.Empty((await Store(directory).ReadBodiesAsync(["abc"], 1_000, 16, StartsWithBrace, Token)).Bodies);

        var store = Store(directory);
        var inFile = Encoding.UTF8.GetBytes("{\"query\":\"" + new string('c', 300_000) + "\"}");
        await store.SaveAsync(Record(method: "POST", requestBody: inFile));
        var hash = (await store.ListAsync(new HistoryFilter { WithRequestBody = true }))[0].RequestBody!.Hash;
        foreach (var file in BodyFiles(directory))
        {
            File.Delete(file);
        }

        var read = await store.ReadBodiesAsync([hash], 400_000, 16, StartsWithBrace, Token);
        Assert.True(read.Succeeded, read.Error);
        Assert.Empty(read.Bodies);
    }
}
