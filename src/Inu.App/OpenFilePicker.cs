using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Inu.App;

/// <summary>Asks the user for a file to read. Tests answer with a path, or with "cancelled".</summary>
public interface IOpenFilePicker
{
    /// <summary>
    /// The chosen file's local path, or <c>null</c> when the user cancelled. Called on the UI thread.
    /// <paramref name="filterName"/> and <paramref name="patterns"/> (<c>*.json</c>) are offered
    /// first; every file can still be chosen.
    /// </summary>
    Task<string?> PickAsync(string title, string filterName, IReadOnlyList<string> patterns);
}

/// <summary>The platform's own open dialog, over the main window.</summary>
public sealed class StorageOpenFilePicker : IOpenFilePicker
{
    public async Task<string?> PickAsync(string title, string filterName, IReadOnlyList<string> patterns)
    {
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (TopLevel.GetTopLevel(window) is not { } top)
        {
            return null;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = [.. patterns] }, FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        if (files.Count == 0)
        {
            return null;
        }

        using var file = files[0];
        return file.TryGetLocalPath();
    }
}
