using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Auth;
using Inu.Core.Bodies;
using Inu.Core.Collections;
using Inu.Core.Curl;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>What a request tab needs from the window: the engine, the clock, and somewhere to save.</summary>
public interface ISendHost
{
    RequestEngine Engine { get; }

    TimeProvider Time { get; }

    /// <summary>
    /// The proxy each send uses, resolved now from the proxy setting and the environment as the
    /// CLI resolves <c>-x</c> and the environment (decision 63); <c>null</c> to connect directly.
    /// A tab opened from history uses this too, never the proxy its entry recorded.
    /// </summary>
    ProxySettings? Proxy { get; }

    /// <summary>Saves a finished send to history. Runs off the UI thread; <c>null</c> when history is off.</summary>
    Task<HistorySaveResult?> SaveAsync(HistoryRecord record);

    /// <summary>Asks where to save a response body; <c>null</c> where there is nobody to ask.</summary>
    ISaveFilePicker? SaveFiles { get; }

    /// <summary>Offers to save the tab's last send into a collection ("Save to collection", decision 94).</summary>
    Task SaveToCollectionAsync(RequestTabViewModel tab);

    /// <summary>
    /// The tab's request changed on disk and the user chose to reload it (decision 96): the tab is
    /// opened again from the file, its edits dropped, its response kept.
    /// </summary>
    Task ReloadFromFileAsync(RequestTabViewModel tab);

    /// <summary>Where collection files are read, for preparing a collection tab's request as it sends.</summary>
    IFileSystem CollectionFiles { get; }

    /// <summary>The OAuth 2.0 tokens INU keeps, in its database, shared with <c>inu run</c> (decision 133).</summary>
    IOAuth2TokenCache TokenCache { get; }

    /// <summary>The GraphQL schemas fetched while INU runs, by endpoint and environment, shared by every tab (decision 137).</summary>
    GraphQLSchemaCache Schemas { get; }

    /// <summary>Opens a web link clicked in a schema's description (M32); <c>null</c> where there is no browser.</summary>
    IWebBrowser? WebBrowser { get; }

    /// <summary>
    /// <paramref name="request"/> prepared to send, off the UI thread, with its collection's chosen
    /// environment, INU's global variables and secrets' values, and the environment INU runs in
    /// for <c>{{process.env.NAME}}</c> (decision 127): what <c>inu run</c> sends for the same file
    /// and environment.
    /// </summary>
    Task<PrepareResult> PrepareAsync(CollectionTree collection, CollectionRequest request, CancellationToken cancellationToken);

    /// <summary>The collection's environments, listed off the UI thread, and the one chosen for it.</summary>
    Task<(IReadOnlyList<string> Names, string? Chosen)> EnvironmentsAsync(CollectionTree collection);

    /// <summary>A collection tab chose <paramref name="environment"/> (<c>null</c> for none) for its collection: every tab of it follows.</summary>
    void ChooseEnvironment(RequestTabViewModel tab, string? environment);

    /// <summary>Opens the Variables panel, with the secrets of the environment chosen for <paramref name="tab"/>'s collection when it has one.</summary>
    void OpenVariables(RequestTabViewModel? tab);

    /// <summary>
    /// Saves a collection tab's edits into its request's file (decision 105), reads the collection
    /// again, and brings the tab up to date with what was written. Returns why it wasn't saved, or <c>null</c>.
    /// </summary>
    Task<string?> SaveRequestFileAsync(RequestTabViewModel tab, CollectionRequestContent content);
}

/// <summary>A collection request as its file has it now, read and prepared, for a tab to reload from or take in.</summary>
public sealed record FileReload(CollectionTree Collection, CollectionRequest Request, PreparedRequest Prepared);

/// <summary>
/// A body the editor can't hold without changing it: bytes that aren't UTF-8 text, a body too large
/// to edit, or one history only kept part of. It is sent exactly as kept, or not at all.
/// </summary>
/// <param name="Bytes">What will be sent.</param>
/// <param name="CanSend">False when history cut the body or lost its file, so sending would send something else.</param>
/// <param name="Description">Shown in place of the editor, saying what the body is and why it isn't editable.</param>
/// <param name="CanFormat">It looks like JSON, so pretty-printing it may make it short enough to edit.</param>
public sealed record KeptBody(ReadOnlyMemory<byte> Bytes, bool CanSend, string Description, bool CanFormat = false);

/// <summary>
/// One request tab: the editor (method, URL, headers, body, options), sending and cancelling, and the
/// response pane. A tab opened from history starts as exactly the request that was sent, so sending
/// it unchanged sends the same bytes (M4's acceptance).
/// </summary>
public sealed partial class RequestTabViewModel : ObservableObject
{
    /// <summary>Above this a body from history isn't opened for editing, and is kept and sent as it was.</summary>
    public const int EditableBodyLimitBytes = ResponseViewModel.PreviewLimitBytes;

    /// <summary>
    /// The longest line the body editor takes (decision 68). Longer than the response pane's cut,
    /// because one edited line is a fraction of a screen, and a JSON body often carries a token of a
    /// thousand characters or more on one line.
    /// </summary>
    public const int EditableLineLimitChars = 4_000;

    private readonly ISendHost _host;
    private readonly SendOptions _baseOptions;
    private bool _tooLargeToEdit;

