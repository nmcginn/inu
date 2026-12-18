using System.Text;
using System.Text.RegularExpressions;
using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Storage;

namespace Inu.Core.Import;

/// <summary>The format an import writes: OpenCollection YAML, Bruno's default since v3.1, or <c>.bru</c>.</summary>
public enum CollectionImportFormat
{
    Yaml,
    Bru,
}

/// <summary>One file of an imported collection: its path under the collection's folder, with <c>/</c> between folders, and its text.</summary>
public sealed record ImportedFile(string RelativePath, string Text);

/// <summary>What an import did: the new collection's folder, or why there's none, and its report.</summary>
public sealed record CollectionImportResult(string? Directory, ImportTree? Collection, IReadOnlyList<ImportNote> Notes, string? Error)
{
    /// <summary>The tool the export came from, as the report names it: Postman or Insomnia.</summary>
    public string Source { get; init; } = "Postman";

    public static CollectionImportResult Failed(string error, IReadOnlyList<ImportNote>? notes = null) => new(null, null, notes ?? [], error);
}

/// <summary>
/// Another tool's export brought in as a new Bruno collection (M13b, decision 153), written as
/// Bruno's app writes an import (its <c>renderer:import-collection</c> handler): a folder named for
/// the collection in the chosen place (<c>Name - 1</c> when that's taken), the collection's own
/// file, a folder file in every folder, a file for every request (<c>Name (1)</c> when two in a
/// folder would share one), and an empty <c>environments</c> folder. Nothing outside the new
/// folder is touched, and a failed import takes back what it wrote.
/// </summary>
public static partial class CollectionImport
{
    /// <summary>Reads <paramref name="exportPath"/> and writes it as a new collection in <paramref name="location"/>.</summary>
    public static async Task<CollectionImportResult> ImportAsync(string exportPath, string location, CollectionImportFormat format, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exportPath);
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(fileSystem);
        byte[] bytes;
        try
        {
            bytes = await fileSystem.ReadAllBytesAsync(exportPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return CollectionImportResult.Failed($"Couldn't read {exportPath}: {e.Message}");
        }

        var read = ExportReader.Read(bytes);
        if (read.Collection is not { } collection)
        {
            return CollectionImportResult.Failed($"Couldn't import {Path.GetFileName(exportPath)}: {read.Error}");
        }

        return (await WriteAsync(collection, read.Notes, location, format, fileSystem, cancellationToken).ConfigureAwait(false)) with { Source = read.Source };
    }

    /// <summary>Writes <paramref name="collection"/> as a new collection in <paramref name="location"/>.</summary>
    public static async Task<CollectionImportResult> WriteAsync(ImportTree collection, IReadOnlyList<ImportNote> notes, string location, CollectionImportFormat format, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(fileSystem);
        var allNotes = notes.ToList();
        List<string> taken;
        try
        {
            taken = [.. fileSystem.ListDirectories(location).Concat(fileSystem.ListFiles(location)).Select(p => Path.GetFileName(p)!)];
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return CollectionImportResult.Failed($"Couldn't look in {location}: {e.Message}", allNotes);
        }

        // A name that sanitises to nothing (`...`) would make the folder the location itself, so it's called Untitled Collection.
        var baseName = collection.Name;
        if (FolderName(baseName).Length == 0)
        {
            baseName = "Untitled Collection";
            allNotes.Add(new("Collection", $"Its name, {collection.Name}, can't be a folder's name, so the collection is called {baseName}."));
        }

        // findUniqueFolderName: the name, then "Name - 1", "Name - 2", … until its folder name is free.
        var name = baseName;
        for (var counter = 1; taken.Contains(FolderName(name), StringComparer.OrdinalIgnoreCase); counter++)
        {
            name = $"{baseName} - {counter}";
        }

        var directory = Path.Join(location, FolderName(name));
        var (files, folders) = Layout(collection, name, format, allNotes);
        var written = new List<string>();
        var made = new List<string>();
        try
        {
            fileSystem.CreateDirectory(directory);
            if (fileSystem.ListFiles(directory).Count > 0 || fileSystem.ListDirectories(directory).Count > 0)
            {
                // Made by something else since the look above: never write into a folder that isn't new.
                return CollectionImportResult.Failed($"Couldn't import into {directory}: a folder by that name appeared while importing. Import again.", allNotes);
            }

            made.Add(directory);
            foreach (var folder in folders)
            {
                var path = Path.Join(directory, folder);
                fileSystem.CreateDirectory(path);
                made.Add(path);
            }

            foreach (var file in files)
            {
                var path = Path.Join(directory, file.RelativePath);
                if (await CollectionSaver.WriteNewFileAsync(path, Encoding.UTF8.GetBytes(file.Text), fileSystem, cancellationToken).ConfigureAwait(false) is { } error)
                {
                    TakeBack(written, made, fileSystem);
                    return CollectionImportResult.Failed($"Couldn't import: {error}", allNotes);
                }

                written.Add(path);
            }
        }
        catch (OperationCanceledException)
        {
            TakeBack(written, made, fileSystem);
            throw;
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            TakeBack(written, made, fileSystem);
            return CollectionImportResult.Failed($"Couldn't import into {directory}: {e.Message}", allNotes);
        }

        return new CollectionImportResult(directory, collection, allNotes, null);
    }

