using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.Bench;

/// <summary>
/// What saving to history adds to <c>inu send</c> (M3 acceptance: at most 10 ms). Each save opens
/// its own connection, checks the schema, writes in one transaction, and applies retention, exactly
/// as one CLI run does; only the process start and the native library load are left out, and the
/// cold-process numbers in decision 54 cover those. The store is filled to its 10,000-entry cap
/// first, so every save also prunes, as it will on a machine that has used inu for a while.
/// </summary>
[MemoryDiagnoser]
public class HistoryWriteBenchmarks
{
    private string _directory = "";
    private HistoryRecord _typical = null!;
    private HistoryRecord _largeBody = null!;

    private readonly byte[] _large = new byte[300 * 1024];
    private int _counter;

    [GlobalSetup]
    public async Task SetUpAsync()
    {
        _directory = Path.Combine(Path.GetTempPath(), "inu-bench", Guid.NewGuid().ToString("N"));
        _typical = Record(Encoding.UTF8.GetBytes("{\"items\":[" + string.Join(',', Enumerable.Range(0, 120).Select(i => $"{{\"id\":{i},\"name\":\"shiba {i}\"}}")) + "]}"));
        _largeBody = Record(_large);

        var store = Store();
        for (var i = 0; i < HistoryStoreOptions.DefaultMaxEntries; i++)
        {
            await store.SaveAsync(_typical, CancellationToken.None);
        }
    }

    [GlobalCleanup]
    public void CleanUp() => Directory.Delete(_directory, recursive: true);

    /// <summary>A GET with curl's headers, an Authorization header, and a 3 KB JSON response.</summary>
    [Benchmark(Baseline = true)]
    public Task<HistorySaveResult> SaveTypicalSend() => Store().SaveAsync(_typical, CancellationToken.None);

    /// <summary>
    /// A response over the 256 KB line, so the body goes to a file beside the database. Its first
    /// bytes change every time, so each save hashes and writes a new file rather than finding one.
    /// </summary>
    [Benchmark]
    public Task<HistorySaveResult> SaveSendWith300KBBody()
    {
        BitConverter.TryWriteBytes(_large, ++_counter);
        return Store().SaveAsync(_largeBody, CancellationToken.None);
    }

    /// <summary>What <c>inu history</c> reads: the 20 most recent of 10,000.</summary>
    [Benchmark]
    public Task<HistoryListResult> ListTwentyMostRecent() => Store().ListAsync(new HistoryFilter { Limit = 20 }, CancellationToken.None);

    private HistoryStore Store() => new(new HistoryStoreOptions { Directory = _directory });

    private static HistoryRecord Record(byte[] body)
    {
        var request = new RequestSpec(
            "GET",
            "http://api.test/items?page=1",
            [new("Host", "api.test"), new("Authorization", "Bearer abc.def.ghi"), new("User-Agent", "inu/0.1.0"), new("Accept", "*/*")]);
        var response = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = 200,
            ReasonPhrase = "OK",
            Headers = [new("Content-Type", "application/json"), new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture)), new("Date", "Tue, 08 Dec 2026 01:00:00 GMT")],
            Body = MessageBody.FromBytes(body),
            EncodedSizeBytes = body.Length,
        };
        var timings = new PhaseTimings(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1), null, TimeSpan.FromMilliseconds(0.1), TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(8));
        return new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, default, response, timings, "127.0.0.1:80")], null),
            StartedAt = DateTimeOffset.UnixEpoch,
            Source = HistorySource.Cli,
        };
    }
}
