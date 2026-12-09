using System.Collections.Concurrent;
using Inu.Core.History;
using Inu.Core.Settings;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// <c>inu send</c> keeps bodies over 8 MB whole when the GUI's setting says so, and
/// <c>INU_HISTORY_FULL_BODIES</c> overrides the setting for a run (decision 64). The setting is in
/// the history database (decision 100), or, before the GUI has moved it in, in an earlier INU's
/// <c>settings.json</c>; it is read only for a send with a body over the cut (decision 97), and a
/// missing or damaged one never fails a send or changes what it prints.
/// </summary>
public sealed class SendHistorySettingTests(ServerFixture fixture)
{
    private const int CutBytes = 8 * 1024 * 1024;

    private static readonly byte[] LargeBody = MakeLargeBody();

    private LoopbackServer Server => fixture.Server;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] MakeLargeBody()
    {
        var body = new byte[CutBytes + 100];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = (byte)('a' + (i % 26));
        }

        return body;
    }

    /// <summary>A route answering with a body 100 bytes over the cut.</summary>
    private string LargeUrl()
    {
        var path = $"/settings/large-{Guid.NewGuid():N}";
        Server.RouteBytes(path, LargeBody);
        return Server.Url(path);
    }

    private string SmallUrl()
    {
        var path = $"/settings/small-{Guid.NewGuid():N}";
        Server.RouteBytes(path, "small"u8.ToArray());
        return Server.Url(path);
    }

    private static async Task<string> HistoryWithSettingAsync(bool? keepFullHistoryBodies)
    {
        var history = TempDirectory.CreateEmpty();
        if (keepFullHistoryBodies is { } keep)
        {
            // Written as the GUI writes it, so the test reads the database the user would have.
            var error = await Settings(history).SaveAsync(new AppSettings { KeepFullHistoryBodies = keep }, Token);
            Assert.Null(error);
        }

        return history;
    }

    private static SettingsStore Settings(string history) => new(new HistoryStoreOptions { Directory = history });

    private static string Database(string history) => Path.Join(history, HistoryLocation.DatabaseFileName);

    /// <summary>An earlier INU's <c>settings.json</c>, which the GUI hasn't moved into the database yet.</summary>
    private static async Task<string> HistoryWithSettingsFileAsync(byte[] contents)
    {
        var history = TempDirectory.CreateEmpty();
        await File.WriteAllBytesAsync(Path.Join(history, SettingsStore.LegacyFileName), contents, Token);
        return history;
    }

    private static async Task<HistoryEntry> OnlyEntryAsync(string history)
    {
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var listed = await store.ListAsync(new HistoryFilter(), Token);
        Assert.True(listed.Succeeded, listed.Error);
        var got = await store.GetAsync(Assert.Single(listed.Entries).Id, Token);
        Assert.True(got.Entry is not null, got.Error);
        return got.Entry;
    }

    private static async Task AssertResponseBodyKeptAsync(string history, bool whole)
    {
        using var entry = await OnlyEntryAsync(history);
        var stored = Assert.Single(entry.Exchanges).Response!.Body;
        Assert.Equal(!whole, stored.Truncated);
        Assert.Equal(LargeBody.Length, stored.OriginalSizeBytes);
        Assert.Equal(whole ? LargeBody.Length : CutBytes, stored.Content.Length);
    }

    private static Dictionary<string, string> Environment(string? fullBodies) =>
        fullBodies is null ? [] : new() { ["INU_HISTORY_FULL_BODIES"] = fullBodies };

    public static TheoryData<bool?, string?, bool> SettingAndEnvironment() => new()
    {
        // No settings file, as before the GUI has ever saved one: the cut, unless the variable says otherwise.
        { null, null, false },
        { null, "1", true },
        { null, "0", false },

        // The setting decides when the variable is unset or empty.
        { true, null, true },
        { true, "", true },
        { false, null, false },
        { false, "", false },

        // Set and not empty, the variable overrides the setting both ways.
        { true, "0", false },
        { true, "1", true },
        { false, "1", true },
        { false, "yes", true },
        { false, "0", false },
    };

    [Theory]
    [MemberData(nameof(SettingAndEnvironment))]
    public async Task The_setting_keeps_a_response_over_8_MB_whole_unless_INU_HISTORY_FULL_BODIES_says_otherwise(bool? setting, string? fullBodies, bool whole)
    {
        var history = await HistoryWithSettingAsync(setting);

        var run = await (Cli.Piped with { HistoryDirectory = history, Environment = Environment(fullBodies) }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(LargeBody, run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
        await AssertResponseBodyKeptAsync(history, whole);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_setting_applies_to_a_request_body_over_8_MB_too(bool keep)
    {
        var history = await HistoryWithSettingAsync(keep);
        var working = TempDirectory.CreateEmpty();
        await File.WriteAllBytesAsync(Path.Join(working, "upload.bin"), LargeBody, Token);

        var run = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = working }).RunAsync("send", "--data-binary", "@upload.bin", SmallUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("small", run.Stdout);
        using var entry = await OnlyEntryAsync(history);
        Assert.Equal(!keep, entry.Request.Body.Truncated);
        Assert.Equal(keep ? LargeBody.Length : CutBytes, entry.Request.Body.Content.Length);
        Assert.Equal(keep, entry.Request.IsComplete);
    }

    public static TheoryData<string, byte[]> DamagedFiles() => new()
    {
        { "not JSON", "{oops"u8.ToArray() },
        { "the setting isn't true or false", """{"keepFullHistoryBodies":"yes"}"""u8.ToArray() },
        { "an array, not an object", "[true]"u8.ToArray() },
        { "another setting is damaged", """{"keepFullHistoryBodies":true,"openCollections":"/work"}"""u8.ToArray() },
        { "not UTF-8", [0xFF, 0xFE, 0x7B, 0x00, 0x7D, 0x00] },
        { "empty", [] },
    };

    [Theory]
    [MemberData(nameof(DamagedFiles))]
    public async Task A_damaged_settings_file_keeps_the_cut_prints_the_body_as_usual_and_warns_in_one_line(string why, byte[] contents)
    {
        _ = why;
        var history = await HistoryWithSettingsFileAsync(contents);

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(LargeBody, run.StdoutBytes);
        var path = Path.Join(history, SettingsStore.LegacyFileName);
        Assert.Equal(
            $"inu: warning: '{path}' isn't a settings file INU can read, so the defaults are in use. History kept the first 8 MB of this send's bodies over 8 MB; INU_HISTORY_FULL_BODIES=1 keeps them whole.\n",
            run.Stderr);
        await AssertResponseBodyKeptAsync(history, whole: false);

        // The file is left as it was: only the GUI moves it into the database (decision 100).
        Assert.Equal(contents, await File.ReadAllBytesAsync(path, Token));
    }

    [Fact]
    public async Task A_settings_file_that_cant_be_read_keeps_the_cut_and_warns_in_one_line()
    {
        // A directory where the file should be: it exists, and reading it fails.
        var history = TempDirectory.CreateEmpty();
        var path = Path.Join(history, SettingsStore.LegacyFileName);
        Directory.CreateDirectory(path);
        var disk = new RecordingFileSystem(fileExists: p => p == path || File.Exists(p));

        var run = await (Cli.Piped with { HistoryDirectory = history, FileSystem = disk }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(LargeBody, run.StdoutBytes);
        Assert.StartsWith($"inu: warning: couldn't read settings from '{path}': ", run.Stderr, StringComparison.Ordinal);
        Assert.EndsWith(" The defaults are in use. History kept the first 8 MB of this send's bodies over 8 MB; INU_HISTORY_FULL_BODIES=1 keeps them whole.\n", run.Stderr, StringComparison.Ordinal);
        Assert.Single(run.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        await AssertResponseBodyKeptAsync(history, whole: false);
    }

    [Fact]
    public async Task A_damaged_settings_file_says_nothing_on_a_send_it_couldnt_have_changed()
    {
        var history = await HistoryWithSettingsFileAsync("{oops"u8.ToArray());

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", SmallUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("small", run.Stdout);
        Assert.Empty(run.StderrBytes);
    }

    [Fact]
    public async Task With_INU_HISTORY_FULL_BODIES_set_a_damaged_settings_file_isnt_read_or_mentioned()
    {
        var history = await HistoryWithSettingsFileAsync("{oops"u8.ToArray());
        var disk = new RecordingFileSystem();

        var run = await (Cli.Piped with { HistoryDirectory = history, FileSystem = disk, Environment = Environment("1") }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        Assert.DoesNotContain(Path.Join(history, SettingsStore.LegacyFileName), disk.Touched);
        await AssertResponseBodyKeptAsync(history, whole: true);
    }

    [Fact]
    public async Task A_save_that_fails_is_the_only_warning_even_with_a_damaged_settings_file()
    {
        var history = await HistoryWithSettingsFileAsync("{oops"u8.ToArray());

        // A file where the body files' folder goes: the settings file reads, and the save fails.
        await File.WriteAllTextAsync(Path.Join(history, HistoryLocation.BodiesDirectoryName), "", Token);

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(LargeBody, run.StdoutBytes);
        Assert.StartsWith("inu: warning: this request wasn't saved to history: ", run.Stderr, StringComparison.Ordinal);
        Assert.Single(run.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task A_send_with_a_body_over_8_MB_reads_the_setting_once_after_the_body_is_printed()
    {
        var history = await HistoryWithSettingAsync(true);

        // Reading settings is the only thing in a send that asks whether the database exists: the
        // save opens it whether it does or not.
        var path = Database(history);
        using var stdout = new MemoryStream();
        long? printedWhenRead = null;
        var disk = new RecordingFileSystem(onTouch: p =>
        {
            if (p == path)
            {
                printedWhenRead ??= stdout.Length;
            }
        });
        using var stderr = new MemoryStream();
        var host = new CliHost
        {
            Stdout = stdout,
            Stderr = stderr,
            WorkingDirectory = history,
            HistoryDirectory = history,
            FileSystem = disk,
            TempDirectory = TempDirectory.CreateEmpty(),
            Resolver = FakeHostResolver.Loopback(),
        };

        var exitCode = await CliApp.RunAsync(["send", LargeUrl()], host, Token);

        Assert.Equal(0, exitCode);
        Assert.Equal(0, stderr.Length);
        Assert.Equal(LargeBody.Length, printedWhenRead);
        Assert.Equal(1, disk.Touched.Count(p => p == path));
        Assert.DoesNotContain(Path.Join(history, SettingsStore.LegacyFileName), disk.Touched);
        await AssertResponseBodyKeptAsync(history, whole: true);
    }

    public static TheoryData<string> SendsThatNeverReadTheSettings() => new()
    {
        "a body under the cut",
        "a body over the cut with INU_HISTORY_FULL_BODIES=0",
        "a body over the cut with --no-save",
        "a body over the cut with INU_NO_HISTORY=1",
    };

    [Theory]
    [MemberData(nameof(SendsThatNeverReadTheSettings))]
    public async Task A_send_the_setting_cant_change_never_reads_the_settings(string send)
    {
        var history = await HistoryWithSettingAsync(true);
        var disk = new RecordingFileSystem();
        var cli = Cli.Piped with { HistoryDirectory = history, FileSystem = disk };
        string[] args = ["send", LargeUrl()];
        switch (send)
        {
            case "a body under the cut":
                args = ["send", SmallUrl()];
                break;
            case "a body over the cut with INU_HISTORY_FULL_BODIES=0":
                cli = cli with { Environment = Environment("0") };
                break;
            case "a body over the cut with --no-save":
                args = ["send", "--no-save", args[1]];
                break;
            case "a body over the cut with INU_NO_HISTORY=1":
                cli = cli with { Environment = new Dictionary<string, string> { ["INU_NO_HISTORY"] = "1" } };
                break;
        }

        var run = await cli.RunAsync(args);

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        Assert.DoesNotContain(Path.Join(history, SettingsStore.LegacyFileName), disk.Touched);
        Assert.DoesNotContain(Database(history), disk.Touched);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Before_the_GUI_has_moved_an_earlier_settings_file_in_the_CLI_reads_it_where_it_is_and_leaves_it(bool keep)
    {
        var contents = keep ? """{"keepFullHistoryBodies":true}"""u8.ToArray() : """{"keepFullHistoryBodies":false}"""u8.ToArray();
        var history = await HistoryWithSettingsFileAsync(contents);

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        await AssertResponseBodyKeptAsync(history, whole: keep);
        Assert.Equal(contents, await File.ReadAllBytesAsync(Path.Join(history, SettingsStore.LegacyFileName), Token));
    }

    [Fact]
    public async Task The_setting_in_the_database_wins_over_a_settings_file_left_beside_it()
    {
        var history = await HistoryWithSettingAsync(false);
        await File.WriteAllTextAsync(Path.Join(history, SettingsStore.LegacyFileName), """{"keepFullHistoryBodies":true}""", Token);

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        await AssertResponseBodyKeptAsync(history, whole: false);
    }

    [Fact]
    public async Task A_keep_full_bodies_setting_the_database_cant_read_keeps_the_cut_and_warns_in_one_line()
    {
        var history = await HistoryWithSettingAsync(true);
        await SetRowAsync(history, SettingNames.KeepFullHistoryBodies, "\"yes\"");

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(LargeBody, run.StdoutBytes);
        Assert.Equal(
            $"inu: warning: INU's database, '{Database(history)}', has a setting it can't read (keepFullHistoryBodies), so that one is at the default. Changing a setting will replace it. History kept the first 8 MB of this send's bodies over 8 MB; INU_HISTORY_FULL_BODIES=1 keeps them whole.\n",
            run.Stderr);
        await AssertResponseBodyKeptAsync(history, whole: false);
    }

    [Fact]
    public async Task Another_setting_the_database_cant_read_doesnt_stop_keep_full_bodies_applying_or_warn()
    {
        var history = await HistoryWithSettingAsync(true);
        await SetRowAsync(history, SettingNames.ProxyMode, "\"system\"");

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        await AssertResponseBodyKeptAsync(history, whole: true);
    }

    [Fact]
    public async Task A_history_database_that_cant_be_read_keeps_the_cut_and_the_failed_save_is_the_one_warning()
    {
        var history = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Database(history), new string('x', 4096), Token);

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", LargeUrl());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(LargeBody, run.StdoutBytes);
        // The settings couldn't be read either, but as decision 97 has it, a failed save says it all.
        Assert.StartsWith("inu: warning: this request wasn't saved to history: ", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("isn't a readable history database", run.Stderr, StringComparison.Ordinal);
        Assert.Single(run.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static async Task SetRowAsync(string history, string name, string value)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Database(history)};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE settings SET value = $v WHERE name = $n";
        command.Parameters.AddWithValue("$n", name);
        command.Parameters.AddWithValue("$v", value);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Token));
    }

    /// <summary>The real disk, recording every path checked or read, so a test can see whether <c>settings.json</c> was.</summary>
    private sealed class RecordingFileSystem(Func<string, bool>? fileExists = null, Action<string>? onTouch = null) : IFileSystem
    {
        private readonly PhysicalFileSystem _disk = new();
        private readonly ConcurrentQueue<string> _touched = new();
        private readonly ConcurrentQueue<string> _reads = new();

        public IReadOnlyCollection<string> Touched => _touched;

        public int Reads(string path) => _reads.Count(p => p == path);

        private void Touch(string path)
        {
            _touched.Enqueue(path);
            onTouch?.Invoke(path);
        }

        public void CreateDirectory(string path) => _disk.CreateDirectory(path);

        public bool FileExists(string path)
        {
            Touch(path);
            return fileExists?.Invoke(path) ?? _disk.FileExists(path);
        }

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
            _disk.WriteAllBytesAsync(path, bytes, cancellationToken);

        public Stream CreateFile(string path) => _disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken)
        {
            Touch(path);
            _reads.Enqueue(path);
            return _disk.ReadAllBytesAsync(path, cancellationToken);
        }

        public IReadableFile OpenRead(string path)
        {
            Touch(path);
            _reads.Enqueue(path);
            return _disk.OpenRead(path);
        }

        public ITemporaryFile CreateTemporaryFile(string directory) => _disk.CreateTemporaryFile(directory);

        public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

        public IReadOnlyList<FileStamp> ListFileStamps(string directory) => _disk.ListFileStamps(directory);

        public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

        public void Move(string source, string destination) => _disk.Move(source, destination);

        public void Replace(string source, string destination) => _disk.Replace(source, destination);

        public void DeleteFile(string path) => _disk.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);
    }
}
