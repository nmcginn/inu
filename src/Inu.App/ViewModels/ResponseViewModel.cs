using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Bodies;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>How a response's status reads at a glance, for colour.</summary>
public enum StatusKind
{
    Success,
    Redirect,
    ClientError,
    ServerError,
    Failed,
}

/// <summary>Maps Core's one classification of a status code onto what the panes colour by.</summary>
internal static class StatusKinds
{
    public static StatusKind Of(int statusCode) => HttpStatus.Classify(statusCode) switch
    {
        StatusClass.ServerError => StatusKind.ServerError,
        StatusClass.ClientError => StatusKind.ClientError,
        StatusClass.Redirect => StatusKind.Redirect,
        _ => StatusKind.Success,
    };
}

/// <summary>A header line in the response pane, as received.</summary>
public sealed record HeaderLine(string Name, string Value);

/// <summary>One row of the timing table: a phase and how long it took, or a hop's heading.</summary>
public sealed record TimingLine(string Phase, string Duration);

/// <summary>
/// What the response pane shows: built from a send that just finished or from a history entry, so
/// both look the same. The body goes through Core's <see cref="BodyPresenter"/> off the UI thread
/// (decoding, pretty-printing, the preview, the hex view). The editor then gets a document holding
/// the first <see cref="FirstPartLines"/> lines, built off the UI thread too, and the rest is
/// appended in slices of about <see cref="SliceBudgetMs"/> each, yielding to input and rendering
/// between them: handing AvaloniaEdit a million lines at once holds the UI thread for over 400 ms
/// (decision 68). Pretty/Raw and "Load full" run the same way, and a newer choice cancels an older one.
/// </summary>
public sealed partial class ResponseViewModel : ObservableObject
{
    /// <summary>PLAN §4.5: above 2 MB the editor shows a preview, not the whole body.</summary>
    public const int PreviewLimitBytes = BodyPresenter.PreviewLimitBytes;

    /// <inheritdoc cref="BodyPresenter.LongLineLimitChars"/>
    public const int LongLineLimitChars = BodyPresenter.LongLineLimitChars;

    /// <summary>
    /// The lines the editor gets at once, in a document built off the UI thread; the rest of the
    /// preview, and "Load full", go in by slices. Taking in a document costs time and garbage for
    /// every line: 100,000 lines held CI's Intel macOS runner for 9 to 94 ms plus up to 37 ms of
    /// layout, and up to 264 ms in the stall test, where 10,000 took 1 or 2 ms (decision 87).
    /// </summary>
    internal const int FirstPartLines = 10_000;

    /// <summary>How long each slice of appending the rest aims to hold the UI thread (<see cref="AppendSlices"/>).</summary>
    internal const double SliceBudgetMs = 8;

    private readonly ISaveFilePicker? _saveFiles;
    private CancellationTokenSource? _presenting;

    /// <summary>What the body belongs to (the send's result, or the history entry), disposed once nothing reads it.</summary>
    private IDisposable? _owner;

    /// <summary>Work still reading the body (presenting it, saving it to a file, history copying it); the owner waits for all of it.</summary>
    private readonly List<Task> _readers = [];

    private ResponseViewModel(ResponseSnapshot snapshot, ISaveFilePicker? saveFiles, BodyViewOptions options, IDisposable? owner)
    {
        Snapshot = snapshot;
        _saveFiles = saveFiles;
        _owner = owner;
        Options = options;
        IsPretty = options.Format;
    }

    /// <summary>Appending the rest of the body; completes when the whole of the current view is in the document.</summary>
    internal Task LoadingRest { get; private set; } = Task.CompletedTask;

    internal ResponseSnapshot Snapshot { get; }

    /// <summary>What the body view was last asked for.</summary>
    internal BodyViewOptions Options { get; private set; }

    public StatusKind Kind => Snapshot.Kind;

    /// <summary><c>HTTP/1.1 200 OK</c>, or what went wrong when no response arrived.</summary>
    public string StatusText => Snapshot.StatusText;

