using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.Http;

namespace Inu.Core.GraphQL;

/// <summary>What asking a server for its schema came to: the schema, why there's none, or cancelled.</summary>
public sealed record GraphQLIntrospectionResult(GraphQLSchema? Schema, string? Error, bool Cancelled = false);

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
        return Read(result, request.Url);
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
        return Read(result, ShownUrl(request));
    }

    /// <summary>The request's URL as INU shows it: an API key's or a token's value in the query left out (decisions 131, 133).</summary>
    public static string ShownUrl(PreparedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return QueryRedaction.Redact(request.Url, request.SecretQueryParameters);
    }

    /// <summary>The schema in <paramref name="result"/>, the answer to the introspection query sent to <paramref name="url"/>.</summary>
    public static GraphQLIntrospectionResult Read(SendResult result, string url)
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

        return new(read.Schema, null);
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

    /// <summary>What a tab says about the schema it checks with: where from and when, in <paramref name="zone"/>'s time, and how many types.</summary>
    public static string Describe(GraphQLCachedSchema? cached, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (cached is null)
        {
            return "No schema yet: Fetch schema asks the endpoint for one, with this request's headers and auth. Until then, only the query's syntax is checked.";
        }

        var types = cached.Schema.Types.Count(t => !t.Name.StartsWith("__", StringComparison.Ordinal));
        var at = TimeZoneInfo.ConvertTime(cached.FetchedAt, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return $"Schema from {cached.Endpoint}, fetched {at}: {types.ToString(CultureInfo.InvariantCulture)} types.";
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
/// The schemas fetched while INU runs, by endpoint and environment (decision 137): every tab for the
/// same pair shares one, and fetching again replaces it. Kept in memory only, so a schema is never
/// older than this run of INU.
/// </summary>
public sealed class GraphQLSchemaCache
{
    private readonly ConcurrentDictionary<GraphQLSchemaKey, GraphQLCachedSchema> _schemas = new();

    public GraphQLCachedSchema? Get(GraphQLSchemaKey key) => _schemas.GetValueOrDefault(key);

    public void Set(GraphQLSchemaKey key, GraphQLCachedSchema schema)
    {
        ArgumentNullException.ThrowIfNull(key);
        _schemas[key] = schema;
    }

    public bool Forget(GraphQLSchemaKey key) => _schemas.TryRemove(key, out _);
}
