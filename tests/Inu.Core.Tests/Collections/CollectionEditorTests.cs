using System.Text;
using Inu.Core.Collections;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Collections.Yaml;
using Inu.Core.Storage;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M9's create, rename, and move (decision 95): each changes one request file and no other, and an
/// existing file only where the change is, so every fixture shape (Bruno's own, hand-edited with
/// comments, flow style, CRLF, a byte order mark, and unknown blocks) keeps every other byte.
/// </summary>
public sealed class CollectionEditorTests
{
    private static readonly PhysicalFileSystem Disk = new();

    /// <summary>A copy of a fixture collection to change.</summary>
    internal static string CopyFixture(string name)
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

    internal static async Task<CollectionTree> OpenAsync(string root)
    {
        var result = await CollectionFormats.OpenAsync(root, Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        return result.Collection!;
    }

    internal static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
        folder.Items.SelectMany(item => item is CollectionFolder child ? new[] { item }.Concat(All(child)) : [item]);

    internal static CollectionRequest Request(CollectionTree collection, string relative) =>
        All(collection.Root).OfType<CollectionRequest>().Single(r => Relative(collection.Directory, r.Path) == relative);

    private static CollectionFolder Folder(CollectionTree collection, string relative) =>
        relative.Length == 0 ? collection.Root : All(collection.Root).OfType<CollectionFolder>().Single(f => Relative(collection.Directory, f.Path) == relative);

    internal static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>Every file under <paramref name="root"/> and its bytes.</summary>
    internal static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Relative(root, f), File.ReadAllBytes);

    /// <summary>Asserts that nothing but the files named changed, appeared, or went.</summary>
    internal static void AssertOnlyChanged(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after, params string[] changed)
    {
        foreach (var (file, bytes) in before.Where(b => !changed.Contains(b.Key)))
        {
            Assert.True(after.TryGetValue(file, out var now), $"{file} went");
            Assert.True(bytes.AsSpan().SequenceEqual(now), $"{file} changed");
        }

        Assert.Empty(after.Keys.Except(before.Keys).Except(changed));
    }

    /// <summary>The name's text in the file as written, from the value's start to its end.</summary>
    private static (int Start, int End) NameSpan(CollectionRequest request)
    {
        var info = (YamlMapping)((YamlMapping)request.File.Document.Root)["info"]!;
        var value = info["name"]!;
        return (value.Start.Offset, value.EndOffset);
    }

