using Inu.Core.History;
using Inu.Core.Http;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// History keeps requests exactly as sent, sensitive headers included, so any entry can be sent
/// again as it was (decided by the maintainer, decision 51). The database stays on the user's
/// machine; output that travels further, such as <c>--json-result</c>, still redacts them.
/// </summary>
public sealed class HistorySensitiveHeaderTests
{
    private static readonly HttpHeader[] Headers =
    [
        new("Host", "api.test"),
        new("authorization", "Bearer s3cr3t-t0ken-4f9a"),
        new("Cookie", "session=c00kie-value-77e1"),
        new("Proxy-Authorization", "Basic cHJveHk6cGFzc3dvcmQ="),
        new("X-Api-Key", "k3y") { Separator = ":" },
    ];

    [Fact]
    public async Task Sensitive_header_values_read_back_exactly_so_the_request_can_be_sent_again()
    {
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(Record(method: "POST", requestBody: "{}"u8.ToArray(), headers: Headers));
        var request = (await store.GetAsync(id)).Request;

        Assert.True(request.IsComplete);
        Assert.Equal(Headers, request.ToRequestSpec()!.Headers);
    }

    [Fact]
    public async Task Every_redirect_hop_keeps_the_headers_it_sent()
    {
        var store = Store(NewDirectory());
        var record = Record(headers: Headers);
        var hop = record.Result.Exchanges[0];
        // The engine drops Authorization on a change of origin (decision 29); history shows what each hop sent.
        var crossOrigin = hop with { Request = hop.Request with { Url = "http://other.test/", Headers = [Headers[0]] } };
        record = record with { Result = record.Result with { Exchanges = [hop, crossOrigin] } };

        var entry = await store.GetAsync(await store.SaveAsync(record));

        Assert.Equal(Headers, entry.Exchanges[0].Request.Headers);
        Assert.Equal([Headers[0]], entry.Exchanges[1].Request.Headers);
    }

    [Fact]
    public async Task The_values_are_in_the_local_database_as_decided()
    {
        // Pins decision 51, so a change of mind is a deliberate test change rather than a surprise.
        var directory = NewDirectory();

        await Store(directory).SaveAsync(Record(headers: Headers));

        Assert.True(AnyFileContains(directory, "s3cr3t-t0ken-4f9a"));
    }

    [Fact]
    public async Task A_failed_save_never_puts_a_header_value_in_its_message()
    {
        var blocker = Path.Combine(NewDirectory(), "file");
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        await File.WriteAllTextAsync(blocker, "not a directory", Token);

        var saved = await Store(Path.Combine(blocker, "history")).SaveAsync(Record(headers: Headers), Token);

        Assert.False(saved.Saved);
        Assert.DoesNotContain("s3cr3t", saved.Error, StringComparison.Ordinal);
    }
}
