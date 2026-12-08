using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.App.ViewModels;

/// <summary>What a request tab needs from the window: the engine, the clock, and somewhere to save.</summary>
public interface ISendHost
{
    RequestEngine Engine { get; }

    TimeProvider Time { get; }

    /// <summary>Saves a finished send to history. Runs off the UI thread; <c>null</c> when history is off.</summary>
    Task<HistorySaveResult?> SaveAsync(HistoryRecord record);
}

/// <summary>
/// A body the editor can't hold without changing it: bytes that aren't UTF-8 text, a body too large
/// to edit, or one history only kept part of. It is sent exactly as kept, or not at all.
/// </summary>
/// <param name="Bytes">What will be sent.</param>
/// <param name="CanSend">False when history cut the body or lost its file, so sending would send something else.</param>
/// <param name="Description">Shown in place of the editor, saying what the body is and why it isn't editable.</param>
public sealed record KeptBody(ReadOnlyMemory<byte> Bytes, bool CanSend, string Description);

/// <summary>
/// One request tab: the editor (method, URL, headers, body, options), sending and cancelling, and the
/// response pane. A tab opened from history starts as exactly the request that was sent, so sending
/// it unchanged sends the same bytes (M4's acceptance).
/// </summary>
public sealed partial class RequestTabViewModel : ObservableObject
{
    /// <summary>Above this a body from history isn't opened for editing, and is kept and sent as it was.</summary>
    public const int EditableBodyLimitBytes = ResponseViewModel.PreviewLimitBytes;

