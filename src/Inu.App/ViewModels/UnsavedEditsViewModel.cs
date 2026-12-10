using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Inu.App.ViewModels;

/// <summary>What the person asked, closing or quitting with edits a file doesn't have.</summary>
public enum UnsavedEditsChoice
{
    Cancel,
    Save,
    DontSave,
}

/// <summary>One tab the panel asks about: its title, and the file its edits would go to.</summary>
public sealed record UnsavedTab(RequestTabViewModel Tab, string Title, string Where);

/// <summary>
/// "Save your edits?" over the window (decision 124): closing a collection tab whose file doesn't
/// have its edits, or quitting with any such tab open, asks first, as Bruno does. One tab is asked
/// about with Save, Don't save, and Cancel; quitting with several lists them once, with Save all.
/// The window does what was chosen: it keeps the panel open, saying it's saving, until the files
/// are written, and closes it either way after.
/// </summary>
public sealed partial class UnsavedEditsViewModel : ObservableObject
{
    private readonly TaskCompletionSource<UnsavedEditsChoice> _choice = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal UnsavedEditsViewModel(IReadOnlyList<RequestTabViewModel> tabs, bool quitting)
    {
        ArgumentOutOfRangeException.ThrowIfZero(tabs.Count);
        Tabs = [.. tabs.Select(t => new UnsavedTab(t, t.Title, t.Source ?? Path.GetFileName(t.CollectionPath) ?? ""))];
        IsQuitting = quitting;
        var file = Path.GetFileName(tabs[0].CollectionPath);
        (Heading, Message) = (quitting, tabs.Count) switch
        {
            (false, _) => (
                $"Save your edits to {tabs[0].Title}?",
                $"This tab has edits that {file} doesn't have yet. Closing it without saving loses them."),
            (true, 1) => (
                "Save your edits before INU quits?",
                $"A tab has edits that {file} doesn't have yet. Quitting without saving loses them."),
            _ => (
                "Save your edits before INU quits?",
                $"{tabs.Count} tabs have edits that their files don't have yet. Quitting without saving loses them."),
        };
        SaveLabel = tabs.Count > 1 ? "Save all" : "Save";
        SaveHint = tabs.Count > 1
            ? "Save each tab's edits into its file, then quit (Enter)"
            : quitting ? $"Save the edits into {file}, then quit (Enter)" : $"Save the edits into {file}, then close the tab (Enter)";
        DontSaveHint = quitting ? "Quit, and lose the edits" : "Close the tab, and lose its edits";
    }

    public IReadOnlyList<UnsavedTab> Tabs { get; }

    /// <summary>Quitting INU, rather than closing one tab: the panel lists every tab it asks about.</summary>
    public bool IsQuitting { get; }

    public string Heading { get; }

    public string Message { get; }

    public string SaveLabel { get; }

    public string SaveHint { get; }

    public string DontSaveHint { get; }

    /// <summary>What was chosen; Cancel when the panel is closed some other way (INU closing under it).</summary>
    public Task<UnsavedEditsChoice> Choice => _choice.Task;

    /// <summary>Set while the window writes the files, so nothing is chosen twice.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DontSaveCommand), nameof(CancelCommand))]
    public partial bool IsSaving { get; internal set; }

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Save() => Choose(UnsavedEditsChoice.Save);

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void DontSave() => Choose(UnsavedEditsChoice.DontSave);

    /// <summary>Escape, or Cancel: nothing is closed, and nothing written.</summary>
    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Cancel() => Choose(UnsavedEditsChoice.Cancel);

    private bool CanChoose() => !IsSaving && !_choice.Task.IsCompleted;

    /// <summary>INU is closing under the panel: whoever is waiting on it hears Cancel.</summary>
    internal void Abandon() => Choose(UnsavedEditsChoice.Cancel);

    private void Choose(UnsavedEditsChoice choice)
    {
        if (_choice.TrySetResult(choice))
        {
            SaveCommand.NotifyCanExecuteChanged();
            DontSaveCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
        }
    }
}
