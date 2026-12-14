using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Collections;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>What the request file panel does.</summary>
public enum RequestFileAction
{
    Create,
    Rename,
    Move,
}

/// <summary>A collection's request file, changed: what it was, and what it is now.</summary>
/// <param name="OldPath">The file before; <c>null</c> for a new request.</param>
/// <param name="Request">The request as read again from the collection.</param>
public sealed record RequestFileChange(RequestFileAction Action, string? OldPath, CollectionTree Collection, CollectionRequest Request);

/// <summary>
/// New request, Rename, and Move in the collections sidebar (M9, decision 95), through Core's
/// <see cref="CollectionEditor"/>, which changes one request file and no other. A new request is
/// HTTP or GraphQL, as Bruno's New Request names them (M12b). The file is written
/// and the collection read again off the UI thread; afterwards the sidebar shows the request,
/// selected, and the window opens a new one or moves the tabs of a renamed or moved one.
/// </summary>
public sealed partial class RequestFileViewModel : ObservableObject
{
    private readonly CollectionsViewModel _collections;
    private readonly IFileSystem _files;
    private readonly Action<RequestFileViewModel> _closed;
    private readonly Func<RequestFileChange, Task> _changed;
    private CollectionTree _collection;
    private CollectionItem _item;
    private bool _fileNameTyped;
    private bool _following;
    private bool _closedOnce;

    /// <summary>The request or folder isn't in the collection any more, so there's nothing to change.</summary>
    private bool _gone;

    /// <param name="item">The folder a new request goes in, or the request to rename or move.</param>
    internal RequestFileViewModel(
        RequestFileAction action,
        CollectionTree collection,
        CollectionItem item,
        CollectionsViewModel collections,
        IFileSystem files,
        Func<RequestFileChange, Task> changed,
        Action<RequestFileViewModel> closed)
    {
        Action = action;
        _collection = collection;
        _item = item;
        _collections = collections;
        _files = files;
        _changed = changed;
        _closed = closed;

        switch (action)
        {
            case RequestFileAction.Create:
                Heading = "New request";
                FileName = "";
                Method = "GET";
                break;
            case RequestFileAction.Rename:
                Heading = "Rename request";
                Name = item.Name;
                FileName = Path.GetFileNameWithoutExtension(item.Path);
                _fileNameTyped = false;
                break;
            default:
                Heading = "Move request";
                var choices = FolderChoices();
                Folders = choices;
                SelectedFolder = choices.FirstOrDefault();
                break;
        }

        UpdateWhere();
    }

    public RequestFileAction Action { get; }

    public string Heading { get; }

    public bool IsCreate => Action == RequestFileAction.Create;

    public bool IsMove => Action == RequestFileAction.Move;

    public bool HasNames => Action != RequestFileAction.Move;

    /// <summary>
    /// A new request is GraphQL rather than HTTP. Choosing GraphQL makes the method POST, as
    /// Bruno's New Request does, and choosing HTTP again makes it GET; a method typed in is kept.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHttp), nameof(UrlPlaceholder))]
    public partial bool IsGraphQL { get; set; }

    /// <summary>The other side of <see cref="IsGraphQL"/>, for the HTTP choice's radio button.</summary>
    public bool IsHttp
    {
        get => !IsGraphQL;
        set => IsGraphQL = !value;
    }

    public string UrlPlaceholder => IsGraphQL ? "{{baseUrl}}/graphql (optional)" : "{{baseUrl}}/users (optional)";

    partial void OnIsGraphQLChanged(bool value)
    {
        var (from, to) = value ? ("GET", "POST") : ("POST", "GET");
        if (string.Equals(Method.Trim(), from, StringComparison.OrdinalIgnoreCase))
        {
            Method = to;
        }
    }

