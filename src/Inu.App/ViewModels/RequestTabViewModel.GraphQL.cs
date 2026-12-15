using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Auth;
using Inu.Core.GraphQL;
using Inu.Core.Http;

namespace Inu.App.ViewModels;

/// <summary>
/// A GraphQL request's query editor (PLAN §4.8, M12, decision 137): the schema it checks with, got
/// only when asked and shared by every tab sending to the same endpoint with the same environment;
/// the query's problems, worked out off the UI thread as it's typed; and completion at the caret,
/// which the view asks for.
/// </summary>
public sealed partial class RequestTabViewModel
{
    /// <summary>How long typing pauses before the query is checked: long enough not to check every keystroke, short enough to feel immediate.</summary>
    internal static int QueryCheckDelayMs { get; set; } = 250;

    private GraphQLSchemaKey? _schemaKey;
    private int _queryChecks;

    /// <summary>The schema the query is checked and completed with, or <c>null</c> until one is fetched for this endpoint and environment.</summary>
    [ObservableProperty]
    public partial GraphQLSchema? QuerySchema { get; private set; }

    /// <summary>Where the schema came from and when, or how to get one.</summary>
    [ObservableProperty]
    public partial string? SchemaStatus { get; private set; }

    /// <summary>Why the last Fetch schema got none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSchemaMessage))]
    public partial string? SchemaMessage { get; private set; }