    /// <summary>The engine's message for a send that didn't complete, written for the user.</summary>
    public string? ErrorMessage => Snapshot.ErrorMessage;

    public bool HasError => ErrorMessage is not null;

    /// <summary>The send failed before a response: the Body and Headers sections say nothing came back.</summary>
    public bool HasNoResponse => !Snapshot.HasResponse;

    public string TimeText => FormatDuration(Snapshot.Total);

    public string SizeText => Snapshot.HasResponse ? Snapshot.SizeText : "";

    /// <summary>Where this came from, for a history entry ("Sent from the CLI at 09:12:03"), and history warnings.</summary>
    public string? Origin => Snapshot.Origin;

    public bool HasOrigin => Origin is not null;

    public IReadOnlyList<HeaderLine> Headers => Snapshot.Headers;

    public IReadOnlyList<TimingLine> Timings => Snapshot.Timings;

    /// <summary>The body as text or hex, read-only; <c>null</c> when there is no body to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBody))]
    public partial TextDocument? Body { get; private set; }

    public bool HasBody => Body is not null;

    /// <summary>Why the body isn't shown, or is shown only in part or changed (decoded, pretty-printed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBodyNotice))]
    public partial string? BodyNotice { get; private set; }

    public bool HasBodyNotice => BodyNotice is not null;

    /// <summary>Colour the body as JSON (decision 68's line-at-a-time colouring).</summary>
    [ObservableProperty]
    public partial bool HighlightJson { get; private set; }

    /// <summary>The rest of the body is still going into the editor; it can be read and scrolled meanwhile.</summary>
    [ObservableProperty]
    public partial bool IsLoadingRest { get; private set; }

    /// <summary>The body is JSON, so it can be shown pretty-printed or exactly as received.</summary>
    [ObservableProperty]
    public partial bool CanFormat { get; private set; }

    /// <summary>Pretty-printed is what's asked for (the default for JSON, as in the CLI on a terminal).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRaw))]
    public partial bool IsPretty { get; private set; }

    public bool IsRaw => !IsPretty;

    /// <summary>The body shown is a preview, and <see cref="LoadFullCommand"/> shows the rest.</summary>
    [ObservableProperty]
    public partial bool CanShowMore { get; private set; }

    /// <summary>The body is being decoded or formatted for a new choice, or the rest of it loaded.</summary>
    [ObservableProperty]
    public partial bool IsWorking { get; private set; }

    /// <summary>There are bytes to save, and somewhere to ask where.</summary>
    public bool CanSave => !Snapshot.Body.IsEmpty && _saveFiles is not null;

    /// <summary>What the last save did, or why it failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveMessage))]
    public partial string? SaveMessage { get; private set; }

    public bool HasSaveMessage => SaveMessage is not null;

    /// <summary>The encoding a text body was decoded with, shown beside the size.</summary>
    [ObservableProperty]
    public partial string? Charset { get; private set; }

    /// <summary>Presents the body off the UI thread and hands the first part of the document to it; the rest follows in slices.</summary>
    /// <param name="owner">What the snapshot's body belongs to: a <see cref="SendResult"/> or a
    /// <see cref="HistoryEntry"/>. The response disposes it after <see cref="Release"/>, which takes
    /// a body's temporary file off the disk (decision 69).</param>
    internal static async Task<ResponseViewModel> CreateAsync(
        ResponseSnapshot snapshot,
        CancellationToken cancellationToken,
        ISaveFilePicker? saveFiles = null,
        BodyViewOptions? options = null,
        IDisposable? owner = null)
    {
        options ??= BodyViewOptions.Default;
        var response = new ResponseViewModel(snapshot, saveFiles, options, owner);
        var presenting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        response._presenting = presenting;
        var presented = await response.ReadingAsync(PresentAsync(snapshot, options, presenting.Token)).ConfigureAwait(true);
        response.Apply(presented, presenting);
        return response;
    }

    /// <summary>True once the response was replaced or its tab closed.</summary>
    internal bool IsReleased { get; private set; }

