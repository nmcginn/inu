using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.Http;

namespace Inu.App.ViewModels;

/// <summary>Which request value a header row follows until the user types over it (decision 59).</summary>
public enum HeaderAuto
{
    /// <summary>An ordinary row: sent exactly as typed.</summary>
    None,

    /// <summary><c>Host</c>, following the URL's authority.</summary>
    Host,

    /// <summary><c>Content-Length</c>, following the body's size, and sent only when there is a body.</summary>
    ContentLength,
}

/// <summary>
/// One line of the headers grid. Every row is visible, editable, and removable; nothing is added at
/// send time that isn't a row here (PLAN §4.2). An auto row's value is computed from the URL or the
/// body so it can't go stale, and typing a value of your own turns it into an ordinary row.
/// </summary>
public sealed partial class HeaderRowViewModel : ObservableObject
{
    private string _value;
    private bool _settingAutoValue;

    public HeaderRowViewModel(string name, string value, string separator = HttpHeader.DefaultSeparator, HeaderAuto auto = HeaderAuto.None)
    {
        Name = name;
        _value = value;
        Separator = separator;
        Auto = auto;
    }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    [ObservableProperty]
    public partial string Name { get; set; }

    /// <summary>
    /// What goes between the name and the value, kept from a history entry so a header typed as
    /// <c>X:1</c> in the CLI is re-sent the same way (decision 38). New rows use <c>": "</c>.
    /// </summary>
    public string Separator { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAuto), nameof(AutoHint), nameof(Placeholder))]
    public partial HeaderAuto Auto { get; set; }

    public bool IsAuto => Auto != HeaderAuto.None;

    public string AutoHint => Auto switch
    {
        HeaderAuto.Host => "Follows the URL. Type a value to fix it.",
        HeaderAuto.ContentLength => "Follows the body, and isn't sent without one. Type a value to fix it.",
        _ => "",
    };

    /// <summary>Shown in an empty value box: where an auto row's value will come from.</summary>
    public string Placeholder => Auto switch
    {
        HeaderAuto.Host => "From the URL",
        HeaderAuto.ContentLength => "From the body; not sent without one",
        _ => "Value",
    };

    /// <summary>The value. Setting it from the grid fixes an auto row at what was typed.</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value) && !_settingAutoValue)
            {
                Auto = HeaderAuto.None;
            }
        }
    }

    /// <summary>Updates an auto row's value without turning it into an ordinary row.</summary>
    internal void SetAutoValue(string value)
    {
        _settingAutoValue = true;
        try
        {
            Value = value;
        }
        finally
        {
            _settingAutoValue = false;
        }
    }

    internal HttpHeader ToHeader() => new(Name, Value) { Separator = Separator };
}
