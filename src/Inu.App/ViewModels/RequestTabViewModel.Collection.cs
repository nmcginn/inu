using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Bodies;
using Inu.Core.Collections;

namespace Inu.App.ViewModels;

/// <summary>One choice of the body type a collection tab's body is edited as.</summary>
public sealed record BodyKindOption(CollectionBodyKind Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One choice in a collection tab's environment list: one of the collection's environments, or none.</summary>
public sealed record EnvironmentChoice(string? Name, string Label)
{
    public static EnvironmentChoice None { get; } = new(null, "No environment");

    public override string ToString() => Label;
}

/// <summary>A parameter row of a collection tab: a query parameter, in step with the URL, or a path parameter's value.</summary>
public sealed partial class ParamRowViewModel : ObservableObject
{
    public ParamRowViewModel(string name, string value, CollectionParamKind kind, bool enabled)
    {
        Name = name;
        Value = value;
        Kind = kind;
        IsEnabled = enabled;
    }

    public CollectionParamKind Kind { get; }

    /// <summary>A path parameter's name is its <c>:name</c> in the URL, so it is changed there, not here.</summary>
    public bool IsPath => Kind == CollectionParamKind.Path;

    public bool IsQuery => Kind == CollectionParamKind.Query;

    public string KindLabel => IsPath ? "path" : "query";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNameFilledIn))]
    public partial bool IsEnabled { get; set; }

    /// <summary>
    /// A query parameter's name is part of the URL, and filled in with it when it's sent; a path
    /// parameter's is the URL's <c>:name</c>, which isn't (decision 123).
    /// </summary>
    public bool IsNameFilledIn => IsQuery && IsEnabled;

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Value { get; set; }

    internal CollectionParam ToParam() => new(Name, Value, Kind, IsEnabled);
}

/// <summary>
/// A collection tab (decision 105): the request as its file holds it, edited as Bruno shows it, and
/// saved back to that file with Ctrl+S, while sending prepares it as INU sends a collection request
/// (decision 83). Its own headers are the editable rows; what INU, the collection, and its folders
/// add is shown read-only above them. The URL keeps its <c>:params</c>, with a parameters table in
/// step with it, the body is edited by its type, and the auth by its mode (decision 135).
/// </summary>
public sealed partial class RequestTabViewModel
{
    private static readonly BodyKindOption[] HttpBodyKinds =
    [
        new(CollectionBodyKind.None, "No body"),
        new(CollectionBodyKind.Json, "JSON"),
        new(CollectionBodyKind.Text, "Text"),
        new(CollectionBodyKind.Xml, "XML"),
        new(CollectionBodyKind.Sparql, "SPARQL"),
        new(CollectionBodyKind.FormUrlEncoded, "Form (URL-encoded)"),
    ];

    private CollectionTree? _collection;

    /// <summary>Set while the URL and the parameters table bring each other up to date, so neither starts it again.</summary>
    private bool _syncingParams;

    private bool _dirtyCheckPosted;

    /// <summary>Set while the environment list is being shown, so showing the chosen one doesn't choose it again.</summary>
    private bool _showingEnvironments;

    /// <summary>
    /// The collection's environments, and "No environment" (decision 127). The one chosen applies to
    /// every tab of the collection, and is kept with INU's settings.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<EnvironmentChoice> Environments { get; private set; } = [EnvironmentChoice.None];

    [ObservableProperty]
    public partial EnvironmentChoice? SelectedEnvironment { get; set; }

    partial void OnSelectedEnvironmentChanged(EnvironmentChoice? value)
    {
        // A list being replaced clears the selection on its way; only a choice counts.
        if (!_showingEnvironments && value is not null && IsCollectionRequest)
        {
            _host.ChooseEnvironment(this, value.Name);
        }
    }

    /// <summary>Lists the collection's environments again, off the UI thread: when the tab opens, its collection is read again, or its list drops down.</summary>
    public async Task RefreshEnvironmentsAsync()
    {
        if (_collection is not { } collection)
        {
            return;
        }

        var (names, chosen) = await _host.EnvironmentsAsync(collection).ConfigureAwait(true);
        if (_collection is { } now && string.Equals(now.Directory, collection.Directory, StringComparison.Ordinal))
        {
            ShowEnvironments(names, chosen);
        }
    }