    public bool HasSchemaMessage => SchemaMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotFetchingSchema))]
    public partial bool IsFetchingSchema { get; private set; }

    public bool IsNotFetchingSchema => !IsFetchingSchema;

    /// <summary>The most problems listed below the query; the editor underlines every one.</summary>
    internal const int ListedProblemsLimit = 50;

    /// <summary>The query's problems as last checked, in the order they're written; the editor underlines each.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueryProblems), nameof(QueryProblemsSummary), nameof(ListedQueryProblems))]
    public partial IReadOnlyList<GraphQLDiagnostic> QueryProblems { get; private set; } = [];

    public bool HasQueryProblems => QueryProblems.Count > 0;

    /// <summary>The first problems, for the list below the query, which builds a row for each: a query pasted against the wrong schema can have thousands.</summary>
    public IReadOnlyList<GraphQLDiagnostic> ListedQueryProblems => QueryProblems.Count <= ListedProblemsLimit ? QueryProblems : [.. QueryProblems.Take(ListedProblemsLimit)];

    public string QueryProblemsSummary => QueryProblems.Count switch
    {
        0 => "",
        1 => "1 problem in the query",
        <= ListedProblemsLimit => $"{QueryProblems.Count} problems in the query",
        var n => $"{n} problems in the query; the first {ListedProblemsLimit} are listed",
    };

    /// <summary>
    /// Which schema the tab uses: its URL as written, with the collection and environment that fill
    /// it in. Asked again as the URL is typed or another environment chosen, and when the tab comes
    /// back to the front, since another tab may have fetched it meanwhile. A lookup in memory, so
    /// it's done here, on the UI thread.
    /// </summary>
    internal void FollowSchema(bool again = false)
    {
        if (!ShowsGraphQLBody || SchemaKey() is not { } key)
        {
            return;
        }

        if (!again && key == _schemaKey)
        {
            return;
        }

        _schemaKey = key;
        ShowSchema(_host.Schemas.Get(key));
    }

    /// <summary>A collection tab's URL as written, in its collection and environment; a plain tab's URL as typed (M30).</summary>
    private GraphQLSchemaKey? SchemaKey() => IsCollectionRequest
        ? _collection is { } collection ? GraphQLSchemaKey.For(Url, collection.Directory, SelectedEnvironment?.Name) : null
        : GraphQLSchemaKey.Unscoped(Url);

    private void ShowSchema(GraphQLCachedSchema? cached)
    {
        SchemaStatus = GraphQLIntrospection.Describe(cached, _host.Time.LocalTimeZone);
        if (!ReferenceEquals(QuerySchema, cached?.Schema))
        {
            QuerySchema = cached?.Schema;
            Docs.Schema = QuerySchema;
            CheckQuerySoon(delayed: false);
        }
    }

    private int _docsLookups;

    /// <summary>The schema documentation pane beside the query (M32).</summary>
    public GraphQLDocsViewModel Docs { get; }

    /// <summary>
    /// F1, or Ctrl+click (Cmd+click on macOS), at <paramref name="offset"/> in the query: the pane
    /// opens at what the name there is, found off the UI thread with completion's reading of the
    /// query, so a half-typed query works too. With nothing documented there, or no schema yet,
    /// the pane opens where it was and says why.
    /// </summary>
    internal async Task ShowDocsAtAsync(int offset)
    {
        if (QuerySchema is not { } schema)
        {
            _docsLookups++;
            Docs.Note = null;
            Docs.IsOpen = true;
            return;
        }

        // Two quick clicks look up two names on the thread pool, which may finish in either order:
        // the later click wins, and the earlier one's answer is dropped.
        var lookup = ++_docsLookups;
        var text = GraphQLQuery.CreateSnapshot();
        var location = await Task.Run(() => GraphQLDocs.At(text.Text, offset, schema), CancellationToken.None).ConfigureAwait(true);
        if (lookup != _docsLookups || !ReferenceEquals(schema, QuerySchema))
        {
            return;
        }

        if (location is null)
        {
            Docs.IsOpen = true;
            Docs.Note = "There's nothing under the caret the schema documents: put it on a field, an argument, a type, an enum value, or a directive.";
            return;
        }

        Docs.ShowAt(location);
    }

    /// <summary>
    /// Bruno's schema button: asks the endpoint for its schema with the introspection query, with
    /// the request's URL, headers, and auth as the tab edits them (an OAuth 2.0 token got or kept as
    /// a send gets it), through its proxy, <c>-k</c>, and timeout, off the UI thread. Cancellable.
    /// Not saved to history: the user asked for the schema, not to send the request.
    /// </summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task FetchSchemaAsync(CancellationToken cancellationToken)
    {
        if (!IsFetchingSchema && SendsGraphQL)
        {
            await FetchPlainSchemaAsync(cancellationToken).ConfigureAwait(true);
            return;
        }

        if (IsFetchingSchema || _collection is not { } collection || FileRequest is not { } request)
        {
            return;
        }

        if (!TryBuildContent(out var content, out var error))
        {
            SchemaMessage = error;
            return;
        }

        IsFetchingSchema = true;
        SchemaMessage = null;
        try
        {
            var key = GraphQLSchemaKey.For(Url, collection.Directory, SelectedEnvironment?.Name);
            var prepared = await _host.PrepareAsync(collection, request.WithContent(content), cancellationToken).ConfigureAwait(true);
            if (prepared.Request is not { } ready)
            {
                SchemaMessage = prepared.Error;
                return;
            }

            var introspection = GraphQLIntrospection.Request(ready);
            var options = introspection.Options with { AllowInvalidCertificates = AllowInvalidCertificates, Proxy = _host.Proxy };
            if (introspection.OAuth2 is { } oauth)
            {
                using var token = await Task.Run(
                    () => OAuth2Tokens.GetAsync(oauth, _host.Engine, options, _host.TokenCache, _host.Time, cancellationToken),
                    CancellationToken.None).ConfigureAwait(true);
                UiWork.Start(() => ShowTokenAsync(oauth));
                if (token.Cancelled)
                {
                    return;
                }

                if (token.Error is { } tokenError)
                {
                    SchemaMessage = tokenError
                        .Replace("The request wasn't sent.", "The schema wasn't asked for.", StringComparison.Ordinal)
                        .Replace("so the request wasn't sent.", "so the schema wasn't asked for.", StringComparison.Ordinal);
                    return;
                }

                introspection = introspection.WithOAuth2Token(token.Token);
            }

            var asking = introspection;
            var fetched = await Task.Run(() => GraphQLIntrospection.FetchAsync(_host.Engine, asking, options, cancellationToken), CancellationToken.None).ConfigureAwait(true);
            if (fetched.Cancelled)
            {
                return;
            }

            if (fetched.Schema is not { } schema)
            {
                SchemaMessage = fetched.Error;
                return;
            }

            _host.Schemas.Set(key, new GraphQLCachedSchema(schema, GraphQLIntrospection.ShownUrl(ready), _host.Time.GetUtcNow()));
            FollowSchema(again: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled while preparing: nothing was asked for.
        }
        finally
        {
            IsFetchingSchema = false;
        }
    }

    /// <summary>
    /// A plain tab's Fetch schema (M30): the introspection query with the tab's URL and every header
    /// it sends, in order and as typed, through INU's proxy, its <c>-k</c>, and its timeout, off the
    /// UI thread and cancellable. A plain tab's auth is its headers, so they carry it.
    /// </summary>
    private async Task FetchPlainSchemaAsync(CancellationToken cancellationToken)
    {
        // The query's body isn't what's asked for, so variables that aren't JSON don't stop this.
        if (!TryBuildHeadersOnly(out var request, out var options, out var error))
        {
            SchemaMessage = error;
            return;
        }

        var key = GraphQLSchemaKey.Unscoped(Url);
        IsFetchingSchema = true;
        SchemaMessage = null;
        try
        {
            var asking = GraphQLIntrospection.Request(request);
            var fetched = await Task.Run(() => GraphQLIntrospection.FetchAsync(_host.Engine, asking, options, cancellationToken), CancellationToken.None).ConfigureAwait(true);
            if (fetched.Cancelled)
            {
                return;
            }

            if (fetched.Schema is not { } schema)
            {
                SchemaMessage = fetched.Error;
                return;
            }

            _host.Schemas.Set(key, new GraphQLCachedSchema(schema, asking.Url, _host.Time.GetUtcNow()));
            FollowSchema(again: true);
        }
        finally
        {
            IsFetchingSchema = false;
        }
    }

    /// <summary>
    /// Checks the query again once typing pauses, off the UI thread, against the schema the tab has
    /// now. A check overtaken by more typing, or by another schema, is dropped unseen.
    /// </summary>
    private void CheckQuerySoon(bool delayed = true)
    {
        if (!ShowsGraphQLBody)
        {
            return;
        }

        var check = ++_queryChecks;
        UiWork.Start(() => CheckQueryAsync(check, delayed));
    }

    private async Task CheckQueryAsync(int check, bool delayed)
    {
        if (delayed)
        {
            await Task.Delay(QueryCheckDelayMs, CancellationToken.None).ConfigureAwait(true);
            if (check != _queryChecks)
            {
                return;
            }
        }

        // A snapshot shares the document's text rather than copying it, so taking one is quick.
        var text = GraphQLQuery.CreateSnapshot();
        var schema = QuerySchema;
        var problems = await Task.Run(() => GraphQLValidator.Validate(text.Text, schema), CancellationToken.None).ConfigureAwait(true);
        if (check == _queryChecks)
        {
            QueryProblems = problems;
        }
    }

    /// <summary>
    /// What can be typed at <paramref name="offset"/> in the query, worked out off the UI thread from
    /// the query as it is now and the tab's schema.
    /// </summary>
    internal async Task<GraphQLCompletion> CompleteQueryAsync(int offset)
    {
        var text = GraphQLQuery.CreateSnapshot();
        var schema = QuerySchema;
        return await Task.Run(() => GraphQLCompletions.At(text.Text, offset, schema), CancellationToken.None).ConfigureAwait(true);
    }
}
