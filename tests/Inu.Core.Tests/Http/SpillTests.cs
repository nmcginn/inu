using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Core.Tests.Http;

/// <summary>
/// PLAN §4.5's buffering (M19, decision 69): a response body over the spill threshold goes to a
/// temporary file instead of memory, arrives byte for byte, and its file is gone once the result is
/// disposed or the send fails.
/// </summary>
public sealed class SpillTests : IDisposable
{
    private const int SmallThreshold = 64 * 1024;

    private readonly string _root = Path.Join(Path.GetTempPath(), "inu-spill-tests", Guid.NewGuid().ToString("N"));

    private string TempDirectory => Path.Join(_root, "inu");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_body_at_the_threshold_stays_in_memory_and_one_byte_more_goes_to_a_temporary_file()
    {
        var files = new CountingFileSystem();
        var engine = Engine(files);
        await using var server = BodyServer.Start();

        using var atThreshold = await engine.SendAsync(Request(server, "/length", SmallThreshold), SendOptions.Default, Token);
        Assert.False(atThreshold.Response!.Body.IsInFile);
        Assert.Equal(0, files.TemporaryFilesCreated);

        using var over = await engine.SendAsync(Request(server, "/length", SmallThreshold + 1), SendOptions.Default, Token);
        Assert.True(over.Response!.Body.IsInFile);
        Assert.Equal(1, files.TemporaryFilesCreated);
        Assert.Equal(BodyServer.Hash(SmallThreshold + 1), Sha256(over.Response.Body));
        Assert.Equal(SmallThreshold + 1, over.Response.EncodedSizeBytes);
    }

