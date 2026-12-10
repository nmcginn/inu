using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>A request file prepared to send with an environment, or why it can't be.</summary>
/// <param name="Environments">The collection's environments, so a front end can suggest one; empty when it has none or wasn't found.</param>
public sealed record CollectionRunResult(PreparedRequest? Request, string? Error, IReadOnlyList<string> Environments);

/// <summary>
/// <c>inu run &lt;file&gt; --env &lt;name&gt;</c> in Core (PLAN §4.3, decision 123): the collection the file is
/// in, its environment, and the request prepared exactly as a collection tab prepares it
/// (<see cref="CollectionRequestPreparer"/>), so the CLI and the GUI send the same thing.
/// </summary>
public static class CollectionRun
{
    /// <summary>
    /// Finds the collection above <paramref name="filePath"/> (the nearest folder with an
    /// <c>opencollection.yml</c> or a <c>bruno.json</c>), reads it, loads <paramref name="environment"/>
    /// when one is named, and prepares the request. Every way that can fail is a message saying what
    /// to do; throws only for cancellation.
    /// </summary>
    public static async Task<CollectionRunResult> PrepareAsync(
        string filePath, string? environment, VariableSources sources, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var path = Path.GetFullPath(filePath);
        if (!fileSystem.FileExists(path))
        {
            return Failed(fileSystem.ListDirectories(Path.GetDirectoryName(path) ?? path).Any(d => string.Equals(Path.GetFullPath(d), path, StringComparison.Ordinal))
                ? $"{filePath} is a folder. inu run sends one request: give its file, such as {Path.Join(filePath, "get-user" + OpenCollectionFormat.RequestExtension)}."
                : $"There's no file {path}. Check the path; a request file ends in {OpenCollectionFormat.RequestExtension} or {BruFormat.RequestExtension}.");
        }

        if (CollectionSaver.FindCollectionRoot(Path.GetDirectoryName(path)!, fileSystem) is not { } root)
        {
            return Failed($"{path} isn't in a Bruno collection: neither its folder nor one above it has an {OpenCollectionFormat.CollectionFileName} or a {BruFormat.ConfigFileName}.");
        }

        var opened = await CollectionFormats.OpenAsync(root, fileSystem, cancellationToken).ConfigureAwait(false);
        if (opened.Collection is not { } collection)
        {
            return Failed(opened.Error!);
        }

        var environments = CollectionEnvironments.Names(collection, fileSystem);
        CollectionRunResult Fail(string error) => new(null, error, environments);

        switch (Find(collection, path))
        {
            case CollectionBrokenFile broken:
                return Fail($"Bruno can't read {path}, so there's no request to send: {broken.Error}");
            case CollectionRequest request:
                if (environment is not null)
                {
                    var (loaded, environmentError) = await CollectionEnvironments.LoadAsync(collection, environment, fileSystem, cancellationToken).ConfigureAwait(false);
                    if (loaded is null)
                    {
                        return Fail(environmentError!);
                    }

                    sources = sources with { Environment = loaded };
                }

                var prepared = await CollectionRequestPreparer.PrepareAsync(collection, request, fileSystem, sources, cancellationToken).ConfigureAwait(false);
                if (prepared.Request is not { } ready)
                {
                    return Fail(prepared.Error!);
                }

                return ready.BodyProblem is { } problem
                    ? Fail($"'{request.Name}' can't be sent: {problem}")
                    : new CollectionRunResult(ready, null, environments);
            default:
                return Fail(NotARequest(collection, path));
        }
    }

    private static CollectionRunResult Failed(string error) => new(null, error, []);

    /// <summary>The request or unreadable file at <paramref name="path"/>, exactly, or the one that matches it ignoring case.</summary>
    private static CollectionItem? Find(CollectionTree collection, string path)
    {
        if (collection.FindItem(path) is { } exact)
        {
            return exact;
        }

        var all = new List<CollectionItem>();
        void Walk(CollectionFolder folder)
        {
            foreach (var item in folder.Items)
            {
                all.Add(item);
                if (item is CollectionFolder child)
                {
                    Walk(child);
                }
            }
        }

        Walk(collection.Root);
        var matches = all.Where(i => i is not CollectionFolder && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>Why a file in the collection's folder isn't one of its requests, as Bruno's walk would leave it out.</summary>
    private static string NotARequest(CollectionTree collection, string path)
    {
        var name = Path.GetFileName(path);
        var relative = Path.GetRelativePath(collection.Directory, path);
        if (!string.Equals(Path.GetExtension(path), collection.RequestExtension, StringComparison.Ordinal))
        {
            return $"{relative} isn't a request file of '{collection.Name}': its requests are {collection.RequestExtension} files ({collection.FormatName}).";
        }

        if (name is OpenCollectionFormat.CollectionFileName or BruFormat.CollectionFileName or "folder.yml" or "folder.bru")
        {
            return $"{relative} holds the settings of a {(name.StartsWith("folder", StringComparison.Ordinal) ? "folder" : "collection")}, not a request. Give a request's file.";
        }

        var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first == CollectionEnvironments.DirectoryName
            ? $"{relative} is an environment, not a request. Give a request's file, and the environment with --env {Path.GetFileNameWithoutExtension(path)}."
            : $"Bruno doesn't read {relative} as a request of '{collection.Name}': it skips node_modules, .git, and the folders its collection file ignores.";
    }
}
