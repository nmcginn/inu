using System.Text;
using Avalonia.Headless.XUnit;
using Inu.App.ViewModels;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M19 in the GUI (decisions 69 to 71): a response over 8 MB is shown and saved from its temporary
/// file, which lives exactly as long as the response that owns it: until it is replaced or its tab
/// closes, and never before history has copied it.
/// </summary>
public sealed class SpilledResponseTests(ServerFixture fixture)
{
    private static readonly byte[] LargeJson = ResponsePaneTests.BodyPresenterLargeJson(20 * 1024 * 1024);

    [AvaloniaFact]
    public async Task A_20_MB_response_is_shown_pretty_printed_from_its_temporary_file_and_saves_byte_for_byte()
    {
        fixture.Server.RouteBytes("/spilled/show", LargeJson, ("Content-Type", "application/json"));
        var files = new CountingFileSystem();
        var saved = Path.Combine(NewDirectory(), "saved.json");
        await using var vm = new MainWindowViewModel(Services(spillFiles: files) with { SaveFiles = new FakeSaveFilePicker(saved) });
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/spilled/show");

        await tab.SendAsync();
        var response = tab.Response!;
        await response.SaveBodyCommand.ExecuteAsync(null);

        Assert.True(response.Snapshot.Body.IsInFile);
        Assert.Equal(1, files.TemporaryFilesOpen);
        Assert.StartsWith("[\n  {\n    \"id\": 0,", response.Body!.Text, StringComparison.Ordinal);
        Assert.StartsWith("Showing the first 2 MB of ", response.BodyNotice, StringComparison.Ordinal);
        Assert.Equal("Saved 20 MB to saved.json.", response.SaveMessage);
        var written = await File.ReadAllBytesAsync(saved, Token);
        Assert.True(LargeJson.AsSpan().SequenceEqual(written));
    }

