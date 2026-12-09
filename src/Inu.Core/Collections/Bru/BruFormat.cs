using System.Text;
using System.Text.Json;
using Inu.Core.Storage;

namespace Inu.Core.Collections.Bru;

/// <summary>
/// Bruno's classic <c>.bru</c> layout (decisions 43, 118): <c>bruno.json</c> and an optional
/// <c>collection.bru</c> at the root, each folder a directory with an optional <c>folder.bru</c>,
/// each request a <c>.bru</c> file. Walked as OpenCollection YAML is (<see cref="DirectoryLayout"/>),
/// with <c>bruno.json</c>'s <c>ignore</c> as the ignore list. Read and sent; not written until M23.
/// </summary>
public sealed class BruFormat : ICollectionFormat
{
    public const string ConfigFileName = "bruno.json";
    public const string CollectionFileName = "collection.bru";
    public const string FolderFileName = "folder.bru";
    public const string RequestExtension = ".bru";

    /// <summary>Why INU won't change a <c>.bru</c> collection's files, for people (decision 118).</summary>
    public const string ReadOnlyReason =
        "INU opens and sends .bru collections, but doesn't change their files yet. Make this change in Bruno for now, or save into a collection in Bruno's YAML format.";

    private readonly DirectoryLayout _layout;

    private BruFormat()
    {
        _layout = new DirectoryLayout
        {
            FormatName = Name,
            CollectionFileName = CollectionFileName,
            FolderFileName = FolderFileName,
            RequestExtension = RequestExtension,
            OtherTrackedFileNames = new HashSet<string>(StringComparer.Ordinal) { ConfigFileName },
            ReadRootAsync = ReadRootAsync,
            ReadFolder = BruReader.ReadFolder,
            ReadRequest = BruReader.ReadRequest,
            ReadOnlyReason = ReadOnlyReason,
        };
    }

    public static BruFormat Instance { get; } = new();

    public string Name => "Bruno .bru";

    /// <summary>A directory with <c>bruno.json</c>, as Bruno's CLI decides, when it has no <c>opencollection.yml</c> (which wins).</summary>
    public bool IsCollection(string directory, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return fileSystem.FileExists(Path.Join(directory, ConfigFileName));
    }

    public Task<CollectionOpenResult> OpenAsync(string directory, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        _layout.OpenAsync(directory, fileSystem, cancellationToken);

    public Task<CollectionOpenResult> ReopenAsync(CollectionTree previous, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        _layout.ReopenAsync(previous, fileSystem, cancellationToken);

    public CollectionSnapshot Scan(CollectionTree collection, IFileSystem fileSystem) => _layout.Scan(collection, fileSystem);

    /// <summary>
    /// <c>bruno.json</c> (its name, version, and ignore list) and, when there is one,
    /// <c>collection.bru</c> (what every request gets). Either one unreadable fails the open, as it
    /// fails Bruno's CLI.
    /// </summary>
    private static async Task<(CollectionSettings? Settings, string? Error)> ReadRootAsync(string root, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var configPath = Path.Join(root, ConfigFileName);
        var (configText, readError) = await DirectoryLayout.ReadTextAsync(fileSystem, configPath, cancellationToken).ConfigureAwait(false);
        if (configText is null)
        {
            return (null, $"{ConfigFileName} couldn't be read: {readError}");
        }

        var (config, configError) = ReadConfig(configPath, configText, Path.GetFileName(root));
        if (config is null)
        {
            return (null, configError!.ToString());
        }

        var defaults = CollectionDefaults.None;
        var file = new CollectionFile { Path = configPath, Source = configText };
        var collectionPath = Path.Join(root, CollectionFileName);
        if (fileSystem.FileExists(collectionPath))
        {
            var (text, collectionReadError) = await DirectoryLayout.ReadTextAsync(fileSystem, collectionPath, cancellationToken).ConfigureAwait(false);
            if (text is null)
            {
                return (null, $"{CollectionFileName} couldn't be read: {collectionReadError}");
            }

            var (read, readFile, error) = BruReader.ReadCollection(collectionPath, text);
            if (read is null)
            {
                return (null, error!.ToString());
            }

            defaults = read;
            file = readFile!;
        }

        return (new CollectionSettings(config.Value.Name, config.Value.Version, defaults, config.Value.Ignore, file), null);
    }

    /// <summary>
    /// <c>bruno.json</c> as <c>JSON.parse</c> reads it: strict JSON, no comments or trailing commas
    /// (a byte order mark is let through). A name that isn't text falls back to the folder's name.
    /// </summary>
    internal static ((string Name, string? Version, IReadOnlyList<string> Ignore)? Config, CollectionFileError? Error) ReadConfig(string path, string text, string folderName)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException e)
        {
            var line = (int)(e.LineNumber ?? 0);
            var bytes = (int)(e.BytePositionInLine ?? 0);
            var lines = text.Split('\n');
            var lineText = line < lines.Length ? lines[line] : "";
            var lineBytes = Encoding.UTF8.GetBytes(lineText);
            var column = Encoding.UTF8.GetCharCount(lineBytes, 0, Math.Min(bytes, lineBytes.Length)) + 1;
            return (null, new CollectionFileError(path, line + 1, column, $"This isn't valid JSON, so Bruno can't read it either: {FirstSentence(e.Message)}"));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, new CollectionFileError(path, 1, 1, "bruno.json should be a JSON object, { … }, with the collection's name and settings."));
            }

            var name = root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String && nameElement.GetString() is { Length: > 0 } named
                ? named
                : folderName;
            string? version = root.TryGetProperty("version", out var versionElement)
                ? versionElement.ValueKind switch
                {
                    JsonValueKind.String => versionElement.GetString(),
                    JsonValueKind.Number => versionElement.GetRawText(),
                    _ => null,
                }
                : null;
            var ignore = new List<string>();
            if (root.TryGetProperty("ignore", out var ignoreElement) && ignoreElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in ignoreElement.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } ignored)
                    {
                        ignore.Add(ignored);
                    }
                }
            }

            return ((name, version, ignore), null);
        }
    }

    private static string FirstSentence(string message)
    {
        var end = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
        return (end > 0 ? message[..end] : message).Trim();
    }
}