    /// <summary>True once the body's owner was disposed, and with it any temporary file.</summary>
    internal bool OwnerDisposed => _owner is null;

    /// <summary>
    /// Stops loading the rest of the body: the response was replaced or its tab closed. The body's
    /// owner is disposed as soon as nothing is still reading the body.
    /// </summary>
    internal void Release()
    {
        IsReleased = true;
        _presenting?.Cancel();
        DisposeOwnerWhenIdle();
    }

    /// <summary>Keeps the body until <paramref name="work"/> (history copying it) is done, even if the response is released first.</summary>
    internal void KeepOwnerUntil(Task work) => _ = ReadingAsync(work);

    /// <summary>Runs <paramref name="work"/> as one of the body's readers; the owner isn't disposed until it ends.</summary>
    private async Task<T> ReadingAsync<T>(Task<T> work)
    {
        _readers.Add(work);
        try
        {
            return await work.ConfigureAwait(true);
        }
        finally
        {
            _readers.Remove(work);
            DisposeOwnerWhenIdle();
        }
    }

    private async Task ReadingAsync(Task work)
    {
        _readers.Add(work);
        try
        {
            await work.ConfigureAwait(true);
        }
        finally
        {
            _readers.Remove(work);
            DisposeOwnerWhenIdle();
        }
    }

    private void DisposeOwnerWhenIdle()
    {
        if (IsReleased && _readers.Count == 0)
        {
            _owner?.Dispose();
            _owner = null;
        }
    }

    /// <summary>What Core makes of the snapshot's body; pure, for tests that don't need the UI thread.</summary>
    internal static BodyView Present(ResponseSnapshot snapshot, BodyViewOptions? options = null) =>
        BodyPresenter.Present(snapshot.Body, snapshot.BodySizeBytes, snapshot.ContentType, options ?? BodyViewOptions.Default, CancellationToken.None);

    [RelayCommand]
    private Task ShowPrettyAsync() => ChangeViewAsync(Options with { Format = true });

    [RelayCommand]
    private Task ShowRawAsync() => ChangeViewAsync(Options with { Format = false });

    /// <summary>PLAN §4.5's "load full": the whole body, still decoded off the UI thread.</summary>
    [RelayCommand]
    private Task LoadFullAsync() => ChangeViewAsync(Options with { Full = true });

    /// <summary>Writes the body's bytes, exactly as received (after content decoding), to a file the user picks.</summary>
    [RelayCommand]
    private async Task SaveBodyAsync()
    {
        if (_saveFiles is null || Snapshot.Body.IsEmpty)
        {
            return;
        }

        SaveTarget? target;
        try
        {
            target = await _saveFiles.PickAsync(Snapshot.SuggestedFileName).ConfigureAwait(true);
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            SaveMessage = $"Couldn't open that file to save the body: {e.Message} Choose another folder and try again.";
            return;
        }

        if (target is null)
        {
            return;
        }

        var body = Snapshot.Body;
        try
        {
            await using (target.ConfigureAwait(false))
            {
                // Off the UI thread: 20 MB to a slow disk takes far longer than 50 ms. A body in a
                // temporary file is copied a part at a time.
                await ReadingAsync(Task.Run(() => body.CopyToAsync(target.Stream, CancellationToken.None))).ConfigureAwait(true);
            }

            SaveMessage = body.Length < Snapshot.BodySizeBytes
                ? $"Saved the {ByteSize.Format(body.Length)} history kept of this {ByteSize.Format(Snapshot.BodySizeBytes)} body to {target.Name}."
                : $"Saved {ByteSize.Format(body.Length)} to {target.Name}.";
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            SaveMessage = $"Couldn't save the body to {target.Name}: {e.Message} Check there's space and you can write there, then try again.";
        }
    }

