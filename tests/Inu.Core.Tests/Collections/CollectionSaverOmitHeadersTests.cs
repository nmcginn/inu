using System.Globalization;
using System.Text;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// A history entry sent without INU's <c>User-Agent</c> or <c>Accept</c>, saved into a collection
/// (M25, decision 122): the saved request names them in Bruno's <c>omitHeaders</c>, written as
/// filestore writes it in YAML and as <c>jsonToBru</c> writes it in <c>.bru</c>, so it prepares to
/// exactly the headers that were sent, and there's nothing left to say about them.
/// </summary>
public sealed class CollectionSaverOmitHeadersTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static readonly HttpHeader Host = new("Host", "api.test");
    private static readonly HttpHeader UserAgent = new("User-Agent", RequestDefaults.UserAgent);
    private static readonly HttpHeader Accept = new("Accept", "*/*");

    /// <summary>A new collection in <paramref name="format"/> (<c>yml</c> or <c>bru</c>) with one folder, <c>api/</c>, and optionally a header every request gets.</summary>
    private static string NewCollection(string format, (string Name, string Value)? collectionHeader = null)
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        if (format == "yml")
        {
            File.WriteAllText(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n"
                + (collectionHeader is { } h ? $"\nrequest:\n  headers:\n    - name: {h.Name}\n      value: {h.Value}\n" : ""));
        }
        else
        {
            File.WriteAllText(Path.Join(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Saved\",\n  \"type\": \"collection\"\n}\n");
            if (collectionHeader is { } h)
            {
                File.WriteAllText(Path.Join(root, "collection.bru"), $"headers {{\n  {h.Name}: {h.Value}\n}}\n");
            }
        }

        return root;
    }

    private static async Task<Inu.Core.History.HistoryEntry> EntryAsync(string method, byte[] body, params HttpHeader[] headers)
    {
        var store = Store(NewDirectory());
        var id = await store.SaveAsync(Record("http://api.test/items", method, requestBody: body, headers: headers));
        return await store.GetAsync(id);
    }

    private static async Task<PreparedRequest> PrepareAsync(string root, string file)
    {
        var opened = await CollectionFormats.OpenAsync(root, Disk, Token);
        var collection = Assert.IsType<CollectionTree>(opened.Collection);
        var request = collection.Root.Items.OfType<CollectionFolder>().Single().Items.OfType<CollectionRequest>().Single(r => r.Path == file);
        var prepared = await CollectionRequestPreparer.PrepareAsync(collection, request, Disk, Token);
        return Assert.IsType<PreparedRequest>(prepared.Request);
    }

    private static string Length(byte[] body) => body.Length.ToString(CultureInfo.InvariantCulture);

    /// <summary>Which defaults the entry went without, and the <c>omitHeaders</c> each format writes for it.</summary>
    public static TheoryData<string, string, string> WentWithout => new()
    {
        { "yml", "User-Agent", "  forwardAuthorizationHeader: true\n  omitHeaders:\n    - User-Agent\n" },
        { "yml", "Accept", "  forwardAuthorizationHeader: true\n  omitHeaders:\n    - Accept\n" },
        { "yml", "User-Agent,Accept", "  forwardAuthorizationHeader: true\n  omitHeaders:\n    - User-Agent\n    - Accept\n" },
        { "bru", "User-Agent", "  maxRedirects: 50\n  omitHeaders: [\n    User-Agent\n  ]\n}\n" },
        { "bru", "Accept", "  maxRedirects: 50\n  omitHeaders: [\n    Accept\n  ]\n}\n" },
        { "bru", "User-Agent,Accept", "  maxRedirects: 50\n  omitHeaders: [\n    User-Agent\n    Accept\n  ]\n}\n" },
    };

    [Theory]
    [MemberData(nameof(WentWithout))]
    public async Task An_entry_sent_without_INU_s_defaults_is_saved_going_without_them_and_prepares_to_exactly_the_headers_sent(string format, string without, string settingsEnd)
    {
        var root = NewCollection(format);
        var omitted = without.Split(',');
        var body = "{\"ok\":true}"u8.ToArray();
        HttpHeader[] sent =
        [
            Host, .. new[] { UserAgent, Accept }.Where(h => !omitted.Contains(h.Name)),
            new("X-Trace", "7"), new("Content-Length", Length(body)), new("Content-Type", "application/json"),
        ];
        var entry = await EntryAsync("POST", body, sent);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Without", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Empty(saved.Notes);
        var text = await File.ReadAllTextAsync(saved.FilePath!, Token);
        Assert.EndsWith(settingsEnd, text, StringComparison.Ordinal);
        var prepared = await PrepareAsync(root, saved.FilePath!);
        Assert.Equal(sent, prepared.ToRequestSpec().Headers);
        Assert.Equal(body, prepared.Body.ToArray());
    }

    [Theory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task An_entry_sent_with_INU_s_defaults_writes_no_omitHeaders(string format)
    {
        var root = NewCollection(format);
        HttpHeader[] sent = [Host, UserAgent, Accept, new("X-Trace", "7")];
        var entry = await EntryAsync("GET", [], sent);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "With", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Empty(saved.Notes);
        Assert.DoesNotContain("omitHeaders", await File.ReadAllTextAsync(saved.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(sent, (await PrepareAsync(root, saved.FilePath!)).ToRequestSpec().Headers);
    }

    [Theory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task A_default_sent_in_another_case_with_another_value_or_out_of_place_is_the_request_s_own_and_nothing_is_omitted(string format)
    {
        var root = NewCollection(format);

        // Neither leads, so each is a row of the request's own, and a header of its own is never left out.
        HttpHeader[] sent = [Host, new("X-Trace", "7"), new("user-agent", "curl/8.11.1"), new("ACCEPT", "*/*")];
        var entry = await EntryAsync("GET", [], sent);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Own", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Empty(saved.Notes);
        Assert.DoesNotContain("omitHeaders", await File.ReadAllTextAsync(saved.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(sent, (await PrepareAsync(root, saved.FilePath!)).ToRequestSpec().Headers);
    }

    [Theory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task A_User_Agent_the_collection_gives_is_still_sent_and_said_since_Bruno_keeps_a_header_set_above(string format)
    {
        // Bruno's omitHeaders never leaves out a header the request sends itself, a collection's
        // included (decision 120), so the saved file names User-Agent and still sends the collection's.
        var root = NewCollection(format, ("User-Agent", "team-tool/2"));
        HttpHeader[] sent = [Host, Accept];
        var entry = await EntryAsync("GET", [], sent);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Team", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(["It also sends User-Agent, which its folder or the collection gives every request in it."], saved.Notes);
        Assert.Contains("omitHeaders", await File.ReadAllTextAsync(saved.FilePath!, Token), StringComparison.Ordinal);
        var prepared = await PrepareAsync(root, saved.FilePath!);
        Assert.Equal([Host, Accept, new("User-Agent", "team-tool/2")], prepared.ToRequestSpec().Headers);
    }

    [Fact]
    public async Task A_secret_header_and_omitHeaders_go_together_and_the_secret_s_value_is_never_written()
    {
        var root = NewCollection("yml");
        var token = "Bearer s3cr3t-" + Guid.NewGuid().ToString("N");
        HttpHeader[] sent = [Host, new("Authorization", token)];
        var entry = await EntryAsync("GET", [], sent);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Secret", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(["Authorization is saved as {{authorization}}, not its value. Set authorization in an environment to send it."], saved.Notes);
        var bytes = await File.ReadAllBytesAsync(saved.FilePath!, Token);
        Assert.DoesNotContain(token, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.EndsWith("  omitHeaders:\n    - User-Agent\n    - Accept\n", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal([Host, new("Authorization", "{{authorization}}")], (await PrepareAsync(root, saved.FilePath!)).ToRequestSpec().Headers);
    }
}
