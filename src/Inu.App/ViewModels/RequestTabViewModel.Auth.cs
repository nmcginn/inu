using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.Http;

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
    [NotifyPropertyChangedFor(nameof(ShowsBasicAuth), nameof(ShowsBearerAuth), nameof(ShowsApiKeyAuth), nameof(ShowsInheritedAuth), nameof(ShowsNoAuth), nameof(ShowsKeptAuth), nameof(KeptAuthDescription), nameof(ShowsAuthSecrets), nameof(ShowsOAuth2Token))]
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
        if (newValue is not null && GivesOAuth2(newValue.Mode) && (oldValue is null || !GivesOAuth2(oldValue.Mode)))
        {
            // Inherit may now get a folder's OAuth 2.0 auth, whose token the tab shows.
            UiWork.Start(RefreshTokenAsync);
        }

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

    /// <summary>The modes that can send with an OAuth 2.0 token: the file's own OAuth 2.0, kept as written, or a folder's, inherited.</summary>
    private static bool GivesOAuth2(string mode) => mode is "oauth2" or "inherit";

    /// <summary>The OAuth 2.0 grant the request was last prepared with, filled in: what Get access token asks with, and the token's key.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsOAuth2Token))]
    public partial OAuth2ClientCredentials? TokenAuth { get; private set; }

    /// <summary>
    /// The request sends with an OAuth 2.0 token INU gets (decision 133), its own or inherited: the
    /// tab shows the token INU keeps for it and can get a new one or forget it (decision 136).
    /// </summary>
    public bool ShowsOAuth2Token => TokenAuth is not null && SelectedAuthMode is { } mode && GivesOAuth2(mode.Mode);

    /// <summary>Whether a token is kept and when it expires, never its value.</summary>
    [ObservableProperty]
    public partial string? TokenStatus { get; private set; }

    /// <summary>What Get access token or Forget token said: why it failed, or a warning that didn't stop it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTokenMessage))]
    public partial string? TokenMessage { get; private set; }

    public bool HasTokenMessage => TokenMessage is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForgetTokenCommand))]
    public partial bool HasKeptToken { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotGettingToken))]
    [NotifyCanExecuteChangedFor(nameof(ForgetTokenCommand))]
    public partial bool IsGettingToken { get; private set; }

    public bool IsNotGettingToken => !IsGettingToken;

    /// <summary>Counts reads of the cache, so a slow one never shows over a later one.</summary>
    private int _tokenReads;

    partial void OnIsSelectedChanged(bool value)
    {
        // inu run, or another tab, may have got or forgotten the token meanwhile.
        if (value && TokenAuth is not null)
        {
            UiWork.Start(() => ShowTokenAsync(TokenAuth));
        }

        // Another tab may have fetched the schema this one uses meanwhile.
        if (value)
        {
            FollowSchema(again: true);
        }
    }

    /// <summary>Prepares the request as the tab edits it, off the UI thread, and shows the token kept for its OAuth 2.0 auth, if it has one.</summary>
    internal async Task RefreshTokenAsync()
    {
        var (auth, _, _) = await PrepareTokenAuthAsync(CancellationToken.None).ConfigureAwait(true);
        await ShowTokenAsync(auth).ConfigureAwait(true);
    }

    /// <summary>Reads what the cache keeps for <paramref name="auth"/>, off the UI thread, into <see cref="TokenStatus"/>.</summary>
    internal async Task ShowTokenAsync(OAuth2ClientCredentials? auth)
    {
        var read = ++_tokenReads;
        TokenAuth = auth;
        if (auth is null)
        {
            TokenStatus = null;
            HasKeptToken = false;
            return;
        }

        var cache = _host.TokenCache;
        var kept = await Task.Run(() => cache.GetAsync(auth.Key, CancellationToken.None), CancellationToken.None).ConfigureAwait(true);
        if (read != _tokenReads)
        {
            return;
        }

        HasKeptToken = kept.Token is not null;
        TokenStatus = ReferenceEquals(cache, OAuth2TokenCaches.None)
            ? "INU has no history directory to keep tokens in, so each send asks for one."
            : kept.Error is { } error
                ? Sentence(error)
                : OAuth2Tokens.Describe(kept.Token, auth, _host.Time.GetUtcNow(), _host.Time.LocalTimeZone);
    }

    /// <summary>
    /// Bruno's Get Access Token (decision 136): a new token asked for with the client's credentials,
    /// whatever INU keeps and whatever <c>autoFetchToken</c> says, through the request's proxy,
    /// <c>-k</c>, and timeout, off the UI thread, and kept for the sends that follow. Cancellable.
    /// </summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task GetTokenAsync(CancellationToken cancellationToken)
    {
        if (IsGettingToken)
        {
            return;
        }

        IsGettingToken = true;
        TokenMessage = null;
        try
        {
            var (auth, options, error) = await PrepareTokenAuthAsync(cancellationToken).ConfigureAwait(true);
            if (auth is null || options is null)
            {
                TokenMessage = error;
                await ShowTokenAsync(auth).ConfigureAwait(true);
                return;
            }

            using var token = await Task.Run(
                () => OAuth2Tokens.FetchAsync(auth, _host.Engine, options, _host.TokenCache, _host.Time, cancellationToken),
                CancellationToken.None).ConfigureAwait(true);
            var said = token.Warnings.Select(Sentence).ToList();
            if (token.Error is { } failed)
            {
                said.Insert(0, failed);
            }

            TokenMessage = said.Count == 0 ? null : string.Join("\n", said);
            await ShowTokenAsync(auth).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled while preparing: nothing was asked for.
        }
        finally
        {
            IsGettingToken = false;
        }
    }

    /// <summary>Drops the token INU keeps for this auth, so the next send asks for one (or, with <c>autoFetchToken</c> off, goes without).</summary>
    [RelayCommand(CanExecute = nameof(CanForgetToken))]
    private async Task ForgetTokenAsync()
    {
        if (TokenAuth is not { } auth)
        {
            return;
        }

        var cache = _host.TokenCache;
        var error = await Task.Run(() => cache.ForgetAsync(auth.Key, CancellationToken.None), CancellationToken.None).ConfigureAwait(true);
        TokenMessage = error is null ? null : Sentence(error);
        await ShowTokenAsync(auth).ConfigureAwait(true);
    }

    private bool CanForgetToken() => HasKeptToken && !IsGettingToken;

    /// <summary>
    /// The request as the tab edits it, prepared off the UI thread as a send prepares it, for its
    /// OAuth 2.0 grant and the options a token request goes with (the request's proxy, <c>-k</c>, and
    /// timeout). The grant is <c>null</c> when the request's auth gets no token, with why when it was asked for.
    /// </summary>
    private async Task<(OAuth2ClientCredentials? Auth, SendOptions? Options, string? Error)> PrepareTokenAuthAsync(CancellationToken cancellationToken)
    {
        if (_collection is not { } collection || FileRequest is not { } request)
        {
            return (null, null, null);
        }

        if (!TryBuildContent(out var content, out var error))
        {
            return (TokenAuth, null, error);
        }

        var result = await _host.PrepareAsync(collection, request.WithContent(content), cancellationToken).ConfigureAwait(true);
        if (result.Request is not { } prepared)
        {
            return (null, null, result.Error);
        }

        if (prepared.OAuth2 is not { } auth)
        {
            return (null, null, "This request's auth gets no OAuth 2.0 token: its notes say why.");
        }

        return (auth, prepared.Options with { AllowInvalidCertificates = AllowInvalidCertificates, Proxy = _host.Proxy }, null);
    }

    /// <summary>Core's messages start in lower case, to follow "inu: warning: "; the window shows them as sentences.</summary>
    private static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
