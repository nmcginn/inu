using System.Globalization;
using System.Text;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using Inu.Core.History;
using Inu.Core.Http;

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

/// <summary>A header line in the response pane, as received.</summary>
public sealed record HeaderLine(string Name, string Value);

/// <summary>One row of the timing table: a phase and how long it took, or a hop's heading.</summary>
public sealed record TimingLine(string Phase, string Duration);

/// <summary>
/// What the response pane shows: built from a send that just finished or from a history entry, so
/// both look the same. Everything slow (decoding the body, splitting it into lines) happens in
/// <see cref="CreateAsync"/> off the UI thread; the view-model it returns only holds the results.
/// </summary>
public sealed class ResponseViewModel
{
    /// <summary>PLAN §4.5: above 2 MB the editor shows a preview, not the whole body.</summary>
    public const int PreviewLimitBytes = 2 * 1024 * 1024;

    /// <summary>
    /// The most of any one line the pane shows, with a marker for the rest (decision 61). AvaloniaEdit
    /// lays out and draws a whole line at once: a 300 KB line of minified JSON held the UI thread for
    /// 80 to 250 ms, and a 10,000 character one, with a fresh response pane, still pushed opening an
    /// entry past 50 ms. A shortened body isn't highlighted, which is stricter than PLAN §4.5's
    /// 10,000 character rule for highlighting.
    /// </summary>
    public const int LongLineLimitChars = 4_000;

    private ResponseViewModel(ResponseSnapshot snapshot, TextDocument? body, string? bodyNotice, bool highlightJson)
    {
        Snapshot = snapshot;
        Body = body;
        BodyNotice = bodyNotice;
        BodyHighlighting = highlightJson ? HighlightingManager.Instance.GetDefinition("Json") : null;
    }

    internal ResponseSnapshot Snapshot { get; }

    public StatusKind Kind => Snapshot.Kind;

    /// <summary><c>HTTP/1.1 200 OK</c>, or what went wrong when no response arrived.</summary>
    public string StatusText => Snapshot.StatusText;

    /// <summary>The engine's message for a send that didn't complete, written for the user.</summary>
    public string? ErrorMessage => Snapshot.ErrorMessage;

    public bool HasError => ErrorMessage is not null;

    public string TimeText => FormatDuration(Snapshot.Total);

    public string SizeText => Snapshot.HasResponse ? Snapshot.SizeText : "";

    /// <summary>Where this came from, for a history entry ("Sent from the CLI at 09:12:03"), and history warnings.</summary>
    public string? Origin => Snapshot.Origin;

    public bool HasOrigin => Origin is not null;

    public IReadOnlyList<HeaderLine> Headers => Snapshot.Headers;

    public IReadOnlyList<TimingLine> Timings => Snapshot.Timings;

    /// <summary>The body as text, read-only; <c>null</c> when there is nothing to show as text.</summary>
    public TextDocument? Body { get; }

    public bool HasBody => Body is not null;

    /// <summary>Why the body isn't shown, or is shown only in part.</summary>
    public string? BodyNotice { get; }

    public bool HasBodyNotice => BodyNotice is not null;

    public IHighlightingDefinition? BodyHighlighting { get; }

    /// <summary>Decodes the body off the UI thread and hands the document to it.</summary>
    internal static async Task<ResponseViewModel> CreateAsync(ResponseSnapshot snapshot, CancellationToken cancellationToken)
    {
        var (document, notice, json) = await Task.Run(
            () =>
            {
                var (text, bodyNotice, highlight) = Present(snapshot);
                if (text is null)
                {
                    return ((TextDocument?)null, bodyNotice, false);
                }

                // The document is built here, then handed to the UI thread, so neither splitting a
                // large body into lines nor copying it happens there.
                var built = new TextDocument(text);
                built.SetOwnerThread(null);
                return (built, bodyNotice, highlight);
            },
            cancellationToken).ConfigureAwait(true);

        document?.SetOwnerThread(Thread.CurrentThread);
        Dispatcher.UIThread.VerifyAccess();
        return new ResponseViewModel(snapshot, document, notice, json);
    }

    /// <summary>The text to show, why it is partial or absent, and whether to highlight it as JSON.</summary>
    internal static (string? Text, string? Notice, bool HighlightJson) Present(ResponseSnapshot snapshot)
    {
        if (!snapshot.HasResponse)
        {
            return (null, null, false);
        }

        var body = snapshot.Body.Span;
        var stored = snapshot.StoredNote;
        if (body.IsEmpty)
        {
            return (null, stored ?? "No body.", false);
        }

        // curl's binary test, as the CLI uses it: such a body is never decoded as text.
        if (MediaTypes.IsBinary(body[..Math.Min(body.Length, PreviewLimitBytes)]))
        {
            return (null, Join(stored, $"Binary body, {FormatBytes(snapshot.BodySizeBytes)}. It isn't shown as text."), false);
        }

        string? notice = stored;
        if (body.Length > PreviewLimitBytes)
        {
            body = body[..Utf8Boundary(body, PreviewLimitBytes)];
            notice = Join(notice, $"Showing the first {FormatBytes(body.Length)} of {FormatBytes(snapshot.BodySizeBytes)}.");
        }

        var text = Encoding.UTF8.GetString(body);
        if (LongestLine(text) > LongLineLimitChars)
        {
            return (ShortenLongLines(text), Join(notice, $"Lines over {LongLineLimitChars.ToString("N0", CultureInfo.CurrentCulture)} characters are cut short here, marked where they end; the body itself arrived whole."), false);
        }

        return (text, notice, MediaTypes.IsJson(snapshot.ContentType));
    }