    /// <summary>
    /// Every file of the collection, in the order Bruno writes them, with paths under the collection's
    /// folder. <paramref name="name"/> is the collection's name after any <c>- 1</c> was added,
    /// which YAML's <c>info.name</c> and <c>bruno.json</c> take, and <c>collection.bru</c>'s
    /// <c>meta</c> doesn't, as in Bruno.
    /// </summary>
    public static IReadOnlyList<ImportedFile> Files(ImportTree collection, string name, CollectionImportFormat format, List<ImportNote>? notes = null)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(name);
        return Layout(collection, name, format, notes ?? []).Files;
    }

    /// <summary>
    /// The files and the folders of the collection, in the order Bruno writes them: the collection's
    /// own files, then each folder's file before its items, then the requests and environments, and
    /// last the <c>environments</c> folder. Folders are listed parents first, and a folder without a
    /// file of its own is listed too, as Bruno's handler makes it.
    /// </summary>
    internal static (List<ImportedFile> Files, List<string> Folders) Layout(ImportTree collection, string name, CollectionImportFormat format, List<ImportNote> notes)
    {
        var files = new List<ImportedFile>();
        var folders = new List<string>();
        string extension;
        if (format == CollectionImportFormat.Yaml)
        {
            extension = OpenCollectionFormat.RequestExtension;
            files.Add(new(OpenCollectionFormat.CollectionFileName, ImportYaml.Collection(collection, name)));
        }
        else
        {
            extension = BruFormat.RequestExtension;
            files.Add(new(BruFormat.ConfigFileName, ImportBru.BrunoJson(name)));
            files.Add(new(BruFormat.CollectionFileName, ImportBru.Collection(collection)));
        }

        AddItems(collection.Items, "", "", extension, format, files, folders, notes);
        AddEnvironments(collection.Environments, extension, format, files, notes);
        folders.Add("environments");
        return (files, folders);
    }

    /// <summary>
    /// Each environment as <c>environments/Name.yml</c> or <c>.bru</c>, its name sanitised as Bruno's
    /// handler does. Bruno writes two of one name over each other; INU names the second apart.
    /// </summary>
    private static void AddEnvironments(IReadOnlyList<ImportedEnvironment> environments, string extension, CollectionImportFormat format, List<ImportedFile> files, List<ImportNote> notes)
    {
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var environment in environments)
        {
            var wanted = FolderName(environment.Name + extension);
            var file = Claim(wanted, claimed);
            if (file != wanted)
            {
                notes.Add(new($"Environment {environment.Name}", $"Saved as {file}, since {wanted} is another environment's file."));
            }

            files.Add(new(Join("environments", file), format == CollectionImportFormat.Yaml ? ImportYaml.Environment(environment) : ImportBru.Environment(environment)));
        }
    }

    private static void AddItems(IReadOnlyList<ImportedItem> items, string folder, string where, string extension, CollectionImportFormat format, List<ImportedFile> files, List<string> folders, List<ImportNote> notes)
    {
        // Request files and folders each claim their names, ignoring case, as Bruno's claimUniqueFilename
        // does for requests. Bruno writes a second folder into the first's; INU names it apart instead,
        // and keeps a request off the folder's or collection's own file, which Bruno would write over.
        var claimedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            folder.Length == 0
                ? (format == CollectionImportFormat.Yaml ? OpenCollectionFormat.CollectionFileName : BruFormat.CollectionFileName)
                : (format == CollectionImportFormat.Yaml ? OpenCollectionFormat.FolderFileName : BruFormat.FolderFileName),
        };
        if (folder.Length == 0 && format == CollectionImportFormat.Bru)
        {
            claimedFiles.Add(BruFormat.ConfigFileName);
        }

        var claimedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", ".git" };
        if (folder.Length == 0)
        {
            claimedFolders.Add("environments");
        }

        foreach (var item in items)
        {
            var path = where.Length == 0 ? item.Name : $"{where} / {item.Name}";
            switch (item)
            {
                case ImportedRequest request:
                    // getFilenameWithFormat, then sanitizeName over the whole file name, extension and all.
                    var wantedFile = FolderName(request.Name + extension);
                    var file = Claim(wantedFile.Length > extension.Length ? wantedFile : "Untitled Request" + extension, claimedFiles);
                    if (IsReserved(wantedFile, format))
                    {
                        notes.Add(new(path, $"Saved as {file}, since Bruno reads {wantedFile} as a folder's or the collection's own file."));
                    }

                    files.Add(new(Join(folder, file), format == CollectionImportFormat.Yaml ? ImportYaml.Request(request) : ImportBru.Request(request)));
                    break;
                case ImportedFolder child:
                    var wanted = FolderName(child.Name);
                    var directory = Claim(wanted.Length > 0 ? wanted : "Untitled Folder", claimedFolders, suffixBeforeExtension: false);
                    if (!string.Equals(directory, wanted, StringComparison.Ordinal))
                    {
                        notes.Add(new(path, wanted.Length == 0
                            ? $"Its folder is called {directory}, since nothing in its name can be in a folder's name."
                            : $"Its folder is called {directory}, since {wanted} is {(wanted is "environments" or "node_modules" or ".git" ? "a folder Bruno doesn't read requests from" : "another folder's name once made a file name")}."));
                    }

                    var childFolder = Join(folder, directory);
                    folders.Add(childFolder);
                    if (child.WritesFolderFile)
                    {
                        files.Add(new(Join(childFolder, format == CollectionImportFormat.Yaml ? OpenCollectionFormat.FolderFileName : BruFormat.FolderFileName), format == CollectionImportFormat.Yaml ? ImportYaml.Folder(child) : ImportBru.Folder(child)));
                    }

                    AddItems(child.Items, childFolder, path, extension, format, files, folders, notes);
                    break;
            }
        }
    }

    private static bool IsReserved(string fileName, CollectionImportFormat format) =>
        format == CollectionImportFormat.Yaml
            ? fileName.Equals(OpenCollectionFormat.CollectionFileName, StringComparison.OrdinalIgnoreCase) || fileName.Equals(OpenCollectionFormat.FolderFileName, StringComparison.OrdinalIgnoreCase)
            : fileName.Equals(BruFormat.CollectionFileName, StringComparison.OrdinalIgnoreCase) || fileName.Equals(BruFormat.FolderFileName, StringComparison.OrdinalIgnoreCase) || fileName.Equals(BruFormat.ConfigFileName, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>claimUniqueFilename</c>: the name, or <c>stem (1).ext</c>, <c>stem (2).ext</c>, … until one is free.</summary>
    private static string Claim(string name, HashSet<string> claimed, bool suffixBeforeExtension = true)
    {
        var dot = suffixBeforeExtension ? name.LastIndexOf('.') : -1;
        var stem = dot > 0 ? name[..dot] : name;
        var extension = dot > 0 ? name[dot..] : "";
        var unique = name;
        for (var counter = 1; claimed.Contains(unique); counter++)
        {
            unique = $"{stem} ({counter}){extension}";
        }

        claimed.Add(unique);
        return unique;
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>
    /// Bruno's <c>sanitizeName</c>: each of <c>&lt;&gt;:"/\|?*</c> and each control character
    /// becomes <c>-</c>, then leading spaces and hyphens and trailing dots and spaces go.
    /// </summary>
    public static string FolderName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var replaced = InvalidNameCharacters().Replace(name, "-");
        return TrailingDotsAndSpaces().Replace(LeadingSpacesAndHyphens().Replace(replaced, ""), "");
    }

    [GeneratedRegex("[<>:\"/\\\\|?*\\x00-\\x1F]")]
    private static partial Regex InvalidNameCharacters();

    // JavaScript's \s, which is Unicode's white space and line terminators, not .NET's.
    [GeneratedRegex("^[\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff\\-]+")]
    private static partial Regex LeadingSpacesAndHyphens();

    [GeneratedRegex("[.\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff]+\\z")]
    private static partial Regex TrailingDotsAndSpaces();

    private static void TakeBack(List<string> written, List<string> made, IFileSystem fileSystem)
    {
        foreach (var path in written)
        {
            try
            {
                fileSystem.DeleteFile(path);
            }
            catch (Exception e) when (FileFailure.IsExpected(e))
            {
                // Best effort: what can't be taken back stays, and the error already says where.
            }
        }

        for (var i = made.Count - 1; i >= 0; i--)
        {
            try
            {
                fileSystem.DeleteEmptyDirectory(made[i]);
            }
            catch (Exception e) when (FileFailure.IsExpected(e))
            {
                // As above.
            }
        }
    }
}
