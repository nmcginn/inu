using Inu.Core.Storage;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Bruno's OpenCollection YAML layout (decision 43): <c>opencollection.yml</c> at the root, each
/// folder a directory with an optional <c>folder.yml</c>, each request a <c>.yml</c> file. Walked
/// as Bruno's own CLI walks it (<see cref="DirectoryLayout"/>).
/// </summary>
public sealed class OpenCollectionFormat : ICollectionFormat
{
    public const string CollectionFileName = "opencollection.yml";
    public const string FolderFileName = "folder.yml";
    public const string RequestExtension = ".yml";

    private readonly DirectoryLayout _layout;

    private OpenCollectionFormat()
    {
        _layout = new DirectoryLayout
        {
            FormatName = Name,
            CollectionFileName = CollectionFileName,
            FolderFileName = FolderFileName,
            RequestExtension = RequestExtension,
            ReadRootAsync = ReadRootAsync,
            ReadFolder = OpenCollectionReader.ReadFolder,
            ReadRequest = OpenCollectionReader.ReadRequest,
        };
    }

    public static OpenCollectionFormat Instance { get; } = new();

    public string Name => "OpenCollection YAML";

    public bool IsCollection(string directory, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return fileSystem.FileExists(Path.Join(directory, CollectionFileName));
    }

    public Task<CollectionOpenResult> OpenAsync(string directory, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        _layout.OpenAsync(directory, fileSystem, cancellationToken);

    public Task<CollectionOpenResult> ReopenAsync(CollectionTree previous, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        _layout.ReopenAsync(previous, fileSystem, cancellationToken);

    public CollectionSnapshot Scan(CollectionTree collection, IFileSystem fileSystem) => _layout.Scan(collection, fileSystem);

    private static async Task<(CollectionSettings? Settings, string? Error)> ReadRootAsync(string root, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var collectionPath = Path.Join(root, CollectionFileName);
        var (text, readError) = await DirectoryLayout.ReadTextAsync(fileSystem, collectionPath, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return (null, $"{CollectionFileName} couldn't be read: {readError}");
        }

        var (settings, error) = OpenCollectionReader.ReadCollection(collectionPath, text);
        return (settings, error?.ToString());
    }
}
