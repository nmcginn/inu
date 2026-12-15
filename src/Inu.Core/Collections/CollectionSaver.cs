using System.Text;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>Where a request was saved and what a person should know about it, or why it wasn't saved. Never both.</summary>
/// <param name="FilePath">The new request file.</param>
/// <param name="Notes">One sentence each: secrets left out, and every way the saved request differs from the one sent.</param>
public sealed record CollectionSaveResult(string? FilePath, IReadOnlyList<string> Notes, string? Error)
{
    public bool Saved => FilePath is not null;

    internal static CollectionSaveResult Failed(string error) => new(null, [], error);
}

/// <summary>
/// Saves a history entry into a collection as a new request file (PLAN §4.7, decision 91), the way
/// both front ends do it: find the collection above the folder named, write the file Bruno would
/// write without touching any other, read it back, and prepare it as INU would send it, so every
/// difference from the request that was sent is said rather than found later.
/// </summary>
public static class CollectionSaver
{
    private static readonly System.Buffers.SearchValues<char> UnsafeNameCharacters = System.Buffers.SearchValues.Create("<>:\"/\\|?*");

    private static readonly HashSet<string> ReservedNames = new(
        ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Saves <paramref name="entry"/>'s request as <c>&lt;name&gt;.yml</c> (<c>&lt;name&gt;.bru</c> in a
    /// <c>.bru</c> collection, decision 121) in <paramref name="folder"/>, a folder of a collection
    /// (an absolute path). <paramref name="name"/> is taken exactly as typed, a <c>.yml</c> or
    /// <c>.bru</c> on it taken off; it is never normalised, so a name a file system would change is
    /// refused rather than saved under another name. Never replaces a file. Throws only for cancellation.
    /// </summary>
    public static Task<CollectionSaveResult> SaveHistoryEntryAsync(HistoryEntry entry, string folder, string name, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        SaveHistoryEntryAsync(entry, folder, name, fileSystem, graphQL: null, cancellationToken);

    /// <summary>
    /// As <see cref="SaveHistoryEntryAsync(HistoryEntry, string, string, IFileSystem, CancellationToken)"/>,
    /// for an entry a GraphQL tab sent (M30): when <paramref name="graphQL"/>'s query and variables
    /// build exactly the body that was sent, it is saved as a GraphQL request holding them as the tab
    /// had them (<see cref="HistoryPromotion.Promote"/>).
    /// </summary>
    public static async Task<CollectionSaveResult> SaveHistoryEntryAsync(
        HistoryEntry entry, string folder, string name, IFileSystem fileSystem, GraphQL.GraphQLBodyParts? graphQL, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fileSystem);

        foreach (var extension in new[] { OpenCollectionFormat.RequestExtension, Bru.BruFormat.RequestExtension })
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^extension.Length];
                break;
            }
        }

        if (NameProblem(name, extension: null) is { } nameProblem)
        {
            return CollectionSaveResult.Failed(nameProblem);
        }

        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (FindCollectionRoot(directory, fileSystem) is not { } root)
        {
            return CollectionSaveResult.Failed(
                $"{directory} isn't in a Bruno collection: neither it nor a folder above it has an {OpenCollectionFormat.CollectionFileName} or a bruno.json. Give the request's place as <collection>/<folder>/<name>.");
        }

        var opened = await CollectionFormats.OpenAsync(root, fileSystem, cancellationToken).ConfigureAwait(false);
        if (opened.Collection is not { } collection)
        {
            return CollectionSaveResult.Failed(opened.Error!);
        }

        var files = RequestFiles.For(collection);
        if ((NameProblem(name, files.Extension) ?? files.NameProblem(name)) is { } formatProblem)
        {
            return CollectionSaveResult.Failed(formatProblem);
        }

        if (FindFolder(collection.Root, directory) is not { } into)
        {
            var exists = fileSystem.ListDirectories(Path.GetDirectoryName(directory) ?? directory)
                .Any(d => string.Equals(Path.GetFullPath(d), directory, StringComparison.OrdinalIgnoreCase));
            return CollectionSaveResult.Failed(exists
                ? $"Bruno doesn't read requests from {directory}: it skips environments/, node_modules, .git, and the folders the collection's {(files == RequestFiles.Bru ? Bru.BruFormat.ConfigFileName : OpenCollectionFormat.CollectionFileName)} ignores. Choose another folder."
                : $"there's no folder {Path.GetRelativePath(root, directory)} in the collection '{collection.Name}' ({root}). Create it first (in Bruno, or as a new directory), or choose a folder that exists.");
        }

        var path = Path.Join(into.Path, name + files.Extension);
        if (fileSystem.FileExists(path))
        {
            return CollectionSaveResult.Failed($"{path} already exists, and saving never replaces a request. Choose another name.");
        }

        var seq = NextSeq(into);
        var promoted = HistoryPromotion.Promote(entry, name, seq, files.Holds, graphQL);
        if (promoted.Promoted is not { } promotion)
        {
            return CollectionSaveResult.Failed(promoted.Error!);
        }

        var notes = new List<string>(promotion.Notes);
        DataFile? data = null;
        if (promotion.DataFile is { } body)
        {
            var (placed, dataError) = await WriteDataFileAsync(root, name, body, fileSystem, cancellationToken).ConfigureAwait(false);
            if (placed is null)
            {
                return CollectionSaveResult.Failed(dataError!);
            }

            data = placed;
            promotion = promotion.WithDataFilePath(placed.RelativePath);
            notes.Add(body.IsText
                ? $"Its body is text a .bru file can't keep exactly ({body.Reason}), so its {body.Bytes.Length:N0} bytes are saved as {placed.RelativePath}, from the collection's root, and the request sends that file."
                : $"Its body isn't UTF-8 text, so its {body.Bytes.Length:N0} bytes are saved as {placed.RelativePath}, from the collection's root, and the request sends that file.");
        }

        CollectionRequest? saved;
        try
        {
            var text = files.NewRequest(promotion.Request);
            if (await WriteNewFileAsync(path, Encoding.UTF8.GetBytes(text), fileSystem, cancellationToken).ConfigureAwait(false) is { } writeError)
            {
                data?.TakeBack(fileSystem);
                return CollectionSaveResult.Failed(writeError);
            }

            // Read back what is now on disk, as opening the collection would.
            var written = Encoding.UTF8.GetString(await fileSystem.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
            (saved, var readError) = files.ReadRequest(path, written);
            if (saved is null)
            {
                fileSystem.DeleteFile(path);
                data?.TakeBack(fileSystem);
                return CollectionSaveResult.Failed($"INU wrote a request it couldn't read back ({readError}), so it removed {path} again. This is a bug in INU; please report it with the entry.");
            }
        }
        catch (OperationCanceledException)
        {
            // WriteNewFileAsync leaves no request behind; nor is its body's file.
            data?.TakeBack(fileSystem);
            throw;
        }

        saved.Parent = into;
        var prepared = await CollectionRequestPreparer.PrepareAsync(collection, saved, fileSystem, cancellationToken).ConfigureAwait(false);
        if (prepared.Request is { } request)
        {
            notes.AddRange(Differences(entry.Request, request, promotion.SecretValues, collection, into, promotion.RebuildsGraphQLBody));
        }

        return new CollectionSaveResult(path, notes, null);
    }

    /// <summary>The folder at a collection's root that holds the bodies that aren't text (decision 107).</summary>
    public const string DataFolderName = "data";

    /// <summary>A body's file under <c>data/</c>, and whether saving made that folder, so a save that fails can take both back.</summary>
    private sealed record DataFile(string FullPath, string RelativePath, string? MadeFolder)
    {
        public void TakeBack(IFileSystem fileSystem)
        {
            TryDelete(fileSystem, FullPath);
            if (MadeFolder is not null)
            {
                try
                {
                    fileSystem.DeleteEmptyDirectory(MadeFolder);
                }
                catch (Exception e) when (FileFailure.IsExpected(e))
                {
                    // Something else is in it now, or it's gone: either way it isn't INU's to remove.
                }
            }
        }
    }

    /// <summary>
    /// Writes a body that isn't text to <c>data/&lt;name&gt;&lt;extension&gt;</c> at the collection's
    /// root (decision 107), making the folder if there isn't one. A name another file has, ignoring
    /// case so the collection still checks out on Windows and macOS, gets " 2", " 3", and so on, so
    /// two saves never share or overwrite a body. Its path is written with <c>/</c>, relative to the
    /// root, as Bruno joins it to the collection's directory on every platform.
    /// </summary>
    private static async Task<(DataFile? File, string? Error)> WriteDataFileAsync(
        string root, string name, PromotedDataFile body, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var existing = fileSystem.ListDirectories(root).Select(Path.GetFileName).ToList();
        var folderName = existing.FirstOrDefault(d => string.Equals(d, DataFolderName, StringComparison.Ordinal))
            ?? existing.SingleOrDefault(d => string.Equals(d, DataFolderName, StringComparison.OrdinalIgnoreCase))
            ?? DataFolderName;
        var folder = Path.Join(root, folderName);
        string? made = null;
        if (!existing.Contains(folderName, StringComparer.Ordinal))
        {
            try
            {
                fileSystem.CreateDirectory(folder);
                made = folder;
            }
            catch (Exception e) when (FileFailure.IsExpected(e))
            {
                return (null, $"couldn't make the folder {folder} for the request's body, which isn't text: {e.Message}");
            }
        }

        var stem = FileNameFor(name, 100);
        var taken = fileSystem.ListFiles(folder).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = 1; n <= 10_000; n++)
        {
            var fileName = n == 1 ? stem + body.Extension : $"{stem} {n.ToString(System.Globalization.CultureInfo.InvariantCulture)}{body.Extension}";
            if (taken.Contains(fileName))
            {
                continue;
            }

            var placed = new DataFile(Path.Join(folder, fileName), folderName + "/" + fileName, made);
            NewFileFailure? failure;
            try
            {
                failure = await TryWriteNewFileAsync(placed.FullPath, body.Bytes, fileSystem, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                placed.TakeBack(fileSystem);
                throw;
            }

            if (failure is null)
            {
                return (placed, null);
            }

            if (!failure.Taken)
            {
                placed.TakeBack(fileSystem);
                return (null, $"couldn't write {placed.FullPath}, the request's body: {failure.Message}");
            }

            // Taken meanwhile: the next name.
        }

        return (null, $"there are too many bodies called {stem} in {folder} already. Choose another name for the request.");
    }

    /// <summary>
    /// Why <paramref name="name"/> can't be a request file's name on Windows, macOS, and Linux alike,
    /// or <c>null</c> when it can. An extension on it is the caller's to take off first.
    /// <paramref name="extension"/> is the collection's (<c>.yml</c> or <c>.bru</c>), whose folder and
    /// collection files a request can't be called; <c>null</c> before the collection is known.
    /// </summary>
    public static string? NameProblem(string name, string? extension = ".yml")
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Trim().Length == 0)
        {
            return "the request needs a name: give its place as <collection>/<folder>/<name>.";
        }

        if (name.AsSpan().IndexOfAny(UnsafeNameCharacters) >= 0 || name.Any(char.IsControl))
        {
            return $"'{name}' can't be a file name everywhere INU runs. Choose a name without < > : \" / \\ | ? * or control characters.";
        }

        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return $"'{name}' ends with a dot or a space, which Windows takes off file names. Choose a name without one.";
        }

        if (ReservedNames.Contains(name.Split('.')[0]))
        {
            return $"'{name}' is a device name on Windows and can't be a file there. Choose another name.";
        }

        if (extension is null)
        {
            return null;
        }

        var file = name + extension;
        var reserved = string.Equals(extension, Bru.BruFormat.RequestExtension, StringComparison.OrdinalIgnoreCase) ? RequestFiles.Bru.ReservedFileNames : RequestFiles.Yaml.ReservedFileNames;
        if (reserved.Any(r => file.Equals(r, StringComparison.OrdinalIgnoreCase)))
        {
            return $"a request can't be called '{name}': Bruno reads {file} as the folder's or collection's own settings. Choose another name.";
        }

        return null;
    }

    /// <summary>
    /// A name for a new request that <see cref="NameProblem"/> accepts and that no file in
    /// <paramref name="taken"/> (file names in the folder, compared ignoring case) already has: the
    /// method and the URL's last path segment, as the tab's title reads, so <c>GET
    /// https://api.test/users/42?x=1</c> is "GET 42". A name already taken gets " 2", " 3", and so on.
    /// <paramref name="extension"/> is the collection's: <c>.yml</c>, or <c>.bru</c>.
    /// </summary>
    public static string SuggestName(string method, string url, IEnumerable<string> taken, string extension = ".yml")
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(taken);
        var files = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);

        var rest = url.Contains("://", StringComparison.Ordinal) ? url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..] : url;
        var end = rest.AsSpan().IndexOfAny('?', '#');
        rest = end >= 0 ? rest[..end] : rest;
        var segments = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var last = segments.Length switch
        {
            0 => "",
            1 => segments[0],
            _ => Uri.UnescapeDataString(segments[^1]),
        };

        var text = FileNameFor($"{method.Trim()} {last}".Trim(), 60);
        if (NameProblem(text, extension) is not null)
        {
            text = "New request";
        }

        var candidate = text;
        for (var n = 2; files.Contains(candidate + extension); n++)
        {
            candidate = $"{text} {n}";
        }

        return candidate;
    }

    /// <summary>
    /// A file name for a request called <paramref name="name"/>, as Bruno's dialogs make one: each
    /// character that can't be in a file name everywhere becomes <c>-</c>, and the dots and spaces
    /// Windows would take off the end are taken off. It may still be one <see cref="NameProblem"/>
    /// refuses (empty, or a device name); a front end shows why.
    /// </summary>
    public static string FileNameFor(string name, int maxLength = 255)
    {
        ArgumentNullException.ThrowIfNull(name);
        var file = new StringBuilder(name.Trim());
        for (var i = 0; i < file.Length; i++)
        {
            if (UnsafeNameCharacters.Contains(file[i]) || char.IsControl(file[i]))
            {
                file[i] = '-';
            }
        }

        var text = file.ToString();
        if (text.Length > maxLength)
        {
            // Never between the halves of a surrogate pair.
            text = text[..(char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)];
        }

        return text.TrimEnd('.', ' ');
    }

    /// <summary>The <c>seq</c> that puts a new request last in <paramref name="folder"/>: one more than its highest.</summary>
    internal static int NextSeq(CollectionFolder folder) =>
        (int)Math.Min(Math.Floor(folder.Items.OfType<CollectionRequest>().Select(r => r.Seq).DefaultIfEmpty(0).Max()) + 1, int.MaxValue);

    internal static string? FindCollectionRoot(string directory, IFileSystem fileSystem)
    {
        for (var current = directory; current is not null; current = Path.GetDirectoryName(current))
        {
            if (CollectionFormats.All.Any(f => f.IsCollection(current, fileSystem)))
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>The folder at <paramref name="directory"/>: the same path exactly, or the one folder that matches it ignoring case.</summary>
    private static CollectionFolder? FindFolder(CollectionFolder root, string directory)
    {
        var all = new List<CollectionFolder>();
        void Walk(CollectionFolder folder)
        {
            all.Add(folder);
            foreach (var child in folder.Items.OfType<CollectionFolder>())
            {
                Walk(child);
            }
        }

        Walk(root);
        string Full(CollectionFolder f) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.Path));
        var target = Path.TrimEndingDirectorySeparator(directory);
        if (all.FirstOrDefault(f => string.Equals(Full(f), target, StringComparison.Ordinal)) is { } exact)
        {
            return exact;
        }

        var near = all.Where(f => string.Equals(Full(f), target, StringComparison.OrdinalIgnoreCase)).ToList();
        return near.Count == 1 ? near[0] : null;
    }

    /// <summary>
    /// Writes a file that must not exist: to a temporary name beside it first, so Bruno and INU
    /// never see half a request, then renamed into place, which fails if the name was taken meanwhile.
    /// </summary>
    internal static async Task<string?> WriteNewFileAsync(string path, ReadOnlyMemory<byte> bytes, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        await TryWriteNewFileAsync(path, bytes, fileSystem, cancellationToken).ConfigureAwait(false) switch
        {
            null => null,
            { Taken: true } => $"{path} already exists, and saving never replaces a request. Choose another name.",
            var failure => $"couldn't write {path}: {failure.Message}",
        };

    /// <summary>Why a new file wasn't written: the name was taken meanwhile, or the disk said no.</summary>
    private sealed record NewFileFailure(bool Taken, string Message);

    private static async Task<NewFileFailure?> TryWriteNewFileAsync(string path, ReadOnlyMemory<byte> bytes, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var temp = Path.Join(Path.GetDirectoryName(path), $".inu-{Guid.NewGuid():N}.tmp");
        try
        {
            await fileSystem.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            fileSystem.Move(temp, path);
            return null;
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            TryDelete(fileSystem, temp);
            return new NewFileFailure(fileSystem.FileExists(path), e.Message);
        }
        catch (OperationCanceledException)
        {
            TryDelete(fileSystem, temp);
            throw;
        }
    }

    /// <summary>
    /// The same query, and the same variables as JSON values (Bruno's body writes them its own way),
    /// for a rebuilt GraphQL body; an <c>operationName</c> the sent body gave is the note's to say.
    /// </summary>
    private static bool SameGraphQL(GraphQL.GraphQLBodyParts? now, GraphQL.GraphQLBodyParts? sent)
    {
        if (now is null || sent is null || now.Query != sent.Query)
        {
            return false;
        }

        using var nowVariables = System.Text.Json.JsonDocument.Parse(now.Variables ?? "{}");
        using var sentVariables = System.Text.Json.JsonDocument.Parse(sent.Variables ?? "{}");
        return System.Text.Json.JsonElement.DeepEquals(nowVariables.RootElement, sentVariables.RootElement);
    }

    internal static void TryDelete(IFileSystem fileSystem, string path)
    {
        try
        {
            fileSystem.DeleteFile(path);
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            // Left behind: a .tmp file, which neither Bruno nor INU reads as a request.
        }
    }

    /// <summary>
    /// Every way the request INU will now send from the file differs from the one history sent, by
    /// header name only, so no value (a secret's least of all) is ever repeated.
    /// </summary>
    /// <param name="rebuildsGraphQLBody">
    /// The file is a GraphQL request whose body Bruno builds from the query and variables sent, in
    /// bytes of its own (M31): its body need only hold the same query and variables, and its
    /// <c>Content-Length</c> follows it.
    /// </param>
    internal static List<string> Differences(
        StoredRequest sent, PreparedRequest prepared, IReadOnlyDictionary<string, string> secrets, CollectionTree collection, CollectionFolder folder,
        bool rebuildsGraphQLBody = false)
    {
        var notes = new List<string>();
        var original = sent.Headers;
        var now = prepared.ToRequestSpec().Headers
            .Select(h => h.Value.StartsWith("{{", StringComparison.Ordinal) && h.Value.EndsWith("}}", StringComparison.Ordinal)
                && secrets.TryGetValue(h.Value[2..^2], out var secret) ? h with { Value = secret } : h)
            .ToList();

        if (prepared.Method != sent.Method || prepared.Url != sent.Url)
        {
            notes.Add("Its method or URL reads back differently from the one sent. This is a bug in INU; please report it with the entry.");
        }

        var sentBody = sent.Body.Content.ReadAll();
        var bodyHolds = rebuildsGraphQLBody
            ? SameGraphQL(GraphQL.GraphQLRequestBody.Read(prepared.Body), GraphQL.GraphQLRequestBody.Read(sentBody))
            : prepared.Body.Span.SequenceEqual(sentBody.Span);
        if (!bodyHolds || prepared.BodyProblem is not null)
        {
            notes.Add("Its body reads back differently from the one sent. This is a bug in INU; please report it with the entry.");
        }

        // Pair each header sent with the first header of the same name still unpaired.
        var pairedWith = new int[original.Count];
        var used = new bool[now.Count];
        for (var i = 0; i < original.Count; i++)
        {
            pairedWith[i] = -1;
            for (var j = 0; j < now.Count; j++)
            {
                if (!used[j] && now[j].Name == original[i].Name)
                {
                    used[j] = true;
                    pairedWith[i] = j;
                    break;
                }
            }
        }

        var inherited = collection.Defaults.Headers.Concat(folder.PathFromRoot().Skip(1).SelectMany(f => f.Defaults.Headers))
            .Where(h => h.Enabled).Select(h => h.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = now.Where((h, j) => !used[j]).Select(h => h.Name).Distinct().ToList();
        var fromAbove = added.Where(inherited.Contains).ToList();
        var addedHere = added.Where(n => !inherited.Contains(n)).ToList();
        if (fromAbove.Count > 0)
        {
            notes.Add($"It also sends {HistoryPromotion.Join(fromAbove)}, which {(folder.Parent is null ? "the collection gives" : "its folder or the collection gives")} every request in it.");
        }

        if (addedHere.Count > 0)
        {
            notes.Add($"It sends {HistoryPromotion.Join(addedHere)}, which INU adds to every collection request; the request sent went without {(addedHere.Count == 1 ? "it" : "them")}.");
        }

        var dropped = original.Where((h, i) => pairedWith[i] < 0).Select(h => h.Name).Distinct().ToList();
        if (dropped.Count > 0)
        {
            notes.Add($"It doesn't send {HistoryPromotion.Join(dropped)} as the request sent did: a collection request can't.");
        }

        var changed = original.Where((h, i) => pairedWith[i] >= 0 && now[pairedWith[i]].Value != h.Value)
            .Select(h => h.Name)
            .Where(name => !rebuildsGraphQLBody || !name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Distinct().ToList();
        if (changed.Count > 0)
        {
            notes.Add($"Its {HistoryPromotion.Join(changed)} {(changed.Count == 1 ? "header has" : "headers have")} a different value from the one sent{(changed.Any(inherited.Contains) ? ": its folder or the collection sets it" : "")}.");
        }

        var spacing = original.Where((h, i) => pairedWith[i] >= 0 && now[pairedWith[i]].Separator != h.Separator).Select(h => h.Name).Distinct().ToList();
        if (spacing.Count > 0)
        {
            notes.Add($"{HistoryPromotion.Join(spacing)} {(spacing.Count == 1 ? "was" : "were")} sent with other spacing after the colon, as typed. A collection file can't keep that, so {(spacing.Count == 1 ? "it goes" : "they go")} as 'Name: value'.");
        }

        var order = pairedWith.Where(j => j >= 0).ToList();
        if (order.Zip(order.Skip(1)).Any(p => p.First > p.Second))
        {
            notes.Add($"Its headers go in a different order: {string.Join(", ", now.Select(h => h.Name))}.");
        }

        return notes;
    }
}
