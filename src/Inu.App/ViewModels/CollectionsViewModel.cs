using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Collections;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>What a row in the collections list is.</summary>
public enum CollectionRowKind
{
    Collection,
    Folder,
    Request,
    Broken,
}

/// <summary>
/// One visible row of the collections tree. The tree is shown as a flat, virtualised list of the
/// rows currently expanded into view (decision 85), so a folder of 2,000 requests costs only the
/// rows on screen to show.
/// </summary>
public sealed partial class CollectionRowViewModel : ObservableObject
{
    private const double IndentPerLevel = 14;

    internal CollectionRowViewModel(CollectionTree collection, CollectionItem item, CollectionRowKind kind, int depth)
    {
        Collection = collection;
        Item = item;
        Kind = kind;
        Depth = depth;
        Name = kind == CollectionRowKind.Collection ? collection.Name : item.Name;
        Method = item is CollectionRequest request
            ? request.Kind switch
            {
                CollectionRequestKind.GraphQL => "GQL",
                CollectionRequestKind.Grpc => "gRPC",
                CollectionRequestKind.WebSocket => "WS",
                _ => request.Method.Length > 6 ? request.Method[..6] : request.Method,
            }
            : "";
    }

    public CollectionTree Collection { get; }

    public CollectionItem Item { get; }

    public CollectionRowKind Kind { get; }

    public int Depth { get; }

    public string Name { get; }

    /// <summary>The request's method, or what kind of request it is when it isn't HTTP.</summary>
    public string Method { get; }

    /// <summary>Built when first shown, so a row costs little to make.</summary>
    public string ToolTip => field ??= Item switch
    {
        CollectionBrokenFile broken => broken.Error.ToString(),
        CollectionRequest r => $"{r.Method} {r.Url}\n{Path.GetRelativePath(Collection.Directory, r.Path)}",
        _ when Kind == CollectionRowKind.Collection => $"{Collection.Directory}\n{Collection.RequestCount} requests" + (Collection.BrokenFiles.Count > 0 ? $", {Collection.BrokenFiles.Count} files that couldn't be read" : ""),
        _ => Path.GetRelativePath(Collection.Directory, Item.Path),
    };

    public Avalonia.Thickness Indent => new(Depth * IndentPerLevel, 0, 0, 0);

    public bool IsExpandable => Kind is CollectionRowKind.Collection or CollectionRowKind.Folder;

    public bool IsRequest => Kind == CollectionRowKind.Request;

    public bool IsBroken => Kind == CollectionRowKind.Broken;

    public bool IsCollection => Kind == CollectionRowKind.Collection;

    public Avalonia.Media.FontWeight NameWeight => IsCollection ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;

    /// <summary>A broken file's error, shown under its name.</summary>
    public string? Error => (Item as CollectionBrokenFile)?.Error.Message is { } message
        ? (Item is CollectionBrokenFile { Error.Line: > 0 } b ? $"Line {b.Error.Line}, column {b.Error.Column}: {message}" : message)
        : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Glyph), nameof(Prefix))]
    public partial bool IsExpanded { get; internal set; }

    public string Glyph => IsBroken ? "!" : !IsExpandable ? "" : IsExpanded ? "▾" : "▸";

    /// <summary>What goes before the name: the expander, the method, or the broken file's mark.</summary>
    public string Prefix => IsRequest ? Method + " " : Glyph + " ";

    /// <summary>The folder whose items are under this row when expanded.</summary>
    internal CollectionFolder? Folder => Kind == CollectionRowKind.Collection ? Collection.Root : Item as CollectionFolder;
}

/// <summary>
/// The collections in the sidebar: opening one (off the UI thread), browsing its tree, and closing
/// it. Which are open is saved in settings, and they open again at the next start (decision 84).
/// </summary>
public sealed partial class CollectionsViewModel : ObservableObject
{
    private readonly IFolderPicker? _folders;
    private readonly IFileSystem _fileSystem;
    private readonly Action<IReadOnlyList<string>> _saveOpen;
    private readonly List<CollectionTree> _open = [];

    /// <summary>The folders expanded, by path, so collapsing a parent or reading a collection again keeps them so.</summary>
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private int _opening;

    public CollectionsViewModel(IFolderPicker? folders, IFileSystem fileSystem, Action<IReadOnlyList<string>> saveOpen)
    {
        _folders = folders;
        _fileSystem = fileSystem;
        _saveOpen = saveOpen;
    }

