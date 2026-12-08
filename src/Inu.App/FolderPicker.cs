using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Inu.App;

/// <summary>Asks the user for a folder. Tests answer with a directory, or with "cancelled".</summary>
public interface IFolderPicker
{
    /// <summary>The chosen folder's local path, or <c>null</c> when the user cancelled. Called on the UI thread.</summary>
    Task<string?> PickAsync(string title);
}

/// <summary>The platform's own folder dialog, over the main window.</summary>
public sealed class StorageFolderPicker : IFolderPicker
{
    public async Task<string?> PickAsync(string title)
    {
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (TopLevel.GetTopLevel(window) is not { } top)
        {
            return null;
        }

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false }).ConfigureAwait(true);
        if (folders.Count == 0)
        {
            return null;
        }

        using var folder = folders[0];
        return folder.TryGetLocalPath();
    }
}
