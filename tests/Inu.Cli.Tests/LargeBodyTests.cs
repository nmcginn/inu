using System.Text;
using System.Text.Json;
using Inu.Cli.Send;
using Inu.Core.History;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// M19 in the CLI (decisions 69 and 70): a body over 8 MB arrives in a temporary file and leaves
/// it exactly as it would have from memory, to a pipe, a terminal, or <c>-o</c>; the file is gone
/// when <c>inu send</c> ends, however it ends; and a temporary directory that can't take it is a
/// message and exit 1, never a crash.
/// </summary>
public sealed class LargeBodyTests(ServerFixture fixture)
{
    private const int OverThreshold = (9 * 1024 * 1024) + 7;

    private LoopbackServer Server => fixture.Server;

    [Fact]
    public async Task A_body_over_8_MB_piped_is_byte_identical_and_its_temporary_file_is_gone_after()
    {
        var body = Bytes(OverThreshold);
        Server.RouteBytes("/large/piped", body);
        var files = new CountingFileSystem();
        var temp = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { FileSystem = files, SystemTempDirectory = temp }).RunAsync("send", Server.Url("/large/piped"));

        Assert.Equal(0, run.ExitCode);
        Assert.True(body.AsSpan().SequenceEqual(run.StdoutBytes));
        Assert.Equal(1, files.TemporaryFilesCreated);
        Assert.Equal(0, files.TemporaryFilesOpen);
        Assert.Empty(Directory.GetFiles(Path.Join(temp, "inu")));
    }

    [Fact]
    public async Task A_body_under_8_MB_never_touches_the_temporary_directory()
    {
        Server.RouteBytes("/large/small", Bytes(8 * 1024 * 1024));
        var files = new CountingFileSystem();
        var temp = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { FileSystem = files, SystemTempDirectory = temp }).RunAsync("send", Server.Url("/large/small"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, files.TemporaryFilesCreated);
        Assert.False(Directory.Exists(Path.Join(temp, "inu")));
    }

    [Fact]
    public async Task A_body_over_8_MB_written_with_o_is_byte_identical()
    {
        var body = Bytes(OverThreshold);
        Server.RouteBytes("/large/output", body);
        var directory = TempDirectory.CreateEmpty();

        var run = await (Cli.Terminal with { WorkingDirectory = directory }).RunAsync("send", "-o", "body.bin", Server.Url("/large/output"));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        var written = await File.ReadAllBytesAsync(Path.Join(directory, "body.bin"), TestContext.Current.CancellationToken);
        Assert.True(body.AsSpan().SequenceEqual(written));
    }

    [Fact]
    public async Task A_20_MB_JSON_body_on_a_terminal_is_pretty_printed_exactly_as_from_memory()
    {
        var body = BodyOutputTests.LargeJson(20 * 1024 * 1024);
        Server.RouteBytes("/large/json", body, ("Content-Type", "application/json"));
        Assert.True(JsonPrettyPrinter.TryFormat(body, color: true, out var expected));

        var run = await Cli.Terminal.RunAsync("send", Server.Url("/large/json"));

        Assert.Equal(0, run.ExitCode);
        Assert.True(expected.WrittenSpan.SequenceEqual(run.StdoutBytes), "the pretty-printed form differs from the in-memory one");
    }

    [Fact]
    public async Task Invalid_JSON_over_8_MB_on_a_terminal_is_printed_as_received_with_nothing_half_formatted()
    {
        // Valid for 9 MB, then a stray comma at the end.
        var body = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat("{\"a\":1}", 1_400_000)) + ",]");
        Server.RouteBytes("/large/broken-json", body, ("Content-Type", "application/json"));

        var run = await Cli.Terminal.RunAsync("send", Server.Url("/large/broken-json"));

        Assert.Equal(0, run.ExitCode);
        Assert.True(body.AsSpan().SequenceEqual(run.StdoutBytes));
    }

    [Fact]
    public async Task A_binary_body_whose_only_NUL_is_past_8_MB_is_still_kept_off_the_terminal()
    {
        var body = Bytes(OverThreshold);
        body.AsSpan().Replace((byte)0, (byte)'.');
        body[^1] = 0;
        Server.RouteBytes("/large/late-nul", body);

        var run = await Cli.Terminal.RunAsync("send", Server.Url("/large/late-nul"));

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("the response body is binary (9,437,191 bytes", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_temporary_directory_is_exit_1_with_a_message_and_no_body()
    {
        Server.RouteBytes("/large/full-disk", Bytes(OverThreshold));
        var files = new FullDiskFileSystem();
        var temp = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { FileSystem = files, SystemTempDirectory = temp }).RunAsync("send", Server.Url("/large/full-disk"));

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(
            $"inu: Couldn't keep the response body: bodies over 8 MB go to a temporary file in '{Path.Join(temp, "inu")}', and writing it failed "
            + $"(No space left on device : '{Path.Join(temp, "inu")}'). Free some space there, or point TMPDIR (TEMP on Windows) at a folder you can write to.\n",
            FirstLine(run.Stderr));
        Assert.Equal(0, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task An_unwritable_temporary_directory_is_exit_1_and_the_failure_is_in_history_and_json_result()
    {
        Server.RouteBytes("/large/unwritable", Bytes(OverThreshold));
        var parent = TempDirectory.CreateEmpty();
        var blocker = Path.Join(parent, "a-file");
        await File.WriteAllTextAsync(blocker, "", TestContext.Current.CancellationToken);
        var history = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { SystemTempDirectory = blocker, HistoryDirectory = history }).RunAsync("send", "--json-result", Server.Url("/large/unwritable"));

        Assert.Equal(1, run.ExitCode);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        Assert.Equal("tempFileFailed", json.RootElement.GetProperty("outcome").GetString());
        Assert.Contains($"go to a temporary file in '{Path.Join(blocker, "inu")}'", run.Stderr, StringComparison.Ordinal);
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var listed = await store.ListAsync(new HistoryFilter(), TestContext.Current.CancellationToken);
        Assert.Equal(Inu.Core.Http.SendOutcome.TempFileFailed, Assert.Single(listed.Entries).Outcome);
    }

    [Fact]
    public async Task Ctrl_C_mid_download_exits_130_and_closes_the_temporary_file()
    {
        var spilled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Server.Route("/large/hang", async context =>
        {
            context.Response.ContentLength = 50L * 1024 * 1024;
            await context.Response.Body.WriteAsync(new byte[9 * 1024 * 1024], context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            spilled.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });
        var files = new CountingFileSystem();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = (Cli.Piped with { FileSystem = files }).RunAsync(cancel.Token, "send", Server.Url("/large/hang"));
        await spilled.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        while (files.TemporaryFilesCreated == 0)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await cancel.CancelAsync();
        var run = await running;

        Assert.Equal(130, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(0, files.TemporaryFilesOpen);
    }

    [Fact]
    public async Task A_body_file_a_power_cut_left_in_the_temporary_directory_is_removed_by_the_next_send()
    {
        Server.RouteBytes("/large/leftover", "small"u8.ToArray());
        var temp = TempDirectory.CreateEmpty();
        var folder = Path.Join(temp, "inu");
        Directory.CreateDirectory(folder);
        var leftover = Path.Join(folder, "00112233aabbccdd" + PhysicalFileSystem.TemporaryFileSuffix);
        await File.WriteAllBytesAsync(leftover, new byte[1024], TestContext.Current.CancellationToken);

        var run = await (Cli.Piped with { SystemTempDirectory = temp }).RunAsync("send", Server.Url("/large/leftover"));

        Assert.Equal(0, run.ExitCode);
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task History_keeps_the_first_8_MB_of_a_body_that_arrived_in_a_temporary_file()
    {
        var body = Bytes(OverThreshold);
        Server.RouteBytes("/large/history", body);
        var history = TempDirectory.CreateEmpty();

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", Server.Url("/large/history"));

        Assert.Equal(0, run.ExitCode);
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var id = Assert.Single((await store.ListAsync(new HistoryFilter(), TestContext.Current.CancellationToken)).Entries).Id;
        using var entry = (await store.GetAsync(id, TestContext.Current.CancellationToken)).Entry!;
        var stored = entry.Exchanges[0].Response!.Body;
        Assert.True(stored.Truncated);
        Assert.Equal(body.Length, stored.OriginalSizeBytes);
        Assert.True(body.AsSpan(0, 8 * 1024 * 1024).SequenceEqual(stored.Content.ReadAll().Span));
    }

    private static string FirstLine(string text) => text[..(text.IndexOf('\n', StringComparison.Ordinal) + 1)];

    /// <summary>Bytes of every value in a pattern that a reordered or dropped megabyte would change.</summary>
    private static byte[] Bytes(int size)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; i++)
        {
            bytes[i] = (byte)((i * 31) ^ (i >> 20));
        }

        return bytes;
    }
}