    public static async Task<TheoryData<string, string>> EveryFixtureRequest()
    {
        var data = new TheoryData<string, string>();
        foreach (var collection in new[] { "orders-api", "hand-edited", "saved" })
        {
            var root = Path.Combine(OpenCollectionTests.Fixtures, collection);
            var tree = (await CollectionFormats.OpenAsync(root, Disk, CancellationToken.None)).Collection!;
            foreach (var request in All(tree.Root).OfType<CollectionRequest>())
            {
                data.Add(collection, Relative(root, request.Path));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryFixtureRequest))]
    public async Task Renaming_any_fixture_request_changes_only_its_name_and_renaming_it_back_restores_Bruno_s_files_byte_for_byte(string fixture, string file)
    {
        var root = CopyFixture(fixture);
        var collection = await OpenAsync(root);
        var request = Request(collection, file);
        var original = request.File.Document.Source;
        var originalName = request.Name;
        var (start, end) = NameSpan(request);
        var before = Snapshot(root);

        // Quoting, a flow indicator, and Japanese: whatever the file's style, the name reads back exactly.
        const string Renamed = "Renamed: {柴犬}, it's \"v2\"";
        var result = await CollectionEditor.RenameRequestAsync(request, Renamed, Path.GetFileNameWithoutExtension(file), Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(request.Path, result.FilePath);
        var after = Snapshot(root);
        AssertOnlyChanged(before, after, file);
        var bytes = after[file];
        var bom = before[file].AsSpan().StartsWith(Encoding.UTF8.Preamble);
        Assert.Equal(bom, bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        var text = Encoding.UTF8.GetString(bytes.AsSpan(bom ? 3 : 0));
        Assert.StartsWith(original[..start], text, StringComparison.Ordinal);
        var kept = end;
        while (kept > start && original[kept - 1] is '\n' or '\r')
        {
            kept--;
        }

        Assert.EndsWith(original[kept..], text, StringComparison.Ordinal);

        var reread = Request(await OpenAsync(root), file);
        Assert.Equal(Renamed, reread.Name);
        Assert.Equal(request.Method, reread.Method);
        Assert.Equal(request.Url, reread.Url);
        Assert.Equal(request.Headers, reread.Headers);
        Assert.Equal(request.Seq, reread.Seq);
        Assert.Equal(request.File.UnknownBlocks.Select(u => u.Text), reread.File.UnknownBlocks.Select(u => u.Text));

        // Back again: a name Bruno wrote comes back exactly as it was.
        var back = await CollectionEditor.RenameRequestAsync(reread, originalName, Path.GetFileNameWithoutExtension(file), Disk, Token);
        Assert.True(back.Succeeded, back.Error);
        var writtenAsBruno = YamlScalarWriter.Write(originalName, "    ") == original[start..end];
        if (writtenAsBruno)
        {
            Assert.Equal(before[file], await File.ReadAllBytesAsync(Path.Join(root, file), Token));
        }
        else
        {
            Assert.Equal(originalName, Request(await OpenAsync(root), file).Name);
        }

        Assert.True(fixture == "hand-edited" || writtenAsBruno, $"{file}'s name isn't written as Bruno writes it");
    }

    [Fact]
    public async Task Renaming_only_the_file_moves_it_with_every_byte_kept_and_both_together_change_the_name_too()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var moved = await CollectionEditor.RenameRequestAsync(Request(collection, "users/get-user.yml"), "Get user", "Get user", Disk, Token);

        Assert.True(moved.Succeeded, moved.Error);
        Assert.Equal(Path.Join(root, "users", "Get user.yml"), moved.FilePath);
        var after = Snapshot(root);
        Assert.False(after.ContainsKey("users/get-user.yml"));
        Assert.Equal(before["users/get-user.yml"], after["users/Get user.yml"]);
        AssertOnlyChanged(before, after, "users/get-user.yml", "users/Get user.yml");

        collection = await OpenAsync(root);
        var both = await CollectionEditor.RenameRequestAsync(Request(collection, "users/Get user.yml"), "Fetch user", "fetch-user.yml", Disk, Token);

        Assert.True(both.Succeeded, both.Error);
        Assert.Equal(Path.Join(root, "users", "fetch-user.yml"), both.FilePath);
        var reread = Request(await OpenAsync(root), "users/fetch-user.yml");
        Assert.Equal("Fetch user", reread.Name);
        Assert.Equal(
            Encoding.UTF8.GetString(before["users/get-user.yml"]).Replace("name: Get user", "name: Fetch user", StringComparison.Ordinal),
            reread.File.Document.Source);
        Assert.False(File.Exists(Path.Join(root, "users", "Get user.yml")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_file_name_that_changes_only_in_case_is_renamed_through_a_step_so_no_file_system_takes_it_for_itself()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var bytes = await File.ReadAllBytesAsync(Path.Join(root, "health.yml"), Token);

        var result = await CollectionEditor.RenameRequestAsync(Request(collection, "health.yml"), "Health", "Health", Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Health.yml"], Directory.GetFiles(root, "*ealth.yml").Select(Path.GetFileName));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Join(root, "Health.yml"), Token));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_case_only_rename_onto_another_file_with_that_exact_name_puts_the_request_back()
    {
        // Two files differing only in case can exist where the file system tells case apart (Linux).
        var root = CopyFixture("orders-api");
        var other = Path.Join(root, "Health.yml");
        await File.WriteAllTextAsync(other, "info:\n  name: Other\n  type: http\n", Token);
        if (File.Exists(Path.Join(root, "HEALTH.yml")))
        {
            // A file system that ignores case can't hold both, so there's nothing to test.
            return;
        }

        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var result = await CollectionEditor.RenameRequestAsync(Request(collection, "health.yml"), "Health", "Health", Disk, Token);

        Assert.Equal("Health.yml already exists in Orders API, and INU never replaces a request. Choose another file name.", result.Error);
        AssertOnlyChanged(before, Snapshot(root));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("create-user", "users already has a request file called create-user.yml")]
    [InlineData("Create-User", "users already has create-user.yml, which Windows and macOS would take for the same file as Create-User.yml")]
    [InlineData("folder", "Bruno reads folder.yml as the folder's or collection's own settings")]
    [InlineData("a/b", "can't be a file name everywhere INU runs")]
    [InlineData("trailing.", "ends with a dot or a space")]
    [InlineData("  ", "needs a file name")]
    public async Task A_file_name_taken_in_the_folder_or_that_can_t_be_a_file_everywhere_is_refused_and_nothing_changes(string fileName, string because)
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var result = await CollectionEditor.RenameRequestAsync(Request(collection, "users/get-user.yml"), "Renamed", fileName, Disk, Token);

        Assert.False(result.Succeeded);
        Assert.Contains(because.Replace("users already", "Users already", StringComparison.Ordinal), result.Error, StringComparison.Ordinal);
        AssertOnlyChanged(before, Snapshot(root));
    }

    [Fact]
    public async Task A_name_taken_but_for_case_is_said_the_same_where_the_file_system_ignores_case()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var disk = new CaseBlindFileSystem();

        var renamed = await CollectionEditor.RenameRequestAsync(Request(collection, "users/get-user.yml"), "Renamed", "Create-User", disk, Token);
        var created = await CollectionEditor.CreateRequestAsync(collection, Folder(collection, "users"), "New", "GET-USER", "GET", "", disk, Token);

        Assert.Equal("Users already has create-user.yml, which Windows and macOS would take for the same file as Create-User.yml. Choose another file name.", renamed.Error);
        Assert.Equal("Users already has get-user.yml, which Windows and macOS would take for the same file as GET-USER.yml. Choose another file name.", created.Error);
    }

    /// <summary>The real disk, except that a file's name is found whatever its case, as on macOS and Windows.</summary>
    private sealed class CaseBlindFileSystem : IFileSystem
    {
        public void CreateDirectory(string path) => Disk.CreateDirectory(path);

        public bool FileExists(string path) =>
            Disk.ListFiles(Path.GetDirectoryName(path)!).Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => Disk.WriteAllBytesAsync(path, bytes, cancellationToken);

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

    [Theory]
    [InlineData("", "needs a name")]
    [InlineData("two\nlines", "one line")]
    [InlineData("a\ttab", "one line")]
    [InlineData("separator\u2028here", "one line")]
    public async Task A_name_that_isn_t_one_line_of_text_is_refused(string name, string because)
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);

        var result = await CollectionEditor.RenameRequestAsync(Request(collection, "health.yml"), name, "health", Disk, Token);

        Assert.False(result.Succeeded);
        Assert.Contains(because, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_changed_on_disk_since_the_collection_was_read_is_left_alone()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var path = Path.Join(root, "health.yml");
        await File.AppendAllTextAsync(path, "docs: changed in Bruno\n", Token);
        var before = Snapshot(root);

        var renamed = await CollectionEditor.RenameRequestAsync(Request(collection, "health.yml"), "Renamed", "renamed", Disk, Token);
        var moved = await CollectionEditor.MoveRequestAsync(collection, Request(collection, "health.yml"), Folder(collection, "users"), Disk, Token);
        File.Delete(path);
        var gone = await CollectionEditor.RenameRequestAsync(Request(collection, "health.yml"), "Renamed", "health", Disk, Token);

        Assert.Equal("health.yml has changed on disk since INU read it, so INU left it alone.", renamed.Error);
        Assert.Equal(renamed.Error, moved.Error);
        Assert.Equal($"{path} isn't there any more: it was moved or deleted outside INU.", gone.Error);
        before.Remove("health.yml");
        AssertOnlyChanged(before, Snapshot(root));
    }

    [Fact]
    public async Task A_file_that_isn_t_UTF_8_is_left_alone_because_writing_it_again_would_change_bytes()
    {
        var root = CopyFixture("orders-api");
        var path = Path.Join(root, "latin1.yml");
        byte[] latin1 = [.. "info:\n  name: Latin-1\n  type: http\n\nhttp:\n  method: GET\n  url: http://localhost/caf"u8, 0xE9, (byte)'\n'];
        await File.WriteAllBytesAsync(path, latin1, Token);
        var collection = await OpenAsync(root);

        var result = await CollectionEditor.RenameRequestAsync(Request(collection, "latin1.yml"), "Renamed", "latin1", Disk, Token);

        Assert.Equal("latin1.yml isn't valid UTF-8 text, so writing it again would change bytes INU can't read. Fix its encoding first (Bruno writes UTF-8).", result.Error);
        Assert.Equal(latin1, await File.ReadAllBytesAsync(path, Token));
    }

    [Fact]
    public async Task A_moved_request_goes_last_in_its_new_folder_with_only_its_seq_changed()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);
        var health = Request(collection, "health.yml");

        var result = await CollectionEditor.MoveRequestAsync(collection, health, Folder(collection, "users"), Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Path.Join(root, "users", "health.yml"), result.FilePath);
        var after = Snapshot(root);
        AssertOnlyChanged(before, after, "health.yml", "users/health.yml");
        Assert.False(after.ContainsKey("health.yml"));
        Assert.Equal(
            Encoding.UTF8.GetString(before["health.yml"]).Replace("  seq: 1\n", "  seq: 4\n", StringComparison.Ordinal),
            Encoding.UTF8.GetString(after["users/health.yml"]));

        var users = Folder(await OpenAsync(root), "users");
        Assert.Equal(["Get user", "Create user", "Delete user", "Health"], users.Items.Select(i => i.Name));
    }

    public static TheoryData<string, string, string> WithoutSeq => new()
    {
        { "a block info", "info:\n  name: No seq\n  type: http\n\nhttp:\n  method: GET\n  url: http://localhost/a\n", "info:\n  name: No seq\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: http://localhost/a\n" },
        { "a comment after type", "info:\n  name: No seq\n  type: http # kind\n  tags: [a]\nhttp:\n  url: http://localhost/a\n", "info:\n  name: No seq\n  type: http # kind\n  seq: 1\n  tags: [a]\nhttp:\n  url: http://localhost/a\n" },
        { "CRLF", "info:\r\n  name: No seq\r\n  type: http\r\n\r\nhttp:\r\n  url: http://localhost/a\r\n", "info:\r\n  name: No seq\r\n  type: http\r\n  seq: 1\r\n\r\nhttp:\r\n  url: http://localhost/a\r\n" },
        { "a flow info", "info: { name: No seq, type: http }\nhttp:\n  url: http://localhost/a\n", "info: { name: No seq, type: http, seq: 1 }\nhttp:\n  url: http://localhost/a\n" },
        { "type last, no final line break", "http:\n  url: http://localhost/a\ninfo:\n    name: No seq\n    type: http", "http:\n  url: http://localhost/a\ninfo:\n    name: No seq\n    type: http\n    seq: 1" },
    };

    [Theory]
    [MemberData(nameof(WithoutSeq))]
    public async Task Moving_a_request_with_no_seq_adds_one_after_its_type_in_the_file_s_own_style(string what, string text, string expected)
    {
        var root = CopyFixture("orders-api");
        await File.WriteAllTextAsync(Path.Join(root, "graphql", "no-seq.yml"), text, Token);
        Directory.CreateDirectory(Path.Join(root, "empty"));
        var collection = await OpenAsync(root);

        var result = await CollectionEditor.MoveRequestAsync(collection, Request(collection, "graphql/no-seq.yml"), Folder(collection, "empty"), Disk, Token);

        Assert.True(result.Succeeded, $"{what}: {result.Error}");
        Assert.Equal(expected, await File.ReadAllTextAsync(Path.Join(root, "empty", "no-seq.yml"), Token));
    }

    public static TheoryData<string, string, string> OddNames => new()
    {
        { "an empty name", "info:\n  name:\n  type: http\n", "info:\n  name: New\n  type: http\n" },
        { "a null name", "info:\n  name: ~ # none\n  type: http\n", "info:\n  name: New # none\n  type: http\n" },
        { "a block name", "info:\n  name: |-\n    Block\n  type: http\n", "info:\n  name: New\n  type: http\n" },
        { "no name", "info:\n  type: http\n", "info:\n  name: New\n  type: http\n" },
        { "no name, flow", "info: {type: http}\n", "info: {name: New, type: http}\n" },
        { "a quoted name, flow", "info: {name: 'Old', type: http}\n", "info: {name: New, type: http}\n" },
    };

    [Theory]
    [MemberData(nameof(OddNames))]
    public void A_name_written_any_way_YAML_allows_or_not_at_all_is_set_where_it_is_or_first_in_info(string what, string text, string expected)
    {
        var document = YamlParser.Parse(text).Document!;

        var (edited, error) = OpenCollectionEdits.SetInfo(document, "New", null);

        Assert.True(error is null, $"{what}: {error}");
        Assert.Equal(expected, edited);
    }

    [Fact]
    public void A_name_with_a_flow_indicator_is_quoted_inside_a_flow_info_and_reads_back_exactly()
    {
        var document = YamlParser.Parse("info: { name: Old, type: http }\nhttp:\n  url: x\n").Document!;

        var (edited, _) = OpenCollectionEdits.SetInfo(document, "a, b [c] \\ \"d\"", null);

        Assert.Equal("info: { name: \"a, b [c] \\\\ \\\"d\\\"\", type: http }\nhttp:\n  url: x\n", edited);
        Assert.Equal("a, b [c] \\ \"d\"", OpenCollectionReader.ReadRequest("x.yml", edited!).Request!.Name);
    }

    [Fact]
    public async Task A_move_into_a_folder_with_that_file_name_another_collection_or_its_own_folder_is_refused()
    {
        var root = CopyFixture("orders-api");
        await File.WriteAllTextAsync(Path.Join(root, "users", "Health.yml"), "info:\n  name: Other health\n  type: http\n", Token);
        var other = await OpenAsync(CopyFixture("saved"));
        var collection = await OpenAsync(root);
        var before = Snapshot(root);
        var health = Request(collection, "health.yml");

        var taken = await CollectionEditor.MoveRequestAsync(collection, health, Folder(collection, "users"), Disk, Token);
        var elsewhere = await CollectionEditor.MoveRequestAsync(collection, health, other.Root, Disk, Token);
        var same = await CollectionEditor.MoveRequestAsync(collection, health, collection.Root, Disk, Token);

        Assert.Equal("Users already has Health.yml, which Windows and macOS would take for the same file as health.yml. Choose another file name.", taken.Error);
        Assert.Equal("'Health' can only move to a folder of its own collection, 'Orders API'. Bruno moves requests within a collection too.", elsewhere.Error);
        Assert.Equal("'Health' is already in Orders API. Choose another folder.", same.Error);
        AssertOnlyChanged(before, Snapshot(root));
    }

    [Fact]
    public async Task A_new_request_is_the_file_Bruno_makes_last_in_its_folder_with_its_auth_inherited()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var result = await CollectionEditor.CreateRequestAsync(collection, Folder(collection, "users"), "List users: all", "List users", "GET", "{{baseUrl}}/users?page=1", Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Path.Join(root, "users", "List users.yml"), result.FilePath);
        AssertOnlyChanged(before, Snapshot(root), "users/List users.yml");
        Assert.Equal(
            """
            info:
              name: "List users: all"
              type: http
              seq: 4

            http:
              method: GET
              url: "{{baseUrl}}/users?page=1"
              auth: inherit

            settings:
              encodeUrl: true
              timeout: 0
              followRedirects: true
              maxRedirects: 5
              forwardAuthorizationHeader: true

            """,
            await File.ReadAllTextAsync(result.FilePath!, Token));

        var reread = await OpenAsync(root);
        var created = Request(reread, "users/List users.yml");
        Assert.Equal("List users: all", created.Name);
        Assert.True(created.Auth.IsInherit);
        Assert.Equal("List users: all", Folder(reread, "users").Items[^1].Name);
    }