    /// <summary>The rows in view: each open collection, and the folders under it that are expanded.</summary>
    public RowList Rows { get; } = [];

    public IReadOnlyList<CollectionTree> Open => _open;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial CollectionRowViewModel? SelectedRow { get; set; }

    public bool HasSelection => SelectedRow is not null;

    /// <summary>Why the last collection couldn't be opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsOpening { get; private set; }

    public bool IsEmpty => _open.Count == 0 && !IsOpening;

    public bool CanPick => _folders is not null;

    /// <summary>Asks for a folder and opens the collection in it.</summary>
    [RelayCommand]
    private async Task PickAsync()
    {
        if (_folders is null)
        {
            return;
        }

        var path = await _folders.PickAsync("Open a Bruno collection").ConfigureAwait(true);
        if (path is not null)
        {
            await OpenAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Opens the collection rooted at <paramref name="directory"/>, reading every file off the UI
    /// thread. One already open is read again and keeps its place. A failure is shown, never thrown.
    /// </summary>
    public async Task OpenAsync(string directory, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _opening++;
        IsOpening = true;
        try
        {
            var result = await Task.Run(() => CollectionFormats.OpenAsync(directory, _fileSystem, CancellationToken.None)).ConfigureAwait(true);
            if (result.Collection is not { } collection)
            {
                Error = result.Error;
                return;
            }

            Error = null;
            var index = _open.FindIndex(c => SamePath(c.Directory, collection.Directory));
            if (index >= 0)
            {
                RemoveRows(_open[index]);
                _open[index] = collection;
            }
            else
            {
                _open.Add(collection);
            }

            InsertRows(collection, index >= 0 ? RowIndexOf(index) : Rows.Count);
            if (save)
            {
                _saveOpen([.. _open.Select(c => c.Directory)]);
            }
        }
        finally
        {
            if (--_opening == 0)
            {
                IsOpening = false;
            }

            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>
    /// Opens the collections that were open last time, in order. One that can't be opened any more
    /// (moved, deleted, or broken) is left out and says why.
    /// </summary>
    public async Task RestoreAsync(IReadOnlyList<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        var errors = new List<string>();
        foreach (var directory in directories)
        {
            await OpenAsync(directory, save: false).ConfigureAwait(true);
            if (Error is { } error)
            {
                errors.Add(error);
            }
        }

        Error = errors.Count == 0 ? null : string.Join("\n", errors);
        _saveOpen([.. _open.Select(c => c.Directory)]);
    }

    /// <summary>Closes the collection <paramref name="row"/> (or the selected row) is in.</summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close(CollectionRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row is null)
        {
            return;
        }

        var collection = row.Collection;
        if (!_open.Remove(collection))
        {
            return;
        }

        RemoveRows(collection);
        _saveOpen([.. _open.Select(c => c.Directory)]);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool CanClose(CollectionRowViewModel? row) => row is not null || SelectedRow is not null;

    /// <summary>
    /// Selects the row of the request or folder at <paramref name="path"/> in an open collection,
    /// expanding the collection and every folder above it so the row is in view. False when no open
    /// collection has it (read the collection again first if the file is new).
    /// </summary>
    public bool Reveal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var collection in _open)
        {
            if (Find(collection.Root, path) is not { } item)
            {
                continue;
            }

            var above = new List<CollectionFolder>();
            for (var folder = item.Parent; folder is not null; folder = folder.Parent)
            {
                above.Insert(0, folder);
            }

            foreach (var folder in above)
            {
                var row = Rows.FirstOrDefault(r => ReferenceEquals(r.Collection, collection) && ReferenceEquals(r.Folder, folder));
                if (row is null)
                {
                    return false;
                }

                SetExpanded(row, true);
            }

            SelectedRow = Rows.FirstOrDefault(r => ReferenceEquals(r.Item, item) && r.Kind != CollectionRowKind.Collection);
            return SelectedRow is not null;
        }

        return false;

        static CollectionItem? Find(CollectionFolder folder, string path)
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
    }

    /// <summary>Expands a collapsed folder or collapses an expanded one.</summary>
    [RelayCommand]
    public void Toggle(CollectionRowViewModel? row)
    {
        if (row is not { IsExpandable: true })
        {
            return;
        }

        SetExpanded(row, !row.IsExpanded);
    }

    /// <summary>Right arrow: expand. Left arrow: collapse, or go up to the folder above.</summary>
    public void SetExpanded(CollectionRowViewModel row, bool expanded)
    {
        ArgumentNullException.ThrowIfNull(row);
        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        if (!row.IsExpandable || row.IsExpanded == expanded)
        {
            if (!expanded && (!row.IsExpandable || !row.IsExpanded))
            {
                // Collapse on a leaf, or a collapsed folder, moves to its parent row.
                for (var i = index - 1; i >= 0; i--)
                {
                    if (Rows[i].Depth < row.Depth)
                    {
                        SelectedRow = Rows[i];
                        break;
                    }
                }
            }

            return;
        }

        row.IsExpanded = expanded;
        if (row.Kind == CollectionRowKind.Folder)
        {
            if (expanded)
            {
                _expanded.Add(row.Item.Path);
            }
            else
            {
                _expanded.Remove(row.Item.Path);
            }
        }

        if (expanded)
        {
            Rows.ReplaceRange(index + 1, 0, ChildRows(row));
        }
        else
        {
            var end = index + 1;
            while (end < Rows.Count && Rows[end].Depth > row.Depth)
            {
                end++;
            }

            Rows.ReplaceRange(index + 1, end - index - 1, []);
        }
    }

    private void InsertRows(CollectionTree collection, int at)
    {
        var root = new CollectionRowViewModel(collection, collection.Root, CollectionRowKind.Collection, 0) { IsExpanded = true };
        Rows.ReplaceRange(at, 0, [root, .. ChildRows(root)]);
    }

    private void RemoveRows(CollectionTree collection)
    {
        var start = -1;
        var end = 0;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i].Collection, collection))
            {
                start = start < 0 ? i : start;
                end = i + 1;
            }
        }

        if (start >= 0)
        {
            if (SelectedRow is { } selected && ReferenceEquals(selected.Collection, collection))
            {
                SelectedRow = null;
            }

            Rows.ReplaceRange(start, end - start, []);
        }
    }

    /// <summary>The row index where the <paramref name="openIndex"/>th open collection's rows start.</summary>
    private int RowIndexOf(int openIndex)
    {
        var seen = -1;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].IsCollection && ++seen == openIndex)
            {
                return i;
            }
        }

        return Rows.Count;
    }

    /// <summary>The rows under <paramref name="row"/>, with any folders already expanded beneath it.</summary>
    private List<CollectionRowViewModel> ChildRows(CollectionRowViewModel row)
    {
        var rows = new List<CollectionRowViewModel>();
        AddChildRows(row, rows);
        return rows;
    }

    private void AddChildRows(CollectionRowViewModel row, List<CollectionRowViewModel> rows)
    {
        if (row.Folder is not { } folder)
        {
            return;
        }

        foreach (var item in folder.Items)
        {
            var kind = item switch
            {
                CollectionFolder => CollectionRowKind.Folder,
                CollectionRequest => CollectionRowKind.Request,
                _ => CollectionRowKind.Broken,
            };
            var child = new CollectionRowViewModel(row.Collection, item, kind, row.Depth + 1)
            {
                IsExpanded = kind == CollectionRowKind.Folder && _expanded.Contains(item.Path),
            };
            rows.Add(child);
            if (child.IsExpanded)
            {
                AddChildRows(child, rows);
            }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>
/// The visible rows. Expanding a folder of thousands of requests is one change, not one per row
/// (decision 85): a single ranged add or remove, which Avalonia's lists take in one go, and which
/// leaves the other rows, and the one with the keyboard focus, where they are.
/// </summary>
public sealed class RowList : ObservableCollection<CollectionRowViewModel>
{
    /// <summary>Replaces <paramref name="removeCount"/> rows at <paramref name="index"/> with <paramref name="rows"/>.</summary>
    public void ReplaceRange(int index, int removeCount, IReadOnlyList<CollectionRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (removeCount == 0 && rows.Count == 0)
        {
            return;
        }

        CheckReentrancy();
        var list = (List<CollectionRowViewModel>)Items;
        if (removeCount > 0)
        {
            var removed = list.GetRange(index, removeCount);
            list.RemoveRange(index, removeCount);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        }

        if (rows.Count > 0)
        {
            list.InsertRange(index, rows);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, rows.ToList(), index));
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
    }
}
