using System.Text;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>The request file after the change, or why nothing was changed. Never both.</summary>
public sealed record CollectionEditResult(string? FilePath, string? Error)
{
    public bool Succeeded => FilePath is not null;

    internal static CollectionEditResult Failed(string error) => new(null, error);
}

/// <summary>
/// Creating, renaming, and moving a collection's requests (M9, decision 95), each by changing one
/// request file and no other. An existing file is changed in its text, not written again, so what
/// INU doesn't touch stays byte for byte (PLAN §4.7); a file that changed on disk since the
/// collection was read is left alone; and the change is read back before it counts, so a file INU
/// would have broken is put back as it was. Throws only for cancellation.
/// </summary>
public static class CollectionEditor
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Why <paramref name="name"/> can't be a request's name (its <c>info.name</c>), or <c>null</c>.
    /// Any text on one line can; its file name is checked on its own (<see cref="CollectionSaver.NameProblem"/>).
    /// </summary>
    public static string? DisplayNameProblem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Trim().Length == 0)
        {
            return "the request needs a name.";
        }

        return name.Any(char.IsControl) || name.Contains('\u2028', StringComparison.Ordinal) || name.Contains('\u2029', StringComparison.Ordinal)
            ? "a request's name is one line, without tabs, line breaks, or other control characters."
            : null;
    }

    /// <summary>
    /// Why <paramref name="name"/> can't be a request's name in <paramref name="collection"/>'s
    /// format, or <c>null</c>: <see cref="DisplayNameProblem"/>, and for a <c>.bru</c> collection
    /// what its <c>meta</c> block can't keep (spaces at the ends, which Bruno trims).
    /// </summary>
    public static string? DisplayNameProblem(string name, CollectionTree collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return DisplayNameProblem(name) ?? RequestFiles.For(collection).NameProblem(name);
    }

    /// <summary>
    /// Why <paramref name="fileName"/> (without its extension) can't be a request file's name, or
    /// <c>null</c>. <paramref name="extension"/> is the collection's: <c>.yml</c>, or <c>.bru</c>.
    /// </summary>
    public static string? FileNameProblem(string fileName, string extension = ".yml")
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return fileName.Trim().Length == 0 ? "the request needs a file name." : CollectionSaver.NameProblem(fileName, extension);
    }

    /// <summary>
    /// <paramref name="content"/> as <paramref name="request"/>'s file would hold it once saved: a
    /// <c>.bru</c> file keeps query parameters and path parameters in blocks of their own, so their
    /// order between the two kinds isn't kept (decision 121). For a tab to tell whether it has
    /// anything to save.
    /// </summary>
    public static CollectionRequestContent AsSaved(CollectionRequest request, CollectionRequestContent content)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(content);
        return RequestFiles.For(request).InFileOrder(content);
    }

    /// <summary>
    /// <paramref name="auth"/> as <paramref name="request"/>'s file would read it back once saved
    /// (decision 135): a YAML file reads an empty field as no value, which an API key's header
    /// leaves out, so a tab sends what <c>inu run</c> would send for the saved file.
    /// </summary>
    public static CollectionAuth AuthAsSaved(CollectionRequest request, CollectionAuth auth)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(auth);
        return RequestFiles.For(request) == RequestFiles.Bru ? CollectionAuthModes.AsBruReads(auth) : CollectionAuthModes.AsYamlReads(auth);
    }

    /// <summary>
    /// A new HTTP request in <paramref name="folder"/> of <paramref name="collection"/>, as Bruno's
    /// "New Request" makes one: last in the folder, its auth inherited, its URL encoded before sending,
    /// and Bruno's settings otherwise. Never replaces a file.
    /// </summary>
    public static Task<CollectionEditResult> CreateRequestAsync(
        CollectionTree collection, CollectionFolder folder, string name, string fileName, string method, string url, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        CreateRequestAsync(collection, folder, CollectionRequestKind.Http, name, fileName, method, url, fileSystem, cancellationToken);

    /// <summary>
    /// A new HTTP or GraphQL request (<paramref name="kind"/>, M12b) in <paramref name="folder"/>
    /// of <paramref name="collection"/>, as Bruno's "New Request" makes either: last in the folder,
    /// its auth inherited, its URL encoded before sending, Bruno's settings otherwise, and no body
    /// (a GraphQL request has no query until one is typed). Never replaces a file.
    /// </summary>
    public static async Task<CollectionEditResult> CreateRequestAsync(
        CollectionTree collection,
        CollectionFolder folder,
        CollectionRequestKind kind,
        string name,
        string fileName,
        string method,
        string url,
        IFileSystem fileSystem,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(fileSystem);

        if (kind is not (CollectionRequestKind.Http or CollectionRequestKind.GraphQL))
        {
            var named = kind == CollectionRequestKind.Grpc ? "gRPC" : kind.ToString();
            return CollectionEditResult.Failed($"INU makes HTTP and GraphQL requests, and doesn't send {named}; make a {named} request in Bruno.");
        }

        var files = RequestFiles.For(collection);
        fileName = TrimExtension(fileName, files);
        if ((DisplayNameProblem(name) ?? files.NameProblem(name) ?? FileNameProblem(fileName, files.Extension)) is { } problem)
        {
            return CollectionEditResult.Failed(problem);
        }

        if (method.Trim().Length == 0 || method.Any(c => c <= ' ' || c >= '\x7f'))
        {
            return CollectionEditResult.Failed($"'{method}' isn't a method INU can send: a method is one word, such as GET or POST.");
        }

        if (url.Any(char.IsControl))
        {
            return CollectionEditResult.Failed("the URL has a line break or another control character in it. Paste it again on one line.");
        }

        var path = Path.Join(folder.Path, fileName + files.Extension);
        if (Taken(folder, path, fileSystem, except: null) is { } taken)
        {
            return CollectionEditResult.Failed(taken);
        }

        var text = files.NewRequest(new NewHttpRequest
        {
            Name = name,
            Kind = kind,
            Seq = CollectionSaver.NextSeq(folder),
            Method = method,
            Url = url,
            EncodeUrl = true,
            TimeoutMs = 0,
            FollowRedirects = true,
            MaxRedirects = CollectionRequestPreparer.BrunoMaxRedirects,
            InheritAuth = true,
        });
        if (await CollectionSaver.WriteNewFileAsync(path, Encoding.UTF8.GetBytes(text), fileSystem, cancellationToken).ConfigureAwait(false) is { } writeError)
        {
            return CollectionEditResult.Failed(writeError.Replace("saving never replaces a request", "INU never replaces a request", StringComparison.Ordinal));
        }

        return new CollectionEditResult(path, null);
    }

    /// <summary>
    /// Renames <paramref name="request"/>: its name (<c>info.name</c>) and its file name, either or
    /// both. The file keeps everything else exactly as it was.
    /// </summary>
    public static async Task<CollectionEditResult> RenameRequestAsync(
        CollectionRequest request, string name, string fileName, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var files = RequestFiles.For(request);
        fileName = TrimExtension(fileName, files);
        if ((DisplayNameProblem(name) ?? (name == request.Name ? null : files.NameProblem(name)) ?? FileNameProblem(fileName, files.Extension)) is { } problem)
        {
            return CollectionEditResult.Failed(problem);
        }

        if (request.Parent is not { } folder)
        {
            return CollectionEditResult.Failed($"{request.Path} isn't in a collection's folder.");
        }

        var destination = Path.Join(Path.GetDirectoryName(request.Path), fileName + files.Extension);
        var newName = name == request.Name ? null : name;
        return await ChangeAsync(request, folder, destination, newName, seq: null, fileSystem, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves <paramref name="request"/> into <paramref name="folder"/> of the same collection, last
    /// there (its <c>seq</c> one more than the folder's highest), keeping its file name.
    /// </summary>
    public static async Task<CollectionEditResult> MoveRequestAsync(
        CollectionTree collection, CollectionRequest request, CollectionFolder folder, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(fileSystem);

        if (!ReferenceEquals(folder.PathFromRoot()[0], collection.Root) || !ReferenceEquals(request.Parent?.PathFromRoot()[0], collection.Root))
        {
            return CollectionEditResult.Failed($"'{request.Name}' can only move to a folder of its own collection, '{collection.Name}'. Bruno moves requests within a collection too.");
        }

        if (ReferenceEquals(request.Parent, folder))
        {
            return CollectionEditResult.Failed($"'{request.Name}' is already in {folder.Name}. Choose another folder.");
        }

        var destination = Path.Join(folder.Path, Path.GetFileName(request.Path));
        return await ChangeAsync(request, folder, destination, name: null, CollectionSaver.NextSeq(folder), fileSystem, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves a collection tab's edits (decision 105): <paramref name="content"/> into
    /// <paramref name="request"/>'s file, changing only what differs from what the file held when
    /// read, each part in place, so the rest of the file stays byte for byte. Refused, with the
    /// file left as it was, when the file changed on disk since it was read, isn't UTF-8, or would
    /// read back as anything but the request with <paramref name="content"/>.
    /// </summary>
    public static async Task<CollectionEditResult> SaveRequestAsync(
        CollectionRequest request, CollectionRequestContent content, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var files = RequestFiles.For(request);
        content = files.InFileOrder(content);
        var before = CollectionRequestContent.Of(request);
        if (content == before)
        {
            return new CollectionEditResult(request.Path, null);
        }

        if ((SaveProblem(request, content) ?? files.ContentProblem(content)) is { } problem)
        {
            return CollectionEditResult.Failed(problem);
        }

        var (current, bom, readError) = await ReadUnchangedAsync(request, fileSystem, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return CollectionEditResult.Failed(readError!);
        }

        var (edited, editError) = files.SetContent(request, content);
        if (edited is null)
        {
            return CollectionEditResult.Failed($"{Path.GetFileName(request.Path)} couldn't be saved: {editError}");
        }

        if (ReadBackProblem(request, request.Path, edited, request.Name, seq: null, content) is { } readBack)
        {
            return CollectionEditResult.Failed($"INU couldn't save {Path.GetFileName(request.Path)} without changing something else in it too ({readBack}), so it left the file as it was. This is a bug in INU; please report it with the file.");
        }

        var bytes = (bom ? Encoding.UTF8.GetPreamble() : []).Concat(Encoding.UTF8.GetBytes(edited)).ToArray();
        if (await ReplaceAsync(request.Path, bytes, fileSystem, cancellationToken).ConfigureAwait(false) is { } writeError)
        {
            return CollectionEditResult.Failed($"couldn't write {request.Path}: {writeError}. The file is as it was.");
        }

        return new CollectionEditResult(request.Path, null);
    }

    /// <summary>Why <paramref name="content"/> can't be written as a request file holds it, or <c>null</c>.</summary>
    private static string? SaveProblem(CollectionRequest request, CollectionRequestContent content)
    {
        if (content.Method.Trim().Length == 0 || content.Method.Any(c => c <= ' ' || c >= '\x7f'))
        {
            return $"'{content.Method}' isn't a method INU can send: a method is one word, such as GET or POST.";
        }

        if (content.Url.Any(char.IsControl))
        {
            return "the URL has a line break or another control character in it. Paste it again on one line.";
        }

        if (content.Auth != request.Auth && !CollectionAuthModes.IsEditable(content.Auth.Mode))
        {
            return $"INU can't write {CollectionAuthModes.Label(content.Auth.Mode)} auth yet, only keep it as the file has it. Choose another auth for this request, or set it in Bruno.";
        }

        // Only rows the tab added or changed: one the file already holds (a .bru ''' value, say) is the file's to keep.
        var edited = content.Headers.Where(h => !request.Headers.Contains(h)).ToList();
        if (edited.FirstOrDefault(h => h.Name.Trim().Length == 0 && h.Value.Length > 0) is { } unnamed)
        {
            return $"a header has the value '{unnamed.Value}' but no name. Give it a name, or remove the row.";
        }

        if (edited.Any(h => h.Name.Any(char.IsControl) || h.Value.Any(c => c is '\r' or '\n')))
        {
            return "a header's name or value has a line break in it, which no request can send. Put it on one line.";
        }

        var kindChanged = content.Body.Kind != request.Body.Kind;
        if (request.Kind == CollectionRequestKind.GraphQL && content.Body.Kind is not (CollectionBodyKind.GraphQL or CollectionBodyKind.None))
        {
            return "a GraphQL request's body is its query and variables.";
        }

        return kindChanged && content.Body.Kind == CollectionBodyKind.MultipartForm
            ? "INU can't write a multipart form body yet. Choose another body type, or edit the body in Bruno."
            : null;
    }

    /// <summary>
    /// Moves the file to <paramref name="destination"/> when that's another path, then sets its name
    /// and seq when given; if that fails, moves it back, so the request is never left half changed.
    /// </summary>
    private static async Task<CollectionEditResult> ChangeAsync(
        CollectionRequest request, CollectionFolder into, string destination, string? name, int? seq, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var source = request.Path;
        var (current, bom, readError) = await ReadUnchangedAsync(request, fileSystem, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return CollectionEditResult.Failed(readError!);
        }

        string? text = null;
        if (name is not null || seq is not null)
        {
            var (edited, editError) = RequestFiles.For(request).SetInfo(request, name, seq);
            if (edited is null)
            {
                return CollectionEditResult.Failed($"{source} couldn't be changed: {editError}");
            }

            if (ReadBackProblem(request, destination, edited, name ?? request.Name, seq) is { } problem)
            {
                return CollectionEditResult.Failed($"INU couldn't change {Path.GetFileName(source)} without changing something else in it too ({problem}), so it left the file as it was. This is a bug in INU; please report it with the file.");
            }

            text = edited;
        }

        var moving = !string.Equals(source, destination, StringComparison.Ordinal);
        if (moving)
        {
            var caseOnly = string.Equals(source, destination, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && Taken(into, destination, fileSystem, except: source) is { } taken)
            {
                return CollectionEditResult.Failed(taken);
            }

            // A file system that ignores case would see a new name differing only in case as taken
            // by the file itself, so that rename goes through a temporary name.
            var step = caseOnly ? Path.Join(Path.GetDirectoryName(source), $".inu-{Guid.NewGuid():N}.tmp") : null;
            try
            {
                if (step is not null)
                {
                    fileSystem.Move(source, step);
                    fileSystem.Move(step, destination);
                }
                else
                {
                    fileSystem.Move(source, destination);
                }
            }
            catch (Exception e) when (FileFailure.IsExpected(e))
            {
                if (step is not null && fileSystem.FileExists(step) && !TryMove(fileSystem, step, source))
                {
                    return CollectionEditResult.Failed($"couldn't rename {source} to {Path.GetFileName(destination)} ({e.Message}), nor put it back: it is at {step} now. Rename that file back to {Path.GetFileName(source)}.");
                }

                return CollectionEditResult.Failed(fileSystem.FileExists(destination)
                    ? $"{Path.GetFileName(destination)} already exists in {into.Name}, and INU never replaces a request. Choose another file name."
                    : $"couldn't move {source} to {destination}: {e.Message}");
            }
        }

        if (text is not null)
        {
            var bytes = (bom ? Encoding.UTF8.GetPreamble() : []).Concat(Encoding.UTF8.GetBytes(text)).ToArray();
            // Not cancelled from here: a request moved but not yet renumbered is half a change.
            if (await ReplaceAsync(destination, bytes, fileSystem, CancellationToken.None).ConfigureAwait(false) is { } writeError)
            {
                var putBack = !moving || TryMove(fileSystem, destination, source);
                return CollectionEditResult.Failed(putBack
                    ? $"couldn't write {destination}: {writeError}. The request is as it was."
                    : $"couldn't write {destination}: {writeError}. The request was moved there but its name and order weren't changed, and INU couldn't move it back to {source}.");
            }
        }

        return new CollectionEditResult(destination, null);
    }

    /// <summary>
    /// The file's text as it is now on disk, and whether it starts with a byte order mark, or why it
    /// can't be changed: it isn't there, it changed since it was read, or it isn't UTF-8, which
    /// writing it back would corrupt.
    /// </summary>
    private static async Task<(string? Text, bool Bom, string? Error)> ReadUnchangedAsync(CollectionRequest request, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = await fileSystem.ReadAllBytesAsync(request.Path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, false, $"{request.Path} isn't there any more: it was moved or deleted outside INU.");
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return (null, false, $"couldn't read {request.Path}: {e.Message}");
        }

        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes.AsSpan(bom ? 3 : 0));
        }
        catch (DecoderFallbackException)
        {
            return (null, false, $"{Path.GetFileName(request.Path)} isn't valid UTF-8 text, so writing it again would change bytes INU can't read. Fix its encoding first (Bruno writes UTF-8).");
        }

        return text == request.File.Source
            ? (text, bom, null)
            : (null, false, $"{Path.GetFileName(request.Path)} has changed on disk since INU read it, so INU left it alone.");
    }

    /// <summary>
    /// What reading <paramref name="text"/> back would change besides the name and seq asked for,
    /// or <c>null</c> when nothing would: the request, its settings, and every block INU doesn't
    /// understand must read back exactly as they were.
    /// </summary>
    private static string? ReadBackProblem(CollectionRequest before, string path, string text, string name, int? seq, CollectionRequestContent? content = null)
    {
        var (after, error) = RequestFiles.For(before).ReadRequest(path, text);
        if (after is null)
        {
            return $"it would no longer read: {error}";
        }

        if (after.Name != name)
        {
            return "the name reads back differently";
        }

        if (after.Seq != (seq ?? before.Seq))
        {
            return "the order reads back differently";
        }

        if (CollectionRequestContent.Of(after) != (content ?? CollectionRequestContent.Of(before)))
        {
            return content is null ? "the request itself reads back differently" : "the request reads back differently from the tab";
        }

        var same = after.Kind == before.Kind
            && (content is not null || after.Auth == before.Auth)
            && after.HasScripts == before.HasScripts
            && after.HasVariables == before.HasVariables
            && after.Variables.SequenceEqual(before.Variables)
            && after.HasAssertions == before.HasAssertions
            && after.Docs == before.Docs
            && after.File.UnknownBlocks.Select(Unknown).SequenceEqual(before.File.UnknownBlocks.Select(Unknown));
        return same ? null : "the request itself reads back differently";

        // A .bru name's path starts with its block's, which is the method's own (get.retry, put.retry).
        static (string, string) Unknown(UnknownBlock u) => (u.KeyPath[(u.KeyPath.IndexOf('.', StringComparison.Ordinal) + 1)..], u.Text);
    }

    /// <summary>
    /// Why <paramref name="path"/> can't be a new request file in <paramref name="folder"/>: a file
    /// is there, or one whose name differs only in case, which Windows and macOS would take for the
    /// same file when the collection is shared.
    /// </summary>
    private static string? Taken(CollectionFolder folder, string path, IFileSystem fileSystem, string? except)
    {
        // The listing first: where the file system ignores case (macOS, Windows), FileExists is
        // also true for a name that differs only in case, and the message should name the real file.
        var file = Path.GetFileName(path);
        var there = fileSystem.ListFiles(folder.Path)
            .Where(f => !string.Equals(f, except, StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Where(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (there.Contains(file, StringComparer.Ordinal) || (there.Count == 0 && fileSystem.FileExists(path)))
        {
            return $"{folder.Name} already has a request file called {file}, and INU never replaces one. Choose another file name.";
        }

        return there.Count == 0
            ? null
            : $"{folder.Name} already has {there[0]}, which Windows and macOS would take for the same file as {file}. Choose another file name.";
    }

    /// <summary>Writes beside the file first, then over it in one step, so nobody ever reads half a request.</summary>
    private static async Task<string?> ReplaceAsync(string path, byte[] bytes, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var temp = Path.Join(Path.GetDirectoryName(path), $".inu-{Guid.NewGuid():N}.tmp");
        try
        {
            await fileSystem.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            fileSystem.Replace(temp, path);
            return null;
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            CollectionSaver.TryDelete(fileSystem, temp);
            return e.Message;
        }
        catch (OperationCanceledException)
        {
            CollectionSaver.TryDelete(fileSystem, temp);
            throw;
        }
    }

    private static bool TryMove(IFileSystem fileSystem, string from, string to)
    {
        try
        {
            fileSystem.Move(from, to);
            return true;
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return false;
        }
    }

    private static string TrimExtension(string fileName, RequestFiles files) =>
        fileName.EndsWith(files.Extension, StringComparison.OrdinalIgnoreCase) ? fileName[..^files.Extension.Length] : fileName;
}