    [Fact]
    public async Task A_new_request_never_replaces_a_file_and_needs_a_method_and_a_one_line_URL()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);
        var users = Folder(collection, "users");

        var taken = await CollectionEditor.CreateRequestAsync(collection, users, "Get user", "GET-USER", "GET", "", Disk, Token);
        var method = await CollectionEditor.CreateRequestAsync(collection, users, "New", "new", "GET POST", "", Disk, Token);
        var url = await CollectionEditor.CreateRequestAsync(collection, users, "New", "new", "GET", "http://a\nb", Disk, Token);

        Assert.Contains("which Windows and macOS would take for the same file as GET-USER.yml", taken.Error, StringComparison.Ordinal);
        Assert.Equal("'GET POST' isn't a method INU can send: a method is one word, such as GET or POST.", method.Error);
        Assert.Contains("on one line", url.Error, StringComparison.Ordinal);
        AssertOnlyChanged(before, Snapshot(root));
    }

    [Fact]
    public async Task A_full_disk_leaves_the_request_where_and_as_it_was_and_writes_nothing()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);
        var full = new FullDiskFileSystem();

        var renamed = await CollectionEditor.RenameRequestAsync(Request(collection, "users/get-user.yml"), "Fetch user", "fetch-user", full, Token);
        var moved = await CollectionEditor.MoveRequestAsync(collection, Request(collection, "health.yml"), Folder(collection, "users"), full, Token);
        var created = await CollectionEditor.CreateRequestAsync(collection, collection.Root, "New", "new", "GET", "", full, Token);

        Assert.StartsWith($"couldn't write {Path.Join(root, "users", "fetch-user.yml")}: No space left on device", renamed.Error, StringComparison.Ordinal);
        Assert.EndsWith("The request is as it was.", renamed.Error, StringComparison.Ordinal);
        Assert.EndsWith("The request is as it was.", moved.Error, StringComparison.Ordinal);
        Assert.Contains("No space left on device", created.Error, StringComparison.Ordinal);
        AssertOnlyChanged(before, Snapshot(root));
    }

    [Fact]
    public void A_file_name_follows_a_name_as_Bruno_s_dialogs_make_one()
    {
        Assert.Equal("List users- all", CollectionSaver.FileNameFor("List users: all"));
        Assert.Equal("a-b-c", CollectionSaver.FileNameFor("a/b\\c"));
        Assert.Equal("Get user", CollectionSaver.FileNameFor("  Get user. . "));
        Assert.Equal("柴犬 取得", CollectionSaver.FileNameFor("柴犬 取得"));
        Assert.Equal("tab-here", CollectionSaver.FileNameFor("tab\there"));
    }
}
