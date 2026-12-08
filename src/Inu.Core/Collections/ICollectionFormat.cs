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
}
