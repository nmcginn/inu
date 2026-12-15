using System.Globalization;
using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.Http;

namespace Inu.Core.GraphQL;

/// <summary>What asking a server for its schema came to: the schema, why there's none, or cancelled.</summary>
/// <param name="PackedAnswer">With a schema, the server's answer as <see cref="GraphQLSchemaStore"/> keeps it.</param>
public sealed record GraphQLIntrospectionResult(GraphQLSchema? Schema, string? Error, bool Cancelled = false, ReadOnlyMemory<byte> PackedAnswer = default);

/// <summary>
/// Asking a GraphQL endpoint for its schema (PLAN §4.8, decision 137): only when the user asks, with
/// the request's own URL, headers, and auth, as Bruno's schema button asks.
/// </summary>
public static class GraphQLIntrospection
{
    /// <summary>
    /// graphql-js 16's <c>getIntrospectionQuery()</c> with its defaults, which Bruno sends: descriptions
    /// and deprecations, and nothing a server older than the October 2021 spec would refuse.
    /// </summary>
    public const string Query = """
        query IntrospectionQuery {
          __schema {
            queryType { name }
            mutationType { name }
            subscriptionType { name }
            types {
              ...FullType
            }
            directives {
              name
              description
              locations
              args {
                ...InputValue
              }
            }
          }
        }

        fragment FullType on __Type {
          kind
          name
          description
          fields(includeDeprecated: true) {
            name
            description
            args {
              ...InputValue
            }
            type {
              ...TypeRef
            }
            isDeprecated
            deprecationReason
          }
          inputFields {
            ...InputValue
          }
          interfaces {
            ...TypeRef
          }
          enumValues(includeDeprecated: true) {
            name
            description
            isDeprecated
            deprecationReason
          }
          possibleTypes {
            ...TypeRef
          }
        }

        fragment InputValue on __InputValue {
          name
          description
          type { ...TypeRef }
          defaultValue
        }

        fragment TypeRef on __Type {
          kind
          name
          ofType {
            kind
            name
            ofType {
              kind
              name
              ofType {
                kind
                name
                ofType {
                  kind
                  name
                  ofType {
                    kind
                    name
                    ofType {
                      kind
                      name
                      ofType {
                        kind
                        name
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """;

    /// <summary>The body sent: <c>{"query": …}</c>, as <c>JSON.stringify</c> writes it.</summary>
    public static ReadOnlyMemory<byte> Body { get; } = BuildBody();

    private static byte[] BuildBody()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("query", Query);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The schema request for a prepared GraphQL request: <c>POST</c> to its URL with every header row
    /// it sends (its own, the collection's and folders', INU's defaults, its auth) and the
    /// introspection query as its JSON body, <c>Content-Type: application/json</c> in place of any
    /// other, and <c>Content-Length</c> following. Its OAuth 2.0 token, if it needs one, is still to get.
    /// </summary>
    public static PreparedRequest Request(PreparedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = Body;
        var headers = new List<PreparedHeader>();
        var typeAt = -1;
        foreach (var header in request.Headers)
        {
            if (header.Enabled && header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                if (typeAt < 0)
                {
                    typeAt = headers.Count;
                    headers.Add(header with { Value = "application/json" });
                }

                continue;
            }

            if (header.Role == PreparedHeaderRole.ContentLength)
            {
                if (typeAt < 0)
                {
                    typeAt = headers.Count;
                    headers.Add(new PreparedHeader("Content-Type", "application/json", true, PreparedHeaderRole.Default));
                }

                headers.Add(header with { Value = body.Length.ToString(CultureInfo.InvariantCulture) });
                continue;
            }

            headers.Add(header);
        }

        if (typeAt < 0)
        {
            headers.Add(new PreparedHeader("Content-Type", "application/json", true, PreparedHeaderRole.Default));
        }

        return request with
        {
            Method = "POST",
            Headers = headers,
            Body = body,
            BodyProblem = null,
            Options = request.Options with { DecodeContent = true },
        };
    }

