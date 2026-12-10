using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Collections;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>
/// A row of the Variables panel: a global variable (name, value, on or off, secret or not), or the
/// value of one of an environment's secrets, whose name is the environment file's.
/// </summary>
public sealed partial class VariableRowViewModel(VariablesViewModel owner, string name, string value, bool enabled, bool secret, bool global) : ObservableObject
{
    /// <summary>A global variable, every part of it editable; otherwise an environment's secret, only its value.</summary>
    public bool IsGlobal { get; } = global;

    [ObservableProperty]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial string Value { get; set; } = value;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = enabled;

    /// <summary>A secret's value is shown as dots until "Show values" is ticked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Reveals))]
    public partial bool IsSecret { get; set; } = secret;

    public bool Reveals => !IsSecret || owner.ShowValues;

    internal void OwnerShowValuesChanged() => OnPropertyChanged(nameof(Reveals));
}

/// <summary>
/// The Variables panel over the window (decision 127), drawn and driven as "Save to collection" is
/// (decision 94): INU's global variables, filled in below a collection's own in every collection
/// (decision 126), and the values of the secrets of the environment chosen for a collection, which
/// Bruno keeps outside the environment's file. Nothing changes until Save; INU keeps both in its
/// database as typed (decision 100), and <c>inu run</c> reads them too.
/// </summary>
public sealed partial class VariablesViewModel : ObservableObject
{
    private readonly StoredVariables _stored;
    private readonly CollectionTree? _collection;
    private readonly string? _environment;
    private readonly IFileSystem _files;
    private readonly Action<StoredVariables> _save;
    private readonly Action<VariablesViewModel> _closed;
    private bool _closedOnce;

    /// <summary>The environment's name as its file has it, once read: what its secrets are kept under.</summary>
    private string? _environmentName;

    public VariablesViewModel(
        StoredVariables stored, CollectionTree? collection, string? environment, IFileSystem files, Action<StoredVariables> save, Action<VariablesViewModel> closed)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(files);
        _stored = stored;
        _collection = collection;
        _environment = environment;
        _files = files;
        _save = save;
        _closed = closed;
        foreach (var variable in stored.Globals)
        {
            Globals.Add(new VariableRowViewModel(this, variable.Name, variable.Value, variable.Enabled, variable.Secret, global: true));
        }

        SecretsHint = collection is null
            ? "To give an environment's secrets their values, open Variables from one of its collection's tabs."
            : environment is null
                ? $"No environment is chosen for {collection.Name}. Choose one in a tab of it to give its secrets values."
                : $"Reading the environment '{environment}'…";
    }

    /// <summary>INU's global variables, in order; a lower one of the same name wins, as in a file.</summary>
    public ObservableCollection<VariableRowViewModel> Globals { get; } = [];

    /// <summary>The chosen environment's secrets, by the names its file gives them, with the values typed in INU.</summary>
    public ObservableCollection<VariableRowViewModel> Secrets { get; } = [];

    /// <summary>"Secrets of 'local' in Orders API", once there are secrets to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecrets))]
    public partial string? SecretsHeading { get; private set; }

    public bool HasSecrets => SecretsHeading is not null;

    /// <summary>Why there are no secrets to give values to, or that they're being read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecretsHint))]
    public partial string? SecretsHint { get; private set; }

    public bool HasSecretsHint => SecretsHint is not null;

    /// <summary>Show secrets' values as typed instead of as dots.</summary>
    [ObservableProperty]
    public partial bool ShowValues { get; set; }

    partial void OnShowValuesChanged(bool value)
    {
        foreach (var row in Globals.Concat(Secrets))
        {
            row.OwnerShowValuesChanged();
        }
    }

    /// <summary>Why Save didn't save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    /// <summary>Done reading the environment, for tests.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the chosen environment, off the UI thread, for the names of its secrets.</summary>
    public Task LoadAsync() => Loading = LoadSecretsAsync();

    private async Task LoadSecretsAsync()
    {
        if (_collection is not { } collection || _environment is not { } environment)
        {
            return;
        }

        // One environment file and its parents: quick enough that closing the panel needn't stop it.
        var files = _files;
        var (loaded, error) = await Task.Run(() => CollectionEnvironments.LoadAsync(collection, environment, files, CancellationToken.None)).ConfigureAwait(true);
        if (_closedOnce)
        {
            return;
        }

        if (loaded is null)
        {
            SecretsHint = $"The environment '{environment}' can't be read, so its secrets can't be listed. {error}";
            return;
        }

        _environmentName = loaded.Name;
        var typed = _stored.SecretsFor(collection.Directory, loaded.Name);
        foreach (var secret in loaded.Variables.Where(v => v.Secret))
        {
            Secrets.Add(new VariableRowViewModel(this, secret.Name, typed.TryGetValue(secret.Name, out var value) ? value : "", enabled: true, secret: true, global: false));
        }

        SecretsHeading = Secrets.Count > 0 ? $"Secrets of '{loaded.Name}' in {collection.Name}" : null;
        SecretsHint = Secrets.Count > 0
            ? "Bruno keeps these values outside the environment's file, and so does INU: in its database, as typed. A secret left empty is sent empty."
            : $"The environment '{loaded.Name}' has no secrets.";
    }

    [RelayCommand]
    private void AddGlobal() => Globals.Add(new VariableRowViewModel(this, "", "", enabled: true, secret: false, global: true));

    [RelayCommand]
    private void RemoveGlobal(VariableRowViewModel? row)
    {
        if (row is not null)
        {
            Globals.Remove(row);
        }
    }

    /// <summary>Enter: the variables as the panel shows them, kept, and the panel closed.</summary>
    [RelayCommand]
    private void Save()
    {
        var globals = new List<CollectionVariable>();
        foreach (var row in Globals)
        {
            if (row.Name.Length == 0 && row.Value.Length == 0)
            {
                continue;
            }

            if (row.Name.Trim().Length == 0)
            {
                // Its value isn't repeated: it may be a secret.
                Error = "A global variable has a value but no name. Give it a name, or remove the row.";
                return;
            }

            if (row.Name.Contains('}', StringComparison.Ordinal))
            {
                Error = $"'{row.Name}' can't be a variable's name: {{{{{row.Name}}}}} ends at its first }}, so nothing could refer to it.";
                return;
            }

            globals.Add(new CollectionVariable(row.Name, row.Value, row.IsEnabled, Secret: row.IsSecret));
        }

        var stored = _stored with { Globals = globals };
        if (_collection is { } collection && _environmentName is { } environment && Secrets.Count > 0)
        {
            // A value kept for a secret the file no longer lists (turned off, say) is kept for when it's back.
            var shown = Secrets.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            var kept = _stored.SecretsFor(collection.Directory, environment).Where(v => !shown.Contains(v.Key));
            stored = stored.WithSecrets(collection.Directory, environment, kept.Concat(Secrets.Select(r => new KeyValuePair<string, string>(r.Name, r.Value))));
        }

        Error = null;
        _save(stored);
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