    private async Task ChangeViewAsync(BodyViewOptions options)
    {
        if (options == Options)
        {
            return;
        }

        Options = options;
        IsPretty = options.Format;
        if (_presenting is { } previous)
        {
            await previous.CancelAsync().ConfigureAwait(true);
        }

        var presenting = new CancellationTokenSource();
        _presenting = presenting;
        IsWorking = true;
        try
        {
            var presented = await ReadingAsync(PresentAsync(Snapshot, options, presenting.Token)).ConfigureAwait(true);
            if (ReferenceEquals(_presenting, presenting))
            {
                Apply(presented, presenting);
            }
        }
        catch (OperationCanceledException) when (presenting.IsCancellationRequested)
        {
            // A newer choice replaced this one; it applies its own result.
        }
        finally
        {
            if (ReferenceEquals(_presenting, presenting) && !IsLoadingRest)
            {
                IsWorking = false;
            }
        }
    }

    /// <summary>The view, the document holding its first part, and where the rest of its text starts.</summary>
    private sealed record Presented(BodyView View, TextDocument? Document, int RestStart);

    private static async Task<Presented> PresentAsync(ResponseSnapshot snapshot, BodyViewOptions options, CancellationToken cancellationToken)
    {
        if (!snapshot.HasResponse)
        {
            return new Presented(new BodyView { Shape = BodyShape.None }, null, 0);
        }

        var presented = await Task.Run(
            () =>
            {
                var view = BodyPresenter.Present(snapshot.Body, snapshot.BodySizeBytes, snapshot.ContentType, options, cancellationToken);
                if (view.Shape == BodyShape.None)
                {
                    return new Presented(view, null, 0);
                }

                // Built here, then handed to the UI thread, so neither splitting the first part
                // into lines nor copying it happens there.
                var restStart = EndOfLines(view.Text, FirstPartLines);
                var built = new TextDocument(restStart == view.Text.Length ? view.Text : view.Text[..restStart]);
                // Read-only text: no undo history to keep a second copy of every appended slice.
                built.UndoStack.SizeLimit = 0;
                built.SetOwnerThread(null);
                return new Presented(view, built, restStart);
            },
            cancellationToken).ConfigureAwait(true);

        presented.Document?.SetOwnerThread(Thread.CurrentThread);
        Dispatcher.UIThread.VerifyAccess();
        return presented;
    }

    private void Apply(Presented presented, CancellationTokenSource presenting)
    {
        var view = presented.View;
        string? notice = Snapshot.StoredNote;
        foreach (var note in view.Notes)
        {
            notice = notice is null ? note : notice + " " + note;
        }

        Body = presented.Document;
        HighlightJson = view.HighlightJson;
        BodyNotice = Snapshot.HasResponse ? notice : null;
        CanFormat = view.CanFormat;
        IsPretty = Options.Format;
        CanShowMore = view.CanShowMore;
        Charset = view.Shape == BodyShape.Text ? view.Charset : null;
        if (presented.Document is { } document && presented.RestStart < view.Text.Length)
        {
            IsLoadingRest = true;
            IsWorking = true;
            LoadingRest = AppendRestAsync(document, view.Text, presented.RestStart, presenting.Token);
        }
        else
        {
            IsLoadingRest = false;
            LoadingRest = Task.CompletedTask;
        }
    }

    /// <summary>
    /// Appends <paramref name="text"/> from <paramref name="start"/> to the document a slice at a
    /// time, each sized from the last to take about <see cref="SliceBudgetMs"/>, with input and
    /// rendering let through between slices. Stops when a newer view replaces this one.
    /// </summary>
    private async Task AppendRestAsync(TextDocument document, string text, int start, CancellationToken cancellationToken)
    {
        var position = start;
        var slices = new AppendSlices();
        try
        {
            while (position < text.Length)
            {
                // A timer, not a low-priority job: the platform runs background jobs only when it
                // has nothing else to do, which a busy UI thread can put off indefinitely. Input and
                // rendering go first either way.
                await Task.Delay(1, CancellationToken.None).ConfigureAwait(true);
                if (cancellationToken.IsCancellationRequested || !ReferenceEquals(Body, document))
                {
                    return;
                }

                var end = slices.End(text, position);
                var clock = Stopwatch.StartNew();
                document.Insert(document.TextLength, text.Substring(position, end - position));
                slices.Took(end - position, clock.Elapsed.TotalMilliseconds);
                position = end;
            }
        }
        finally
        {
            if (ReferenceEquals(Body, document))
            {
                IsLoadingRest = false;
                IsWorking = false;
            }
        }
    }