    /// <summary>
    /// The schema request for a tab that isn't a collection's (M30), from the request its editor
    /// describes: <c>POST</c> to its URL with every header it sends, in order and as typed, the
    /// introspection query as its JSON body, <c>Content-Type: application/json</c> in place of the
    /// first and any other left out, and <c>Content-Length</c> fitting the body, added before any
    /// <c>Content-Type</c> it had to add if the request had none.
    /// </summary>
    public static RequestSpec Request(RequestSpec request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = Body;
        var length = body.Length.ToString(CultureInfo.InvariantCulture);
        var headers = new List<HttpHeader>();
        bool type = false, framed = false;
        foreach (var header in request.Headers)
        {
            if (header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                if (!type)
                {
                    type = true;
                    headers.Add(header with { Value = "application/json" });
                }

                continue;
            }

            if (header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (!framed)
                {
                    framed = true;
                    headers.Add(header with { Value = length });
                }

                continue;
            }

            headers.Add(header);
        }

        if (!framed)
        {
            headers.Add(new HttpHeader("Content-Length", length));
        }

        if (!type)
        {
            headers.Add(new HttpHeader("Content-Type", "application/json"));
        }

        return new RequestSpec("POST", request.Url, headers, body);
    }

    /// <summary>Sends a plain tab's schema request (<see cref="Request(RequestSpec)"/>) and reads the schema from what comes back.</summary>
    public static async Task<GraphQLIntrospectionResult> FetchAsync(RequestEngine engine, RequestSpec request, SendOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        using var result = await engine.SendAsync(request, options with { DecodeContent = true }, cancellationToken).ConfigureAwait(false);
        return Read(result, request.Url, cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="request"/>, a schema request with any token it needs, and reads the schema
    /// from what comes back. Every failure is a sentence naming the URL (a secret query parameter's
    /// value left out) and what to check; none is thrown.
    /// </summary>
    public static async Task<GraphQLIntrospectionResult> FetchAsync(RequestEngine engine, PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        using var result = await engine.SendAsync(request.ToRequestSpec(), options, cancellationToken).ConfigureAwait(false);
        return Read(result, ShownUrl(request), cancellationToken);
    }

    /// <summary>The request's URL as INU shows it: an API key's or a token's value in the query left out (decisions 131, 133).</summary>
    public static string ShownUrl(PreparedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return QueryRedaction.Redact(request.Url, request.SecretQueryParameters);
    }

    /// <summary>
    /// The schema in <paramref name="result"/>, the answer to the introspection query sent to
    /// <paramref name="url"/>. Cancelled while the answer is read or packed, it's cancelled: a
    /// schema the user stopped waiting for isn't used or kept.
    /// </summary>
    public static GraphQLIntrospectionResult Read(SendResult result, string url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Outcome == SendOutcome.Cancelled)
        {
            return new(null, null, Cancelled: true);
        }

        var failed = $"Fetching the schema from {url} failed";
        if (!result.Succeeded || result.Response is not { } response)
        {
            return new(null, $"{failed}: {result.ErrorMessage}");
        }

        var status = $"{response.StatusCode.ToString(CultureInfo.InvariantCulture)} {response.ReasonPhrase}".TrimEnd();
        using var json = ParseJson(response.Body);
        var root = json?.RootElement;
        if (response.StatusCode is < 200 or >= 300)
        {
            var said = root is { } r && GraphQLSchema.FromIntrospection(r).Error is { } e && e.StartsWith("it answered with", StringComparison.Ordinal) ? $" ({e["it answered ".Length..]})" : "";
            var hint = response.StatusCode switch
            {
                401 or 403 => " The schema is asked for with the request's own headers and auth: check them, or its environment.",
                404 or 405 => " Check that the URL is the GraphQL endpoint.",
                _ => "",
            };
            return new(null, $"{failed}: it answered {status}{said}.{hint}");
        }

        if (root is not { } answer)
        {
            var html = response.HeaderValues("Content-Type").Any(v => v.Contains("html", StringComparison.OrdinalIgnoreCase));
            return new(null, $"{failed}: it answered {status} with a body that isn't JSON.{(html ? " It's a web page: check that the URL is the GraphQL endpoint." : "")}");
        }

        var read = GraphQLSchema.FromIntrospection(answer);
        if (read.Schema is null)
        {
            var hint = read.Error!.StartsWith("it answered with", StringComparison.Ordinal) ? " The server may have introspection turned off, or want other headers or auth." : "";
            return new(null, $"{failed}: {read.Error}.{hint}");
        }

        // Packed here, on the thread that read the answer, so a tab never holds the answer itself.
        try
        {
            using var answerBytes = response.Body.OpenRead();
            var packed = GraphQLSchemaStore.Pack(answerBytes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new(read.Schema, null, PackedAnswer: packed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(null, null, Cancelled: true);
        }
    }

    private static JsonDocument? ParseJson(MessageBody body)
    {
        if (body.IsEmpty)
        {
            return null;
        }

        try
        {
            using var stream = body.OpenRead();
            return JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a tab says about the schema it checks with: where from, how long ago (as of
    /// <paramref name="now"/>) and when, in <paramref name="zone"/>'s time, and how many types.
    /// </summary>
    public static string Describe(GraphQLCachedSchema? cached, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (cached is null)
        {
            return "No schema yet: Fetch schema asks the endpoint for one, with this request's headers and auth. Until then, only the query's syntax is checked.";
        }

        var types = cached.Schema.Types.Count(t => !t.Name.StartsWith("__", StringComparison.Ordinal));
        var at = TimeZoneInfo.ConvertTime(cached.FetchedAt, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return $"Schema from {cached.Endpoint}, fetched {Ago(now - cached.FetchedAt)} ({at}): {types.ToString(CultureInfo.InvariantCulture)} types.";
    }

    /// <summary>"just now", "5 minutes ago", "2 days ago": the largest whole unit, as a person says it.</summary>
    public static string Ago(TimeSpan elapsed)
    {
        // A clock set back since the fetch is no reason to say "in 3 minutes".
        static string Of(long n, string unit) => $"{n.ToString(CultureInfo.InvariantCulture)} {unit}{(n == 1 ? "" : "s")} ago";
        return elapsed switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalHours: < 1 } => Of((long)elapsed.TotalMinutes, "minute"),
            { TotalDays: < 1 } => Of((long)elapsed.TotalHours, "hour"),
            _ => Of((long)elapsed.TotalDays, "day"),
        };
    }
}

/// <summary>
/// Which schema a request checks with (PLAN §4.8): its endpoint, the URL with its variables filled in,
/// and its environment, the collection's folder and the environment chosen there, since another
/// environment can send other headers or auth, and so see another schema.
/// </summary>
public sealed record GraphQLSchemaKey(string Endpoint, string Environment)
{
    /// <summary>The key for a collection request sent to <paramref name="endpoint"/> with <paramref name="environment"/> chosen (or none) in the collection at <paramref name="collectionRoot"/>.</summary>
    public static GraphQLSchemaKey For(string endpoint, string collectionRoot, string? environment) =>
        new(endpoint, $"{collectionRoot}\n{environment}");

    /// <summary>
    /// The key for a tab that isn't a collection's (M30): its URL as typed, with no variables to fill
    /// in and no environment. Never the same as a collection's key, whose environment part always
    /// names the collection's folder.
    /// </summary>
    public static GraphQLSchemaKey Unscoped(string endpoint) => new(endpoint, "");
}

public sealed record GraphQLCachedSchema(GraphQLSchema Schema, string Endpoint, DateTimeOffset FetchedAt);

/// <summary>
/// The schemas INU has, by endpoint and environment (decision 137): every tab for the same pair
/// shares one, and fetching again replaces it. With a store (M33, decision 148), a fetched schema
/// is also kept there, and one kept by an earlier run is read from it the first time a tab asks
/// for its key, off the caller's thread, never at startup. Writes to the store run one at a time,
/// in the order they were asked for, so a forget can't be overtaken by the save before it.
/// </summary>
public sealed class GraphQLSchemaCache
{
    private static readonly Task<string?> NothingToRead = Task.FromResult<string?>(null);

    /// <summary>Guards everything below, so a read's result is checked and published in one step against a fetch or forget.</summary>
    private readonly Lock _gate = new();
    private readonly Dictionary<GraphQLSchemaKey, GraphQLCachedSchema> _schemas = [];
    private readonly Dictionary<GraphQLSchemaKey, Task<string?>> _reads = [];

    /// <summary>Counts each key's fetches and forgets, so a read of the store one overtook doesn't put back what it replaced.</summary>
    private readonly Dictionary<GraphQLSchemaKey, long> _revisions = [];
    private readonly IGraphQLSchemaStore? _store;

    /// <summary>The last write asked of the store; each new one starts after it.</summary>
    private Task _writes = Task.CompletedTask;

    public GraphQLSchemaCache(IGraphQLSchemaStore? store = null)
    {
        _store = store;
    }

    /// <summary>Whether a fetched schema outlasts this run of INU: there's somewhere to keep it.</summary>
    public bool KeepsSchemas => _store is not null;

    /// <summary>The schema in memory for <paramref name="key"/>. A lookup, cheap enough for the UI thread; one still in the store needs <see cref="ReadAsync"/> first.</summary>
    public GraphQLCachedSchema? Get(GraphQLSchemaKey key)
    {
        lock (_gate)
        {
            return _schemas.GetValueOrDefault(key);
        }
    }

    /// <summary>
    /// Reads the schema kept for <paramref name="key"/> by an earlier run into memory, once per key
    /// however many tabs ask, on the thread pool. Returns a note when there was one that couldn't
    /// be read (it has been forgotten), or the store couldn't be read; then the next ask tries again.
    /// </summary>
    public Task<string?> ReadAsync(GraphQLSchemaKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        TaskCompletionSource<string?> read;
        long revision;
        lock (_gate)
        {
            if (_store is null || _schemas.ContainsKey(key))
            {
                return NothingToRead;
            }

            if (_reads.TryGetValue(key, out var reading))
            {
                return reading;
            }

            // Installed before the read starts, so however fast it ends, it finds itself here.
            read = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _reads[key] = read.Task;
            revision = _revisions.GetValueOrDefault(key);
        }

        _ = Task.Run(() => ReadFromStoreAsync(key, revision, read));
        return read.Task;
    }

    private async Task ReadFromStoreAsync(GraphQLSchemaKey key, long revision, TaskCompletionSource<string?> read)
    {
        GraphQLStoredSchemaRead found;
        try
        {
            found = await _store!.GetAsync(key, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // A bug, not an expected failure (those are values): the caller sees it.
            lock (_gate)
            {
                Withdraw(key, read.Task);
            }

            read.SetException(e);
            return;
        }

        string? note;
        lock (_gate)
        {
            // A fetch or forget of this key since the read began wins; another key's doesn't matter.
            var current = _revisions.GetValueOrDefault(key) == revision;
            if (current && found.Schema is { } kept)
            {
                _schemas.TryAdd(key, kept);
            }

            note = current ? found.Note : null;
            if (note is not null)
            {
                Withdraw(key, read.Task);
            }
        }

        read.SetResult(note);
    }

    /// <summary>Lets the next ask read the store again, unless a fetch or forget has put its own mark there since. Called holding the gate.</summary>
    private void Withdraw(GraphQLSchemaKey key, Task<string?> read)
    {
        if (_reads.TryGetValue(key, out var there) && ReferenceEquals(there, read))
        {
            _reads.Remove(key);
        }
    }

    /// <summary>Uses <paramref name="schema"/> for <paramref name="key"/> from now on, in memory only.</summary>
    public void Set(GraphQLSchemaKey key, GraphQLCachedSchema schema)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(schema);
        lock (_gate)
        {
            _revisions[key] = _revisions.GetValueOrDefault(key) + 1;
            _schemas[key] = schema;
            _reads[key] = NothingToRead;
        }
    }

    /// <summary>
    /// Uses <paramref name="schema"/> for <paramref name="key"/> from now on, at once, and keeps it
    /// in the store with its packed answer, on the thread pool, after any write asked for before.
    /// Returns why it couldn't be kept, or <c>null</c>.
    /// </summary>
    public Task<string?> KeepAsync(GraphQLSchemaKey key, GraphQLCachedSchema schema, ReadOnlyMemory<byte> packedAnswer, CancellationToken cancellationToken)
    {
        Set(key, schema);
        return _store is { } store && !packedAnswer.IsEmpty
            ? Write(() => store.SaveAsync(key, schema, packedAnswer, cancellationToken))
            : NothingToRead;
    }

    /// <summary>
    /// Stops using the schema for <paramref name="key"/>, at once, and drops it from the store, on
    /// the thread pool, after any write asked for before. Returns why the store couldn't drop it, or <c>null</c>.
    /// </summary>
    public Task<string?> ForgetAsync(GraphQLSchemaKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            _revisions[key] = _revisions.GetValueOrDefault(key) + 1;
            _schemas.Remove(key);
            _reads[key] = NothingToRead;
        }

        return _store is { } store ? Write(() => store.ForgetAsync(key, cancellationToken)) : NothingToRead;
    }

    /// <summary>
    /// Finishes when every write asked of the store so far has, so closing INU doesn't cut off a
    /// schema it showed as fetched, or a forget. Each write is bounded by the database's busy timeout.
    /// </summary>
    public Task WhenWrittenAsync()
    {
        lock (_gate)
        {
            return _writes;
        }
    }

    private Task<string?> Write(Func<Task<string?>> write)
    {
        lock (_gate)
        {
            var written = AfterAsync(_writes, write);
            _writes = written;
            return written;
        }
    }

    private static async Task<string?> AfterAsync(Task before, Func<Task<string?>> write)
    {
        // The one before's outcome is its own caller's to see; this one only waits its turn.
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await Task.Run(write).ConfigureAwait(false);
    }
}
