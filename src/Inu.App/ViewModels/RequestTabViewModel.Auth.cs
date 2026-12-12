using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.Collections;

namespace Inu.App.ViewModels;

/// <summary>One choice in a collection tab's auth list: a mode the tab edits, or the file's own mode it keeps.</summary>
public sealed record AuthModeOption(string Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Where an API key goes: a header, the URL's query, or what the file says that is neither.</summary>
public sealed record ApiKeyPlacementOption(string Placement, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A collection tab's auth (decision 135): none, inherit, Basic, Bearer, or API key, chosen and
/// edited here and saved into the file as Bruno writes it. Any other mode is shown, kept as the
/// file has it, and sent as before. Choosing another mode starts it empty, and choosing the file's
/// own again brings back what the file has, as Bruno's auth pane does.
/// </summary>
public sealed partial class RequestTabViewModel
{
    private static readonly ApiKeyPlacementOption[] StandardPlacements =
    [
        new("header", "Header"),
        new("queryparams", "Query params"),
    ];

    /// <summary>Set while the tab fills its auth fields itself, so that isn't taken for the user choosing a mode.</summary>
    private bool _loadingAuth;

    /// <summary>The modes this tab can choose: the five INU edits, and the file's own when it's another.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AuthModeOption> AuthModes { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBasicAuth), nameof(ShowsBearerAuth), nameof(ShowsApiKeyAuth), nameof(ShowsInheritedAuth), nameof(ShowsNoAuth), nameof(ShowsKeptAuth), nameof(KeptAuthDescription), nameof(ShowsAuthSecrets))]
    public partial AuthModeOption? SelectedAuthMode { get; set; }

    [ObservableProperty]
    public partial string AuthUsername { get; set; } = "";

    [ObservableProperty]
    public partial string AuthPassword { get; set; } = "";

    [ObservableProperty]
    public partial string AuthToken { get; set; } = "";

    [ObservableProperty]
    public partial string AuthKey { get; set; } = "";

    [ObservableProperty]
    public partial string AuthValue { get; set; } = "";

    /// <summary>Header and query, and what the file says when it's neither (so opening it changes nothing).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ApiKeyPlacementOption> ApiKeyPlacements { get; private set; } = StandardPlacements;

    [ObservableProperty]
    public partial ApiKeyPlacementOption? SelectedApiKeyPlacement { get; set; }

    /// <summary>The password, token, and API key's value are dots until asked for, as Bruno's are.</summary>
    [ObservableProperty]
    public partial bool RevealsAuthSecrets { get; set; }

    /// <summary>What <c>inherit</c> gets here, and from where: "Uses the Bearer token auth set on the folder 'Users'."</summary>
    [ObservableProperty]
    public partial string? InheritedAuth { get; private set; }

    public bool ShowsBasicAuth => SelectedAuthMode?.Mode == "basic";

    public bool ShowsBearerAuth => SelectedAuthMode?.Mode == "bearer";

    public bool ShowsApiKeyAuth => SelectedAuthMode?.Mode == "apikey";

    /// <summary>A mode with a secret field: the password, the token, or the key's value.</summary>
    public bool ShowsAuthSecrets => ShowsBasicAuth || ShowsBearerAuth || ShowsApiKeyAuth;

    public bool ShowsInheritedAuth => SelectedAuthMode?.Mode == "inherit";

    public bool ShowsNoAuth => SelectedAuthMode?.Mode == "none";

    /// <summary>The file's own mode, which INU sends or says it can't, but doesn't edit.</summary>
    public bool ShowsKeptAuth => SelectedAuthMode is { } mode && !CollectionAuthModes.IsEditable(mode.Mode);

    public string? KeptAuthDescription => ShowsKeptAuth
        ? $"{SelectedAuthMode!.Label} is kept as the file has it: INU doesn't edit it yet. Change it in Bruno or in the file, or choose another auth here to replace it."
        : null;

    /// <summary>The file's auth into the tab's list and fields, on opening and after a save.</summary>
    private void ShowFileAuth(CollectionTree collection, CollectionRequest request, bool fields)
    {
        var current = SelectedAuthMode?.Mode;
        List<AuthModeOption> modes = [.. CollectionAuthModes.Editable.Select(m => new AuthModeOption(m, CollectionAuthModes.Label(m)))];
        if (!CollectionAuthModes.IsEditable(request.Auth.Mode))
        {
            modes.Add(new AuthModeOption(request.Auth.Mode, CollectionAuthModes.Label(request.Auth.Mode)));
        }

        _loadingAuth = true;
        try
        {
            if (!modes.SequenceEqual(AuthModes))
            {
                AuthModes = modes;
            }

            if (fields)
            {
                LoadAuthFields(request.Auth);
            }

            SelectedAuthMode = modes.FirstOrDefault(m => m.Mode == (fields ? request.Auth.Mode : current)) ?? modes.First(m => m.Mode == request.Auth.Mode);
        }
        finally
        {
            _loadingAuth = false;
        }

        InheritedAuth = CollectionRequestPreparer.InheritedAuthSummary(collection, request);
    }

    /// <summary>An auth's fields into the boxes, or empty ones for a mode the file doesn't have.</summary>
    private void LoadAuthFields(CollectionAuth auth)
    {
        AuthUsername = auth.Username ?? "";
        AuthPassword = auth.Password ?? "";
        AuthToken = auth.Token ?? "";
        AuthKey = auth.Key ?? "";
        AuthValue = auth.Value ?? "";
        var placement = auth.Mode == "apikey" ? auth.Placement ?? "" : "header";
        ApiKeyPlacements = StandardPlacements.Any(p => p.Placement == placement)
            ? StandardPlacements
            : [.. StandardPlacements, new ApiKeyPlacementOption(placement, placement.Length == 0 ? "Not set: nothing is sent" : $"'{placement}': nothing is sent")];
        SelectedApiKeyPlacement = ApiKeyPlacements.First(p => p.Placement == placement);
    }

    partial void OnSelectedAuthModeChanged(AuthModeOption? oldValue, AuthModeOption? newValue)
    {
        if (_loadingAuth || newValue is null || oldValue is null || FileRequest is not { } request)
        {
            return;
        }

        // As Bruno's updateRequestAuthMode: the file's own mode comes back as the file has it, and
        // any other starts afresh (an API key in a header, as Bruno's pane sets it).
        _loadingAuth = true;
        try
        {
            LoadAuthFields(newValue.Mode == request.Auth.Mode ? request.Auth : new CollectionAuth(newValue.Mode) { Placement = "header" });
        }
        finally
        {
            _loadingAuth = false;
        }
    }

    /// <summary>
    /// The auth the tab holds, as the file would read it back once saved, so what the tab sends and
    /// shows is what <c>inu run</c> sends for the saved file. A mode INU keeps is the file's.
    /// </summary>
    private CollectionAuth AuthShape()
    {
        var request = FileRequest!;
        CollectionAuth auth = SelectedAuthMode?.Mode switch
        {
            null => request.Auth,
            "none" => CollectionAuth.None,
            "inherit" => CollectionAuth.Inherit,
            "basic" => new("basic") { Username = AuthUsername, Password = AuthPassword },
            "bearer" => new("bearer") { Token = AuthToken },
            "apikey" => new("apikey") { Key = AuthKey, Value = AuthValue, Placement = SelectedApiKeyPlacement?.Placement ?? "" },
            _ => request.Auth,
        };
        return CollectionEditor.AuthAsSaved(request, auth);
    }

    private static bool IsAuthProperty(string? name) => name is nameof(SelectedAuthMode) or nameof(AuthUsername) or nameof(AuthPassword)
        or nameof(AuthToken) or nameof(AuthKey) or nameof(AuthValue) or nameof(SelectedApiKeyPlacement);
}
