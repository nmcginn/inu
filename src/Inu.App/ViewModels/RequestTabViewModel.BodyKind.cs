using System.Globalization;
using System.Text;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.Bodies;
using Inu.Core.Collections;
using Inu.Core.GraphQL;

namespace Inu.App.ViewModels;

/// <summary>
/// A tab that isn't a collection's sends its body as text or as GraphQL (M30). As GraphQL it has
/// M12's query editor, and sends the body a collection's GraphQL request sends for the same query
/// and variables, with <c>Content-Type: application/json</c> as a row the user sees. Switching
/// keeps the URL, headers, and both bodies: text that is already a GraphQL body opens in the
/// editors, anything else is kept and comes back on switching again.
/// </summary>
public sealed partial class RequestTabViewModel
{
    private static readonly BodyKindOption[] PlainBodyKinds =
    [
        new(CollectionBodyKind.Text, "Text"),
        new(CollectionBodyKind.GraphQL, "GraphQL"),
    ];

    /// <summary>Set once the tab is built, so the body type it starts with isn't taken for a switch.</summary>
    private bool _followsBodyKind;

    /// <summary>Counts switches, so one overtaken by the next never applies what it read.</summary>
    private int _bodySwitches;

    /// <summary>The <c>Content-Type</c> row the switch to GraphQL added, taken out again on switching back if it's unchanged.</summary>
    private HeaderRowViewModel? _addedContentType;

    /// <summary>
    /// The editors' versions when they last agreed with the text body: filled in from it, or written
    /// into it. Edited since, the text body is out of date, and switching back to text rewrites it.
    /// </summary>
    private (ITextSourceVersion Query, ITextSourceVersion Variables)? _agreesWithText;

    /// <summary>The GraphQL body's size, for the Content-Length row: worked out off the UI thread once typing pauses, <c>null</c> while the variables aren't JSON.</summary>
    private long? _graphQLBodySizeBytes;

    private int _sizeChecks;

    /// <summary>What a switch of the body's type did with the body it left: kept it, or couldn't take its query.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBodySwitchNote))]
    public partial string? BodySwitchNote { get; private set; }

    public bool HasBodySwitchNote => BodySwitchNote is not null;

    /// <summary>The last switch's work off the UI thread, for tests.</summary>
    internal Task BodySwitching { get; private set; } = Task.CompletedTask;

    /// <summary>A plain tab sent as GraphQL: its body is the query editor's, not the text editor's.</summary>
    private bool SendsGraphQL => !IsCollectionRequest && SelectedBodyKind?.Kind == CollectionBodyKind.GraphQL;

    /// <summary>
    /// New tab's GraphQL choice: <c>POST</c>, curl's visible defaults with <c>Content-Type:
    /// application/json</c> after them, as a collection's GraphQL request sends them, and the caret
    /// in the query, as a new collection GraphQL request opens (decision 139).
    /// </summary>
    public static RequestTabViewModel NewGraphQL(ISendHost host)
    {
        var contentType = new HeaderRowViewModel("Content-Type", "application/json");
        var tab = new RequestTabViewModel(host, "POST", "", [.. NewRequestHeaders(), contentType], new TextDocument(), kept: null, Core.Http.SendOptions.Default, graphQL: true)
        {
            StartsInQuery = true,
        };
        tab._addedContentType = contentType;
        return tab;
    }

    /// <summary>Called by the constructor once everything else is in place.</summary>
    private void StartBodyKind(bool graphQL)
    {
        BodyKinds = PlainBodyKinds;
        SelectedBodyKind = PlainBodyKinds[graphQL ? 1 : 0];
        GraphQLQuery.TextChanged += (_, _) =>
        {
            CheckQuerySoon();
            SizeGraphQLBodySoon();
        };
        GraphQLVariables.TextChanged += (_, _) => SizeGraphQLBodySoon();
        _followsBodyKind = true;
        if (graphQL)
        {
            SizeGraphQLBodySoon(delayed: false);
            CheckQuerySoon(delayed: false);
            FollowSchema(again: true);
        }
    }

    partial void OnSelectedBodyKindChanged(BodyKindOption? oldValue, BodyKindOption? newValue)
    {
        OnPropertyChanged(nameof(Title));
        if (!_followsBodyKind || IsCollectionRequest || newValue is null || oldValue?.Kind == newValue.Kind)
        {
            return;
        }

        var switching = ++_bodySwitches;
        BodySwitchNote = null;
        var work = newValue.Kind == CollectionBodyKind.GraphQL ? ToGraphQLAsync(switching) : ToTextAsync(switching);
        BodySwitching = work;
        UiWork.Start(() => work);
    }

