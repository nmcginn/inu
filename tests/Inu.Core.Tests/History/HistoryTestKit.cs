using System.Globalization;
using System.Text;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Secrets;

namespace Inu.Core.Tests.History;

/// <summary>Temporary history directories, stores over them, and records to save.</summary>
internal static class HistoryTestKit
{
    /// <summary>This test process's directories; <see cref="Http.ServerFixture"/> deletes the root when the run ends.</summary>
    public static readonly string Root =
        Path.Combine(Path.GetTempPath(), "inu-core-tests", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

    public static string NewDirectory() => Path.Combine(Root, Guid.NewGuid().ToString("N"));

    public static HistoryStore Store(string directory, ISecretStore? secrets = null) =>
        new(new HistoryStoreOptions { Directory = directory, Secrets = secrets ?? new UnavailableSecretStore() });

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A completed one-hop send, built by hand so the test controls every field.</summary>
    public static HistoryRecord Record(
        string url = "http://api.test/items",
        string method = "GET",
        int status = 200,
        byte[]? requestBody = null,
        byte[]? responseBody = null,
        DateTimeOffset? startedAt = null,
        IReadOnlyList<HttpHeader>? headers = null)
    {
        var request = new RequestSpec(method, url, headers ?? [new("Host", "api.test"), new("Accept", "*/*")], requestBody ?? []);
        var body = responseBody ?? "{\"ok\":true}"u8.ToArray();
        var response = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = status,
            ReasonPhrase = status == 200 ? "OK" : "Other",
            Headers = [new("Content-Type", "application/json"), new("content-length", body.Length.ToString(CultureInfo.InvariantCulture))],
            Body = body,
            EncodedSizeBytes = body.Length,
        };
        var timings = new PhaseTimings(TimeSpan.FromTicks(1234), TimeSpan.FromTicks(5678), null, TimeSpan.FromTicks(91), TimeSpan.FromTicks(1011), TimeSpan.FromTicks(1213), TimeSpan.FromTicks(141516));
        return new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, Encoding.ASCII.GetBytes("ignored head"), response, timings, "127.0.0.1:80")], null),
            StartedAt = startedAt ?? new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero),
            Source = HistorySource.Cli,
        };
    }

    public static async Task<string> SaveAsync(this HistoryStore store, HistoryRecord record)
    {
        var saved = await store.SaveAsync(record, Token);
        Assert.True(saved.Saved, saved.Error);
        return saved.Id!;
    }

    public static async Task<HistoryEntry> GetAsync(this HistoryStore store, string id)
    {
        var got = await store.GetAsync(id, Token);
        Assert.True(got.Succeeded, got.Error);
        Assert.NotNull(got.Entry);
        return got.Entry;
    }

    public static async Task<IReadOnlyList<HistorySummary>> ListAsync(this HistoryStore store, HistoryFilter? filter = null)
    {
        var listed = await store.ListAsync(filter ?? new HistoryFilter(), Token);
        Assert.True(listed.Succeeded, listed.Error);
        return listed.Entries;
    }

    /// <summary>Every file under <paramref name="directory"/>: the database, its WAL and shared-memory files, and body files.</summary>
    public static IReadOnlyList<string> AllFiles(string directory) =>
        Directory.Exists(directory) ? [.. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)] : [];

    public static IReadOnlyList<string> BodyFiles(string directory) =>
        AllFiles(directory).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == HistoryLocation.BodiesDirectoryName).ToList();

    /// <summary>True when <paramref name="needle"/> appears in any file under <paramref name="directory"/>, as UTF-8 or UTF-16.</summary>
    public static bool AnyFileContains(string directory, string needle)
    {
        var utf8 = Encoding.UTF8.GetBytes(needle);
        var utf16 = Encoding.Unicode.GetBytes(needle);
        return AllFiles(directory).Any(f =>
        {
            var bytes = File.ReadAllBytes(f);
            return bytes.AsSpan().IndexOf(utf8) >= 0 || bytes.AsSpan().IndexOf(utf16) >= 0;
        });
    }
}
