using Inu.Core.History;
using Inu.Core.Http;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary><c>inu history</c>'s filters: host, status, and time (PLAN §4.3), oldest first.</summary>
public sealed class HistoryListTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static async Task<HistoryStore> SeededAsync()
    {
        var store = Store(NewDirectory());
        await store.SaveAsync(Record(url: "http://api.test/a", status: 200, startedAt: Noon.AddHours(-3)));
        await store.SaveAsync(Record(url: "https://API.test:8443/b", status: 404, startedAt: Noon.AddHours(-2)));
        await store.SaveAsync(Record(url: "http://other.test/c", status: 503, startedAt: Noon.AddHours(-1)));
        await store.SaveAsync(Record(url: "http://犬.test/d", status: 201, startedAt: Noon));
        return store;
    }

    private static async Task<IEnumerable<string>> UrlsAsync(HistoryStore store, HistoryFilter filter) =>
        (await store.ListAsync(filter)).Select(e => e.Url);

    [Fact]
    public async Task Entries_are_listed_oldest_first_with_their_summary()
    {
        var store = await SeededAsync();

        var entries = await store.ListAsync();

        Assert.Equal(["http://api.test/a", "https://API.test:8443/b", "http://other.test/c", "http://犬.test/d"], entries.Select(e => e.Url));
        var first = entries[0];
        Assert.Equal((Noon.AddHours(-3), HistorySource.Cli, "GET", "api.test", SendOutcome.Completed, 200), (first.StartedAt, first.Source, first.Method, first.Host, first.Outcome, first.StatusCode));
        Assert.Equal(TimeSpan.FromTicks(141516), first.Total);
        Assert.Equal(11, first.ResponseBodySizeBytes);
    }

    [Fact]
    public async Task A_limit_keeps_the_most_recent_matches()
    {
        var store = await SeededAsync();

        Assert.Equal(["http://other.test/c", "http://犬.test/d"], await UrlsAsync(store, new HistoryFilter { Limit = 2 }));
    }

    [Theory]
    [InlineData("api.test")]
    [InlineData("API.TEST")]
    public async Task The_host_filter_matches_exactly_ignoring_case_and_port(string host)
    {
        var store = await SeededAsync();

        Assert.Equal(["http://api.test/a", "https://API.test:8443/b"], await UrlsAsync(store, new HistoryFilter { Host = host }));
    }

    [Fact]
    public async Task A_unicode_host_matches_its_IDN_form()
    {
        var store = await SeededAsync();

        Assert.Equal(["http://犬.test/d"], await UrlsAsync(store, new HistoryFilter { Host = "犬.test" }));
        Assert.Equal(["http://犬.test/d"], await UrlsAsync(store, new HistoryFilter { Host = "xn--d4x.test" }));
    }

    [Fact]
    public async Task The_status_filter_takes_a_code_or_a_class()
    {
        var store = await SeededAsync();

        Assert.Equal(["https://API.test:8443/b"], await UrlsAsync(store, new HistoryFilter { Status = (404, 404) }));
        Assert.Equal(["http://api.test/a", "http://犬.test/d"], await UrlsAsync(store, new HistoryFilter { Status = (200, 299) }));
    }

    [Fact]
    public async Task A_send_with_no_response_never_matches_a_status_filter()
    {
        var store = Store(NewDirectory());
        await store.SaveAsync(Record() with { Result = new SendResult(SendOutcome.TimedOut, [], "timed out") });

        Assert.Empty(await store.ListAsync(new HistoryFilter { Status = (100, 599) }));
        Assert.Single(await store.ListAsync());
    }

    [Fact]
    public async Task Since_is_inclusive_and_until_is_exclusive()
    {
        var store = await SeededAsync();

        Assert.Equal(
            ["https://API.test:8443/b", "http://other.test/c"],
            await UrlsAsync(store, new HistoryFilter { Since = Noon.AddHours(-2), Until = Noon }));
    }

    [Fact]
    public async Task Filters_combine()
    {
        var store = await SeededAsync();

        Assert.Equal(
            ["https://API.test:8443/b"],
            await UrlsAsync(store, new HistoryFilter { Host = "api.test", Status = (400, 499), Since = Noon.AddDays(-1) }));
    }

    [Fact]
    public async Task An_id_filter_finds_exactly_that_entry_or_nothing()
    {
        var store = Store(NewDirectory());
        var first = await store.SaveAsync(Record(url: "http://api.test/a"));
        await store.SaveAsync(Record(url: "http://api.test/b"));

        Assert.Equal(["http://api.test/a"], await UrlsAsync(store, new HistoryFilter { Id = first }));
        Assert.Empty(await store.ListAsync(new HistoryFilter { Id = "00000000" }));
    }

    [Theory]
    [InlineData("7f3a2c01", true)]
    [InlineData("0", true)]
    [InlineData("00000000000000000000000000000000", true)]
    [InlineData("000000000000000000000000000000000", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("7F3A2C01", false)]
    [InlineData("7f3a2c0g", false)]
    [InlineData(" 7f3a2c01", false)]
    [InlineData("7f3a-2c01", false)]
    public void An_id_is_well_formed_when_it_is_1_to_32_lowercase_hex_digits(string? id, bool wellFormed) =>
        Assert.Equal(wellFormed, HistoryIds.IsWellFormed(id));
}