    /// <summary>
    /// Shows <paramref name="names"/> and selects <paramref name="chosen"/>. An environment chosen
    /// earlier whose file has gone stays in the list, marked, so the tab says what it's set to.
    /// </summary>
    internal void ShowEnvironments(IReadOnlyList<string> names, string? chosen)
    {
        List<EnvironmentChoice> choices = [EnvironmentChoice.None, .. names.Select(n => new EnvironmentChoice(n, n))];
        if (chosen is not null && !names.Contains(chosen, StringComparer.Ordinal))
        {
            choices.Add(new EnvironmentChoice(chosen, $"{chosen} (not found)"));
        }

        _showingEnvironments = true;
        try
        {
            if (!choices.SequenceEqual(Environments))
            {
                Environments = choices;
            }

            SelectedEnvironment = choices.First(c => c.Name == chosen);
        }
        finally
        {
            _showingEnvironments = false;
        }
    }

    /// <summary>
    /// The notes say what the request, as the tab edits it, is filled in with now: after another
    /// environment is chosen, or the Variables panel saved. What the file sends is taken again too,
    /// so a later change outside INU is compared with what it sends with these variables, not the
    /// ones before. Preparing runs off the UI thread.
    /// </summary>
    internal async Task RefreshNotesAsync()
    {
        if (_collection is not { } collection || FileRequest is not { } request || !TryBuildContent(out var content, out _))
        {
            return;
        }

        var edited = await _host.PrepareAsync(collection, request.WithContent(content), CancellationToken.None).ConfigureAwait(true);
        var file = await _host.PrepareAsync(collection, request, CancellationToken.None).ConfigureAwait(true);
        if (!ReferenceEquals(_collection, collection) || !ReferenceEquals(FileRequest, request))
        {
            // The tab took the file again meanwhile, and that prepared what it needs.
            return;
        }

        if (edited.Request is { } prepared)
        {
            Notes = prepared.Notes.Count == 0 ? null : string.Join("\n", prepared.Notes);
            VariableMarks = prepared.UndefinedReferences;
            // Another environment may fill the token URL, client, or scope in differently.
            await ShowTokenAsync(prepared.OAuth2).ConfigureAwait(true);
        }

        if (file.Request is { } opened)
        {
            OpenedFrom = opened;
        }
    }

    /// <summary>
    /// Which <c>{{references}}</c> the tab's editors mark as nothing setting them (PLAN §4.6, decision
    /// 128), from the variables the request was last prepared with: reading the environment,
    /// <c>.env</c>, and INU's variables happens there, off the UI thread. The scopes don't change as
    /// the tab is edited, so each field asks it about its own text as it's typed; it changes when
    /// another environment is chosen, the Variables panel is saved, or the file is taken again.
    /// </summary>
    [ObservableProperty]
    public partial UndefinedReferences VariableMarks { get; private set; } = UndefinedReferences.None;

    /// <summary>The tab's "Variables…": INU's global variables, and the secrets of the environment chosen for its collection.</summary>
    [RelayCommand]
    private void OpenVariables() => _host.OpenVariables(this);

    /// <summary>
    /// The request as its file held it when the tab opened, was last saved, or last took in a change
    /// made outside INU: what Save changes from, and what tells whether the tab has unsaved edits.
    /// </summary>
    internal CollectionRequest? FileRequest { get; private set; }

    /// <summary>The collection the tab's request was last read from.</summary>
    internal CollectionTree? Collection => _collection;

    /// <summary>A collection's own request, edited as its file holds it; otherwise a history or new tab.</summary>
    public bool IsCollectionRequest => FileRequest is not null;

    /// <summary>History and new tabs show every header the request sends as an editable row (PLAN §4.2).</summary>
    public bool ShowsAllHeaders => !IsCollectionRequest;

    /// <summary>Query and path parameters, in the file's order; the query ones are the URL's query.</summary>
    public ObservableCollection<ParamRowViewModel> Params { get; } = [];

    /// <summary>A URL-encoded form's fields.</summary>
    public ObservableCollection<HeaderRowViewModel> FormFields { get; } = [];

    public TextDocument GraphQLQuery { get; }

    public TextDocument GraphQLVariables { get; }

    /// <summary>What INU, the collection, and its folders add to the request's own headers, read-only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InheritedSummary))]
    public partial IReadOnlyList<InheritedHeader> InheritedHeaders { get; private set; } = [];