    /// <summary>
    /// Text to GraphQL: a <c>Content-Type: application/json</c> row unless one is there, and the text
    /// body read off the UI thread. A GraphQL body fills the editors; anything else stays as it was,
    /// for switching back, and the note says so.
    /// </summary>
    private async Task ToGraphQLAsync(int switching)
    {
        if (!Headers.Any(h => h.IsEnabled && h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            _addedContentType = new HeaderRowViewModel("Content-Type", "application/json");
            Headers.Add(_addedContentType);
        }

        _agreesWithText = null;
        _graphQLBodySizeBytes = null;
        SizeGraphQLBodySoon(delayed: false);
        CheckQuerySoon(delayed: false);
        FollowSchema(again: true);
        UpdateAutoHeaders();

        var kept = KeptBody;
        if (kept is { CanSend: false })
        {
            BodySwitchNote = "The text body isn't whole (history kept only part of it), so it can't be read as GraphQL. It's kept as it is.";
            return;
        }

        // Snapshots share the documents' text rather than copying it.
        var text = kept is null ? Body.CreateSnapshot() : null;
        if (text is { TextLength: 0 })
        {
            return;
        }

        var query = GraphQLQuery.CreateSnapshot();
        var variables = GraphQLVariables.CreateSnapshot();
        var (queryVersion, variablesVersion) = (GraphQLQuery.Version, GraphQLVariables.Version);
        var read = await Task.Run(() => ReadTextBody(kept?.Bytes ?? Encoding.UTF8.GetBytes(text!.Text), query, variables)).ConfigureAwait(true);
        if (switching != _bodySwitches)
        {
            return;
        }

        BodySwitchNote = read.Note;
        if (read.Query is null)
        {
            return;
        }

        // Typed into meanwhile: what was typed wins over the text body.
        if (GraphQLQuery.Version.CompareAge(queryVersion) != 0 || GraphQLVariables.Version.CompareAge(variablesVersion) != 0)
        {
            return;
        }

        if (!read.Same)
        {
            GraphQLQuery.Text = read.Query;
            GraphQLVariables.Text = read.Variables!;
        }

        _agreesWithText = (GraphQLQuery.Version, GraphQLVariables.Version);
    }

    /// <summary>What switching to GraphQL, or opening from history, takes from the text body, read off the UI thread.</summary>
    /// <param name="IsGraphQL">The body is a GraphQL request body, whether or not the editors can hold it.</param>
    private sealed record TextBodyRead(string? Query, string? Variables, bool Same, string? Note, bool IsGraphQL = true);

    private static TextBodyRead ReadTextBody(ReadOnlyMemory<byte> body, ITextSource query, ITextSource variables)
    {
        const string Kept = "The text body is kept as it is: switch back to Text to send it.";
        if (GraphQLRequestBody.Read(body) is not { } parts)
        {
            return new(null, null, false, "The text body isn't a GraphQL request body ({\"query\": …}), so the query starts from what was here before. " + Kept, IsGraphQL: false);
        }

        var queryBytes = Encoding.UTF8.GetByteCount(parts.Query);
        if (queryBytes > EditableBodyLimitBytes || BodyPresenter.HasLineLongerThan(parts.Query, EditableLineLimitChars))
        {
            return new(null, null, false, $"The text body is a GraphQL request, but its query is too large to edit here ({ByteSize.Format(queryBytes)}, or a line over {EditableLineLimitChars.ToString("N0", CultureInfo.CurrentCulture)} characters). " + Kept);
        }

        // The variables are sent as JSON.stringify writes them whatever their spacing, so they can be
        // indented to read, and to fit the editor, without changing what is sent.
        var variablesText = "";
        if (parts.Variables is { } raw)
        {
            if (!JsonFormatter.TryFormat(Encoding.UTF8.GetBytes(raw), colors: null, out var formatted))
            {
                return new(null, null, false, "The text body is a GraphQL request whose variables INU couldn't read. " + Kept);
            }

            if (formatted.WrittenCount > EditableBodyLimitBytes || BodyPresenter.HasLineLongerThan(Encoding.UTF8.GetString(formatted.WrittenSpan), EditableLineLimitChars))
            {
                return new(null, null, false, $"The text body is a GraphQL request, but its variables are too large to edit here ({ByteSize.Format(formatted.WrittenCount)}). " + Kept);
            }

            // The formatter ends a document with a line break, which the editor would show as an empty line.
            variablesText = Encoding.UTF8.GetString(formatted.WrittenSpan).TrimEnd('\n');
        }

        var note = parts.OperationName is { } name
            ? $"The body names its operation ({name}), and is sent as it is until the query or variables are edited. Then it's built without the name, as Bruno builds one: if the query has more than one operation the server needs it, so edit the body as Text instead."
            : null;
        var same = query.Text == parts.Query && variables.Text == variablesText;
        return new(parts.Query, variablesText, same, note);
    }

    /// <summary>
    /// GraphQL to text: the row the switch to GraphQL added goes if it's unchanged, and the text body
    /// comes back as it was, unless it held this query and the query has been edited since, or it's
    /// empty and the query isn't: then it becomes the body GraphQL would send, byte for byte.
    /// </summary>
    private async Task ToTextAsync(int switching)
    {
        if (_addedContentType is { } added && Headers.Contains(added) && added.IsEnabled
            && added.Name == "Content-Type" && added.Value == "application/json")
        {
            Headers.Remove(added);
        }

        _addedContentType = null;
        UpdateAutoHeaders();

        var textEmpty = KeptBody is null && Body.TextLength == 0;
        var editorsEmpty = GraphQLQuery.TextLength == 0 && GraphQLVariables.TextLength == 0;
        var edited = _agreesWithText is not { } agreed
            || GraphQLQuery.Version.CompareAge(agreed.Query) != 0 || GraphQLVariables.Version.CompareAge(agreed.Variables) != 0;
        if (!(textEmpty ? !editorsEmpty : _agreesWithText is not null && edited))
        {
            return;
        }

        var query = GraphQLQuery.CreateSnapshot();
        var variables = GraphQLVariables.CreateSnapshot();
        var (queryVersion, variablesVersion) = (GraphQLQuery.Version, GraphQLVariables.Version);
        var built = await Task.Run(() =>
        {
            if (GraphQLRequestBody.Build(query.Text, variables.Text) is not { } bytes)
            {
                return ((TextDocument?)null, (KeptBody?)null, false);
            }

            var (text, keptBody) = BodyForEditor(bytes, "the query and variables build it");
            var document = new TextDocument(text ?? "");
            document.SetOwnerThread(null);
            return (document, keptBody, true);
        }).ConfigureAwait(true);
        if (switching != _bodySwitches)
        {
            return;
        }

        var (document, kept, ok) = built;
        if (!ok)
        {
            BodySwitchNote = "The GraphQL variables aren't valid JSON, so the text body is the one from before. The query and variables are kept: switch back to GraphQL for them.";
            return;
        }

        document!.SetOwnerThread(Thread.CurrentThread);
        KeptBodyMessage = null;
        KeptBody = kept;
        Body.Text = document.Text;
        _agreesWithText = (queryVersion, variablesVersion);
        UpdateAutoHeaders();
    }

    /// <summary>
    /// Works out the GraphQL body's size off the UI thread once typing pauses, for the Content-Length
    /// row; a send builds the body itself, so the row is never out of date on the wire.
    /// </summary>
    private void SizeGraphQLBodySoon(bool delayed = true)
    {
        if (!SendsGraphQL)
        {
            return;
        }

        var check = ++_sizeChecks;
        UiWork.Start(() => SizeGraphQLBodyAsync(check, delayed));
    }

    private async Task SizeGraphQLBodyAsync(int check, bool delayed)
    {
        if (delayed)
        {
            await Task.Delay(QueryCheckDelayMs, CancellationToken.None).ConfigureAwait(true);
            if (check != _sizeChecks)
            {
                return;
            }
        }

        var query = GraphQLQuery.CreateSnapshot();
        var variables = GraphQLVariables.CreateSnapshot();
        // Unedited, the body sent is the text body the editors were read from.
        var asText = EditorsAgreeWithText;
        var kept = KeptBody;
        var text = asText && kept is null ? Body.CreateSnapshot() : null;
        var size = await Task.Run(
            () => asText ? kept?.Bytes.Length ?? Encoding.UTF8.GetByteCount(text!.Text) : (long?)GraphQLRequestBody.Build(query.Text, variables.Text)?.LongLength,
            CancellationToken.None).ConfigureAwait(true);
        if (check == _sizeChecks && SendsGraphQL)
        {
            _graphQLBodySizeBytes = size;
            UpdateAutoHeaders();
        }
    }

    /// <summary>
    /// For Save to collection: the query and variables a GraphQL tab holds, which save its last send
    /// as a GraphQL request when they built it (<see cref="HistoryPromotion.Promote"/>); <c>null</c> for a text tab.
    /// </summary>
    internal GraphQLBodyParts? SentGraphQL() => SendsGraphQL ? new GraphQLBodyParts(GraphQLQuery.Text, GraphQLVariables.Text, null) : null;

    /// <summary>
    /// The editors hold exactly what the text body was read into, or written from, and haven't been
    /// edited since: the text body is then the GraphQL body, as it was written (M31), so an entry
    /// from history is sent again byte for byte however its JSON was spaced or ordered.
    /// </summary>
    private bool EditorsAgreeWithText => _agreesWithText is { } agreed
        && GraphQLQuery.Version.CompareAge(agreed.Query) == 0 && GraphQLVariables.Version.CompareAge(agreed.Variables) == 0
        && KeptBody is not { CanSend: false };

    /// <summary>
    /// The body a GraphQL tab sends now, or why there's none: the text body it was read from while
    /// the query and variables are as read, otherwise the body they build.
    /// </summary>
    private bool TryBuildGraphQLBody(out ReadOnlyMemory<byte> body, out string? error)
    {
        if (EditorsAgreeWithText)
        {
            body = KeptBody is { } kept ? kept.Bytes : Encoding.UTF8.GetBytes(Body.Text);
            error = null;
            return true;
        }

        if (GraphQLRequestBody.Build(GraphQLQuery.Text, GraphQLVariables.Text) is { } built)
        {
            body = built;
            error = null;
            return true;
        }

        body = default;
        error = "The GraphQL variables aren't valid JSON, so there's no body to send. Fix them, or clear them to send none.";
        return false;
    }
}