    /// <summary>Counts sends, so a slow history save never names an entry for a later send's response.</summary>
    private int _sends;

    public RequestTabViewModel(ISendHost host)
        : this(host, "GET", "", NewRequestHeaders(), new TextDocument(), kept: null, SendOptions.Default)
    {
    }

    private RequestTabViewModel(
        ISendHost host,
        string method,
        string url,
        IEnumerable<HeaderRowViewModel> headers,
        TextDocument body,
        KeptBody? kept,
        SendOptions options,
        TextDocument? graphQLQuery = null,
        TextDocument? graphQLVariables = null,
        bool graphQL = false,
        bool graphQLFromBody = false)
    {
        _host = host;
        Docs = new GraphQLDocsViewModel(host.WebBrowser);
        GraphQLQuery = graphQLQuery ?? new TextDocument();
        GraphQLVariables = graphQLVariables ?? new TextDocument();
        _baseOptions = options;
        // The rows and body first: setting the URL and kept body updates the auto rows.
        Headers = new ObservableCollection<HeaderRowViewModel>(headers);
        Body = body;
        Method = method;
        Url = url;
        KeptBody = kept;
        FollowRedirects = options.FollowRedirects;
        AllowInvalidCertificates = options.AllowInvalidCertificates;
        TimeoutSeconds = options.TimeoutMs is { } ms ? ms / 1000m : null;
        // A keyboard paste is checked before it reaches the editor (KeepIfTooLargeToEdit). Anything
        // else that inserts that much (a drop, or code) moves to a kept body before the editor's next
        // layout pass. Changed says what was inserted; TextChanged comes after it, once the
        // document is consistent and may be changed again.
        Body.Changed += (_, e) => _tooLargeToEdit |= KeptBody is null && e.InsertionLength > 1 && IsTooLargeToEdit(e.Offset, e.InsertionLength);
        Body.TextChanged += (_, _) =>
        {
            if (_tooLargeToEdit)
            {
                // Once whatever made the change has finished with the document (AvaloniaEdit selects
                // dropped text after inserting it), and before the next layout pass.
                _tooLargeToEdit = false;
                Dispatcher.UIThread.Post(KeepPastedBody, DispatcherPriority.Send);
                return;
            }

            UpdateAutoHeaders();
            UpdateBodyHighlighting();
        };
        Headers.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<HeaderRowViewModel>() ?? [])
            {
                row.PropertyChanged += (_, _) => UpdateBodyHighlighting();
            }