    [AvaloniaFact]
    public async Task Sending_again_closes_the_last_response_file_but_only_after_history_has_copied_it()
    {
        fixture.Server.RouteBytes("/spilled/twice", LargeJson, ("Content-Type", "application/json"));
        var files = new CountingFileSystem();
        // History's body files wait at a gate, so the first save is still copying when the second response replaces the first.
        using var gate = new GatedFileSystem();
        var services = Services(spillFiles: files, history: o => o with { FileSystem = gate });
        await using var vm = new MainWindowViewModel(services);
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/spilled/twice");

        var first = tab.SendCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => gate.Waiting == 1, because: "the first save to reach the gate");
        var firstResponse = tab.Response!;
        var second = tab.SendCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => !ReferenceEquals(tab.Response, firstResponse) && gate.Waiting == 2, because: "the second response and its save");

        Assert.True(firstResponse.IsReleased);
        Assert.False(firstResponse.OwnerDisposed);
        Assert.Equal(2, files.TemporaryFilesOpen);

        gate.Open();
        await Task.WhenAll(first, second);
        await WaitUntilAsync(() => firstResponse.OwnerDisposed, because: "the first response's file to close");

        Assert.Null(tab.HistoryWarning);
        Assert.Equal(1, files.TemporaryFilesOpen);
        var store = Store(services);
        var entries = (await store.ListAsync(new HistoryFilter(), Token)).Entries;
        Assert.Equal(2, entries.Count);
        foreach (var summary in entries)
        {
            using var entry = (await store.GetAsync(summary.Id, Token)).Entry!;
            Assert.True(LargeJson.AsSpan(0, 8 * 1024 * 1024).SequenceEqual(entry.Exchanges[0].Response!.Body.Content.ReadAll().Span));
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_tab_closes_its_response_file()
    {
        fixture.Server.RouteBytes("/spilled/close", LargeJson, ("Content-Type", "application/json"));
        var files = new CountingFileSystem();
        await using var vm = new MainWindowViewModel(Services(spillFiles: files));
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/spilled/close");
        await tab.SendAsync();
        Assert.Equal(1, files.TemporaryFilesOpen);

        vm.CloseTabCommand.Execute(tab);
        await WaitUntilAsync(() => files.TemporaryFilesOpen == 0, because: "the closed tab's file to close");
    }

    [AvaloniaFact]
    public async Task A_full_temporary_directory_shows_a_message_in_the_pane_and_leaves_no_file()
    {
        fixture.Server.RouteBytes("/spilled/full", LargeJson, ("Content-Type", "application/json"));
        var files = new FullDiskFileSystem();
        await using var vm = new MainWindowViewModel(Services(spillFiles: files));
        var tab = vm.SelectedTab!;
        tab.Url = fixture.Server.Url("/spilled/full");

        await tab.SendAsync();

        Assert.Equal(StatusKind.Failed, tab.Response!.Kind);
        Assert.Equal("Couldn't keep the body", tab.Response.StatusText);
        Assert.StartsWith("Couldn't keep the response body: bodies over 8 MB go to a temporary file in ", tab.Response.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, files.TemporaryFilesOpen);
    }

    [AvaloniaFact]
    public async Task A_history_entry_kept_whole_over_8_MB_opens_from_its_file_and_closing_its_tab_closes_it()
    {
        var services = Services(history: o => o with { KeepFullBodies = true });
        var record = new HistoryRecord
        {
            Request = new RequestSpec("GET", "http://api.test/large", [new("Host", "api.test")]),
            Options = SendOptions.Default,
            Result = new SendResult(
                SendOutcome.Completed,
                [new Exchange(
                    new RequestSpec("GET", "http://api.test/large", [new("Host", "api.test")]),
                    ReadOnlyMemory<byte>.Empty,
                    new ReceivedResponse { HttpVersion = "HTTP/1.1", StatusCode = 200, ReasonPhrase = "OK", Headers = [new("Content-Type", "application/json")], Body = MessageBody.FromBytes(LargeJson), EncodedSizeBytes = LargeJson.Length },
                    new PhaseTimings(null, null, null, null, null, null, TimeSpan.FromMilliseconds(5)),
                    "127.0.0.1:80")],
                null),
            StartedAt = DateTimeOffset.UnixEpoch,
            Source = HistorySource.Cli,
        };
        var id = (await Store(services).SaveAsync(record, Token)).Id!;
        await using var vm = new MainWindowViewModel(services);
        var entry = (await Store(services).GetAsync(id, Token)).Entry!;

        var (tab, response) = await RequestTabViewModel.FromHistoryAsync(vm, entry, TimeZoneInfo.Utc);
        var body = response.Snapshot.Body;

        Assert.True(body.IsInFile);
        Assert.Equal(LargeJson.Length, body.Length);
        Assert.StartsWith("[\n  {\n    \"id\": 0,", response.Body!.Text, StringComparison.Ordinal);
        tab.Response = response;
        tab.Release();
        Assert.True(response.OwnerDisposed);
        Assert.Throws<ObjectDisposedException>(() => body.ReadPrefix(1));
    }

    [AvaloniaFact]
    public async Task Starting_the_window_removes_body_files_a_power_cut_left_behind()
    {
        var services = Services();
        var folder = services.Spill!.Directory;
        Directory.CreateDirectory(folder);
        var leftover = Path.Join(folder, "aabbccddeeff0011" + Inu.Core.Storage.PhysicalFileSystem.TemporaryFileSuffix);
        await File.WriteAllBytesAsync(leftover, Encoding.ASCII.GetBytes("left by a crash"), Token);
        await using var vm = new MainWindowViewModel(services);

        await vm.StartAsync();

        await WaitUntilAsync(() => !File.Exists(leftover), because: "the leftover to be removed");
    }
}

/// <summary>The real disk, except that creating a file waits until the test opens the gate.</summary>
internal sealed class GatedFileSystem : Inu.Core.Storage.IFileSystem, IDisposable
{
    private readonly Inu.Core.Storage.PhysicalFileSystem _disk = new();
    private readonly ManualResetEventSlim _gate = new();
    private int _waiting;

    public int Waiting => Volatile.Read(ref _waiting);

    public void Open() => _gate.Set();

    public void Dispose() => _gate.Dispose();

    public Stream CreateFile(string path)
    {
        Interlocked.Increment(ref _waiting);
        // History saves on the thread pool, so blocking here holds only that save.
        _gate.Wait(TimeSpan.FromSeconds(30));
        return _disk.CreateFile(path);
    }

    public void CreateDirectory(string path) => _disk.CreateDirectory(path);

    public bool FileExists(string path) => _disk.FileExists(path);

    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => _disk.WriteAllBytesAsync(path, bytes, cancellationToken);

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => _disk.ReadAllBytesAsync(path, cancellationToken);

    public Inu.Core.Storage.IReadableFile OpenRead(string path) => _disk.OpenRead(path);

    public Inu.Core.Storage.ITemporaryFile CreateTemporaryFile(string directory) => _disk.CreateTemporaryFile(directory);

    public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

    public IReadOnlyList<Inu.Core.Storage.FileStamp> ListFileStamps(string directory) => _disk.ListFileStamps(directory);

    public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

    public void Move(string source, string destination) => _disk.Move(source, destination);

    public void Replace(string source, string destination) => _disk.Replace(source, destination);

    public void DeleteFile(string path) => _disk.DeleteFile(path);

    public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);
}