    internal static string FormatDuration(TimeSpan duration) =>
        duration.TotalMilliseconds < 10
            ? duration.TotalMilliseconds.ToString("0.0", CultureInfo.CurrentCulture) + " ms"
            : duration.TotalMilliseconds < 10_000
                ? duration.TotalMilliseconds.ToString("0", CultureInfo.CurrentCulture) + " ms"
                : duration.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";

    internal static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.CurrentCulture) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        _ => (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
    };

    private static string? Join(string? first, string? second) =>
        first is null ? second : second is null ? first : first + " " + second;

    /// <summary>The largest length up to <paramref name="limit"/> that doesn't split a UTF-8 sequence.</summary>
    private static int Utf8Boundary(ReadOnlySpan<byte> bytes, int limit)
    {
        var end = limit;
        // Step back over continuation bytes (10xxxxxx) to the start of the sequence they belong to.
        while (end > 0 && end > limit - 4 && (bytes[end] & 0xC0) == 0x80)
        {
            end--;
        }

        return end;
    }

    /// <summary>Every line longer than <see cref="LongLineLimitChars"/> cut there, with a marker saying how much is hidden.</summary>
    private static string ShortenLongLines(string text)
    {
        var shown = new StringBuilder(Math.Min(text.Length, PreviewLimitBytes));
        var start = 0;
        while (start <= text.Length)
        {
            var next = text.IndexOf('\n', start);
            var end = next < 0 ? text.Length : next;
            var length = end - start;
            if (length > LongLineLimitChars)
            {
                // Never split a surrogate pair.
                var keep = char.IsHighSurrogate(text[start + LongLineLimitChars - 1]) ? LongLineLimitChars - 1 : LongLineLimitChars;
                shown.Append(text, start, keep)
                    .Append(CultureInfo.CurrentCulture, $" … [{length - keep:N0} more characters on this line]");
            }
            else
            {
                shown.Append(text, start, length);
            }

            if (next < 0)
            {
                break;
            }

            shown.Append('\n');
            start = next + 1;
        }

        return shown.ToString();
    }

    private static int LongestLine(string text)
    {
        var longest = 0;
        var start = 0;
        while (start <= text.Length)
        {
            var next = text.IndexOf('\n', start);
            var end = next < 0 ? text.Length : next;
            longest = Math.Max(longest, end - start);
            if (next < 0 || longest > LongLineLimitChars)
            {
                break;
            }

            start = next + 1;
        }

        return longest;
    }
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

    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>The body's size as received, after decoding: larger than <see cref="Body"/> when history cut it.</summary>
    public long BodySizeBytes { get; init; }

    public string SizeText { get; init; } = "";

    public string? ContentType { get; init; }

    /// <summary>Why a body from history isn't whole: cut at 8 MB, or its file is gone.</summary>
    public string? StoredNote { get; init; }

    public string? Origin { get; init; }

    public static ResponseSnapshot From(SendResult result)
    {
        var hops = result.Exchanges.Select(e => (e.Timings, e.Request.Url)).ToList();
        var response = result.Response;
        return Build(
            result.Outcome,
            result.ErrorMessage,
            response is null ? null : (response.HttpVersion, response.StatusCode, response.ReasonPhrase, response.Headers, response.Body, response.DecodedSizeBytes, response.EncodedSizeBytes, response.Decoding, response.DecodingNote),
            hops,
            storedNote: null,
            origin: null);
    }

    public static ResponseSnapshot From(HistoryEntry entry, string origin)
    {
        var hops = entry.Exchanges.Select(e => (e.Timings, e.Request.Url)).ToList();
        var response = entry.Exchanges.Count == 0 ? null : entry.Exchanges[^1].Response;
        string? storedNote = null;
        if (response?.Body is { Missing: true })
        {
            storedNote = "The saved body's file is missing from the history directory, so it can't be shown.";
        }
        else if (response?.Body is { Truncated: true } cut)
        {
            storedNote = $"History kept the first {ResponseViewModel.FormatBytes(cut.Bytes.Length)} of this {ResponseViewModel.FormatBytes(cut.OriginalSizeBytes)} body.";
        }

        return Build(
            entry.Outcome,
            entry.ErrorMessage,
            response is null ? null : (response.HttpVersion, response.StatusCode, response.ReasonPhrase, response.Headers, response.Body.Bytes, response.Body.OriginalSizeBytes, response.EncodedSizeBytes, response.Decoding, response.DecodingNote),
            hops,
            storedNote,
            origin);
    }

    private static ResponseSnapshot Build(
        SendOutcome outcome,
        string? error,
        (string Version, int Status, string Reason, IReadOnlyList<HttpHeader> Headers, ReadOnlyMemory<byte> Body, long DecodedBytes, long EncodedBytes, ContentDecoding Decoding, string? DecodingNote)? response,
        List<(PhaseTimings Timings, string Url)> hops,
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
        var message = outcome == SendOutcome.Completed ? null : error;
        if (r.DecodingNote is { } note)
        {
            storedNote = storedNote is null ? note : storedNote + " " + note;
        }

        return new ResponseSnapshot
        {
            Kind = r.Status switch
            {
                >= 500 => StatusKind.ServerError,
                >= 400 => StatusKind.ClientError,
                >= 300 => StatusKind.Redirect,
                _ => StatusKind.Success,
            },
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
        _ => outcome.ToString(),
    };
}
