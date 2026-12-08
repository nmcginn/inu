using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Inu.App;

/// <summary>Asks the user where to save a file. Tests answer with a temporary file, or with "cancelled".</summary>
public interface ISaveFilePicker
{
    /// <summary>
    /// Where to write, or <c>null</c> when the user cancelled. Called on the UI thread; the caller
    /// writes to the target's stream and disposes the target.
    /// </summary>
    Task<SaveTarget?> PickAsync(string suggestedName);
}

/// <summary>A file the user chose: a stream to write it through, and its name for messages.</summary>
public sealed class SaveTarget(Stream stream, string name, IDisposable? owner = null) : IAsyncDisposable
{
    public Stream Stream { get; } = stream;

    public string Name { get; } = name;

    public async ValueTask DisposeAsync()
    {
        await Stream.DisposeAsync().ConfigureAwait(false);
        // The storage item outlives its stream: on macOS it holds the folder's access while writing.
        owner?.Dispose();
    }
}

/// <summary>The platform's own save dialog, over the main window.</summary>
public sealed class StorageSaveFilePicker : ISaveFilePicker
{
    public async Task<SaveTarget?> PickAsync(string suggestedName)
    {
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (TopLevel.GetTopLevel(window) is not { } top)
        {
            return null;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the response body",
            SuggestedFileName = suggestedName,
            ShowOverwritePrompt = true,
        }).ConfigureAwait(true);
        if (file is null)
        {
            return null;
        }

        try
        {
            return new SaveTarget(await file.OpenWriteAsync().ConfigureAwait(true), file.Name, file);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
