using System.Diagnostics;
using System.Globalization;
using System.Text;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;

// inu-history-probe write <directory> <tag> <count> [maxEntries]
//   Saves <count> entries as fast as it can, pruning to [maxEntries] if given. Any failed save is
//   printed to stderr, exit 1.
// inu-history-probe read <directory> <expected> <timeoutMs>
//   Lists every entry until there are <expected>, printing each distinct count seen on one
//   line. Exit 1 on a failed read, a count that went down, or the timeout.
// inu-history-probe load-settings <directory>
//   Loads settings as the GUI does at start (moving settings.json in), printing "notice" or
//   "quiet", then the settings. Exit 1 when the load reports an error.
// inu-history-probe save-settings <directory> <count>
//   Saves settings <count> times, toggling keep-full-bodies. Any failed save is printed to
//   stderr, exit 1.
// inu-history-probe keep-schemas <directory> <count>
//   Keeps <count> GraphQL schemas, each under its own endpoint, as the GUI keeps a fetched one.
//   Any failed save is printed to stderr, exit 1.
if (args.Length == 3 && args[0] == "keep-schemas")
{
    var schemas = new GraphQLSchemaStore(new HistoryStoreOptions { Directory = args[1] });
    var answer = """{"data":{"__schema":{"queryType":{"name":"Query"},"types":[{"kind":"OBJECT","name":"Query","fields":[{"name":"me","args":[],"type":{"kind":"SCALAR","name":"String"}}]},{"kind":"SCALAR","name":"String"}],"directives":[]}}}"""u8.ToArray();
    var packed = GraphQLSchemaStore.Pack(new MemoryStream(answer));
    var schema = GraphQLSchema.FromIntrospection(System.Text.Json.JsonDocument.Parse(answer).RootElement).Schema!;
    var count = int.Parse(args[2], CultureInfo.InvariantCulture);
    for (var i = 0; i < count; i++)
    {
        var endpoint = $"http://probe.test/graphql/{i.ToString(CultureInfo.InvariantCulture)}";
        if (await schemas.SaveAsync(GraphQLSchemaKey.Unscoped(endpoint), new GraphQLCachedSchema(schema, endpoint, DateTimeOffset.UnixEpoch.AddSeconds(i)), packed, CancellationToken.None) is { } error)
        {
            Console.Error.WriteLine($"schema save {i} failed: {error}");
            return 1;
        }
    }

    return 0;
}

if (args.Length >= 2 && args[0] is "load-settings" or "save-settings")
{
    var settings = new SettingsStore(new HistoryStoreOptions { Directory = args[1] });
    if (args[0] == "load-settings")
    {
        var loaded = await settings.LoadAsync(CancellationToken.None);
        if (loaded.Error is not null)
        {
            Console.Error.WriteLine(loaded.Error);
            return 1;
        }

        var s = loaded.Settings;
        Console.WriteLine($"{(loaded.Notice is null ? "quiet" : "notice")} {s.KeepFullHistoryBodies} {s.ProxyMode} {s.Proxy} {string.Join('|', s.OpenCollections)}");
        return 0;
    }

    var saves = int.Parse(args[2], CultureInfo.InvariantCulture);
    for (var i = 0; i < saves; i++)
    {
        if (await settings.SaveAsync(new AppSettings { KeepFullHistoryBodies = i % 2 == 0, OpenCollections = [$"/work/{i}"] }, CancellationToken.None) is { } error)
        {
            Console.Error.WriteLine($"settings save {i} failed: {error}");
            return 1;
        }
    }

    return 0;
}

if (args.Length != 4 && !(args.Length == 5 && args[0] == "write"))
{
    Console.Error.WriteLine("usage: write <dir> <tag> <count> [maxEntries] | read <dir> <expected> <timeoutMs> | load-settings <dir> | save-settings <dir> <count> | keep-schemas <dir> <count>");
    return 2;
}

var options = new HistoryStoreOptions { Directory = args[1] };
var store = new HistoryStore(args.Length == 5 ? options with { MaxEntries = int.Parse(args[4], CultureInfo.InvariantCulture) } : options);

if (args[0] == "write")
{
    var tag = args[2];
    var count = int.Parse(args[3], CultureInfo.InvariantCulture);
    for (var i = 0; i < count; i++)
    {
        var url = $"http://probe.test/{tag}/{i.ToString(CultureInfo.InvariantCulture)}";
        var request = new RequestSpec("POST", url, [new("Host", "probe.test"), new("Content-Length", "5")], "hello"u8.ToArray());
        var response = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = 200,
            ReasonPhrase = "OK",
            Headers = [new("Content-Length", "2")],
            Body = MessageBody.FromBytes(Encoding.ASCII.GetBytes(tag)),
            EncodedSizeBytes = tag.Length,
        };
        var timings = new PhaseTimings(null, TimeSpan.FromMilliseconds(1), null, null, null, null, TimeSpan.FromMilliseconds(2));
        var record = new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, ReadOnlyMemory<byte>.Empty, response, timings, "127.0.0.1:80")], null),
            StartedAt = DateTimeOffset.UnixEpoch.AddSeconds(i),
            Source = HistorySource.Cli,
        };

        var saved = await store.SaveAsync(record, CancellationToken.None);
        if (!saved.Saved)
        {
            Console.Error.WriteLine($"save {i} failed: {saved.Error}");
            return 1;
        }
    }

    return 0;
}

var expected = int.Parse(args[2], CultureInfo.InvariantCulture);
var timeout = Stopwatch.StartNew();
var seen = new List<int>();
while (timeout.ElapsedMilliseconds < int.Parse(args[3], CultureInfo.InvariantCulture))
{
    var listed = await store.ListAsync(new HistoryFilter(), CancellationToken.None);
    if (!listed.Succeeded)
    {
        Console.Error.WriteLine($"read failed: {listed.Error}");
        return 1;
    }

    var count = listed.Entries.Count;
    if (seen.Count > 0 && count < seen[^1])
    {
        Console.Error.WriteLine($"the count went down from {seen[^1]} to {count}");
        return 1;
    }

    if (seen.Count == 0 || count != seen[^1])
    {
        seen.Add(count);
    }

    if (count == expected)
    {
        Console.WriteLine(string.Join(' ', seen));
        return 0;
    }

    await Task.Delay(5);
}

Console.Error.WriteLine($"timed out at {(seen.Count == 0 ? 0 : seen[^1])} of {expected} entries");
return 1;