    /// <summary>Which request, or which folder a new one goes in.</summary>
    [ObservableProperty]
    public partial string Where { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    [NotifyPropertyChangedFor(nameof(FileHint))]
    public partial string Name { get; set; } = "";

    /// <summary>The file name, without <c>.yml</c>. It follows the name, as Bruno's dialogs do, until it's typed in.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    [NotifyPropertyChangedFor(nameof(FileHint))]
    public partial string FileName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameProblem))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial string? NameProblem { get; private set; }

    public bool HasNameProblem => NameProblem is not null;

    public static IReadOnlyList<string> CommonMethods => RequestTabViewModel.CommonMethods;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial string Method { get; set; } = "";

    [ObservableProperty]
    public partial string Url { get; set; } = "";

    /// <summary>For a move: the other folders of the request's collection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoOtherFolder))]
    public partial IReadOnlyList<CollectionFolderChoice> Folders { get; private set; } = [];

    public bool HasNoOtherFolder => IsMove && Folders.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    [NotifyPropertyChangedFor(nameof(FileHint))]
    public partial CollectionFolderChoice? SelectedFolder { get; set; }

    /// <summary>The file the request will be: "users/List users.yml in Orders API, last in Users."</summary>
    public string? FileHint
    {
        get
        {
            if (NameProblem is not null)
            {
                return null;
            }

            if (IsMove)
            {
                return SelectedFolder is { } folder
                    ? $"Moves to {Relative(Path.Join(folder.Folder.Path, Path.GetFileName(_item.Path)))}, last in {folder.Folder.Name}."
                    : null;
            }

            var directory = IsCreate ? _item.Path : Path.GetDirectoryName(_item.Path)!;
            return FileName.Trim().Length == 0 ? null : $"Saved as {Relative(Path.Join(directory, TrimExtension(FileName) + _collection.RequestExtension))} in {_collection.Name}.";
        }
    }

    /// <summary>Why the change wasn't made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial bool IsWorking { get; private set; }

    /// <summary>The change being made, for tests.</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;

    public string CommitText => Action switch
    {
        RequestFileAction.Create => "Create",
        RequestFileAction.Rename => "Rename",
        _ => "Move",
    };

    private bool CanCommit => !IsWorking && !_closedOnce && !_gone && NameProblem is null && Action switch
    {
        RequestFileAction.Move => SelectedFolder is not null,
        RequestFileAction.Create => Name.Trim().Length > 0 && FileName.Trim().Length > 0 && Method.Trim().Length > 0,
        _ => Name.Trim().Length > 0 && FileName.Trim().Length > 0,
    };

    partial void OnNameChanged(string value)
    {
        if (!_fileNameTyped)
        {
            _following = true;
            try
            {
                FileName = CollectionSaver.FileNameFor(value);
            }
            finally
            {
                _following = false;
            }
        }

        Check();
    }

    partial void OnFileNameChanged(string value)
    {
        _fileNameTyped |= !_following && Action != RequestFileAction.Move && (value.Length > 0 || Name.Length > 0);
        Check();
    }

    /// <summary>The first problem with what's typed, as it's typed; nothing until there's something to check.</summary>
    private void Check()
    {
        if (!HasNames)
        {
            return;
        }

        var file = TrimExtension(FileName);
        NameProblem = (Name.Length > 0 ? CollectionEditor.DisplayNameProblem(Name, _collection) : null)
            ?? (file.Length > 0 ? CollectionEditor.FileNameProblem(file, _collection.RequestExtension) : null);
    }

    /// <summary>Makes the change off the UI thread, reads the collection again, and shows the request in the sidebar.</summary>
    [RelayCommand(CanExecute = nameof(CanCommit))]
    private Task CommitAsync()
    {
        Working = CommitCoreAsync();
        return Working;
    }

    private async Task CommitCoreAsync()
    {
        IsWorking = true;
        Error = null;

        // INU's own change, so the check for changes made outside INU waits until it's done (decision 96).
        using var paused = _collections.PauseWatching();
        try
        {
            var collection = _collection;
            var item = _item;
            var (name, fileName, method, url, folder) = (Name, FileName, Method.Trim(), Url, SelectedFolder?.Folder);
            var kind = IsGraphQL ? CollectionRequestKind.GraphQL : CollectionRequestKind.Http;
            var files = _files;
            var result = await Task.Run(() => Action switch
            {
                RequestFileAction.Create => CollectionEditor.CreateRequestAsync(collection, (CollectionFolder)item, kind, name, fileName, method, url, files, CancellationToken.None),
                RequestFileAction.Rename => CollectionEditor.RenameRequestAsync((CollectionRequest)item, name, fileName, files, CancellationToken.None),
                _ => CollectionEditor.MoveRequestAsync(collection, (CollectionRequest)item, folder!, files, CancellationToken.None),
            }).ConfigureAwait(true);

            // Either way the collection is read again: after a change to show it, after a refusal
            // because the file may have changed outside INU.
            await _collections.ReadAgainAsync(collection.Directory).ConfigureAwait(true);
            var reread = _collections.Open.FirstOrDefault(c => string.Equals(c.Directory, collection.Directory, StringComparison.Ordinal));
            if (result.FilePath is not { } path)
            {
                Error = result.Error;
                Retarget(reread);
                return;
            }

            _collections.Reveal(path);
            if (reread is not null && Find(reread.Root, path) is CollectionRequest request)
            {
                await _changed(new RequestFileChange(Action, Action == RequestFileAction.Create ? null : item.Path, reread, request)).ConfigureAwait(true);
            }

            Close();
        }
        finally
        {
            IsWorking = false;
        }
    }

    /// <summary>Cancel or Escape.</summary>
    [RelayCommand]
    private void Close()
    {
        if (_closedOnce)
        {
            return;
        }

        _closedOnce = true;
        CommitCommand.NotifyCanExecuteChanged();
        _closed(this);
    }

    /// <summary>
    /// After a refusal, points the panel at the request or folder as the collection now reads,
    /// so another try works on what is on disk; says so when it isn't there any more.
    /// </summary>
    private void Retarget(CollectionTree? reread)
    {
        var found = reread is null ? null : SamePath(reread.Root.Path, _item.Path) ? reread.Root : Find(reread.Root, _item.Path);
        if (reread is null || found is null)
        {
            Error += $" {(_item is CollectionFolder ? "That folder" : "That request")} isn't in the collection any more.";
            _gone = true;
            CommitCommand.NotifyCanExecuteChanged();
            return;
        }

        if (_item is CollectionRequest before && found is CollectionRequest now && before.File.Source != now.File.Source)
        {
            Error += " The collection has been read again, so you can try once more.";
        }

        _collection = reread;
        _item = found;
        if (IsMove)
        {
            var selected = SelectedFolder?.Folder.Path;
            var choices = FolderChoices();
            Folders = choices;
            SelectedFolder = choices.Find(f => SamePath(f.Folder.Path, selected ?? "")) ?? choices.FirstOrDefault();
        }

        UpdateWhere();
    }

    private void UpdateWhere()
    {
        var folders = (_item as CollectionFolder ?? _item.Parent)?.PathFromRoot().Skip(1).Select(f => f.Name) ?? [];
        var trail = string.Join(" › ", new[] { _collection.Name }.Concat(folders));
        Where = IsCreate ? $"In {trail}" : $"{_item.Name}: {Relative(_item.Path)} in {_collection.Name}";
    }

    /// <summary>Every folder of the request's collection but the one it's in.</summary>
    private List<CollectionFolderChoice> FolderChoices()
    {
        var choices = new List<CollectionFolderChoice>();
        void Walk(CollectionFolder folder, string display)
        {
            if (!ReferenceEquals(folder, _item.Parent))
            {
                choices.Add(new CollectionFolderChoice(_collection, folder, display));
            }

            foreach (var child in folder.Items.OfType<CollectionFolder>())
            {
                Walk(child, $"{display} › {child.Name}");
            }
        }

        Walk(_collection.Root, _collection.Name);
        return choices;
    }

    private string Relative(string path) => Path.GetRelativePath(_collection.Directory, path).Replace('\\', '/');

    private static CollectionItem? Find(CollectionFolder folder, string path)
    {
        foreach (var item in folder.Items)
        {
            if (SamePath(item.Path, path))
            {
                return item;
            }

            if (item is CollectionFolder child && Find(child, path) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);

    private string TrimExtension(string name) =>
        name.EndsWith(_collection.RequestExtension, StringComparison.OrdinalIgnoreCase) ? name[..^_collection.RequestExtension.Length] : name;
}
