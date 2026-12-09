using System.Globalization;
using Inu.Core.History;
using Inu.Core.Http;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>
/// <see cref="HistoryStore.HasBodyOverCut"/> answers whether saving would cut a body, which is
/// when the CLI reads the keep-full-bodies setting (decision 97). It must agree with what the
/// store actually cuts, for every body a record holds.
/// </summary>
public sealed class HistoryCutTests
{
    private const int CutBytes = 16;

    private static HistoryStore SmallCutStore(string directory) =>
        new(new HistoryStoreOptions { Directory = directory, TruncateBodiesOverBytes = CutBytes });

    private static byte[] Bytes(int count) => [.. Enumerable.Repeat((byte)'x', count)];

    private static ReceivedResponse Response(byte[] body) => new()
    {
        HttpVersion = "HTTP/1.1",
        StatusCode = 302,
        ReasonPhrase = "Found",
        Headers = [new("Location", "/next"), new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture))],
        Body = MessageBody.FromBytes(body),
        EncodedSizeBytes = body.Length,
    };

    /// <summary>A record whose first hop is a redirect with <paramref name="firstHopBody"/>, before the record's own one hop.</summary>
    private static HistoryRecord WithRedirectFirst(byte[] firstHopBody)
    {
        var record = Record();
        var first = record.Result.Exchanges[0] with { Response = Response(firstHopBody) };
        return record with { Result = record.Result with { Exchanges = [first, .. record.Result.Exchanges] } };
    }

    /// <summary>A record whose one hop went through a proxy that answered CONNECT with <paramref name="answerBody"/>.</summary>
    private static HistoryRecord WithTunnelAnswer(byte[] answerBody)
    {
        var record = Record(url: "https://api.test/items");
        var hop = record.Result.Exchanges[0] with
        {
            Response = null,
            Tunnel = new ProxyTunnel("api.test:443", [new("Host", "api.test:443")], "CONNECT api.test:443 HTTP/1.1\r\n\r\n"u8.ToArray(), Response(answerBody) with { StatusCode = 403, ReasonPhrase = "Forbidden" }),
        };
        return record with { Result = new SendResult(SendOutcome.TunnelFailed, [hop], null) };
    }

    public static TheoryData<string, bool> Records() => new()
    {
        { "every body exactly at the cut", false },
        { "a request body over the cut", true },
        { "a response body over the cut", true },
        { "a redirect hop's body over the cut", true },
        { "a proxy's answer to CONNECT over the cut", true },
    };

    private static HistoryRecord Build(string name) => name switch
    {
        "every body exactly at the cut" => Record(requestBody: Bytes(CutBytes), responseBody: Bytes(CutBytes)),
        "a request body over the cut" => Record(method: "POST", requestBody: Bytes(CutBytes + 1)),
        "a response body over the cut" => Record(responseBody: Bytes(CutBytes + 1)),
        "a redirect hop's body over the cut" => WithRedirectFirst(Bytes(CutBytes + 1)),
        "a proxy's answer to CONNECT over the cut" => WithTunnelAnswer(Bytes(CutBytes + 1)),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Records))]
    public async Task A_body_over_the_cut_is_found_wherever_the_record_holds_it_and_the_store_cuts_exactly_those(string name, bool over)
    {
        var record = Build(name);
        var store = SmallCutStore(NewDirectory());

        Assert.Equal(over, store.HasBodyOverCut(record));

        using var entry = await store.GetAsync(await store.SaveAsync(record));
        var bodies = new List<StoredBody> { entry.Request.Body };
        foreach (var exchange in entry.Exchanges)
        {
            bodies.Add(exchange.Request.Body);
            bodies.AddRange(new[] { exchange.Response?.Body, exchange.Tunnel?.Response?.Body }.OfType<StoredBody>());
        }

        Assert.Equal(over, bodies.Any(b => b.Truncated));
    }

    [Fact]
    public void The_answer_is_the_same_for_a_store_that_keeps_bodies_whole()
    {
        var record = Record(responseBody: Bytes(CutBytes + 1));
        var keeping = new HistoryStore(new HistoryStoreOptions { Directory = NewDirectory(), TruncateBodiesOverBytes = CutBytes, KeepFullBodies = true });

        Assert.True(keeping.HasBodyOverCut(record));
    }
}