    /// <summary>Where the text after its first <paramref name="lines"/> lines begins.</summary>
    private static int EndOfLines(string text, int lines)
    {
        var position = 0;
        for (var i = 0; i < lines && position < text.Length; i++)
        {
            var newline = text.IndexOf('\n', position);
            if (newline < 0)
            {
                return text.Length;
            }

            position = newline + 1;
        }

        return position;
    }

    internal static string FormatDuration(TimeSpan duration) =>
        duration.TotalMilliseconds < 10
            ? duration.TotalMilliseconds.ToString("0.0", CultureInfo.CurrentCulture) + " ms"
            : duration.TotalMilliseconds < 10_000
                ? duration.TotalMilliseconds.ToString("0", CultureInfo.CurrentCulture) + " ms"
                : duration.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";

    internal static string FormatBytes(long bytes) => ByteSize.Format(bytes);
}

/// <summary>
/// The parts of a response the pane shows, taken from a <see cref="SendResult"/> or a
/// <see cref="HistoryEntry"/>. Pure data, so it can be built and tested off the UI thread.
/// </summary>
internal sealed record ResponseSnapshot
{
    public required StatusKind Kind { get; init; }

    public required string StatusText { get; init; }

    public string? ErrorMessage { get; init; }

    public required bool HasResponse { get; init; }

    public required IReadOnlyList<HeaderLine> Headers { get; init; }

    public required IReadOnlyList<TimingLine> Timings { get; init; }

    public required TimeSpan Total { get; init; }

    /// <summary>The body: in memory, or in a temporary or history file read a part at a time (decision 69).</summary>
    public MessageBody Body { get; init; } = MessageBody.Empty;

    /// <summary>The body's size as received, after decoding: larger than <see cref="Body"/> when history cut it.</summary>
    public long BodySizeBytes { get; init; }

    public string SizeText { get; init; } = "";

    public string? ContentType { get; init; }

    /// <summary>Why a body from history isn't whole: cut at 8 MB, or its file is gone.</summary>
    public string? StoredNote { get; init; }

    public string? Origin { get; init; }

    /// <summary>What "save to file" suggests: the server's file name, the URL's, or <c>response</c>.</summary>
    public string SuggestedFileName { get; init; } = "response";

    /// <param name="result">What came back.</param>
    /// <param name="proxies">The proxy settings it was sent with, so a send a setting kept direct says so.</param>
    public static ResponseSnapshot From(SendResult result, ProxySettings? proxies = null)
    {
        var hops = result.Exchanges.Select(e => (e.Timings, e.Request.Url, Via(e.Proxy?.Authority, e.Proxy?.SettingName, proxies?.DirectBy))).ToList();
        var response = result.Response;
        var last = result.Exchanges.Count == 0 ? null : result.Exchanges[^1];
        var error = ExplainProxy(
            result.Outcome,
            result.ErrorMessage,
            last?.Proxy is { } proxy ? (proxy.Authority, proxy.SettingName) : null,
            last?.Request.Headers ?? [],
            last?.Response is { } answer ? (answer.HttpVersion, answer.StatusCode, answer.ReasonPhrase) : null,
            last?.Tunnel?.Response?.StatusCode);
        return Build(
            result.Outcome,
            error,
            response is null ? null : (response.HttpVersion, response.StatusCode, response.ReasonPhrase, response.Headers, response.Body, response.DecodedSizeBytes, response.EncodedSizeBytes, response.Decoding, response.DecodingNote),
            hops,
            storedNote: null,
            origin: null);
    }

