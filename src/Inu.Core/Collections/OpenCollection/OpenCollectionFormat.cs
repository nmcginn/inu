using System.Globalization;
using System.Text;
using Inu.Core.Storage;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Bruno's OpenCollection YAML layout (decision 43): <c>opencollection.yml</c> at the root, each
/// folder a directory with an optional <c>folder.yml</c>, each request a <c>.yml</c> file. Walked
/// as Bruno's own CLI walks it (<c>@usebruno/cli</c> 4.4.0): <c>environments/</c>, <c>.git</c>,
/// <c>node_modules</c>, symbolic links, and the collection's ignore list are left out.
/// </summary>
public sealed class OpenCollectionFormat : ICollectionFormat
{
    public const string CollectionFileName = "opencollection.yml";
    public const string FolderFileName = "folder.yml";
    public const string RequestExtension = ".yml";

    public static OpenCollectionFormat Instance { get; } = new();

    public string Name => "OpenCollection YAML";

    public bool IsCollection(string directory, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return fileSystem.FileExists(Path.Join(directory, CollectionFileName));
    }

    public async Task<CollectionOpenResult> OpenAsync(string directory, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var collectionPath = Path.Join(root, CollectionFileName);
        var (text, readError) = await ReadTextAsync(fileSystem, collectionPath, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return new CollectionOpenResult(null, $"Couldn't open the collection: {CollectionFileName} couldn't be read: {readError}");
        }

        var (settings, error) = OpenCollectionReader.ReadCollection(collectionPath, text);
        if (settings is null)
        {
            return new CollectionOpenResult(null, $"Couldn't open the collection: {error}");
        }

        var walk = new Walk(root, fileSystem, settings.Ignore, cancellationToken);
        var folder = new CollectionFolder { Name = settings.Name, Path = root };
        folder.SetItems(await walk.ItemsAsync(root).ConfigureAwait(false));
        return new CollectionOpenResult(
            new CollectionTree
            {
                Name = settings.Name,
                Directory = root,
                FormatName = Name,
                Version = settings.Version,
                Defaults = settings.Defaults,
                Root = folder,
                File = settings.File,
                BrokenFiles = walk.Broken,
                RequestCount = walk.RequestCount,
            },
            null);
    }

    /// <summary>A file as UTF-8 text, as Bruno reads it (invalid bytes become U+FFFD, a byte order mark is dropped), or why it couldn't be read.</summary>
    private static async Task<(string? Text, string? Error)> ReadTextAsync(IFileSystem fileSystem, string path, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await fileSystem.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var span = bytes.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                span = span[3..];
            }