    private readonly ISendHost _host;
    private readonly SendOptions _baseOptions;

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
        SendOptions options)
    {
        _host = host;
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
        Body.TextChanged += (_, _) =>
        {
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
    [NotifyPropertyChangedFor(nameof(HasKeptBody), nameof(HasEditableBody))]
    public partial KeptBody? KeptBody { get; set; }

    public bool HasKeptBody => KeptBody is not null;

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
    /// JSON highlighting for the body editor, when a Content-Type row says JSON or the body starts
    /// like JSON; none for a body over <see cref="HighlightBodyLimitChars"/>, where it would cost
    /// more than it shows.
    /// </summary>
    [ObservableProperty]
    public partial IHighlightingDefinition? BodyHighlighting { get; private set; }

    /// <summary>Above this the body editor isn't highlighted.</summary>
    public const int HighlightBodyLimitChars = 256 * 1024;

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

    public string Title
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Url))
            {
                return "New request";
            }

            var shown = Url.Contains("://", StringComparison.Ordinal) ? Url[(Url.IndexOf("://", StringComparison.Ordinal) + 3)..] : Url;
            return $"{Method} {(shown.Length > 32 ? shown[..31] + "…" : shown)}";
        }
    }

    /// <summary>
    /// A tab holding exactly the request <paramref name="entry"/> sent, as the user specified it,
    /// with its options, and the response it got, for the caller to show once the tab is on screen.
    /// Decoding both bodies happens off the UI thread.
    /// </summary>
    public static async Task<(RequestTabViewModel Tab, ResponseViewModel Response)> FromHistoryAsync(ISendHost host, HistoryEntry entry, TimeZoneInfo localZone)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);
        var request = entry.Request;
        var (document, kept) = await Task.Run(() =>
        {
            var (text, keptBody) = BodyFromHistory(request.Body);
            var built = new TextDocument(text ?? "");
            built.SetOwnerThread(null);
            return (built, keptBody);
        }).ConfigureAwait(true);
        document.SetOwnerThread(Thread.CurrentThread);

        var tab = new RequestTabViewModel(host, request.Method, request.Url, RowsFromHistory(request), document, kept, entry.Options)
        {
            HistoryId = entry.Id,
        };

        var when = TimeZoneInfo.ConvertTime(entry.StartedAt, localZone);
        var source = entry.Source == HistorySource.Cli ? "the CLI" : "INU";
        var origin = $"History entry {entry.Id}, sent from {source} on {when.ToString("MMM d 'at' HH:mm:ss", CultureInfo.CurrentCulture)}.";
        var response = await ResponseViewModel.CreateAsync(ResponseSnapshot.From(entry, origin), CancellationToken.None).ConfigureAwait(true);
        return (tab, response);
    }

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

        if (!TryBuild(out var request, out var options, out var error))
        {
            RequestError = error;
            return;
        }

        RequestError = null;
        HistoryWarning = null;
        IsSending = true;
        try
        {
            var startedAt = _host.Time.GetUtcNow();
            // Task.Run so nothing the engine does before its first await (resolving, connecting)
            // can run on the UI thread.
            var result = await Task.Run(() => _host.Engine.SendAsync(request, options, cancellationToken), CancellationToken.None).ConfigureAwait(true);
            Response = await ResponseViewModel.CreateAsync(ResponseSnapshot.From(result), CancellationToken.None).ConfigureAwait(true);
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
            var saved = await Task.Run(() => _host.SaveAsync(record), CancellationToken.None).ConfigureAwait(true);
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

    /// <summary>The request exactly as the editor describes it, or why it can't be sent.</summary>
    internal bool TryBuild(out RequestSpec request, out SendOptions options, out string? error)
    {
        request = null!;
        options = null!;
        if (string.IsNullOrWhiteSpace(Url))
        {
            error = "Type a URL to send the request to.";
            return false;
        }

        ReadOnlyMemory<byte> body;
        if (KeptBody is { } kept)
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

            headers.Add(row.ToHeader());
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
            // The GUI sends directly until M18 builds decision 63's proxy support.
            Proxy = null,
        };
        error = null;
        return true;
    }

    partial void OnUrlChanged(string value) => UpdateAutoHeaders();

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
                    length ??= KeptBody is { } kept ? kept.Bytes.Length : Encoding.UTF8.GetByteCount(Body.Text);
                    row.SetAutoValue(length == 0 ? "" : length.Value.ToString(CultureInfo.InvariantCulture));
                    break;
            }
        }
    }

    private void UpdateBodyHighlighting()
    {
        var json = Body.TextLength is > 0 and <= HighlightBodyLimitChars && (DeclaresJson() || StartsLikeJson());
        var wanted = json ? HighlightingManager.Instance.GetDefinition("Json") : null;
        if (!ReferenceEquals(wanted, BodyHighlighting))
        {
            BodyHighlighting = wanted;
        }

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
    private static List<HeaderRowViewModel> RowsFromHistory(StoredRequest request)
    {
        var authority = RequestUrl.TryParse(request.Url, out var parsed, out _) ? parsed.Authority : null;
        var length = request.Body.OriginalSizeBytes.ToString(CultureInfo.InvariantCulture);
        var rows = new List<HeaderRowViewModel>();
        bool host = false, contentLength = false;
        foreach (var header in request.Headers)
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
                auto = header.Value == length && request.Body.OriginalSizeBytes > 0 ? HeaderAuto.ContentLength : HeaderAuto.None;
            }

            rows.Add(new HeaderRowViewModel(header.Name, header.Value, header.Separator, auto));
        }

        return rows;
    }

    /// <summary>The body as editable text, or kept as bytes when editing it as text would change it.</summary>
    private static (string? Text, KeptBody? Kept) BodyFromHistory(StoredBody body)
    {
        var size = ResponseViewModel.FormatBytes(body.OriginalSizeBytes);
        if (!body.IsComplete)
        {
            var why = body.Missing ? "its file is missing from the history directory" : $"history kept only the first {ResponseViewModel.FormatBytes(body.Bytes.Length)}";
            return (null, new KeptBody(body.Bytes, CanSend: false, $"This request's {size} body can't be sent again: {why}."));
        }

        var bytes = body.Bytes.Span;
        if (bytes.Length > EditableBodyLimitBytes)
        {
            return (null, new KeptBody(body.Bytes, CanSend: true, $"A {size} body, too large to edit here. It will be sent exactly as before."));
        }

        if (!Utf8.IsValid(bytes) || MediaTypes.IsBinary(bytes))
        {
            return (null, new KeptBody(body.Bytes, CanSend: true, $"A {size} body that isn't UTF-8 text. It will be sent exactly as before, byte for byte."));
        }

        return (Encoding.UTF8.GetString(bytes), null);
    }
}
