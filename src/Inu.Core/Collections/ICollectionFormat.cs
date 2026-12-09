using Inu.Core.Collections.OpenCollection;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>
/// A collection format on disk (decision 43): Bruno's OpenCollection YAML now, classic <c>.bru</c>
/// behind the same interface later (M15). A format reads a whole collection directory into the
/// one model both front ends use.
/// </summary>
public interface ICollectionFormat
{
    /// <summary>The format as people know it, for messages.</summary>
    string Name { get; }

    /// <summary>Whether <paramref name="directory"/> is the root of a collection in this format.</summary>
    bool IsCollection(string directory, IFileSystem fileSystem);

    /// <summary>
    /// Reads the collection. A file that can't be read is a <see cref="CollectionBrokenFile"/> in
    /// the tree; only a collection file that can't be read fails the whole open. Never throws for
    /// either, only for cancellation.
    /// </summary>
    Task<CollectionOpenResult> OpenAsync(string directory, IFileSystem fileSystem, CancellationToken cancellationToken);

    /// <summary>
    /// Reads <paramref name="previous"/> again, as <see cref="OpenAsync"/> would, except that a
    /// request whose file is listed the same as when <paramref name="previous"/> was read is taken
    /// from it rather than read and parsed again (decision 96). <paramref name="previous"/> is left as it was.
    /// </summary>
    Task<CollectionOpenResult> ReopenAsync(CollectionTree previous, IFileSystem fileSystem, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the collection's files as they are now, reading none of them, to compare with
    /// <see cref="CollectionTree.Snapshot"/>. A folder that can't be listed is part of the answer, not an exception.
    /// </summary>
    CollectionSnapshot Scan(CollectionTree collection, IFileSystem fileSystem);
}

/// <summary>Every format INU reads, and opening a directory in whichever one it's in.</summary>
public static class CollectionFormats
{
    public static IReadOnlyList<ICollectionFormat> All { get; } = [OpenCollectionFormat.Instance];

    /// <summary>
    /// Opens the collection rooted at <paramref name="directory"/>, or says why not: no collection
    /// there, a format INU doesn't read yet, or a collection file it can't read (with its line).
    /// </summary>
    public static Task<CollectionOpenResult> OpenAsync(string directory, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(fileSystem);
        foreach (var format in All)
        {
            if (format.IsCollection(directory, fileSystem))
            {
                return format.OpenAsync(directory, fileSystem, cancellationToken);
            }
        }

        var error = fileSystem.FileExists(Path.Join(directory, "bruno.json"))
            ? $"{directory} is a Bruno collection in the classic .bru format (it has bruno.json). INU reads Bruno's YAML collections (opencollection.yml) so far; .bru collections are planned."
            : $"{directory} isn't a Bruno collection: it has no {OpenCollectionFormat.CollectionFileName}. Choose the folder that holds it.";
        return Task.FromResult(new CollectionOpenResult(null, error));
    }

    /// <summary>
    /// Whether any of <paramref name="collection"/>'s files has been added, removed, or written
    /// since it was read, by listing its folders and reading no file (decision 96). Off the UI
    /// thread: it lists every folder of the collection.
    /// </summary>
    /// <param name="now">What was seen, so a caller can tell a later change from this one.</param>
    public static bool HasChanged(CollectionTree collection, IFileSystem fileSystem, out CollectionSnapshot now)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(fileSystem);
        now = FormatOf(collection).Scan(collection, fileSystem);
        return !now.SameAs(collection.Snapshot);
    }

    /// <summary>
    /// Reads an open collection again, taking each request whose file hasn't changed from
    /// <paramref name="previous"/> (decision 96): after INU changes a file, or when one changed
    /// outside INU. Fails as <see cref="OpenAsync"/> does, and when a folder can't be listed any more.
    /// </summary>
    public static async Task<CollectionOpenResult> ReopenAsync(CollectionTree previous, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var format = FormatOf(previous);
        try
        {
            return format.IsCollection(previous.Directory, fileSystem)
                ? await format.ReopenAsync(previous, fileSystem, cancellationToken).ConfigureAwait(false)
                : await OpenAsync(previous.Directory, fileSystem, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new CollectionOpenResult(null, $"Couldn't read {previous.Name} again: {e.Message}");
        }
    }

    private static ICollectionFormat FormatOf(CollectionTree collection) =>
        All.FirstOrDefault(f => f.Name == collection.FormatName) ?? All[0];
}
