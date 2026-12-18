using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Import;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>A choice in the import's format list.</summary>
public sealed record ImportFormatChoice(CollectionImportFormat Format, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A line of the import's report: where in the export, and what happened.</summary>
public sealed record ImportNoteRow(string Where, string Message);

/// <summary>
/// "Import collection…" (M13b, decision 153): a Postman export, a folder to put the new collection
/// in, and a format, then Core's <see cref="CollectionImport"/> off the UI thread. The new
/// collection opens in the sidebar, and the panel stays open with the report: everything the
/// collection doesn't hold as the export had it. A failure keeps the panel open, saying why.
/// </summary>
public sealed partial class ImportCollectionViewModel : ObservableObject
{
    private readonly IFileSystem _files;
    private readonly IOpenFilePicker? _openFiles;
    private readonly IFolderPicker? _folders;
    private readonly Func<string, Task> _opened;
    private readonly Action<ImportCollectionViewModel> _closed;
    private CancellationTokenSource? _importing;
    private bool _closedOnce;

    /// <param name="files">Where the export is read and the collection written.</param>
    /// <param name="opened">Opens the new collection, by its folder, in the sidebar.</param>
    /// <param name="closed">The panel is done.</param>
    /// <param name="location">The folder chosen last time, to start from.</param>
    internal ImportCollectionViewModel(IFileSystem files, IOpenFilePicker? openFiles, IFolderPicker? folders, Func<string, Task> opened, Action<ImportCollectionViewModel> closed, string? location)
    {
        _files = files;
        _openFiles = openFiles;
        _folders = folders;
        _opened = opened;
        _closed = closed;
        Location = location ?? "";
        SelectedFormat = Formats[0];
    }

    /// <summary>YAML first, Bruno's default for a new or imported collection since v3.1.</summary>
    public static IReadOnlyList<ImportFormatChoice> Formats { get; } =
    [
        new(CollectionImportFormat.Yaml, "OpenCollection YAML (Bruno's default)"),
        new(CollectionImportFormat.Bru, "Bru (.bru files)"),
    ];

    /// <summary>The export's path, chosen or typed.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string ExportPath { get; set; } = "";

    /// <summary>The folder the collection's own folder goes in.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string Location { get; set; } = "";

    [ObservableProperty]
    public partial ImportFormatChoice SelectedFormat { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsImporting { get; private set; }

    /// <summary>Why the last import didn't happen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    /// <summary>What was imported where, once it has been.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDone), nameof(IsEditable), nameof(CloseLabel))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string? Summary { get; private set; }

    public bool IsDone => Summary is not null;

    /// <summary>Cancel, until the import is done; then Close.</summary>
    public string CloseLabel => IsDone ? "Close" : "Cancel";

    /// <summary>The choices can change until the import starts, and not after it's done.</summary>
    public bool IsEditable => !IsImporting && !IsDone;

    /// <summary>The report: one row for each thing the collection doesn't hold as the export had it, set once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    public partial IReadOnlyList<ImportNoteRow> Notes { get; private set; } = [];

    public bool HasNotes => Notes.Count > 0;

    public bool CanBrowseExport => _openFiles is not null;

    public bool CanBrowseLocation => _folders is not null;

    /// <summary>The folder the last import went into, so the next one starts there.</summary>
    public string? ImportedTo { get; private set; }

    [RelayCommand]
    private async Task BrowseExportAsync()
    {
        if (_openFiles is null || !IsEditable)
        {
            return;
        }

        var path = await _openFiles.PickAsync("Import a Postman or Insomnia export", "Postman or Insomnia export (JSON)", ["*.json"]).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        ExportPath = path;
        if (Location.Length == 0)
        {
            // Beside the export, until a folder is chosen.
            Location = Path.GetDirectoryName(path) ?? "";
        }
    }

    [RelayCommand]
    private async Task BrowseLocationAsync()
    {
        if (_folders is null || !IsEditable)
        {
            return;
        }

        if (await _folders.PickAsync("Where should the collection's folder go?").ConfigureAwait(true) is { } path)
        {
            Location = path;
        }
    }

    private bool CanImport() => !IsImporting && !IsDone && ExportPath.Trim().Length > 0 && Location.Trim().Length > 0;

    /// <summary>Reads, converts, and writes off the UI thread; Close cancels it, taking back what it wrote.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        var export = ExportPath.Trim();
        var location = Location.Trim();
        if (!Path.IsPathFullyQualified(export) || !Path.IsPathFullyQualified(location))
        {
            Error = "Give the export and the folder as full paths, or choose them with Browse….";
            return;
        }

        Error = null;
        IsImporting = true;
        using var importing = new CancellationTokenSource();
        _importing = importing;
        var files = _files;
        var format = SelectedFormat.Format;
        try
        {
            var result = await Task.Run(() => CollectionImport.ImportAsync(export, location, format, files, importing.Token), importing.Token).ConfigureAwait(true);
            if (result.Directory is not { } directory)
            {
                Error = result.Error;
                return;
            }

            ImportedTo = location;
            Notes = [.. result.Notes.Select(n => new ImportNoteRow(n.Where, n.Message))];
            var count = result.Collection!.RequestCount;
            Summary = string.Create(
                CultureInfo.CurrentCulture,
                $"Imported {count:N0} request{(count == 1 ? "" : "s")} into {directory}, and opened it in the sidebar. {(Notes.Count == 0 ? "Everything in the export was imported." : $"Not everything is as it was in {result.Source}: {(Notes.Count == 1 ? "one thing" : $"{Notes.Count:N0} things")} below.")}");
            await _opened(directory).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (importing.IsCancellationRequested)
        {
            // Closed while importing: what was written has been taken back.
        }
        finally
        {
            _importing = null;
            IsImporting = false;
        }
    }

    /// <summary>Closes the panel, cancelling an import still running.</summary>
    [RelayCommand]
    private void Close()
    {
        _importing?.Cancel();
        if (_closedOnce)
        {
            return;
        }

        _closedOnce = true;
        _closed(this);
    }
}