    public static ResponseSnapshot From(HistoryEntry entry, string origin)
    {
        var hops = entry.Exchanges.Select(e => (e.Timings, e.Request.Url, Via(e.Proxy?.Authority, e.Proxy?.SettingName, entry.Options.Proxy?.DirectBy))).ToList();
        var response = entry.Exchanges.Count == 0 ? null : entry.Exchanges[^1].Response;
        string? storedNote = null;
        if (response?.Body is { Missing: true })
        {
            storedNote = "The saved body's file is missing from the history directory, so it can't be shown.";
        }
        else if (response?.Body is { Truncated: true } cut)
        {
            storedNote = $"History kept the first {ResponseViewModel.FormatBytes(cut.Content.Length)} of this {ResponseViewModel.FormatBytes(cut.OriginalSizeBytes)} body.";
        }

        var last = entry.Exchanges.Count == 0 ? null : entry.Exchanges[^1];
        var error = ExplainProxy(
            entry.Outcome,
            entry.ErrorMessage,
            last?.Proxy is { } proxy ? (proxy.Authority, proxy.SettingName) : null,
            last?.Request.Headers ?? [],
            response is null ? null : (response.HttpVersion, response.StatusCode, response.ReasonPhrase),
            last?.Tunnel?.Response?.StatusCode);
        return Build(
            entry.Outcome,
            error,
            response is null ? null : (response.HttpVersion, response.StatusCode, response.ReasonPhrase, response.Headers, response.Body.Content, response.Body.OriginalSizeBytes, response.EncodedSizeBytes, response.Decoding, response.DecodingNote),
            hops,
            storedNote,
            origin);
    }

    /// <summary>
    /// The message the pane shows: the send's own when it didn't complete, and none when it did,
    /// unless a proxy, not the server, answered with 407. Then it says so in the words
    /// <c>inu send</c> uses (M18), and where the GUI takes the proxy's credentials, or a proxy's
    /// 407 to an <c>http://</c> request would pass for the server's answer.
    /// </summary>
    private static string? ExplainProxy(
        SendOutcome outcome,
        string? error,
        (string Authority, string SettingName)? proxy,
        IReadOnlyList<HttpHeader> requestHeaders,
        (string Version, int Status, string Reason)? answer,
        int? tunnelStatus)
    {
        var shown = outcome == SendOutcome.Completed ? null : error;
        if (proxy is not { } via)
        {
            return shown;
        }

        if (outcome == SendOutcome.Completed && answer is { Status: 407 } a)
        {
            return ProxyAnswers.NotPassedOn(via.Authority, via.SettingName, a.Version, a.Status, a.Reason, ProxyAnswers.CarriesCredentials(requestHeaders))
                + " " + ProxyCredentialsHint(via.SettingName);
        }

        if (outcome == SendOutcome.TunnelFailed && tunnelStatus == 407 && error is not null)
        {
            return error + " " + ProxyCredentialsHint(via.SettingName);
        }

        return shown;
    }

    /// <summary>
    /// The timing table's "Proxy" row: the proxy and where it came from, or "none" and the setting
    /// that said so (decision 100), since a direct send otherwise looks like one no proxy was set for.
    /// </summary>
    private static string? Via(string? authority, string? settingName, string? directBy) =>
        authority is not null ? $"{authority} (from {settingName})"
        : directBy is not null ? $"none (from {directBy})"
        : null;

    /// <summary>The GUI's counterpart of the CLI's <c>-U</c> hint: credentials go in the proxy's address, wherever that was set.</summary>
    private static string ProxyCredentialsHint(string settingName) =>
        settingName == SettingsViewModel.ProxySettingName
            ? "Credentials go in the proxy's address in Settings: http://user:password@host:port."
            : $"Credentials go in the proxy's address in {settingName} (http://user:password@host:port), or in Settings under \"Always use this proxy\".";

