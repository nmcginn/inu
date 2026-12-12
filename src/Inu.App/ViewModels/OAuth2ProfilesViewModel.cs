using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Auth;

namespace Inu.App.ViewModels;

/// <summary>One OAuth 2.0 profile in the panel, every field editable.</summary>
public sealed partial class OAuth2ProfileRowViewModel(OAuth2ProfilesViewModel owner, OAuth2Profile? profile) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Usage))]
    public partial string Name { get; set; } = profile?.Name ?? "";

    [ObservableProperty]
    public partial string TokenUrl { get; set; } = profile?.TokenUrl ?? "";

    [ObservableProperty]
    public partial string ClientId { get; set; } = profile?.ClientId ?? "";

    /// <summary>Shown as dots until "Show secrets" is ticked; kept as typed either way (decision 132).</summary>
    [ObservableProperty]
    public partial string ClientSecret { get; set; } = profile?.ClientSecret ?? "";

    [ObservableProperty]
    public partial string Scope { get; set; } = profile?.Scope ?? "";

    /// <summary>The client's id and secret as Basic auth; otherwise in the body, Bruno's default.</summary>
    [ObservableProperty]
    public partial bool CredentialsInHeader { get; set; } = profile?.CredentialsInHeader ?? false;

    public bool RevealsSecret => owner.ShowSecrets;

    /// <summary>How the CLI names it, so the panel says what to type: <c>inu send --oauth2-profile staging &lt;url&gt;</c>.</summary>
    public string Usage => $"inu send --oauth2-profile {Quoted(Name.Trim().Length == 0 ? "<name>" : Name.Trim())} <url>";

    internal bool IsBlank =>
        Name.Length == 0 && TokenUrl.Length == 0 && ClientId.Length == 0 && ClientSecret.Length == 0 && Scope.Length == 0;

    /// <summary>The profile as it will be kept: its name and token URL trimmed, the rest as typed.</summary>
    internal OAuth2Profile ToProfile() => new()
    {
        Name = Name.Trim(),
        TokenUrl = TokenUrl.Trim(),
        ClientId = ClientId,
        ClientSecret = ClientSecret,
        Scope = Scope,
        CredentialsInHeader = CredentialsInHeader,
    };

    internal void OwnerShowSecretsChanged() => OnPropertyChanged(nameof(RevealsSecret));

    /// <summary>
    /// A name with anything else than letters, digits, and <c>-_.</c> quoted: in single quotes, which
    /// POSIX shells and PowerShell read alike, or double quotes for a name with a single quote in it.
    /// </summary>
    private static string Quoted(string name) =>
        name == "<name>" || name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? name
            : name.Contains('\'', StringComparison.Ordinal) ? $"\"{name}\"" : $"'{name}'";
}

/// <summary>
/// The OAuth 2.0 profiles panel over the window (decision 132), opened from Settings and drawn and
/// driven as the Variables panel is (decision 127): each profile's name, token URL, client id and
/// secret, scope, and how the credentials are sent. Nothing changes until Save, which refuses
/// what <c>inu send --oauth2-profile</c> couldn't use, saying which profile and why. INU keeps them
/// in its database beside its settings, the secret as typed (decision 100), and <c>inu send</c>
/// reads them.
/// </summary>
public sealed partial class OAuth2ProfilesViewModel : ObservableObject
{
    private readonly Action<IReadOnlyList<OAuth2Profile>> _save;
    private readonly Action<OAuth2ProfilesViewModel> _closed;
    private bool _closedOnce;

    public OAuth2ProfilesViewModel(IReadOnlyList<OAuth2Profile> profiles, Action<IReadOnlyList<OAuth2Profile>> save, Action<OAuth2ProfilesViewModel> closed)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        _save = save;
        _closed = closed;
        foreach (var profile in profiles)
        {
            Profiles.Add(new OAuth2ProfileRowViewModel(this, profile));
        }

        if (Profiles.Count == 0)
        {
            // An empty panel's first job is adding one.
            Profiles.Add(new OAuth2ProfileRowViewModel(this, null));
        }
    }

    public ObservableCollection<OAuth2ProfileRowViewModel> Profiles { get; } = [];

    /// <summary>Show client secrets as typed instead of as dots.</summary>
    [ObservableProperty]
    public partial bool ShowSecrets { get; set; }

    partial void OnShowSecretsChanged(bool value)
    {
        foreach (var row in Profiles)
        {
            row.OwnerShowSecretsChanged();
        }
    }

    /// <summary>Why Save didn't save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [RelayCommand]
    private void AddProfile() => Profiles.Add(new OAuth2ProfileRowViewModel(this, null));

    [RelayCommand]
    private void RemoveProfile(OAuth2ProfileRowViewModel? row)
    {
        if (row is not null)
        {
            Profiles.Remove(row);
        }
    }

    /// <summary>Enter: the profiles as the panel shows them, kept, and the panel closed; or why not.</summary>
    [RelayCommand]
    private void Save()
    {
        var profiles = Profiles.Where(r => !r.IsBlank).Select(r => r.ToProfile()).ToList();
        if (OAuth2Profiles.Problem(profiles) is { } problem)
        {
            Error = problem;
            return;
        }

        Error = null;
        _save(profiles);
        Close();
    }

    /// <summary>Escape, or Cancel: nothing changes.</summary>
    [RelayCommand]
    private void Close()
    {
        if (!_closedOnce)
        {
            _closedOnce = true;
            _closed(this);
        }
    }
}
