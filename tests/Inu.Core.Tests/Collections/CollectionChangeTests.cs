using System.Reflection;
using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// Telling that a collection changed on disk without reading its files, and reading it again
/// while taking every unchanged request from the last read (decision 96): what the desktop app
/// polls and reloads with when a collection is edited in Bruno, an editor, or by git.
/// </summary>
public sealed class CollectionChangeTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static string CopyFixture(string name)
    {
        var from = Path.Combine(OpenCollectionTests.Fixtures, name);
        var to = NewDirectory();
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Join(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return to;
    }

    private static async Task<CollectionTree> OpenAsync(string root, IFileSystem? fileSystem = null)
    {
        var result = await CollectionFormats.OpenAsync(root, fileSystem ?? Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        return result.Collection!;
    }

    private static async Task<CollectionTree> ReopenAsync(CollectionTree previous, IFileSystem? fileSystem = null)
    {
        var result = await CollectionFormats.ReopenAsync(previous, fileSystem ?? Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        return result.Collection!;
    }

    private static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
        folder.Items.SelectMany(item => item is CollectionFolder child ? new[] { item }.Concat(All(child)) : [item]);

    private static CollectionRequest Request(CollectionTree collection, string relative) =>
        Assert.IsType<CollectionRequest>(collection.FindItem(Path.GetFullPath(Path.Join(collection.Directory, relative))));

    private static bool Changed(CollectionTree collection) => CollectionFormats.HasChanged(collection, Disk, out _);

    /// <summary>Writes <paramref name="text"/> and moves the file's time on, so even a rewrite of the same size has a new stamp.</summary>
    private static void Write(string root, string relative, string text)
    {
        var path = Path.Join(root, relative);
        var before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.UtcNow;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(2));
    }

    private static string Text(string root, string relative) => File.ReadAllText(Path.Join(root, relative));

    [Fact]
    public async Task A_collection_nothing_has_touched_has_not_changed_and_checking_reads_no_file()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var counting = new ReadCountingFileSystem();

        Assert.False(CollectionFormats.HasChanged(collection, counting, out var now));

        Assert.Equal(0, counting.Reads);
        Assert.True(now.SameAs(collection.Snapshot));
        // 13 .yml files outside environments/, and the one file a file body sends.
        Assert.Equal(14, now.FileCount);
    }

    [Theory]
    [InlineData("users/get-user.yml")]
    [InlineData("users/folder.yml")]
    [InlineData("opencollection.yml")]
    [InlineData("realtime/ticker.yml")]
    public async Task Rewriting_any_collection_file_is_a_change_even_at_the_same_size(string file)
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);

        Write(root, file, Text(root, file));

        Assert.True(Changed(collection));
    }

    [Fact]
    public async Task Adding_or_removing_a_request_or_a_folder_is_a_change()
    {
        var root = CopyFixture("orders-api");
        var added = await OpenAsync(root);
        Write(root, "users/list-users.yml", "info:\n  name: List users\n  type: http\n\nhttp:\n  method: GET\n  url: http://localhost/users\n");
        Assert.True(Changed(added));

        var removed = await OpenAsync(root);
        File.Delete(Path.Join(root, "health.yml"));
        Assert.True(Changed(removed));

        var folder = await OpenAsync(root);
        Directory.CreateDirectory(Path.Join(root, "orders"));
        Assert.True(Changed(folder));
    }

    [Fact]
    public async Task A_file_body_s_file_changing_is_a_change_since_a_tab_holds_its_bytes()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);

        await File.WriteAllBytesAsync(Path.Join(root, "forms/data/avatar.bin"), [0x89, 0x50, 0x4E, 0x47, 1, 2, 3], Token);

        Assert.True(Changed(collection));
        var reread = await ReopenAsync(collection);
        File.Delete(Path.Join(root, "forms/data/avatar.bin"));
        Assert.True(Changed(reread));
    }

    [Theory]
    [InlineData("forms/data/notes.txt")]
    [InlineData("environments/staging.yml")]
    [InlineData(".git/HEAD.yml")]
    [InlineData("node_modules/x/package.yml")]
    [InlineData("users/notes.yaml")]
    public async Task Files_Bruno_doesn_t_read_as_part_of_the_collection_are_not_a_change(string file)
    {
        var root = CopyFixture("orders-api");
        Directory.CreateDirectory(Path.Join(root, ".git"));
        Directory.CreateDirectory(Path.Join(root, "node_modules", "x"));
        var collection = await OpenAsync(root);

        Write(root, file, "anything: at all\n");

        Assert.False(Changed(collection));
    }

    [Fact]
    public async Task A_folder_in_the_collection_s_ignore_list_is_not_watched()
    {
        var root = CopyFixture("orders-api");
        var settings = Text(root, "opencollection.yml");
        Write(root, "opencollection.yml", settings.Replace("extensions: {}", "extensions:\n  bruno:\n    ignore:\n      - scratch", StringComparison.Ordinal));
        Directory.CreateDirectory(Path.Join(root, "scratch"));
        var collection = await OpenAsync(root);

        Write(root, "scratch/try.yml", "info:\n  name: Try\n");

        Assert.False(Changed(collection));
    }

    [Fact]
    public async Task Reading_again_reads_only_the_changed_request_and_takes_every_other_from_the_last_read()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Request(collection, "users/create-user.yml");
        Write(root, "users/get-user.yml", Text(root, "users/get-user.yml").Replace("name: Get user", "name: Fetch user", StringComparison.Ordinal));
        var counting = new ReadCountingFileSystem();

        var reread = await ReopenAsync(collection, counting);

        // The changed request, the collection's file, and the two folder files are read; no other request is.
        Assert.Equal(["folder.yml", "folder.yml", "get-user.yml", "opencollection.yml"], counting.Read.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(collection.RequestCount, reread.RequestCount);
        Assert.Equal(collection.RequestCount - 1, reread.ReusedRequests);
        Assert.Equal("Fetch user", Request(reread, "users/get-user.yml").Name);
        Assert.False(Changed(reread));

        // The unchanged request shares its parsed file, and the last read's tree is left as it was.
        var after = Request(reread, "users/create-user.yml");
        Assert.NotSame(before, after);
        Assert.Same(before.File, after.File);
        Assert.Same(collection.FindItem(Path.Join(root, "users")), before.Parent);
        Assert.Same(reread.FindItem(Path.Join(root, "users")), after.Parent);
        Assert.Equal("Get user", Request(collection, "users/get-user.yml").Name);
    }

    [Fact]
    public async Task Reading_again_gives_the_same_tree_as_opening_afresh()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        Write(root, "users/delete-user.yml", Text(root, "users/delete-user.yml").Replace("seq: 3", "seq: 0.5", StringComparison.Ordinal));
        File.Delete(Path.Join(root, "health.yml"));
        Write(root, "graphql/broken.yml", "info: [unclosed\n");

        var reread = await ReopenAsync(collection);
        var fresh = await OpenAsync(root);

        Assert.Equal(Describe(fresh.Root), Describe(reread.Root));
        Assert.Equal(fresh.RequestCount, reread.RequestCount);
        Assert.Equal(fresh.BrokenFiles.Select(b => b.Error.ToString()), reread.BrokenFiles.Select(b => b.Error.ToString()));
        Assert.True(fresh.Snapshot!.SameAs(reread.Snapshot));

        static string Describe(CollectionFolder folder) =>
            string.Join("\n", All(folder).Select(i => $"{i.GetType().Name} {i.Path} {i.Name} {(i as CollectionRequest)?.Seq} {i.Parent?.Path}"));
    }

    [Fact]
    public async Task A_request_taken_from_the_last_read_keeps_every_property_it_had()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        Write(root, "health.yml", Text(root, "health.yml") + "\n");

        var reread = await ReopenAsync(collection);

        var properties = typeof(CollectionRequest).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != nameof(CollectionItem.Parent)).ToList();
        Assert.Contains(properties, p => p.Name == nameof(CollectionRequest.File));
        foreach (var before in All(collection.Root).OfType<CollectionRequest>().Where(r => Path.GetFileName(r.Path) != "health.yml"))
        {
            var after = Assert.IsType<CollectionRequest>(reread.FindItem(before.Path));
            foreach (var property in properties)
            {
                Assert.Equal(property.GetValue(before), property.GetValue(after));
            }
        }
    }

    [Fact]
    public async Task A_file_written_while_it_was_being_read_is_seen_as_changed_afterwards()
    {
        var root = CopyFixture("orders-api");
        var path = Path.Join(root, "health.yml");

        // The file changes after its folder was listed and before it is read: the read has the new
        // text, and the stamp kept is the old one, so the next check reads it again rather than
        // keeping a stamp that hides a change.
        var racing = new ReadCountingFileSystem
        {
            BeforeRead = p =>
            {
                if (p == path)
                {
                    Write(root, "health.yml", Text(root, "health.yml").Replace("name: Health", "name: Health check", StringComparison.Ordinal));
                }
            },
        };
        var collection = await OpenAsync(root, racing);

        Assert.True(Changed(collection));
        var reread = await ReopenAsync(collection);
        Assert.Equal("Health check", Request(reread, "health.yml").Name);
        Assert.False(Changed(reread));
    }

    [Fact]
    public async Task A_collection_whose_folder_is_gone_has_changed_and_reading_it_again_says_why()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);

        Directory.Delete(root, recursive: true);

        Assert.True(Changed(collection));
        var reread = await CollectionFormats.ReopenAsync(collection, Disk, Token);
        Assert.False(reread.Succeeded);
        Assert.Contains("isn't a Bruno collection", reread.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_that_can_t_be_listed_is_a_change_and_never_an_exception()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var locked = new ReadCountingFileSystem { Unlistable = Path.Join(root, "users") };

        Assert.True(CollectionFormats.HasChanged(collection, locked, out _));
        var reread = await CollectionFormats.ReopenAsync(collection, locked, Token);

        Assert.False(reread.Succeeded);
        Assert.Contains("Couldn't read Orders API again", reread.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_request_prepared_from_two_reads_sends_the_same_and_a_changed_header_doesn_t()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var first = await PrepareAsync(collection, "users/create-user.yml");

        Write(root, "users/create-user.yml", Text(root, "users/create-user.yml").Replace("name: Create user", "name: Make a user", StringComparison.Ordinal));
        var renamed = await ReopenAsync(collection);
        var second = await PrepareAsync(renamed, "users/create-user.yml");
        Assert.NotEqual(first.Name, second.Name);
        Assert.True(first.SendsSameAs(second));

        Write(root, "users/folder.yml", Text(root, "users/folder.yml").Replace("value: payments", "value: billing", StringComparison.Ordinal));
        var folderChanged = await ReopenAsync(renamed);
        var third = await PrepareAsync(folderChanged, "users/create-user.yml");
        Assert.False(second.SendsSameAs(third));
        Assert.Contains(third.Headers, h => h is { Name: "X-Team", Value: "billing" });

        static async Task<PreparedRequest> PrepareAsync(CollectionTree collection, string file)
        {
            var prepared = await CollectionRequestPreparer.PrepareAsync(collection, Request(collection, file), Disk, Token);
            return Assert.IsType<PreparedRequest>(prepared.Request);
        }
    }

    /// <summary>The real disk, counting the files read through it, and optionally failing to list one folder.</summary>
    private sealed class ReadCountingFileSystem : IFileSystem
    {
        private readonly List<string> _read = [];

        public IReadOnlyList<string> Read => _read;

        public int Reads => _read.Count;

        public Action<string>? BeforeRead { get; init; }

        public string? Unlistable { get; init; }

        public void CreateDirectory(string path) => Disk.CreateDirectory(path);

        public bool FileExists(string path) => Disk.FileExists(path);

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => Disk.WriteAllBytesAsync(path, bytes, cancellationToken);

        public Stream CreateFile(string path) => Disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken)
        {
            BeforeRead?.Invoke(path);
            _read.Add(path);
            return Disk.ReadAllBytesAsync(path, cancellationToken);
        }

        public IReadableFile OpenRead(string path) => Disk.OpenRead(path);

        public ITemporaryFile CreateTemporaryFile(string directory) => Disk.CreateTemporaryFile(directory);

        public IReadOnlyList<string> ListFiles(string directory) => Disk.ListFiles(directory);

        public IReadOnlyList<FileStamp> ListFileStamps(string directory) =>
            directory == Unlistable ? throw new UnauthorizedAccessException($"Access to the path '{directory}' is denied.") : Disk.ListFileStamps(directory);

        public IReadOnlyList<string> ListDirectories(string directory) => Disk.ListDirectories(directory);

        public void Move(string source, string destination) => Disk.Move(source, destination);

        public void Replace(string source, string destination) => Disk.Replace(source, destination);

        public void DeleteFile(string path) => Disk.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => Disk.DeleteEmptyDirectory(path);
    }
}
