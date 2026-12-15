using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Http;

namespace Inu.App.ViewModels;

/// <summary>One item of the method box: a method to send, or Custom…, which asks for one.</summary>
public sealed class MethodChoice
{
    private MethodChoice(string? method) => Method = method;

    /// <summary>The item that opens the field for a method that isn't listed.</summary>
    public static MethodChoice CustomEntry { get; } = new(null);

    /// <summary>The method, exactly as it's sent; <c>null</c> for Custom….</summary>
    public string? Method { get; }

    public bool IsCustomEntry => Method is null;

    public string Display => Method ?? "Custom…";

    public static MethodChoice For(string method) => new(method);

    /// <summary>What typing in the closed box matches against (Avalonia's text search).</summary>
    public override string ToString() => Display;
}

/// <summary>
/// The method box (decision 141): RFC 9110's methods in a list that can't be mistyped, the request's
/// own method as an item of its own when it isn't one of them, and Custom… for PURGE, PROPFIND, and
/// the rest, which takes only an HTTP token. A method is never changed on the way: <c>get</c> from a
/// file, history, or <c>-X get</c> is its own item, shown and sent as <c>get</c>.
/// </summary>
public sealed partial class MethodChoicesViewModel : ObservableObject
{
    private bool _showing;
    private string _method = "";

    public MethodChoicesViewModel()
    {
        Choices = new ObservableCollection<MethodChoice>(HttpMethods.Standard.Select(MethodChoice.For)) { MethodChoice.CustomEntry };
    }

    /// <summary>The standard methods, then the one method of this box that isn't (the last one it held), then Custom….</summary>
    public ObservableCollection<MethodChoice> Choices { get; }

    /// <summary>The method the box holds, as it is sent.</summary>
    public string Method => _method;

    /// <summary>Raised when the user chooses a method, from the list or the custom field.</summary>
    public event EventHandler<string>? MethodChosen;

    /// <summary>Raised when Custom… is chosen, for the view to open the field.</summary>
    public event EventHandler? CustomRequested;

    [ObservableProperty]
    public partial MethodChoice? Selected { get; set; }

    /// <summary>Whether the custom field is open.</summary>
    [ObservableProperty]
    public partial bool IsCustomOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomProblem), nameof(HasCustomProblem), nameof(CustomNote), nameof(HasCustomNote))]
    [NotifyCanExecuteChangedFor(nameof(CommitCustomCommand))]
    public partial string CustomText { get; set; } = "";

    /// <summary>Why the custom field's text can't be sent as a method. Nothing is said while it's empty.</summary>
    public string? CustomProblem => CustomText.Length == 0 ? null : HttpMethods.Problem(CustomText);

    public bool HasCustomProblem => CustomProblem is not null;

    /// <summary>A word on <c>get</c> and the like: sent as typed, which a server may not read as GET.</summary>
    public string? CustomNote => HasCustomProblem ? null : HttpMethods.CaseNote(CustomText);

    public bool HasCustomNote => CustomNote is not null;

    /// <summary>
    /// Shows <paramref name="method"/> as it is, from the request: a standard method selects its
    /// item, and any other text (whatever it is; it came from a file or history and is sent as
    /// written) becomes the box's own item. Raises nothing.
    /// </summary>
    public void Show(string? method)
    {
        _method = method ?? "";
        _showing = true;
        try
        {
            Selected = ItemFor(_method);
        }
        finally
        {
            _showing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCommitCustom))]
    private void CommitCustom()
    {
        if (!CanCommitCustom())
        {
            return;
        }

        IsCustomOpen = false;
        Choose(CustomText);
    }

    private bool CanCommitCustom() => HttpMethods.IsToken(CustomText);

    /// <summary>Closes the custom field and goes back to the method the box held.</summary>
    [RelayCommand]
    private void CancelCustom()
    {
        IsCustomOpen = false;
        Show(_method);
    }

    partial void OnSelectedChanged(MethodChoice? value)
    {
        if (_showing || value is null)
        {
            return;
        }

        if (value.IsCustomEntry)
        {
            // Starts from the box's own method, so a typo in it is a keystroke away.
            CustomText = HttpMethods.IsStandard(_method) ? "" : _method;
            IsCustomOpen = true;
            CustomRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Choose(value.Method!);
    }

    private void Choose(string method)
    {
        Show(method);
        MethodChosen?.Invoke(this, method);
    }

    private MethodChoice? ItemFor(string method)
    {
        if (method.Length == 0)
        {
            return null;
        }

        var listed = Choices.FirstOrDefault(c => string.Equals(c.Method, method, StringComparison.Ordinal));
        if (listed is not null)
        {
            return listed;
        }

        // One item for a method that isn't standard: the newest takes the place of the last, so the
        // list stays short and the one before can still be gone back to until another is typed.
        var item = MethodChoice.For(method);
        var custom = Choices.Count - 1;
        if (custom > HttpMethods.Standard.Count)
        {
            Choices[custom - 1] = item;
        }
        else
        {
            Choices.Insert(custom, item);
        }

        return item;
    }
}