            return (Encoding.UTF8.GetString(span), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, e.Message);
        }
    }

    private sealed class Walk(string root, IFileSystem fileSystem, IReadOnlyList<string> ignore, CancellationToken cancellationToken)
    {
        private readonly List<CollectionBrokenFile> _broken = [];

        public IReadOnlyList<CollectionBrokenFile> Broken => _broken;

        public int RequestCount { get; private set; }

        public async Task<List<CollectionItem>> ItemsAsync(string directory)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folders = new List<CollectionFolder>();
            foreach (var child in fileSystem.ListDirectories(directory))
            {
                if (IsIgnored(child))
                {
                    continue;
                }

                folders.Add(await FolderAsync(child).ConfigureAwait(false));
            }

            var requests = new List<CollectionRequest>();
            var broken = new List<CollectionBrokenFile>();
            var files = fileSystem.ListFiles(directory).OrderBy(Path.GetFileName, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (name is CollectionFileName or FolderFileName || !Path.GetExtension(name).Equals(RequestExtension, StringComparison.Ordinal))
                {
                    continue;
                }

                var (text, readError) = await ReadTextAsync(fileSystem, file, cancellationToken).ConfigureAwait(false);
                if (text is null)
                {
                    broken.Add(BrokenItem(file, new CollectionFileError(file, 0, 0, $"Couldn't be read: {readError}")));
                    continue;
                }

                var (request, error) = OpenCollectionReader.ReadRequest(file, text);
                if (request is null)
                {
                    broken.Add(BrokenItem(file, error!));
                    continue;
                }

                requests.Add(request);
            }

            RequestCount += requests.Count;
            _broken.AddRange(broken);

            // Folders by name then seq, requests by seq (a stable sort, so equal seqs stay in name order).
            var items = new List<CollectionItem>(folders.Count + requests.Count + broken.Count);
            items.AddRange(SortByNameThenSequence(folders));
            items.AddRange(requests.OrderBy(r => r.Seq));
            items.AddRange(broken);
            return items;
        }

        private async Task<CollectionFolder> FolderAsync(string directory)
        {
            var folderFile = Path.Join(directory, FolderFileName);
            FolderSettings? settings = null;
            CollectionBrokenFile? brokenFolderFile = null;
            if (fileSystem.FileExists(folderFile))
            {
                var (text, readError) = await ReadTextAsync(fileSystem, folderFile, cancellationToken).ConfigureAwait(false);
                if (text is null)
                {
                    brokenFolderFile = BrokenItem(folderFile, new CollectionFileError(folderFile, 0, 0, $"Couldn't be read: {readError}"));
                }
                else
                {
                    var (read, error) = OpenCollectionReader.ReadFolder(folderFile, text);
                    settings = read;
                    if (read is null)
                    {
                        brokenFolderFile = BrokenItem(folderFile, error!);
                    }
                }
            }

            var folder = new CollectionFolder
            {
                Name = settings?.Name is { Length: > 0 } name ? name : Path.GetFileName(directory),
                Path = directory,
                Seq = settings?.Seq,
                Defaults = settings?.Defaults ?? CollectionDefaults.None,
                File = settings?.File,
            };
            var items = await ItemsAsync(directory).ConfigureAwait(false);
            if (brokenFolderFile is not null)
            {
                // Its folder still opens, without the folder's own settings, and says why.
                _broken.Add(brokenFolderFile);
                items.Insert(0, brokenFolderFile);
            }

            folder.SetItems(items);
            return folder;
        }

        private static CollectionBrokenFile BrokenItem(string path, CollectionFileError error) =>
            new() { Name = Path.GetFileName(path), Path = path, Error = error };

        private bool IsIgnored(string directory)
        {
            var name = Path.GetFileName(directory);
            if (name is ".git" or "node_modules")
            {
                return true;
            }

            var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
            if (relative == "environments")
            {
                return true;
            }

            foreach (var entry in ignore)
            {
                var trimmed = entry.Replace('\\', '/').Trim('/');
                if (trimmed == name || trimmed == relative)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// <c>sortByNameThenSequence</c> from <c>@usebruno/common</c>: folders in name order, then each
    /// folder with a positive whole <c>seq</c> moved to position <c>seq</c>, in seq order.
    /// </summary>
    internal static List<CollectionFolder> SortByNameThenSequence(IEnumerable<CollectionFolder> folders)
    {
        var byName = folders.OrderBy(f => Path.GetFileName(f.Path), StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.None)).ToList();
        static bool HasSeq(CollectionFolder f) => f.Seq is { } seq && seq > 0 && seq == Math.Floor(seq) && seq <= int.MaxValue;
        var result = byName.Where(f => !HasSeq(f)).ToList();
        foreach (var folder in byName.Where(HasSeq).OrderBy(f => f.Seq))
        {
            var index = (int)folder.Seq!.Value - 1;
            if (index < result.Count && result[index].Seq == folder.Seq)
            {
                // Bruno groups equal seqs together at that position.
                var end = index;
                while (end < result.Count && result[end].Seq == folder.Seq)
                {
                    end++;
                }

                result.Insert(end, folder);
            }
            else
            {
                result.Insert(Math.Min(index, result.Count), folder);
            }
        }

        return result;
    }
}