    private static ResponseSnapshot Build(
        SendOutcome outcome,
        string? error,
        (string Version, int Status, string Reason, IReadOnlyList<HttpHeader> Headers, MessageBody Body, long DecodedBytes, long EncodedBytes, ContentDecoding Decoding, string? DecodingNote)? response,
        List<(PhaseTimings Timings, string Url, string? Proxy)> hops,
        string? storedNote,
        string? origin)
    {
        var total = TimeSpan.FromTicks(hops.Sum(h => h.Timings.Total.Ticks));
        var timings = new List<TimingLine>();
        for (var i = 0; i < hops.Count; i++)
        {
            var t = hops[i].Timings;
            if (hops.Count > 1)
            {
                timings.Add(new TimingLine($"Hop {i + 1}", hops[i].Url));
            }

            if (hops[i].Proxy is { } via)
            {
                // Which proxy, as -v's "Using the proxy" line says: an http:// hop through one has
                // no tunnel to show, and the proxy may have come from a variable the user forgot.
                timings.Add(new TimingLine("Proxy", via));
            }

            Add("DNS", t.Dns);
            Add("Connect", t.Connect);
            Add("Proxy tunnel", t.Tunnel);
            Add("TLS", t.Tls);
            Add("Send", t.Send);
            Add("Wait (time to first byte)", t.Wait);
            Add("Download", t.Download);
            Add(hops.Count > 1 ? "Hop total" : "Total", t.Total);
        }

        if (hops.Count > 1)
        {
            Add("Total", total);
        }

        void Add(string phase, TimeSpan? duration)
        {
            if (duration is { } d)
            {
                timings.Add(new TimingLine(phase, ResponseViewModel.FormatDuration(d)));
            }
        }

        if (response is not { } r)
        {
            return new ResponseSnapshot
            {
                Kind = StatusKind.Failed,
                StatusText = OutcomeText(outcome),
                ErrorMessage = error ?? OutcomeText(outcome),
                HasResponse = false,
                Headers = [],
                Timings = timings,
                Total = total,
                Origin = origin,
            };
        }

        var size = ResponseViewModel.FormatBytes(r.DecodedBytes);
        if (r.Decoding == ContentDecoding.Decoded && r.EncodedBytes != r.DecodedBytes)
        {
            size += $" ({ResponseViewModel.FormatBytes(r.EncodedBytes)} on the wire)";
        }

        // A send that stopped after a complete response (a redirect cap) still shows its message.
        var message = error;
        if (r.DecodingNote is { } note)
        {
            storedNote = storedNote is null ? note : storedNote + " " + note;
        }

        return new ResponseSnapshot
        {
            Kind = StatusKinds.Of(r.Status),
            StatusText = string.IsNullOrEmpty(r.Reason) ? $"{r.Version} {r.Status}" : $"{r.Version} {r.Status} {r.Reason}",
            ErrorMessage = message,
            HasResponse = true,
            Headers = [.. r.Headers.Select(h => new HeaderLine(h.Name, h.Value))],
            Timings = timings,
            Total = total,
            Body = r.Body,
            BodySizeBytes = r.DecodedBytes,
            SizeText = size,
            ContentType = r.Headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value,
            StoredNote = storedNote,
            Origin = origin,
            SuggestedFileName = BodyFileName.Suggest(hops.Count > 0 ? hops[^1].Url : null, r.Headers),
        };
    }

    internal static string OutcomeText(SendOutcome outcome) => outcome switch
    {
        SendOutcome.Completed => "Completed",
        SendOutcome.InvalidRequest => "Not sent",
        SendOutcome.DnsFailed => "DNS lookup failed",
        SendOutcome.ConnectFailed => "Couldn't connect",
        SendOutcome.TlsFailed => "TLS failed",
        SendOutcome.TimedOut => "Timed out",
        SendOutcome.Cancelled => "Cancelled",
        SendOutcome.ConnectionLost => "Connection lost",
        SendOutcome.ProtocolError => "Not a valid HTTP response",
        SendOutcome.RedirectStopped => "Redirects stopped",
        SendOutcome.TunnelFailed => "Proxy tunnel refused",
        SendOutcome.TempFileFailed => "Couldn't keep the body",
        _ => outcome.ToString(),
    };
}