    [Theory]
    [InlineData("/length")]
    [InlineData("/chunked")]
    [InlineData("/close")]
    public async Task A_body_over_the_threshold_arrives_byte_for_byte_whatever_its_framing(string framing)
    {
        var files = new CountingFileSystem();
        await using var server = BodyServer.Start();
        const int size = (3 * 1024 * 1024) + 17;

        using var result = await Engine(files).SendAsync(Request(server, framing, size), SendOptions.Default, Token);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.True(result.Response!.Body.IsInFile);
        Assert.Equal(size, result.Response.Body.Length);
        Assert.Equal(BodyServer.Hash(size), Sha256(result.Response.Body));
        Assert.Equal(1, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task A_chunked_body_that_crosses_the_threshold_part_way_moves_what_it_has_to_the_file()
    {
        var files = new CountingFileSystem();
        await using var server = BodyServer.Start();
        // Four 1 MB chunks against a 2.5 MB threshold: the third chunk crosses it.
        const int size = 4 * 1024 * 1024;

        using var result = await Engine(files, (5 * 1024 * 1024) / 2).SendAsync(Request(server, "/chunked", size), SendOptions.Default, Token);

        Assert.True(result.Response!.Body.IsInFile);
        Assert.Equal(BodyServer.Hash(size), Sha256(result.Response.Body));
    }

    [Fact]
    public async Task A_small_gzip_body_that_decodes_past_the_threshold_keeps_only_its_decoded_form_in_a_file()
    {
        var files = new CountingFileSystem();
        var decoded = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("{\"shiba\":\"inu\"},", 20_000)));
        var gzip = Gzip(decoded);
        Assert.True(gzip.Length < SmallThreshold && decoded.Length > SmallThreshold);
        await using var server = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await connection.WriteAsync($"HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: {gzip.Length}\r\n\r\n");
            await connection.WriteAsync(gzip);
        });

        using var result = await Engine(files).SendAsync(new RequestSpec("GET", server.Url("/gzip"), [new("Host", "x")]), SendOptions.Default, Token);

        Assert.Equal(ContentDecoding.Decoded, result.Response!.Decoding);
        Assert.True(result.Response.Body.IsInFile);
        Assert.Equal(decoded, result.Response.Body.ToArray());
        Assert.Equal(gzip.Length, result.Response.EncodedSizeBytes);
        Assert.Equal(1, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task A_large_gzip_body_frees_its_encoded_file_once_it_is_decoded()
    {
        var files = new CountingFileSystem();
        var decoded = RandomNumberGenerator.GetBytes(SmallThreshold * 3);
        var gzip = Gzip(decoded);
        Assert.True(gzip.Length > SmallThreshold);
        await using var server = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await connection.WriteAsync($"HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: {gzip.Length}\r\n\r\n");
            await connection.WriteAsync(gzip);
        });

        using var result = await Engine(files).SendAsync(new RequestSpec("GET", server.Url("/gzip"), [new("Host", "x")]), SendOptions.Default, Token);

        Assert.Equal(decoded, result.Response!.Body.ToArray());
        Assert.Equal(2, files.TemporaryFilesCreated);
        Assert.Equal(1, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task Disposing_the_result_closes_the_temporary_file_and_reading_afterwards_is_a_bug_not_garbage()
    {
        var files = new CountingFileSystem();
        await using var server = BodyServer.Start();

        var result = await Engine(files).SendAsync(Request(server, "/length", SmallThreshold * 2), SendOptions.Default, Token);
        var body = result.Response!.Body;
        Assert.Equal(1, files.TemporaryFilesOpen);
        result.Dispose();

        Assert.Equal(0, files.TemporaryFilesOpen);
        Assert.Throws<ObjectDisposedException>(() => body.ReadPrefix(10));
        Assert.Empty(Directory.GetFiles(TempDirectory));
    }

    [Fact]
    public async Task Cancelling_mid_download_returns_within_100_ms_and_leaves_no_file()
    {
        var files = new CountingFileSystem();
        var spilled = new TaskCompletionSource();
        await using var server = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await connection.WriteAsync($"HTTP/1.1 200 OK\r\nContent-Length: {SmallThreshold * 10}\r\n\r\n");
            await connection.WriteAsync(new byte[SmallThreshold * 2]);
            spilled.TrySetResult();
            await Task.Delay(Timeout.Infinite, connection.Stopping);
        });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var sending = Engine(files).SendAsync(new RequestSpec("GET", server.Url("/slow"), [new("Host", "x")]), SendOptions.Default, cancel.Token);
        await spilled.Task.WaitAsync(Token);
        while (files.TemporaryFilesCreated == 0)
        {
            await Task.Delay(5, Token);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await cancel.CancelAsync();
        using var result = await sending;

        Assert.True(clock.Elapsed < CiBudgets.Cancel, CiBudgets.CancelTook(clock.ElapsedMilliseconds));
        Assert.Equal(SendOutcome.Cancelled, result.Outcome);
        Assert.Null(result.Response);
        Assert.Equal(0, files.TemporaryFilesOpen);
        Assert.Empty(Directory.GetFiles(TempDirectory));
    }

    [Fact]
    public async Task A_connection_lost_after_spilling_leaves_no_file()
    {
        var files = new CountingFileSystem();
        await using var server = RawServer.Start(async connection =>
        {
            await connection.ReadRequestHeadAsync();
            await connection.WriteAsync($"HTTP/1.1 200 OK\r\nContent-Length: {SmallThreshold * 10}\r\n\r\n");
            await connection.WriteAsync(new byte[SmallThreshold * 3]);
            await connection.CloseGracefullyAsync();
        });

        using var result = await Engine(files).SendAsync(new RequestSpec("GET", server.Url("/cut"), [new("Host", "x")]), SendOptions.Default, Token);

        Assert.Equal(SendOutcome.ConnectionLost, result.Outcome);
        Assert.Equal(1, files.TemporaryFilesCreated);
        Assert.Equal(0, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task A_full_disk_is_a_TempFileFailed_outcome_that_names_the_directory_and_leaves_no_file()
    {
        var files = new FullDiskFileSystem();
        await using var server = BodyServer.Start();

        using var result = await Engine(files).SendAsync(Request(server, "/chunked", SmallThreshold * 3), SendOptions.Default, Token);

        Assert.Equal(SendOutcome.TempFileFailed, result.Outcome);
        Assert.Null(result.Response);
        Assert.Contains($"'{TempDirectory}'", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("No space left on device", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Free some space there, or point TMPDIR (TEMP on Windows) at a folder you can write to.", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, files.TemporaryFilesCreated);
        Assert.Equal(0, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task An_unwritable_temporary_directory_is_a_TempFileFailed_outcome_and_a_small_body_never_notices()
    {
        // A directory can't be made under a regular file, whoever runs the test (root included).
        Directory.CreateDirectory(_root);
        var blocker = Path.Join(_root, "not-a-directory");
        await File.WriteAllTextAsync(blocker, "", Token);
        var engine = new RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System, new SpillSettings(Path.Join(blocker, "inu"), new PhysicalFileSystem()) { ThresholdBytes = SmallThreshold });
        await using var server = BodyServer.Start();

        using var small = await engine.SendAsync(Request(server, "/length", 1000), SendOptions.Default, Token);
        using var large = await engine.SendAsync(Request(server, "/length", SmallThreshold * 2), SendOptions.Default, Token);

        Assert.True(small.Succeeded);
        Assert.Equal(SendOutcome.TempFileFailed, large.Outcome);
        Assert.StartsWith("Couldn't keep the response body: bodies over 64 KB go to a temporary file in", large.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(Path.Join(blocker, "inu"), large.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_spill_settings_every_body_stays_in_memory_as_before()
    {
        await using var server = BodyServer.Start();

        using var result = await new RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System).SendAsync(Request(server, "/chunked", SmallThreshold * 4), SendOptions.Default, Token);

        Assert.False(result.Response!.Body.IsInFile);
        Assert.Equal(BodyServer.Hash(SmallThreshold * 4), Sha256(result.Response.Body));
    }

    [Fact]
    public async Task A_body_in_a_file_reads_the_same_by_range_by_stream_by_copy_and_from_several_threads()
    {
        await using var server = BodyServer.Start();
        const int size = SmallThreshold * 5;
        using var result = await Engine(new CountingFileSystem()).SendAsync(Request(server, "/length", size), SendOptions.Default, Token);
        var body = result.Response!.Body;
        var expected = BodyServer.Bytes(size);

        Assert.Equal(expected, body.ToArray());
        Assert.Equal(expected.AsSpan(1000, 70_000).ToArray(), body.ReadRange(1000, 70_000).ToArray());
        Assert.Equal(expected.AsSpan(size - 10).ToArray(), body.ReadRange(size - 10, 100).ToArray());
        Assert.True(body.ReadRange(size + 5, 10).IsEmpty);

        await using (var stream = body.OpenRead())
        {
            stream.Position = 12_345;
            using var rest = new MemoryStream();
            await stream.CopyToAsync(rest, Token);
            Assert.Equal(expected.AsSpan(12_345).ToArray(), rest.ToArray());
        }

        using var copied = new MemoryStream();
        await body.CopyToAsync(copied, Token, count: 100_000);
        Assert.Equal(expected.AsSpan(0, 100_000).ToArray(), copied.ToArray());

        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(() => Sha256(body), Token)).ToArray();
        Assert.All(await Task.WhenAll(readers), hash => Assert.Equal(BodyServer.Hash(size), hash));
    }

    [Fact]
    public async Task Removing_leftovers_deletes_only_INU_body_files_and_leaves_open_ones_readable()
    {
        var files = new PhysicalFileSystem();
        var spill = new SpillSettings(TempDirectory, files);
        Directory.CreateDirectory(TempDirectory);
        var leftover = Path.Join(TempDirectory, "0123456789abcdef" + PhysicalFileSystem.TemporaryFileSuffix);
        var unrelated = Path.Join(TempDirectory, "notes.txt");
        await File.WriteAllTextAsync(leftover, "from a power cut", Token);
        await File.WriteAllTextAsync(unrelated, "not ours", Token);
        using var open = files.CreateTemporaryFile(TempDirectory);
        await open.AppendAsync("still here"u8.ToArray(), Token);

        var removed = spill.RemoveLeftovers();

        Assert.Equal(1, removed);
        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(unrelated));
        var buffer = new byte[10];
        Assert.Equal(10, open.Read(0, buffer));
        Assert.Equal("still here"u8.ToArray(), buffer);
    }

    [Fact]
    public void Removing_leftovers_from_a_directory_that_doesnt_exist_does_nothing()
    {
        Assert.Equal(0, new SpillSettings(Path.Join(_root, "missing"), new PhysicalFileSystem()).RemoveLeftovers());
    }

    [Fact]
    public void A_temporary_file_is_never_visible_by_name_where_the_platform_allows_it()
    {
        using var file = new PhysicalFileSystem().CreateTemporaryFile(TempDirectory);

        // Unlinked at once on macOS and Linux; on Windows it is there until closed, with delete-on-close.
        Assert.Equal(OperatingSystem.IsWindows() ? 1 : 0, Directory.GetFiles(TempDirectory).Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(TempDirectory));
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RequestEngine Engine(IFileSystem files, int threshold = SmallThreshold) =>
        new(FakeHostResolver.Loopback(), TimeProvider.System, new SpillSettings(TempDirectory, files) { ThresholdBytes = threshold });

    private static RequestSpec Request(RawServer server, string framing, long size) =>
        new("GET", server.Url($"{framing}/{size}"), [new("Host", "x")]);

    internal static string Sha256(MessageBody body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[100_003];
        for (long offset = 0; offset < body.Length;)
        {
            var read = body.Read(offset, buffer);
            hash.AppendData(buffer, 0, read);
            offset += read;
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static byte[] Gzip(byte[] bytes)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(bytes);
        }

        return buffer.ToArray();
    }
}

/// <summary>
/// A raw server whose <c>/length/N</c>, <c>/chunked/N</c>, and <c>/close/N</c> send an N-byte body
/// with that framing, written a megabyte at a time from one buffer, so a 200 MB response costs the
/// server no memory. Every megabyte starts with its own index, so a reordered or repeated part changes the hash.
/// </summary>
internal static class BodyServer
{
    private const int Part = 1024 * 1024;

    private static readonly byte[] Pattern = RandomNumberGenerator.GetBytes(Part);

    public static RawServer Start() => RawServer.Start(async connection =>
    {
        var head = Encoding.ASCII.GetString(await connection.ReadRequestHeadAsync());
        var target = head.Split(' ')[1].Split('/');
        var framing = target[1];
        var size = long.Parse(target[2], System.Globalization.CultureInfo.InvariantCulture);
        var stream = connection.Stream;
        var headers = framing switch
        {
            "length" => $"Content-Length: {size}\r\n",
            "chunked" => "Transfer-Encoding: chunked\r\n",
            _ => "Connection: close\r\n",
        };
        await connection.WriteAsync($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n{headers}\r\n");
        var buffer = new byte[Part];
        for (long offset = 0, index = 0; offset < size; offset += Part, index++)
        {
            var count = (int)Math.Min(Part, size - offset);
            Fill(buffer, index);
            if (framing == "chunked")
            {
                await connection.WriteAsync($"{count:X}\r\n");
            }

            await stream.WriteAsync(buffer.AsMemory(0, count), connection.Stopping);
            if (framing == "chunked")
            {
                await connection.WriteAsync("\r\n");
            }
        }

        if (framing == "chunked")
        {
            await connection.WriteAsync("0\r\n\r\n");
        }

        await connection.CloseGracefullyAsync();
    });

    /// <summary>The body <see cref="Start"/> sends for <paramref name="size"/>, for tests small enough to hold it.</summary>
    public static byte[] Bytes(int size)
    {
        var bytes = new byte[size];
        var buffer = new byte[Part];
        for (int offset = 0, index = 0; offset < size; offset += Part, index++)
        {
            Fill(buffer, index);
            buffer.AsSpan(0, Math.Min(Part, size - offset)).CopyTo(bytes.AsSpan(offset));
        }

        return bytes;
    }

    public static string Hash(long size)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Part];
        for (long offset = 0, index = 0; offset < size; offset += Part, index++)
        {
            Fill(buffer, index);
            hash.AppendData(buffer, 0, (int)Math.Min(Part, size - offset));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Fill(byte[] buffer, long index)
    {
        Pattern.CopyTo(buffer, 0);
        BitConverter.TryWriteBytes(buffer, index);
    }
}