            UpdateAutoHeaders();
            UpdateBodyHighlighting();
        };
        foreach (var row in Headers)
        {
            row.PropertyChanged += (_, _) => UpdateBodyHighlighting();
        }

        UpdateAutoHeaders();
        UpdateBodyHighlighting();
        if (graphQLFromBody)
        {
            // The editors hold the text body's query and variables: until they're edited, that body is what's sent.
            _agreesWithText = (GraphQLQuery.Version, GraphQLVariables.Version);
        }

        StartBodyKind(graphQL);
    }

    /// <summary>Methods offered in the drop-down. Any other token can be typed.</summary>
    public static IReadOnlyList<string> CommonMethods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string Method { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string Url { get; set; }

    public ObservableCollection<HeaderRowViewModel> Headers { get; }

    /// <summary>The body as text, sent as UTF-8 exactly as written, whatever the method (PLAN §4.2).</summary>
    public TextDocument Body { get; }

    /// <summary>Set when the body is bytes the editor can't hold; then it, not <see cref="Body"/>, is sent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeptBody), nameof(HasEditableBody), nameof(CanFormatKeptBody))]
    public partial KeptBody? KeptBody { get; set; }

    public bool HasKeptBody => KeptBody is not null;

    public bool CanFormatKeptBody => KeptBody is { CanFormat: true };

    /// <summary>Why pretty-printing a kept body didn't make it editable.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeptBodyMessage))]
    public partial string? KeptBodyMessage { get; private set; }

    public bool HasKeptBodyMessage => KeptBodyMessage is not null;

    public bool HasEditableBody => KeptBody is null;

    [ObservableProperty]
    public partial bool FollowRedirects { get; set; }

    /// <summary>curl's <c>-k</c>. The view shows a warning for as long as it's on (PLAN §4.2).</summary>
    [ObservableProperty]
    public partial bool AllowInvalidCertificates { get; set; }

    /// <summary>The whole send, redirects included; empty for no limit.</summary>
    [ObservableProperty]
    public partial decimal? TimeoutSeconds { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(ShowResponse), nameof(ShowPrompt))]
    [NotifyCanExecuteChangedFor(nameof(SaveToCollectionCommand), nameof(ReloadFromFileCommand))]
    public partial bool IsSending { get; set; }

    public bool IsIdle => !IsSending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResponse), nameof(ShowResponse), nameof(ShowPrompt))]
    public partial ResponseViewModel? Response { get; set; }

    public bool HasResponse => Response is not null;

    /// <summary>The last response, hidden while a new send is on its way so the two can't be confused.</summary>
    public bool ShowResponse => HasResponse && !IsSending;

    public bool ShowPrompt => !HasResponse && !IsSending;

    /// <summary>
    /// Colour the body editor as JSON, when a Content-Type row says JSON or the body starts like
    /// JSON. Colouring is per visible line (decision 68), so it costs the same for any size of body.
    /// </summary>
    [ObservableProperty]
    public partial bool HighlightJson { get; private set; }

    /// <summary>Why the request wasn't sent, before it reached the engine.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRequestError))]
    public partial string? RequestError { get; set; }

    public bool HasRequestError => RequestError is not null;

    /// <summary>A failed history save: the response is still shown, as the CLI still prints (PLAN §4.4).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistoryWarning))]
    public partial string? HistoryWarning { get; set; }

    public bool HasHistoryWarning => HistoryWarning is not null;

    /// <summary>The tab on screen. Set by the window when the selection changes.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>The history entry this tab was opened from, if any.</summary>
    public string? HistoryId { get; private init; }

    /// <summary>
    /// The history entry behind the response shown: the one the tab was opened from, then each send
    /// once history has saved it. <c>null</c> while sending, and when history didn't save the send.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveToCollectionCommand))]
    [NotifyPropertyChangedFor(nameof(SaveToCollectionHint))]
    public partial string? EntryId { get; private set; }

    /// <summary>
    /// A tab that isn't a collection's request can save its last send into one. A collection request's
    /// own tab saves back to its file instead, which M9's editing will add.
    /// </summary>
    public bool CanSaveToCollection => CollectionPath is null && EntryId is not null && !IsSending;

    public bool OffersSaveToCollection => CollectionPath is null;

    public string SaveToCollectionHint => EntryId is null
        ? "Send the request first: what's saved into a collection is a request as it was sent, from history."
        : "Save this request, as it was last sent, into an open collection (Ctrl+S, or Cmd+S on macOS)";

    /// <summary>The collection request file this tab was opened from, if any; it follows a rename or move.</summary>
    [ObservableProperty]
    public partial string? CollectionPath { get; private set; }

    /// <summary>The collection request's name, which titles the tab.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? RequestName { get; private set; }

    /// <summary>Where a collection request came from: "Orders API › Users › create-user.yml".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    public partial string? Source { get; private set; }

    public bool HasSource => Source is not null;

    /// <summary>
    /// What Bruno would do with a collection request that INU won't (decision 83), one line each,
    /// so a difference is never silent.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    public partial string? Notes { get; private set; }

    public bool HasNotes => Notes is not null;

    /// <summary>
    /// The file's request this tab is up to date with: the one it opened from, or a newer one its
    /// edits were kept over (decision 96). A change on disk is compared with this.
    /// </summary>
    internal PreparedRequest? OpenedFrom { get; private set; }

    /// <summary>The request as the file has it now, offered while the tab's edits stand in the way of reloading it.</summary>
    internal FileReload? PendingReload { get; private set; }

    /// <summary>What changed on disk since this collection tab opened, and what INU did about it (decision 96).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileChange), nameof(OffersReload), nameof(DismissLabel))]
    [NotifyCanExecuteChangedFor(nameof(ReloadFromFileCommand))]
    public partial string? FileChange { get; private set; }

    public bool HasFileChange => FileChange is not null;

    /// <summary>The file has a request to reload: the tab's edits, or a send, kept it from reloading on its own.</summary>
    public bool OffersReload => PendingReload is not null;

    public string DismissLabel => PendingReload is null ? "Dismiss" : "Keep my edits";

    private bool _detachingResponse;

    public string Title
    {
        get
        {
            if (RequestName is { Length: > 0 } name)
            {
                return name.Length > 40 ? name[..39] + "…" : name;
            }

            if (string.IsNullOrWhiteSpace(Url))
            {
                return SendsGraphQL ? "New GraphQL request" : "New request";
            }

            var shown = Url.Contains("://", StringComparison.Ordinal) ? Url[(Url.IndexOf("://", StringComparison.Ordinal) + 3)..] : Url;
            return $"{Method} {(shown.Length > 32 ? shown[..31] + "…" : shown)}";
        }
    }

    /// <summary>
    /// A tab holding exactly the request <paramref name="entry"/> sent, as the user specified it,
    /// with its options, and the response it got, for the caller to show once the tab is on screen.
    /// A body that is a GraphQL request body opens in the query editor (M31), whatever sent it, and
    /// is sent byte for byte as it was until the query or variables are edited. Decoding both
    /// bodies, and telling GraphQL from anything else, happens off the UI thread.
    /// </summary>
    public static async Task<(RequestTabViewModel Tab, ResponseViewModel Response)> FromHistoryAsync(ISendHost host, HistoryEntry entry, TimeZoneInfo localZone)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);
        var request = entry.Request;
        var (document, kept, graphQL) = await Task.Run(() =>
        {
            var (text, keptBody, content) = BodyFromHistory(request.Body);
            var built = new TextDocument(text ?? "");
            built.SetOwnerThread(null);
            return (built, keptBody, GraphQLFromHistory(request.Body, content));
        }).ConfigureAwait(true);
        document.SetOwnerThread(Thread.CurrentThread);
        graphQL?.Query?.SetOwnerThread(Thread.CurrentThread);
        graphQL?.Variables?.SetOwnerThread(Thread.CurrentThread);

        var opensAsGraphQL = graphQL?.Query is not null;
        var tab = new RequestTabViewModel(
            host, request.Method, request.Url, RowsFromHistory(request), document, kept, entry.Options,
            graphQL?.Query, graphQL?.Variables, graphQL: opensAsGraphQL, graphQLFromBody: opensAsGraphQL)
        {
            HistoryId = entry.Id,
            EntryId = entry.Id,
        };
        tab.BodySwitchNote = graphQL?.Note;

        var when = TimeZoneInfo.ConvertTime(entry.StartedAt, localZone);
        var source = entry.Source == HistorySource.Cli ? "the CLI" : "INU";
        var origin = $"History entry {entry.Id}, sent from {source} on {when.ToString("MMM d 'at' HH:mm:ss", CultureInfo.CurrentCulture)}.";
        // The response owns the entry from here, and closes the body files it holds when it goes.
        var response = await ResponseViewModel.CreateAsync(ResponseSnapshot.From(entry, origin), CancellationToken.None, host.SaveFiles, owner: entry).ConfigureAwait(true);
        return (tab, response);
    }

    /// <summary>
    /// A tab holding exactly the request a pasted curl command describes (decision 138): what
    /// <c>inu send</c> would send for the same arguments, its options included, ready to send or
    /// edit. Its notes say whatever about the command the tab doesn't do as a terminal would.
    /// Decoding the body happens off the UI thread.
    /// </summary>
    public static async Task<RequestTabViewModel> FromCurlAsync(ISendHost host, PastedCurl pasted)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(pasted);
        var built = pasted.Built ?? throw new ArgumentException("Only a command that was read opens in a tab.", nameof(pasted));
        var request = built.Request;
        var (document, kept) = await Task.Run(() =>
        {
            var (text, keptBody) = BodyForEditor(request.Body, "pasted");
            var editable = new TextDocument(text ?? "");
            editable.SetOwnerThread(null);
            return (editable, keptBody);
        }).ConfigureAwait(true);
        document.SetOwnerThread(Thread.CurrentThread);

        var shell = pasted.Dialect switch
        {
            ShellDialect.PowerShell => "PowerShell",
            ShellDialect.Cmd => "Command Prompt",
            _ => "bash or zsh",
        };
        return new RequestTabViewModel(host, request.Method, request.Url, RowsFor(request.Url, request.Headers, request.Body.Length), document, kept, built.Options)
        {
            Source = $"A pasted curl command, read as {shell} reads it.",
            Notes = pasted.Notes.Count == 0 ? null : string.Join("\n", pasted.Notes),
        };
    }

    /// <summary>
    /// Whether this collection tab differs from what its file holds (decision 105), or sends with
    /// invalid certificates accepted, which the file can't hold. A tab that isn't a collection's has
    /// no file to compare with, and counts as edited.
    /// </summary>
    internal bool HasEdits => !IsCollectionRequest || AllowInvalidCertificates || HasContentEdits();

    /// <summary>
    /// Says what changed on disk. With <paramref name="pending"/>, offers to reload the tab from it,
    /// or keep the tab as it is; without, the file can't be reloaded from (gone, or unreadable), or
    /// it already was, and the notice can be dismissed.
    /// </summary>
    internal void ShowFileChange(string? message, FileReload? pending)
    {
        PendingReload = pending;
        OnPropertyChanged(nameof(OffersReload));
        OnPropertyChanged(nameof(DismissLabel));
        FileChange = message;
        ReloadFromFileCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Hands this tab's response to <paramref name="from"/>'s replacement, without closing what it holds.</summary>
    internal void TakeResponse(RequestTabViewModel from)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (from.Response is not { } response)
        {
            return;
        }

        from._detachingResponse = true;
        try
        {
            from.Response = null;
        }
        finally
        {
            from._detachingResponse = false;
        }

        Response = response;
    }

    private bool CanReloadFromFile => PendingReload is not null && !IsSending;

    /// <summary>Reload from file: the tab's edits go, and the request is opened again as the file has it now.</summary>
    [RelayCommand(CanExecute = nameof(CanReloadFromFile))]
    private Task ReloadFromFileAsync() => _host.ReloadFromFileAsync(this);

    /// <summary>
    /// Keep my edits, or Dismiss: the notice goes. Edits kept over a newer file are compared with
    /// that file from now on, so the same change isn't offered again, and the next one is.
    /// </summary>
    [RelayCommand]
    private void DismissFileChange()
    {
        if (PendingReload is { } newer)
        {
            TakeFile(newer.Collection, newer.Request, newer.Prepared);
        }

        ShowFileChange(null, pending: null);
    }

    /// <summary>Asks the window to save the last send into a collection.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveToCollection))]
    private Task SaveToCollectionAsync() => _host.SaveToCollectionAsync(this);

    [RelayCommand]
    private void AddHeader() => Headers.Add(new HeaderRowViewModel("", ""));

    [RelayCommand]
    private void RemoveHeader(HeaderRowViewModel row) => Headers.Remove(row);

    /// <summary>Drops a kept body for an empty editable one.</summary>
    [RelayCommand]
    private void ReplaceKeptBody()
    {
        KeptBody = null;
        Body.Text = "";
        UpdateAutoHeaders();
    }

    /// <summary>
    /// Pretty-prints a kept JSON body (off the UI thread) and opens it for editing, when that makes
    /// it short enough to edit. This changes the body that will be sent, which is why it's a button.
    /// </summary>
    [RelayCommand]
    private async Task FormatKeptBodyAsync()
    {
        if (KeptBody is not { CanFormat: true } kept)
        {
            return;
        }

        var (document, problem) = await Task.Run(() =>
        {
            if (!JsonFormatter.TryFormat(kept.Bytes.Span, colors: null, out var formatted))
            {
                return ((TextDocument?)null, "It isn't valid JSON, so it can't be pretty-printed. It will still be sent exactly as it is.");
            }

            var text = Encoding.UTF8.GetString(formatted.WrittenSpan);
            if (formatted.WrittenCount > EditableBodyLimitBytes || BodyPresenter.HasLineLongerThan(text, EditableLineLimitChars))
            {
                return (null, $"Even pretty-printed it's too large to edit here ({ByteSize.Format(formatted.WrittenCount)}). It will still be sent exactly as it is.");
            }

            var built = new TextDocument(text);
            built.SetOwnerThread(null);
            return (built, (string?)null);
        }).ConfigureAwait(true);

        if (document is null || !ReferenceEquals(KeptBody, kept))
        {
            KeptBodyMessage = problem;
            return;
        }

        document.SetOwnerThread(Thread.CurrentThread);
        KeptBodyMessage = null;
        KeptBody = null;
        // One replace of the whole text, as one undo step.
        Body.Text = document.Text;
        Body.UndoStack.ClearAll();
    }

    /// <summary>
    /// Sends the request on a background thread and shows what came back, then saves it to history.
    /// Cancelling (the generated <c>SendCancelCommand</c>) returns within the engine's 100 ms.
    /// </summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SendAsync(CancellationToken cancellationToken)
    {
        if (IsSending)
        {
            return;
        }

        var (request, options, error, oauth) = await BuildForSendAsync(cancellationToken).ConfigureAwait(true);
        if (request is null || options is null)
        {
            RequestError = error;
            return;
        }

        RequestError = null;
        HistoryWarning = null;
        EntryId = null;
        var send = ++_sends;
        IsSending = true;
        try
        {
            if (oauth is not null)
            {
                request = await WithTokenAsync(oauth, options, cancellationToken).ConfigureAwait(true);
                if (request is null)
                {
                    return;
                }
            }

            var startedAt = _host.Time.GetUtcNow();
            // Task.Run so nothing the engine does before its first await (resolving, connecting)
            // can run on the UI thread.
            var result = await Task.Run(() => _host.Engine.SendAsync(request, options, cancellationToken), CancellationToken.None).ConfigureAwait(true);
            // Pretty or raw, as the last response in this tab was shown; always a preview to start.
            var view = BodyViewOptions.Default with { Format = Response?.Options.Format ?? true };
            // The response owns the result, and with it any temporary file its body is in (decision 69).
            var response = await ResponseViewModel.CreateAsync(ResponseSnapshot.From(result, options.Proxy), CancellationToken.None, _host.SaveFiles, view, owner: result).ConfigureAwait(true);
            Response = response;
            IsSending = false;

            // After the response is on screen, so saving never delays it (as in the CLI, decision 52).
            var record = new HistoryRecord
            {
                Request = request,
                Options = options,
                Result = result,
                StartedAt = startedAt,
                Source = HistorySource.Gui,
            };
            var saving = Task.Run(() => _host.SaveAsync(record), CancellationToken.None);
            // Sending again or closing the tab mustn't remove the body's file while history copies it.
            response.KeepOwnerUntil(saving);
            var saved = await saving.ConfigureAwait(true);
            if (saved is { Saved: true, Id: { } id } && send == _sends)
            {
                EntryId = id;
            }

            if (saved is { Saved: false, Error: { } saveError })
            {
                HistoryWarning = $"Not saved to history: {saveError} The response above is unaffected.";
            }
        }
        finally
        {
            IsSending = false;
        }
    }

    /// <summary>
    /// The collection request with its OAuth 2.0 token (decision 133), got off the UI thread as
    /// <c>inu run</c> gets it: kept, refreshed, or asked for through the same proxy and <c>-k</c>.
    /// <c>null</c> when it can't be had, with why in <see cref="RequestError"/>, or when cancelled.
    /// What doesn't stop the send joins the tab's notes.
    /// </summary>
    private async Task<RequestSpec?> WithTokenAsync(PreparedRequest prepared, SendOptions options, CancellationToken cancellationToken)
    {
        var oauth = prepared.OAuth2!;
        using var token = await Task.Run(
            () => OAuth2Tokens.GetAsync(oauth, _host.Engine, options, _host.TokenCache, _host.Time, cancellationToken),
            CancellationToken.None).ConfigureAwait(true);
        if (token.Warnings.Count > 0)
        {
            var warnings = token.Warnings.Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
            Notes = string.Join("\n", Notes is null ? warnings : warnings.Prepend(Notes));
        }

        // What's kept may have changed: a token got, refreshed, or kept for the first time.
        UiWork.Start(() => ShowTokenAsync(oauth));
        if (token.Cancelled)
        {
            return null;
        }

        if (token.Error is { } error)
        {
            RequestError = error;
            return null;
        }

        return prepared.WithOAuth2Token(token.Token).ToRequestSpec();
    }

    /// <summary>
    /// What a send sends: the editor's request as it stands, or, for a collection tab, the request
    /// as edited, prepared as INU sends a collection request (decision 83), with the OAuth 2.0
    /// grant whose token it still needs. Preparing may read a file body, so it runs off the UI thread.
    /// </summary>
    private async Task<(RequestSpec? Request, SendOptions? Options, string? Error, PreparedRequest? NeedsToken)> BuildForSendAsync(CancellationToken cancellationToken)
    {
        if (FileRequest is null || _collection is null)
        {
            return TryBuild(out var built, out var builtOptions, out var buildError) ? (built, builtOptions, null, null) : (null, null, buildError, null);
        }

        if (!TryBuildContent(out var content, out var error))
        {
            return (null, null, error, null);
        }

        PrepareResult result;
        try
        {
            result = await _host.PrepareAsync(_collection, FileRequest.WithContent(content), cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (null, null, null, null);
        }

        if (result.Request is not { } prepared)
        {
            return (null, null, result.Error, null);
        }

        // The notes follow the edits: a {{variable}} typed in, or taken out, says so. So do the
        // marks, should an environment file have changed since the tab last prepared.
        Notes = prepared.Notes.Count == 0 ? null : string.Join("\n", prepared.Notes);
        VariableMarks = prepared.UndefinedReferences;
        if (prepared.BodyProblem is { } problem)
        {
            return (null, null, problem, null);
        }

        return (prepared.ToRequestSpec(), prepared.Options with { AllowInvalidCertificates = AllowInvalidCertificates, Proxy = _host.Proxy }, null, prepared.OAuth2 is null ? null : prepared);
    }

    /// <summary>The request exactly as the editor describes it, or why it can't be sent.</summary>
    internal bool TryBuild(out RequestSpec request, out SendOptions options, out string? error) => TryBuild(out request, out options, out error, bodyInstead: null);

    /// <summary>
    /// The request as the editor describes it with another body, which its Content-Length row
    /// follows: what a plain tab's Fetch schema starts from, whatever the tab's own body is.
    /// </summary>
    private bool TryBuildHeadersOnly(out RequestSpec request, out SendOptions options, out string? error) =>
        TryBuild(out request, out options, out error, GraphQLIntrospection.Body);

    private bool TryBuild(out RequestSpec request, out SendOptions options, out string? error, ReadOnlyMemory<byte>? bodyInstead)
    {
        request = null!;
        options = null!;
        if (string.IsNullOrWhiteSpace(Url))
        {
            error = "Type a URL to send the request to.";
            return false;
        }

        ReadOnlyMemory<byte> body;
        if (bodyInstead is { } instead)
        {
            body = instead;
        }
        else if (SendsGraphQL)
        {
            if (!TryBuildGraphQLBody(out body, out error))
            {
                return false;
            }
        }
        else if (KeptBody is { } kept)
        {
            if (!kept.CanSend)
            {
                error = "This body can't be sent as it was, because history didn't keep all of it. Replace the body to send the request.";
                return false;
            }

            body = kept.Bytes;
        }
        else
        {
            body = Encoding.UTF8.GetBytes(Body.Text);
        }

        var headers = new List<HttpHeader>();
        var defaults = new HashSet<string>(_baseOptions.DefaultHeaderNames, StringComparer.OrdinalIgnoreCase);
        foreach (var row in Headers)
        {
            if (!row.IsEnabled || (row.Name.Length == 0 && row.Value.Length == 0))
            {
                continue;
            }

            if (row.Name.Trim().Length == 0)
            {
                error = $"A header has the value '{row.Value}' but no name. Give it a name, or remove the row.";
                return false;
            }

            if (row.Auto == HeaderAuto.ContentLength && body.IsEmpty)
            {
                continue;
            }

            if (row.IsAuto)
            {
                defaults.Add(row.Name);
            }

            // The row shows the body's length as it last worked it out; the send uses the body's own.
            headers.Add(row.Auto == HeaderAuto.ContentLength
                ? row.ToHeader() with { Value = body.Length.ToString(CultureInfo.InvariantCulture) }
                : row.ToHeader());
        }

        int? timeoutMs = null;
        if (TimeoutSeconds is { } seconds)
        {
            if (seconds <= 0 || seconds > int.MaxValue / 1000)
            {
                error = "The timeout has to be a positive number of seconds, or empty for none.";
                return false;
            }

            timeoutMs = (int)Math.Ceiling(seconds * 1000);
        }

        request = new RequestSpec(Method, Url, headers, body);
        options = _baseOptions with
        {
            FollowRedirects = FollowRedirects,
            AllowInvalidCertificates = AllowInvalidCertificates,
            TimeoutMs = timeoutMs,
            DefaultHeaderNames = defaults,
            Proxy = _host.Proxy,
        };
        error = null;
        return true;
    }

    partial void OnUrlChanged(string value)
    {
        UpdateAutoHeaders();
        if (!IsCollectionRequest)
        {
            FollowSchema();
        }
    }

    partial void OnResponseChanged(ResponseViewModel? oldValue, ResponseViewModel? newValue)
    {
        if (!_detachingResponse)
        {
            oldValue?.Release();
        }
    }

    /// <summary>The tab is closing: nothing it shows needs to finish loading.</summary>
    internal void Release() => Response?.Release();

    partial void OnKeptBodyChanged(KeptBody? value) => UpdateAutoHeaders();

    private void UpdateAutoHeaders()
    {
        Dispatcher.UIThread.VerifyAccess();
        string? authority = RequestUrl.TryParse(Url ?? "", out var parsed, out _) ? parsed.Authority : null;
        long? length = null;
        foreach (var row in Headers)
        {
            switch (row.Auto)
            {
                case HeaderAuto.Host:
                    row.SetAutoValue(authority ?? "");
                    break;
                case HeaderAuto.ContentLength:
                    if (SendsGraphQL)
                    {
                        // Unknown until worked out, or while the variables aren't JSON: the send says why.
                        row.SetAutoValue(_graphQLBodySizeBytes is { } size ? size.ToString(CultureInfo.InvariantCulture) : "");
                        break;
                    }

                    length ??= KeptBody is { } kept ? kept.Bytes.Length : Encoding.UTF8.GetByteCount(Body.Text);
                    row.SetAutoValue(length == 0 ? "" : length.Value.ToString(CultureInfo.InvariantCulture));
                    break;
            }
        }
    }

    private void UpdateBodyHighlighting()
    {
        HighlightJson = Body.TextLength > 0 && (SelectedBodyKind?.Kind == CollectionBodyKind.Json || DeclaresJson() || StartsLikeJson());

        bool DeclaresJson() => Headers.Any(h => h.IsEnabled && h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && MediaTypes.IsJson(h.Value));

        bool StartsLikeJson()
        {
            for (var i = 0; i < Body.TextLength && i < 64; i++)
            {
                var c = Body.GetCharAt(i);
                if (!char.IsWhiteSpace(c))
                {
                    return c is '{' or '[';
                }
            }

            return false;
        }
    }

    /// <summary>Whether the text just inserted leaves the body too large, or a line too long, for the editor to lay out within 50 ms.</summary>
    private bool IsTooLargeToEdit(int offset, int length)
    {
        if (Body.TextLength > EditableBodyLimitBytes)
        {
            return true;
        }

        var last = Body.GetLineByOffset(offset + length);
        for (var line = Body.GetLineByOffset(offset); line is not null; line = line.NextLine)
        {
            if (line.Length > EditableLineLimitChars)
            {
                return true;
            }

            if (line == last)
            {
                break;
            }
        }

        return false;
    }

    /// <summary>
    /// For a paste: when replacing <paramref name="length"/> characters at <paramref name="offset"/>
    /// with <paramref name="text"/> would leave a body too large or a line too long to edit, the
    /// body that would result becomes a kept body without ever reaching the editor, and this returns
    /// <c>true</c>. Otherwise nothing changes, and the caller pastes as usual.
    /// </summary>
    public bool KeepIfTooLargeToEdit(string text, int offset, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (KeptBody is not null)
        {
            return false;
        }

        // The pasted text joins the start of the line it lands on and the end of the line it ends on.
        var lineStart = Body.GetLineByOffset(offset).Offset;
        var end = offset + length;
        var lineEnd = Body.GetLineByOffset(end).EndOffset;
        var tooLarge = Body.TextLength - length + text.Length > EditableBodyLimitBytes
            || BodyPresenter.HasLineLongerThan(Body.GetText(lineStart, offset - lineStart) + text + Body.GetText(end, lineEnd - end), EditableLineLimitChars);
        if (!tooLarge)
        {
            return false;
        }

        var whole = Body.GetText(0, offset) + text + Body.GetText(end, Body.TextLength - end);
        var bytes = Encoding.UTF8.GetBytes(whole);
        KeptBodyMessage = null;
        KeptBody = new KeptBody(bytes, CanSend: true, Describe(bytes.Length, whole, "pasted"), CanFormat: StartsLikeJson(whole));
        Body.Text = "";
        Body.UndoStack.ClearAll();
        return true;
    }

    /// <summary>Moves the whole body, as it now reads, out of the editor into a kept body sent exactly as pasted.</summary>
    private void KeepPastedBody()
    {
        if (KeptBody is not null || !IsTooLargeToEdit(0, Body.TextLength))
        {
            return;
        }

        var text = Body.Text;
        var bytes = Encoding.UTF8.GetBytes(text);
        KeptBodyMessage = null;
        KeptBody = new KeptBody(bytes, CanSend: true, Describe(bytes.Length, text, "pasted"), CanFormat: StartsLikeJson(text));
        Body.Text = "";
        // Undo would only bring it back into the editor, and straight out again.
        Body.UndoStack.ClearAll();
    }

    private static string Describe(long sizeBytes, string text, string how)
    {
        var size = ByteSize.Format(sizeBytes);
        return sizeBytes > EditableBodyLimitBytes
            ? $"A {size} body, too large to edit here. It will be sent exactly as {how}."
            : $"A {size} body with a line too long to edit here (over {EditableLineLimitChars.ToString("N0", CultureInfo.CurrentCulture)} characters). It will be sent exactly as {how}."
                + (StartsLikeJson(text) ? " Pretty-printing it may make it short enough to edit." : "");
    }

    private static bool StartsLikeJson(string text)
    {
        foreach (var c in text.AsSpan(0, Math.Min(text.Length, 64)))
        {
            if (!char.IsWhiteSpace(c))
            {
                return c is '{' or '[';
            }
        }

        return false;
    }

    /// <summary>curl's visible defaults (RequestDefaults), with Host and Content-Length following the request.</summary>
    private static IEnumerable<HeaderRowViewModel> NewRequestHeaders() =>
    [
        new("Host", "", auto: HeaderAuto.Host),
        new("User-Agent", RequestDefaults.UserAgent),
        new("Accept", "*/*"),
        new("Content-Length", "", auto: HeaderAuto.ContentLength),
    ];

    /// <summary>
    /// Every header exactly as sent. The first <c>Host</c> that matches the URL, and the first
    /// <c>Content-Length</c> that matches the body, become auto rows: unchanged, they send the same
    /// value, and they stay right if the URL or body is edited.
    /// </summary>
    private static List<HeaderRowViewModel> RowsFromHistory(StoredRequest request) => RowsFor(request.Url, request.Headers, request.Body.OriginalSizeBytes);

    /// <summary>The rows for a request about to be sent as <paramref name="headers"/> say, as <see cref="RowsFromHistory"/> makes them.</summary>
    private static List<HeaderRowViewModel> RowsFor(string url, IReadOnlyList<HttpHeader> headers, long bodySizeBytes)
    {
        var authority = RequestUrl.TryParse(url, out var parsed, out _) ? parsed.Authority : null;
        var length = bodySizeBytes.ToString(CultureInfo.InvariantCulture);
        var rows = new List<HeaderRowViewModel>();
        bool host = false, contentLength = false;
        foreach (var header in headers)
        {
            var auto = HeaderAuto.None;
            if (!host && header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                host = true;
                auto = header.Value == authority ? HeaderAuto.Host : HeaderAuto.None;
            }
            else if (!contentLength && header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                contentLength = true;
                auto = header.Value == length && bodySizeBytes > 0 ? HeaderAuto.ContentLength : HeaderAuto.None;
            }

            rows.Add(new HeaderRowViewModel(header.Name, header.Value, header.Separator, auto));
        }

        return rows;
    }

    /// <summary>The body as editable text, or kept as bytes when editing it as text would change it, and the bytes it holds.</summary>
    private static (string? Text, KeptBody? Kept, ReadOnlyMemory<byte> Content) BodyFromHistory(StoredBody body)
    {
        var size = ResponseViewModel.FormatBytes(body.OriginalSizeBytes);
        // A request body is sent from memory, so one history kept in a file is read whole here.
        var content = body.Content.ReadAll();
        if (!body.IsComplete)
        {
            var why = body.Missing ? "its file is missing from the history directory" : $"history kept only the first {ResponseViewModel.FormatBytes(content.Length)}";
            return (null, new KeptBody(content, CanSend: false, $"This request's {size} body can't be sent again: {why}."), content);
        }

        var (text, kept) = BodyForEditor(content, "before");
        return (text, kept, content);
    }

    /// <summary>A history entry's GraphQL body read into the query editor's documents, or why it opens as text.</summary>
    private sealed record HistoryGraphQL(TextDocument? Query, TextDocument? Variables, string? Note);

    /// <summary>
    /// The query and variables of a history entry's body when it is a GraphQL request body the
    /// editors can hold, as switching a text tab to GraphQL reads one (M30), so the two agree. The
    /// sidebar marks the same bodies (<see cref="HistoryViewModel"/>). A body over the editor's
    /// limit is never parsed: it stays text, sent as kept. Runs off the UI thread.
    /// </summary>
    private static HistoryGraphQL? GraphQLFromHistory(StoredBody body, ReadOnlyMemory<byte> content)
    {
        if (!body.IsComplete || content.Length > EditableBodyLimitBytes)
        {
            return null;
        }

        var read = ReadTextBody(content, EmptyText, EmptyText);
        if (read.Query is null)
        {
            return read.IsGraphQL
                ? new HistoryGraphQL(null, null, "This entry's body is a GraphQL request, but its query or variables are too large to edit here, so it opens as text, sent exactly as before.")
                : null;
        }

        var query = new TextDocument(read.Query);
        var variables = new TextDocument(read.Variables!);
        query.SetOwnerThread(null);
        variables.SetOwnerThread(null);
        return new HistoryGraphQL(query, variables, read.Note);
    }

    private static readonly StringTextSource EmptyText = new("");

    /// <summary>A complete body as editable text, or kept as bytes, sent exactly <paramref name="how"/> ("before", "pasted").</summary>
    private static (string? Text, KeptBody? Kept) BodyForEditor(ReadOnlyMemory<byte> content, string how)
    {
        var size = ResponseViewModel.FormatBytes(content.Length);
        var bytes = content.Span;
        if (bytes.Length > EditableBodyLimitBytes)
        {
            return (null, new KeptBody(content, CanSend: true, $"A {size} body, too large to edit here. It will be sent exactly as {how}."));
        }

        if (!Utf8.IsValid(bytes) || MediaTypes.IsBinary(bytes))
        {
            return (null, new KeptBody(content, CanSend: true, $"A {size} body that isn't UTF-8 text. It will be sent exactly as {how}, byte for byte."));
        }

        var text = Encoding.UTF8.GetString(bytes);
        if (BodyPresenter.HasLineLongerThan(text, EditableLineLimitChars))
        {
            return (null, new KeptBody(content, CanSend: true, Describe(content.Length, text, how), CanFormat: StartsLikeJson(text)));
        }

        return (text, null);
    }
}