    /// <summary>
    /// Every inherited header sent, by name, where the list is folded away: "Also sent: Host,
    /// User-Agent, Accept, X-Team (Users)". So nothing is sent that the tab doesn't name.
    /// </summary>
    public string InheritedSummary
    {
        get
        {
            var sent = InheritedHeaders.Where(h => h.Enabled && !h.Replaced)
                .Select(h => h.From == Core.ProductInfo.Name ? h.Name : $"{h.Name} ({h.From})")
                .ToList();
            return sent.Count == 0 ? "Nothing else is sent with the request's own headers." : "Also sent: " + string.Join(", ", sent);
        }
    }

    /// <summary>The body types this tab's body can be edited as.</summary>
    public IReadOnlyList<BodyKindOption> BodyKinds { get; private set; } = HttpBodyKinds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTextBody), nameof(ShowsFormBody), nameof(ShowsGraphQLBody), nameof(ShowsNoBody), nameof(ShowsFixedBody), nameof(FixedBodyDescription))]
    public partial BodyKindOption? SelectedBodyKind { get; set; }

    /// <summary>Every tab but a collection's GraphQL request, whose body is its query: a plain tab's is text or GraphQL (M30).</summary>
    public bool ShowsBodyKinds => !IsCollectionRequest || FileRequest!.Kind != CollectionRequestKind.GraphQL;

    /// <summary>The text editor: a history or new tab sent as text, and a collection tab's JSON, text, XML, or SPARQL body.</summary>
    public bool ShowsTextBody => SelectedBodyKind?.Kind is CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql;

    public bool ShowsFormBody => SelectedBodyKind?.Kind == CollectionBodyKind.FormUrlEncoded;

    public bool ShowsGraphQLBody => SelectedBodyKind?.Kind == CollectionBodyKind.GraphQL;

    public bool ShowsNoBody => IsCollectionRequest && SelectedBodyKind?.Kind == CollectionBodyKind.None;

    /// <summary>A file or multipart body, which INU sends (or says why it can't) but doesn't edit yet.</summary>
    public bool ShowsFixedBody => SelectedBodyKind?.Kind is CollectionBodyKind.File or CollectionBodyKind.MultipartForm;

    public string? FixedBodyDescription => SelectedBodyKind?.Kind switch
    {
        CollectionBodyKind.File when FileRequest?.Body.Files.FirstOrDefault(f => f.Selected) is { } file =>
            $"Sends the file {file.FilePath}{(file.ContentType.Length > 0 ? $" as {file.ContentType}" : "")}. INU can't choose a body file yet: choose another body type to replace it, or change it in Bruno.",
        CollectionBodyKind.File => "A file body with no file chosen, so nothing is sent. INU can't choose a body file yet: choose another body type, or choose the file in Bruno.",
        CollectionBodyKind.MultipartForm => "A multipart form, which INU can't build or edit yet. Choose another body type to replace it, or edit it in Bruno.",
        _ => null,
    };

    /// <summary>
    /// The tab's view is to show the query editor, with the caret in it, the next time it's on
    /// screen: a GraphQL request just made with New request (M12b), which has nothing yet but a
    /// query to write. The view clears it once done, so the tab opens there only the once.
    /// </summary>
    [ObservableProperty]
    public partial bool StartsInQuery { get; set; }

    /// <summary>The tab differs from its file: Save would write something.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool HasUnsavedChanges { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    /// <summary>Why the last Save didn't write the file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    public partial string? SaveError { get; private set; }

    public bool HasSaveError => SaveError is not null;

    public string SaveHint =>
        "Save these edits to " + (CollectionPath is { } path ? Path.GetFileName(path) : "the request's file") + " (Ctrl+S, or Cmd+S on macOS). Invalid certificates (-k) are this tab's only, and aren't saved.";

    /// <summary>
    /// A tab holding a collection request as its file has it (decision 105), with what INU, the
    /// collection, and its folders add shown above its own headers, and the notes from preparing it
    /// (decision 83). Building the editors' documents happens off the UI thread.
    /// </summary>
    public static async Task<RequestTabViewModel> FromCollectionAsync(ISendHost host, CollectionTree collection, CollectionRequest request, PreparedRequest prepared)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prepared);
        var body = request.Body;
        var (document, kept, query, variables) = await Task.Run(() =>
        {
            var (text, keptBody) = BodyFromFile(body);
            var built = new TextDocument(text ?? "");
            var graphQuery = new TextDocument(body.GraphQLQuery);
            var graphVariables = new TextDocument(body.GraphQLVariables);
            built.SetOwnerThread(null);
            graphQuery.SetOwnerThread(null);
            graphVariables.SetOwnerThread(null);
            return (built, keptBody, graphQuery, graphVariables);
        }).ConfigureAwait(true);
        document.SetOwnerThread(Thread.CurrentThread);
        query.SetOwnerThread(Thread.CurrentThread);
        variables.SetOwnerThread(Thread.CurrentThread);

        var rows = request.Headers.Select(h => new HeaderRowViewModel(h.Name, h.Value) { IsEnabled = h.Enabled });
        var tab = new RequestTabViewModel(host, request.Method, request.Url, rows, document, kept, prepared.Options, query, variables)
        {
            CollectionPath = request.Path,
        };
        tab.Open(collection, request, prepared);
        return tab;
    }

    /// <summary>Fills the parts only a collection tab has, and starts following its edits.</summary>
    private void Open(CollectionTree collection, CollectionRequest request, PreparedRequest prepared)
    {
        _collection = collection;
        FileRequest = request;
        OpenedFrom = prepared;
        TakeNameAndNotes(request, prepared);
        foreach (var parameter in request.Params)
        {
            Params.Add(new ParamRowViewModel(parameter.Name, parameter.Value, parameter.Kind, parameter.Enabled));
        }

        foreach (var field in request.Body.Fields)
        {
            FormFields.Add(new HeaderRowViewModel(field.Name, field.Value) { IsEnabled = field.Enabled });
        }

        TimeoutSeconds = request.Settings.TimeoutMs is { } ms ? ms / 1000m : null;
        FollowRedirects = request.Settings.FollowRedirects;
        BodyKinds = request.Kind == CollectionRequestKind.GraphQL
            ? [new(CollectionBodyKind.GraphQL, "GraphQL")]
            : request.Body.Kind is CollectionBodyKind.File or CollectionBodyKind.MultipartForm
                ? [.. HttpBodyKinds, new(request.Body.Kind, request.Body.Kind == CollectionBodyKind.File ? "File" : "Multipart form")]
                : HttpBodyKinds;
        SelectedBodyKind = BodyKinds.FirstOrDefault(k => k.Kind == request.Body.Kind) ?? BodyKinds[0];
        ShowFileAuth(collection, request, fields: true);
        UiWork.Start(() => ShowTokenAsync(prepared.OAuth2));

        Params.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<ParamRowViewModel>() ?? [])
            {
                row.PropertyChanged += OnParamChanged;
            }

            UrlFollowsParams();
        };
        foreach (var row in Params)
        {
            row.PropertyChanged += OnParamChanged;
        }

        FormFields.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<HeaderRowViewModel>() ?? [])
            {
                row.PropertyChanged += (_, _) => ScheduleDirtyCheck();
            }

            ScheduleDirtyCheck();
        };
        foreach (var row in FormFields)
        {
            row.PropertyChanged += (_, _) => ScheduleDirtyCheck();
        }

        Headers.CollectionChanged += (_, _) => FollowEdits();
        foreach (var row in Headers)
        {
            row.PropertyChanged += (_, _) => FollowEdits();
        }

        Body.TextChanged += (_, _) => FollowEdits();
        // The query is checked as it's typed in every tab (StartBodyKind).
        GraphQLQuery.TextChanged += (_, _) => ScheduleDirtyCheck();
        GraphQLVariables.TextChanged += (_, _) => ScheduleDirtyCheck();
        PropertyChanged += OnCollectionTabPropertyChanged;
        InheritedHeaders = CollectionRequestPreparer.InheritedHeaders(collection, request);
        OnPropertyChanged(nameof(IsCollectionRequest));
        OnPropertyChanged(nameof(ShowsAllHeaders));
        OnPropertyChanged(nameof(ShowsBodyKinds));
        OnPropertyChanged(nameof(BodyKinds));
        CollectionTaken();
        UiWork.Start(RefreshEnvironmentsAsync);
    }

    private void OnCollectionTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Url):
                ParamsFollowUrl();
                FollowEdits();
                FollowSchema();
                break;
            case nameof(SelectedEnvironment):
                FollowSchema();
                break;
            case nameof(Method) or nameof(FollowRedirects) or nameof(TimeoutSeconds) or nameof(KeptBody):
                FollowEdits();
                break;
            case nameof(SelectedBodyKind):
                UpdateBodyHighlighting();
                FollowEdits();
                break;
            case nameof(CollectionPath):
                OnPropertyChanged(nameof(SaveHint));
                break;
            case var name when IsAuthProperty(name):
                FollowEdits();
                break;
        }
    }

    private void OnParamChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ParamRowViewModel { IsQuery: true })
        {
            UrlFollowsParams();
        }
        else
        {
            FollowEdits();
        }
    }

    /// <summary>Typing the URL: the parameters table follows its query and <c>:names</c>, as Bruno's does.</summary>
    private void ParamsFollowUrl()
    {
        if (_syncingParams || FileRequest is null)
        {
            return;
        }

        var current = Params.Select(p => p.ToParam()).ToList();
        var updated = CollectionParams.FollowUrl(current, Url);
        if (ReferenceEquals(updated, current))
        {
            return;
        }

        _syncingParams = true;
        try
        {
            // Rows that read the same stay, so a row being typed in keeps its focus.
            for (var i = 0; i < updated.Count; i++)
            {
                if (i < Params.Count && Params[i].ToParam() == updated[i])
                {
                    continue;
                }

                var parameter = updated[i];
                var row = new ParamRowViewModel(parameter.Name, parameter.Value, parameter.Kind, parameter.Enabled);
                if (i < Params.Count)
                {
                    Params[i] = row;
                }
                else
                {
                    Params.Add(row);
                }
            }

            while (Params.Count > updated.Count)
            {
                Params.RemoveAt(Params.Count - 1);
            }
        }
        finally
        {
            _syncingParams = false;
        }
    }

    /// <summary>A query parameter edited in the table: the URL's query is written from the enabled ones, as Bruno's is.</summary>
    private void UrlFollowsParams()
    {
        if (_syncingParams)
        {
            return;
        }

        _syncingParams = true;
        try
        {
            Url = CollectionParams.UrlWithQuery(Url, [.. Params.Select(p => p.ToParam())]);
        }
        finally
        {
            _syncingParams = false;
        }

        FollowEdits();
    }

    /// <summary>The read-only headers follow the rows, URL, and body type; whether there's anything to save is checked once the edit is done.</summary>
    private void FollowEdits()
    {
        if (_collection is not { } collection || FileRequest is not { } request)
        {
            return;
        }

        // Only whether the body is empty matters to the headers shown (Bruno sends no Content-Type
        // for an empty JSON body), so the body's text isn't copied on every keystroke.
        var shape = Shape();
        var light = request.WithContent(shape with
        {
            Body = shape.Body.Kind is CollectionBodyKind.Json ? shape.Body with { Data = HasBodyText() ? "{}" : "" } : shape.Body,
        });
        var inherited = CollectionRequestPreparer.InheritedHeaders(collection, light);
        if (!inherited.SequenceEqual(InheritedHeaders))
        {
            InheritedHeaders = inherited;
        }

        ScheduleDirtyCheck();
    }

    private bool HasBodyText() => KeptBody is { } kept ? !kept.Bytes.IsEmpty : Body.TextLength > 0;

    /// <summary>
    /// Whether the tab has unsaved edits, once per burst of changes: comparing reads the whole body,
    /// so it runs after the typing that changed it, not inside every keystroke.
    /// </summary>
    private void ScheduleDirtyCheck()
    {
        if (_dirtyCheckPosted || FileRequest is null)
        {
            return;
        }

        _dirtyCheckPosted = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _dirtyCheckPosted = false;
                HasUnsavedChanges = HasContentEdits();
            },
            DispatcherPriority.Background);
    }

    /// <summary>The tab's request differs from its file's.</summary>
    private bool HasContentEdits() =>
        FileRequest is { } request && (!TryBuildContent(out var content, out _) || CollectionEditor.AsSaved(request, content) != CollectionRequestContent.Of(request));

    /// <summary>The request as the tab shows it, without the body's text; for the read-only headers.</summary>
    private CollectionRequestContent Shape() => new()
    {
        Method = Method,
        Url = Url,
        Headers = [.. Headers.Where(h => h.Name.Length > 0 || h.Value.Length > 0).Select(h => new CollectionHeader(h.Name, h.Value, h.IsEnabled))],
        Params = [.. Params.Select(p => p.ToParam())],
        Body = SelectedBodyKind?.Kind switch
        {
            CollectionBodyKind.FormUrlEncoded => new CollectionBody(CollectionBodyKind.FormUrlEncoded),
            CollectionBodyKind.File or CollectionBodyKind.MultipartForm => FileRequest!.Body,
            { } kind => new CollectionBody(kind),
            null => CollectionBody.None,
        },
        Auth = AuthShape(),
        Settings = FileRequest!.Settings,
    };

    /// <summary>The request as the tab edits it, as its file would hold it, or why it can't be.</summary>
    internal bool TryBuildContent(out CollectionRequestContent content, out string? error)
    {
        var draft = CaptureContent(out error);
        content = draft?.Build()!;
        return draft is not null;
    }

    /// <summary>
    /// What the tab shows, taken on the UI thread without copying the body: the editors' documents
    /// as snapshots, which share their text with the document, and a kept body's bytes, which are
    /// never changed. <see cref="ContentDraft.Build"/> then reads them on any thread, so a large
    /// body's text is made off the UI thread. <c>null</c>, with why, when the tab can't be built.
    /// </summary>
    private ContentDraft? CaptureContent(out string? error)
    {
        var request = FileRequest ?? throw new InvalidOperationException("Only a collection tab has a file to build for.");
        int? timeoutMs = null;
        if (TimeoutSeconds is { } seconds)
        {
            if (seconds < 0 || seconds > int.MaxValue / 1000)
            {
                error = "The timeout has to be a positive number of seconds, or empty for none.";
                return null;
            }

            timeoutMs = seconds == 0 ? null : (int)Math.Ceiling(seconds * 1000);
        }

        var kind = SelectedBodyKind?.Kind ?? CollectionBodyKind.None;
        error = null;
        return new ContentDraft(
            request,
            Shape(),
            kind,
            kind is CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql && KeptBody is null ? Body.CreateSnapshot() : null,
            KeptBody?.Bytes,
            kind == CollectionBodyKind.FormUrlEncoded
                ? [.. FormFields.Where(f => f.Name.Length > 0 || f.Value.Length > 0).Select(f => new CollectionFormField(f.Name, f.Value, f.IsEnabled))]
                : [],
            kind == CollectionBodyKind.GraphQL ? GraphQLQuery.CreateSnapshot() : null,
            kind == CollectionBodyKind.GraphQL ? GraphQLVariables.CreateSnapshot() : null,
            request.Settings with { FollowRedirects = FollowRedirects, TimeoutMs = timeoutMs });
    }

    /// <summary>The tab's request as <see cref="CaptureContent"/> took it, built into what its file would hold on whichever thread calls <see cref="Build"/>.</summary>
    private sealed record ContentDraft(
        CollectionRequest Request,
        CollectionRequestContent Shape,
        CollectionBodyKind Kind,
        ITextSource? Text,
        ReadOnlyMemory<byte>? KeptBytes,
        IReadOnlyList<CollectionFormField> Fields,
        ITextSource? GraphQLQuery,
        ITextSource? GraphQLVariables,
        CollectionRequestSettings Settings)
    {
        public CollectionRequestContent Build()
        {
            var body = Kind switch
            {
                CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql =>
                    new CollectionBody(Kind) { Data = KeptBytes is { } kept ? Encoding.UTF8.GetString(kept.Span) : Text!.Text },
                CollectionBodyKind.FormUrlEncoded => new CollectionBody(Kind) { Fields = [.. Fields] },
                CollectionBodyKind.GraphQL when GraphQLQuery!.TextLength == 0 && GraphQLVariables!.TextLength == 0 && Request.Body.Kind == CollectionBodyKind.None => CollectionBody.None,
                CollectionBodyKind.GraphQL => new CollectionBody(Kind) { GraphQLQuery = GraphQLQuery.Text, GraphQLVariables = GraphQLVariables!.Text },
                CollectionBodyKind.File or CollectionBodyKind.MultipartForm => Request.Body,
                _ => CollectionBody.None,
            };
            return Shape with { Body = body, Settings = Settings };
        }

        /// <summary>Whether Save would write anything: the request built and saved differs from the file's.</summary>
        public bool DiffersFromFile() => CollectionEditor.AsSaved(Request, Build()) != CollectionRequestContent.Of(Request);
    }

    /// <summary>
    /// Whether closing this tab loses edits its file doesn't have (decision 124): what the unsaved
    /// dot shows, worked out afresh off the UI thread, since comparing reads the whole body and the
    /// dot may not have caught up with the last keystroke. A tab that can't be built (a timeout
    /// that isn't a number of seconds) counts as edited, as the dot counts it. History and new tabs
    /// have no file, so nothing to lose here.
    /// </summary>
    internal async Task<bool> HasUnsavedEditsAsync()
    {
        if (FileRequest is null)
        {
            return false;
        }

        var draft = CaptureContent(out _);
        return draft is null || await Task.Run(draft.DiffersFromFile).ConfigureAwait(true);
    }

    /// <summary>Ctrl+S on a collection tab: its edits into its file, through Core's one-file change (decision 105).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync() => await SaveEditsAsync().ConfigureAwait(true);

    /// <summary>
    /// Writes the tab's edits into its file, building them off the UI thread, and says whether the
    /// file now has them. Why not is in <see cref="SaveError"/>, and a file changed outside INU
    /// meanwhile shows decision 96's notice; the tab keeps its edits either way.
    /// </summary>
    internal async Task<bool> SaveEditsAsync()
    {
        if (IsSaving)
        {
            return false;
        }

        var draft = CaptureContent(out var error);
        if (draft is null)
        {
            SaveError = error;
            return false;
        }

        IsSaving = true;
        try
        {
            var content = await Task.Run(draft.Build).ConfigureAwait(true);
            SaveError = await _host.SaveRequestFileAsync(this, content).ConfigureAwait(true);
            return SaveError is null;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanSave() => IsCollectionRequest && !IsSaving;

    /// <summary>The collection the tab's file is in has been taken (opened or read again), so its file's name, and whether Save can run, may have changed.</summary>
    private void CollectionTaken()
    {
        OnPropertyChanged(nameof(SaveHint));
        SaveCommand.NotifyCanExecuteChanged();
        FollowSchema();
        CheckQuerySoon(delayed: false);
    }

    /// <summary>
    /// The file now holds what this tab saved, or took in a change made outside INU that the tab
    /// agrees with: the tab is up to date with it, and keeps everything it shows.
    /// </summary>
    internal void TakeFile(CollectionTree collection, CollectionRequest request, PreparedRequest prepared)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prepared);
        _collection = collection;
        FileRequest = request;
        OpenedFrom = prepared;
        CollectionPath = request.Path;
        TakeNameAndNotes(request, prepared);
        ShowFileAuth(collection, request, fields: false);
        SaveError = null;
        CollectionTaken();
        FollowEdits();
        UiWork.Start(RefreshEnvironmentsAsync);
        // What the file now holds was prepared already; preparing it again would only make garbage.
        UiWork.Start(() => ShowTokenAsync(prepared.OAuth2));
    }

    private void TakeNameAndNotes(CollectionRequest request, PreparedRequest prepared)
    {
        RequestName = request.Name;
        Source = prepared.Source;
        Notes = prepared.Notes.Count == 0 ? null : string.Join("\n", prepared.Notes);
        VariableMarks = prepared.UndefinedReferences;
    }

    [RelayCommand]
    private void AddParam() => Params.Add(new ParamRowViewModel("", "", CollectionParamKind.Query, true));

    [RelayCommand]
    private void RemoveParam(ParamRowViewModel row)
    {
        // A path parameter is the URL's :name; it goes when the URL loses it.
        if (row is { IsQuery: true })
        {
            Params.Remove(row);
        }
    }

    [RelayCommand]
    private void AddFormField() => FormFields.Add(new HeaderRowViewModel("", ""));

    [RelayCommand]
    private void RemoveFormField(HeaderRowViewModel row) => FormFields.Remove(row);

    /// <summary>A raw body's text for the editor, or kept as bytes when it's too large or long-lined to edit.</summary>
    private static (string? Text, KeptBody? Kept) BodyFromFile(CollectionBody body)
    {
        if (body.Kind is not (CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql))
        {
            return ("", null);
        }

        var text = body.Data;
        var sizeBytes = Encoding.UTF8.GetByteCount(text);
        if (sizeBytes > EditableBodyLimitBytes || BodyPresenter.HasLineLongerThan(text, EditableLineLimitChars))
        {
            return (null, new KeptBody(Encoding.UTF8.GetBytes(text), CanSend: true, Describe(sizeBytes, text, "the collection has it"), CanFormat: StartsLikeJson(text)));
        }

        return (text, null);
    }
}
