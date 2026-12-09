using System.IO.Compression;
using System.Text;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Tests.Http;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.History;

/// <summary>What goes into history comes back out exactly: the request, every hop, and every body (PLAN §4.4).</summary>
public sealed class HistoryRoundTripTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task A_request_read_back_from_history_reaches_the_echo_server_byte_for_byte_as_the_original()
    {
        // Mixed case, duplicates, a custom separator, a GET with a body: everything wire fidelity protects.
        var request = new RequestSpec(
            "GET",
            Server.Url("/echo?q=%2F&x=1"),
            [
                new("Host", $"127.0.0.1:{Server.HttpPort}"),
                new("x-lower", "1"),
                new("X-UPPER", "2"),
                new("x-lower", "3"),
                new("X-Tight", "4") { Separator = ":" },
                new("Content-Length", "11"),
            ],
            "hello world"u8.ToArray());
        var original = await Send.Async(request);
        Assert.True(original.Succeeded, original.ErrorMessage);
        var store = Store(NewDirectory());
        var id = await store.SaveAsync(new HistoryRecord
        {
            Request = request,
            Options = SendOptions.Default,
            Result = original,
            StartedAt = DateTimeOffset.UnixEpoch,
            Source = HistorySource.Cli,
        });

        var entry = await store.GetAsync(id);
        var again = await Send.Async(entry.Request.ToRequestSpec()!);

        Assert.True(entry.Request.IsComplete);
        Assert.Equal(original.Response!.Body.ToArray(), again.Response!.Body.ToArray());
        Assert.Equal(original.Response.Body.ToArray(), entry.Exchanges[0].Response!.Body.Content.ToArray());
    }

    [Fact]
    public async Task Every_hop_header_and_timing_reads_back_exactly()
    {
        var request = new RequestSpec("PURGE", "http://api.test/a", [new("Host", "api.test"), new("x-a", "1"), new("X-A", "2")]);
        var redirect = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.1",
            StatusCode = 307,
            ReasonPhrase = "",
            Headers = [new("location", "/b"), new("Set-Thing", "x"), new("set-thing", "y")],
            Interim = [new InterimResponse(100, "Continue", [new("X-Interim", "1")])],
            Body = MessageBody.Empty,
            EncodedSizeBytes = 0,
        };
        var final = new ReceivedResponse
        {
            HttpVersion = "HTTP/1.0",
            StatusCode = 299,
            ReasonPhrase = "Custom Reason",
            Headers = [new("Content-Encoding", "gzip"), new("TRANSFER-ENCODING", "chunked")],
            Trailers = [new("X-Checksum", "abc")],
            Body = MessageBody.FromBytes("decoded"u8.ToArray()),
            EncodedSizeBytes = 27,
            Decoding = ContentDecoding.Decoded,
        };
        var second = request with { Url = "http://api.test/b" };
        var hop1 = new PhaseTimings(TimeSpan.FromTicks(1), TimeSpan.FromTicks(2), null, TimeSpan.FromTicks(4), TimeSpan.FromTicks(5), null, TimeSpan.FromTicks(7));
        var hop2 = new PhaseTimings(null, TimeSpan.FromTicks(22), TimeSpan.FromTicks(33), TimeSpan.FromTicks(44), TimeSpan.FromTicks(55), TimeSpan.FromTicks(66), TimeSpan.FromTicks(77));
        var options = new SendOptions
        {
            FollowRedirects = true,
            MaxRedirects = 3,
            KeepMethodOnRedirect = true,
            TimeoutMs = 1500,
            AllowInvalidCertificates = true,
            DecodeContent = false,
            DefaultHeaderNames = new HashSet<string>(["Host", "Accept"], StringComparer.OrdinalIgnoreCase),
        };
        var started = new DateTimeOffset(2026, 12, 8, 1, 2, 3, 456, TimeSpan.Zero);
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(new HistoryRecord
        {
            Request = request,
            Options = options,
            Result = new SendResult(SendOutcome.Completed, [new Exchange(request, default, redirect, hop1, "10.0.0.1:80"), new Exchange(second, default, final, hop2, "[::1]:80")], null),
            StartedAt = started,
            Source = HistorySource.Gui,
        });
        var entry = await store.GetAsync(id);

        Assert.Equal(id, entry.Id);
        Assert.Equal(started, entry.StartedAt);
        Assert.Equal(HistorySource.Gui, entry.Source);
        Assert.Equal(SendOutcome.Completed, entry.Outcome);
        var resent = entry.Request.ToRequestSpec()!;
        Assert.Equal((request.Method, request.Url), (resent.Method, resent.Url));
        Assert.Equal(request.Headers, resent.Headers);
        Assert.Equal(options with { DefaultHeaderNames = entry.Options.DefaultHeaderNames }, entry.Options);
        Assert.True(options.DefaultHeaderNames.SetEquals(entry.Options.DefaultHeaderNames));
        Assert.Equal(2, entry.Exchanges.Count);
        Assert.Equal("http://api.test/b", entry.Exchanges[1].Request.Url);
        Assert.Equal(hop1, entry.Exchanges[0].Timings);
        Assert.Equal(hop2, entry.Exchanges[1].Timings);
        Assert.Equal("[::1]:80", entry.Exchanges[1].RemoteAddress);

        var first = entry.Exchanges[0].Response!;
        Assert.Equal(redirect.Headers, first.Headers);
        Assert.Equal("", first.ReasonPhrase);
        var interim = Assert.Single(first.Interim);
        Assert.Equal((100, "Continue"), (interim.StatusCode, interim.ReasonPhrase));
        Assert.Equal(redirect.Interim[0].Headers, interim.Headers);

        var last = entry.Exchanges[1].Response!;
        Assert.Equal(("HTTP/1.0", 299, "Custom Reason"), (last.HttpVersion, last.StatusCode, last.ReasonPhrase));
        Assert.Equal(final.Headers, last.Headers);
        Assert.Equal(final.Trailers, last.Trailers);
        Assert.Equal("decoded"u8.ToArray(), last.Body.Content.ToArray());
        Assert.Equal((27L, ContentDecoding.Decoded), (last.EncodedSizeBytes, last.Decoding));
    }

    [Fact]
    public async Task A_send_that_got_no_response_is_saved_with_how_it_ended()
    {
        var request = Send.Request("GET", "http://127.0.0.1:1/nothing-listens");
        var result = await Send.Async(request);
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(new HistoryRecord { Request = request, Options = SendOptions.Default, Result = result, StartedAt = DateTimeOffset.UnixEpoch, Source = HistorySource.Cli });
        var entry = await store.GetAsync(id);
        var summary = Assert.Single(await store.ListAsync());

        Assert.Equal(SendOutcome.ConnectFailed, entry.Outcome);
        Assert.Equal(result.ErrorMessage, entry.ErrorMessage);
        Assert.Null(entry.Exchanges.Single().Response);
        Assert.Null(summary.StatusCode);
        Assert.Null(summary.ResponseBodySizeBytes);
        Assert.Equal(SendOutcome.ConnectFailed, summary.Outcome);
    }

    [Fact]
    public async Task A_request_the_engine_refused_is_saved_even_with_no_hops()
    {
        var request = Send.Request("GET", "ftp://example.test/file");
        var result = await Send.Async(request);
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(new HistoryRecord { Request = request, Options = SendOptions.Default, Result = result, StartedAt = DateTimeOffset.UnixEpoch, Source = HistorySource.Cli });
        var entry = await store.GetAsync(id);

        Assert.Equal(SendOutcome.InvalidRequest, entry.Outcome);
        Assert.Empty(entry.Exchanges);
        Assert.Equal("ftp://example.test/file", entry.Request.Url);
        Assert.Equal("", Assert.Single(await store.ListAsync()).Host);
    }

    [Fact]
    public async Task A_cancelled_send_is_recorded_as_cancelled()
    {
        var record = Record() with { Result = new SendResult(SendOutcome.Cancelled, [], "The request was cancelled.") };
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(record);

        Assert.Equal(SendOutcome.Cancelled, (await store.GetAsync(id)).Outcome);
    }

    [Fact]
    public async Task Ids_are_eight_lowercase_hex_digits_and_unique()
    {
        var store = Store(NewDirectory());
        var ids = new List<string>();
        for (var i = 0; i < 50; i++)
        {
            ids.Add(await store.SaveAsync(Record()));
        }

        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{8}$", id));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public async Task An_id_that_is_already_taken_is_drawn_again()
    {
        var directory = NewDirectory();
        var draws = new Queue<string>(["aaaaaaaa", "aaaaaaaa", "bbbbbbbb"]);
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, NewId = draws.Dequeue });

        var first = await store.SaveAsync(Record());
        var second = await store.SaveAsync(Record());

        Assert.Equal("aaaaaaaa", first);
        Assert.Equal("bbbbbbbb", second);
        Assert.Equal(2, (await store.ListAsync()).Count);
    }

    [Fact]
    public async Task An_unknown_id_reads_as_no_entry_not_an_error()
    {
        var store = Store(NewDirectory());
        await store.SaveAsync(Record());

        var got = await store.GetAsync("00000000", Token);

        Assert.True(got.Succeeded);
        Assert.Null(got.Entry);
    }

    [Fact]
    public async Task Reading_a_store_that_doesnt_exist_yet_is_empty_and_creates_nothing()
    {
        var directory = NewDirectory();
        var store = Store(directory);

        Assert.Empty(await store.ListAsync());
        Assert.Null((await store.GetAsync("abcdef12", Token)).Entry);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task The_database_is_in_WAL_mode_so_readers_never_block_the_writer()
    {
        var directory = NewDirectory();
        await Store(directory).SaveAsync(Record());

        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Join(directory, "history.db")};Pooling=False");
        await connection.OpenAsync(Token);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";

        Assert.Equal("wal", await command.ExecuteScalarAsync(Token));
    }

    [Fact]
    public async Task Many_saves_one_connection_at_a_time_keep_the_WAL_small()
    {
        // Each CLI run opens, saves, and closes as the only connection. SQLite then checkpoints on
        // close; with that turned off the WAL grew without bound, past 290 MB (decision 54).
        var directory = NewDirectory();
        for (var i = 0; i < 300; i++)
        {
            await Store(directory).SaveAsync(Record(responseBody: HistoryRoundTripTests.Filled(16 * 1024, (byte)i)));
        }

        var wal = Path.Join(directory, "history.db-wal");
        Assert.True(!File.Exists(wal) || new FileInfo(wal).Length < 4 * 1024 * 1024, "The WAL kept growing.");
    }

    [Fact]
    public async Task Unicode_in_the_path_and_query_and_an_explicit_port_are_kept_as_typed()
    {
        var url = "http://[::1]:8443/café/犬?q=ü";
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(Record(url: url));

        Assert.Equal(url, (await store.GetAsync(id)).Request.Url);
        Assert.Equal("::1", Assert.Single(await store.ListAsync()).Host);
    }

    public static TheoryData<string, byte[]> AwkwardBodies() => new()
    {
        { "empty", [] },
        { "latin-1", Encoding.Latin1.GetBytes("café über") },
        { "shift_jis", [0x83, 0x56, 0x83, 0x6F, 0x8C, 0xA2] },
        { "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0xFF] },
        { "gzip", Gzip("{\"compressed\":true}") },
        { "just under 256 KB", Filled(256 * 1024, 0x41) },
        { "just over 256 KB", Filled((256 * 1024) + 1, 0x42) },
    };

    [Theory]
    [MemberData(nameof(AwkwardBodies))]
    public async Task Request_and_response_bodies_read_back_byte_for_byte(string kind, byte[] body)
    {
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(Record(method: "POST", requestBody: body, responseBody: body));
        var entry = await store.GetAsync(id);

        Assert.True(body.AsSpan().SequenceEqual(entry.Request.Body.Content.ReadAll().Span), kind);
        Assert.True(body.AsSpan().SequenceEqual(entry.Exchanges[0].Response!.Body.Content.ReadAll().Span), kind);
        Assert.Equal(body.Length, entry.Request.Body.OriginalSizeBytes);
        Assert.False(entry.Request.Body.Truncated);
    }

    [Theory]
    [InlineData(204)]
    [InlineData(304)]
    public async Task A_bodiless_status_reads_back_with_an_empty_body(int status)
    {
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(Record(status: status, responseBody: []));
        var response = (await store.GetAsync(id)).Exchanges[0].Response!;

        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Body.Content.IsEmpty);
        Assert.True(response.Body.IsComplete);
        Assert.Equal(0, Assert.Single(await store.ListAsync()).ResponseBodySizeBytes);
    }

    [Fact]
    public async Task Bodies_up_to_256_KB_stay_in_the_database_and_larger_ones_become_files_named_by_hash()
    {
        var directory = NewDirectory();
        var store = Store(directory);

        await store.SaveAsync(Record(responseBody: Filled(256 * 1024, 0x61)));
        Assert.Empty(BodyFiles(directory));

        var large = Filled((256 * 1024) + 1, 0x62);
        await store.SaveAsync(Record(responseBody: large));
        var file = Assert.Single(BodyFiles(directory));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(large)), Path.GetFileName(file));
        Assert.Equal(large, await File.ReadAllBytesAsync(file, Token));
    }

    [Fact]
    public async Task The_same_large_body_saved_twice_is_stored_once()
    {
        var directory = NewDirectory();
        var store = Store(directory);
        var body = Filled(300 * 1024, 0x63);

        // As the request body and the response body, in two entries.
        await store.SaveAsync(Record(method: "PUT", requestBody: body, responseBody: body));
        await store.SaveAsync(Record(method: "PUT", requestBody: body, responseBody: body));

        Assert.Single(BodyFiles(directory));
    }

    [Fact]
    public async Task A_20_MB_single_line_JSON_body_is_kept_to_its_first_8_MB_and_says_so()
    {
        var directory = NewDirectory();
        var store = Store(directory);
        var body = LargeJson(20 * 1024 * 1024);

        var id = await store.SaveAsync(Record(responseBody: body));
        var stored = (await store.GetAsync(id)).Exchanges[0].Response!.Body;

        Assert.True(stored.Truncated);
        Assert.False(stored.IsComplete);
        Assert.Equal(body.Length, stored.OriginalSizeBytes);
        Assert.Equal(8 * 1024 * 1024, stored.Content.Length);
        Assert.True(body.AsSpan(0, 8 * 1024 * 1024).SequenceEqual(stored.Content.ReadAll().Span));
        Assert.Equal(8 * 1024 * 1024, new FileInfo(Assert.Single(BodyFiles(directory))).Length);
        // The listing reports the size the user received, not the size kept.
        Assert.Equal(body.Length, Assert.Single(await store.ListAsync()).ResponseBodySizeBytes);
    }

    [Fact]
    public async Task Opting_in_keeps_a_body_over_8_MB_whole()
    {
        var directory = NewDirectory();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = directory, KeepFullBodies = true });
        var body = LargeJson(9 * 1024 * 1024);

        var id = await store.SaveAsync(Record(responseBody: body));
        var stored = (await store.GetAsync(id)).Exchanges[0].Response!.Body;

        Assert.True(stored.IsComplete);
        Assert.Equal(body, stored.Content.ToArray());
    }

    [Fact]
    public async Task A_truncated_request_body_cant_be_sent_again_as_it_was()
    {
        var store = Store(NewDirectory());

        var id = await store.SaveAsync(Record(method: "POST", requestBody: Filled((8 * 1024 * 1024) + 1, 0x64)));
        var request = (await store.GetAsync(id)).Request;

        Assert.False(request.IsComplete);
        Assert.Null(request.ToRequestSpec());
    }

    [Fact]
    public async Task A_body_file_deleted_behind_the_stores_back_reads_as_missing_not_as_an_error()
    {
        var directory = NewDirectory();
        var store = Store(directory);
        var id = await store.SaveAsync(Record(responseBody: Filled(400 * 1024, 0x65)));
        File.Delete(Assert.Single(BodyFiles(directory)));

        var body = (await store.GetAsync(id)).Exchanges[0].Response!.Body;

        Assert.True(body.Missing);
        Assert.True(body.Content.IsEmpty);
        Assert.Equal(400 * 1024, body.OriginalSizeBytes);
    }

    internal static byte[] Filled(int length, byte value)
    {
        var bytes = new byte[length];
        bytes.AsSpan().Fill(value);
        return bytes;
    }

    /// <summary>One line of minified JSON, exactly <paramref name="sizeBytes"/> long.</summary>
    internal static byte[] LargeJson(int sizeBytes)
    {
        var json = new byte[sizeBytes];
        json.AsSpan().Fill((byte)'1');
        "[1"u8.CopyTo(json);
        for (var i = 3; i < sizeBytes - 1; i += 2)
        {
            json[i - 1] = (byte)',';
        }

        json[^1] = (byte)']';
        return json;
    }

    private static byte[] Gzip(string text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return output.ToArray();
    }
}
