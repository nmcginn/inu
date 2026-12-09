using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// A history entry whose request body isn't text, saved into a collection (decision 107): its bytes
/// go in a file under the collection's <c>data/</c> folder, the request gets a <c>file</c> body
/// naming it, a failed save takes both back, and renaming or moving the request never touches it.
/// </summary>
public sealed class CollectionSaverDataFileTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF];

    /// <summary>A new collection with the folders <c>api/</c> and <c>other/</c>.</summary>
    private static string NewCollection()
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        Directory.CreateDirectory(Path.Join(root, "other"));
        File.WriteAllText(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n");
        return root;
    }

    /// <summary>An entry sent as <c>inu send --data-binary @file</c> sends it: curl's leading headers, then <paramref name="headers"/>, then the length.</summary>
    private static async Task<Inu.Core.History.HistoryEntry> EntryAsync(byte[] body, params HttpHeader[] headers)
    {
        var store = Store(NewDirectory());
        HttpHeader[] sent =
        [
            new("Host", "api.test"), new("User-Agent", RequestDefaults.UserAgent), new("Accept", "*/*"), .. headers,
            new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ];
        var id = await store.SaveAsync(Record("http://api.test/upload", "POST", requestBody: body, headers: sent));
        return await store.GetAsync(id);
    }

    private static async Task<PreparedRequest> PrepareAsync(string root, string relative)
    {
        var opened = await CollectionFormats.OpenAsync(root, Disk, Token);
        var collection = Assert.IsType<CollectionTree>(opened.Collection);
        var request = All(collection.Root).OfType<CollectionRequest>().Single(r => Path.GetRelativePath(root, r.Path).Replace('\\', '/') == relative);
        var prepared = await CollectionRequestPreparer.PrepareAsync(collection, request, Disk, Token);
        return Assert.IsType<PreparedRequest>(prepared.Request);
    }

    private static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
        folder.Items.SelectMany(item => item is CollectionFolder child ? new[] { item }.Concat(All(child)) : [item]);

    private static string[] FilesIn(string root) =>
        [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task The_bytes_go_under_data_and_the_request_sends_them_with_the_Content_Type_sent()
    {
        var root = NewCollection();
        var entry = await EntryAsync(Png, new HttpHeader("Content-Type", "image/png"));

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Upload", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(["api/Upload.yml", "data/Upload.png", "opencollection.yml"], FilesIn(root));
        Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Join(root, "data", "Upload.png"), Token));
        Assert.Contains("  body:\n    type: file\n    data:\n      - filePath: data/Upload.png\n        contentType: image/png\n        selected: true\n", await File.ReadAllTextAsync(saved.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(["Its body isn't UTF-8 text, so its 10 bytes are saved as data/Upload.png, from the collection's root, and the request sends that file."], saved.Notes);
        var prepared = await PrepareAsync(root, "api/Upload.yml");
        Assert.Equal(Png, prepared.Body.ToArray());
        Assert.Equal(new HttpHeader("Content-Type", "image/png"), prepared.ToRequestSpec().Headers.Single(h => h.Name == "Content-Type"));
    }

    [Fact]
    public async Task Two_bodies_saved_under_one_name_never_share_or_overwrite_a_file()
    {
        var root = NewCollection();
        byte[] other = [0xFF, 0xFE, 0x00, 0x01];
        var first = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(Png, new HttpHeader("Content-Type", "image/png")), Path.Join(root, "api"), "Upload", Disk, Token);
        // Another case on a case-sensitive disk is still the same name where the collection is checked out on Windows or macOS.
        await File.WriteAllBytesAsync(Path.Join(root, "data", "upload 2.png"), [1], Token);

        var second = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(other, new HttpHeader("Content-Type", "image/png")), Path.Join(root, "other"), "Upload", Disk, Token);

        Assert.True(first.Saved && second.Saved, first.Error ?? second.Error);
        Assert.Contains("filePath: data/Upload 3.png\n", await File.ReadAllTextAsync(second.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(Png, (await PrepareAsync(root, "api/Upload.yml")).Body.ToArray());
        Assert.Equal(other, (await PrepareAsync(root, "other/Upload.yml")).Body.ToArray());
        Assert.Equal([1], await File.ReadAllBytesAsync(Path.Join(root, "data", "upload 2.png"), Token));
    }

    [Fact]
    public async Task Renaming_and_moving_the_request_leave_its_body_s_file_where_it_is_and_it_still_sends_it()
    {
        var root = NewCollection();
        var saved = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(Png, new HttpHeader("Content-Type", "image/png")), Path.Join(root, "api"), "Upload", Disk, Token);
        Assert.True(saved.Saved, saved.Error);

        var opened = (await CollectionFormats.OpenAsync(root, Disk, Token)).Collection!;
        var request = All(opened.Root).OfType<CollectionRequest>().Single();
        var renamed = await CollectionEditor.RenameRequestAsync(request, "Upload avatar", "Upload avatar", Disk, Token);
        Assert.Null(renamed.Error);
        opened = (await CollectionFormats.OpenAsync(root, Disk, Token)).Collection!;
        request = All(opened.Root).OfType<CollectionRequest>().Single();
        var moved = await CollectionEditor.MoveRequestAsync(opened, request, All(opened.Root).OfType<CollectionFolder>().Single(f => f.Path.EndsWith("other", StringComparison.Ordinal)), Disk, Token);
        Assert.Null(moved.Error);

        Assert.Equal(["data/Upload.png", "opencollection.yml", "other/Upload avatar.yml"], FilesIn(root));
        Assert.Equal(Png, (await PrepareAsync(root, "other/Upload avatar.yml")).Body.ToArray());
    }

    public static TheoryData<string, string, string> Extensions => new()
    {
        { "image/png", "Body.png", "image/png" },
        { "IMAGE/JPEG; q=1", "Body.jpg", "IMAGE/JPEG; q=1" },
        { "text/plain; charset=iso-8859-1", "Body.txt", "text/plain; charset=iso-8859-1" },
        { "application/x-gzip", "Body.gz", "application/x-gzip" },
        // gzip sent as JSON: the type is what was sent, and nothing known names its file.
        { "application/json", "Body.bin", "application/json" },
        { "application/octet-stream", "Body.bin", "application/octet-stream" },
    };

    [Theory]
    [MemberData(nameof(Extensions))]
    public async Task The_file_is_named_for_the_request_with_an_extension_for_its_Content_Type(string sentType, string file, string contentType)
    {
        var root = NewCollection();
        byte[] gzip = [0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0xE9];

        var saved = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(gzip, new HttpHeader("Content-Type", sentType)), Path.Join(root, "api"), "Body", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Contains($"      - filePath: data/{file}\n        contentType: {contentType}\n", await File.ReadAllTextAsync(saved.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(gzip, (await PrepareAsync(root, "api/Body.yml")).Body.ToArray());
    }

    [Fact]
    public async Task A_body_sent_without_a_Content_Type_is_saved_with_none_and_the_one_INU_adds_is_said()
    {
        var root = NewCollection();

        var saved = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(Png), Path.Join(root, "api"), "Bare", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Contains("      - filePath: data/Bare.bin\n        contentType: \"\"\n        selected: true\n", await File.ReadAllTextAsync(saved.FilePath!, Token), StringComparison.Ordinal);
        Assert.Contains("It sends Content-Type, which INU adds to every collection request; the request sent went without it.", saved.Notes);
    }

    [Fact]
    public async Task A_data_folder_that_is_already_there_is_used_as_it_is()
    {
        var root = NewCollection();
        Directory.CreateDirectory(Path.Join(root, "data"));
        await File.WriteAllBytesAsync(Path.Join(root, "data", "avatar.bin"), [7], Token);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(Png, new HttpHeader("Content-Type", "image/png")), Path.Join(root, "api"), "Upload", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(["api/Upload.yml", "data/Upload.png", "data/avatar.bin", "opencollection.yml"], FilesIn(root));
    }

    [Fact]
    public async Task A_body_over_256_KB_kept_beside_the_history_database_is_saved_whole()
    {
        var root = NewCollection();
        var body = new byte[(300 * 1024) + 3];
        new Random(107).NextBytes(body);
        body[0] = 0xFF;

        var saved = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(body, new HttpHeader("Content-Type", "application/octet-stream")), Path.Join(root, "api"), "Large", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Join(root, "data", "Large.bin"), Token));
        Assert.Equal(body, (await PrepareAsync(root, "api/Large.yml")).Body.ToArray());
    }

    [Fact]
    public async Task When_the_request_can_t_be_written_its_body_s_file_and_the_data_folder_it_made_are_taken_back()
    {
        var root = NewCollection();
        var entry = await EntryAsync(Png, new HttpHeader("Content-Type", "image/png"));

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Upload", new RequestFilesFail(), Token);

        Assert.False(saved.Saved);
        Assert.StartsWith($"couldn't write {Path.Join(root, "api", "Upload.yml")}: ", saved.Error, StringComparison.Ordinal);
        Assert.Equal(["opencollection.yml"], FilesIn(root));
        Assert.False(Directory.Exists(Path.Join(root, "data")));
    }

    [Fact]
    public async Task When_the_body_s_file_can_t_be_written_nothing_is_left_behind()
    {
        var root = NewCollection();
        var entry = await EntryAsync(Png, new HttpHeader("Content-Type", "image/png"));

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Upload", new Inu.Testing.FullDiskFileSystem(), Token);

        Assert.False(saved.Saved);
        Assert.StartsWith($"couldn't write {Path.Join(root, "data", "Upload.png")}, the request's body: ", saved.Error, StringComparison.Ordinal);
        Assert.Equal(["opencollection.yml"], FilesIn(root));
        Assert.False(Directory.Exists(Path.Join(root, "data")));
    }

    [Fact]
    public async Task A_file_called_data_at_the_root_is_reported_and_left_alone()
    {
        var root = NewCollection();
        await File.WriteAllTextAsync(Path.Join(root, "data"), "notes\n", Token);

        var saved = await CollectionSaver.SaveHistoryEntryAsync(await EntryAsync(Png, new HttpHeader("Content-Type", "image/png")), Path.Join(root, "api"), "Upload", Disk, Token);

        Assert.False(saved.Saved);
        Assert.StartsWith($"couldn't make the folder {Path.Join(root, "data")} for the request's body, which isn't text: ", saved.Error, StringComparison.Ordinal);
        Assert.Equal(["data", "opencollection.yml"], FilesIn(root));
        Assert.Equal("notes\n", await File.ReadAllTextAsync(Path.Join(root, "data"), Token));
    }

    [Fact]
    public async Task Cancelling_after_the_body_s_file_is_written_takes_it_back()
    {
        var root = NewCollection();
        var entry = await EntryAsync(Png, new HttpHeader("Content-Type", "image/png"));
        using var cancel = new CancellationTokenSource();
        var files = new RequestFilesFail(onRequestFile: cancel.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Upload", files, cancel.Token));

        Assert.Equal(["opencollection.yml"], FilesIn(root));
        Assert.False(Directory.Exists(Path.Join(root, "data")));
    }

    /// <summary>
    /// The real disk, except that writing a request file fails as a full disk does, or, with
    /// <c>onRequestFile</c>, calls it (to cancel) and then writes as usual: the body's file under
    /// <c>data/</c> has been written by then.
    /// </summary>
    private sealed class RequestFilesFail(Action? onRequestFile = null) : IFileSystem
    {
        public void CreateDirectory(string path) => Disk.CreateDirectory(path);

        public bool FileExists(string path) => Disk.FileExists(path);

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            if (Path.GetFileName(Path.GetDirectoryName(path)) != "data")
            {
                if (onRequestFile is null)
                {
                    return Task.FromException(new IOException("No space left on device"));
                }

                onRequestFile();
            }

            return Disk.WriteAllBytesAsync(path, bytes, cancellationToken);
        }

        public Stream CreateFile(string path) => Disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => Disk.ReadAllBytesAsync(path, cancellationToken);

        public IReadableFile OpenRead(string path) => Disk.OpenRead(path);

        public ITemporaryFile CreateTemporaryFile(string directory) => Disk.CreateTemporaryFile(directory);

        public IReadOnlyList<string> ListFiles(string directory) => Disk.ListFiles(directory);

        public IReadOnlyList<FileStamp> ListFileStamps(string directory) => Disk.ListFileStamps(directory);

        public IReadOnlyList<string> ListDirectories(string directory) => Disk.ListDirectories(directory);

        public void Move(string source, string destination) => Disk.Move(source, destination);

        public void Replace(string source, string destination) => Disk.Replace(source, destination);

        public void DeleteFile(string path) => Disk.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => Disk.DeleteEmptyDirectory(path);
    }
}
