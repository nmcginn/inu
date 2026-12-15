using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using HotChocolate;
using HotChocolate.Execution;
using Inu.Core.GraphQL;
using Microsoft.Extensions.DependencyInjection;

namespace Inu.Testing;

/// <summary>
/// The GraphQL fixture (PLAN's testing strategy, decision 137): a real Hot Chocolate executor over
/// <see cref="Sdl"/>, answering at a path on the loopback server as a GraphQL endpoint does. Every
/// field resolves to null; what's tested is the schema it describes, which is what INU asks for.
/// </summary>
public sealed class GraphQLFixtureServer
{
    /// <summary>The fixture schema: an interface, a union, enums with a deprecated value, input objects, defaults, and a deprecated field.</summary>
    public const string Sdl = """
        "Something with an id."
        interface Node {
          id: ID!
        }

        "A person who can sign in."
        type User implements Node {
          id: ID!
          name: String!
          email: String
          username: String @deprecated(reason: "Use name.")
          role: Role!
          posts(first: Int = 10, after: String): [Post!]!
          friends: [User!]!
        }

        type Post implements Node {
          id: ID!
          title: String!
          author: User!
          tags: [String!]!
        }

        enum Role {
          ADMIN
          EDITOR
          VIEWER
          GUEST @deprecated(reason: "No longer used.")
        }

        input UserFilter {
          role: Role
          nameContains: String
          ids: [ID!]
        }

        input CreateUserInput {
          name: String!
          email: String
          role: Role = VIEWER
        }

        union SearchResult = User | Post

        type Query {
          "The signed-in user."
          me: User
          user(id: ID!): User
          users(filter: UserFilter, first: Int = 20, active: Boolean): [User!]!
          node(id: ID!): Node
          search(text: String!): [SearchResult!]!
        }

        type Mutation {
          createUser(input: CreateUserInput!): User!
          deleteUser(id: ID!): Boolean!
        }
        """;

    private static readonly Lazy<Task<IRequestExecutor>> Executor = new(BuildAsync);
    private static readonly Lazy<Task<GraphQLSchema>> FixtureSchema = new(ReadSchemaAsync);

    private readonly ConcurrentQueue<string> _requests = new();

    public GraphQLFixtureServer(LoopbackServer server, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        Path = path ?? $"/graphql/{Guid.NewGuid():N}";
        Url = server.Url(Path);
        server.Route(Path, async context =>
        {
            var raw = await LoopbackServer.RawRequestAsync(context).ConfigureAwait(false);
            var request = Encoding.UTF8.GetString(raw);
            _requests.Enqueue(request);
            var (status, contentType, body) = await AnswerAsync(request).ConfigureAwait(false);
            context.Response.StatusCode = status;
            context.Response.ContentType = contentType;
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.ContentLength = bytes.Length;
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        });
    }

    public string Path { get; }

    /// <summary><c>http://127.0.0.1:port/graphql/…</c>.</summary>
    public string Url { get; }

    /// <summary>When set, a request without exactly this <c>Authorization</c> header is answered 401.</summary>
    public string? RequiredAuthorization { get; set; }

    /// <summary>Answers every query with the error Hot Chocolate gives when introspection is turned off.</summary>
    public bool IntrospectionOff { get; set; }

    /// <summary>When set, the answer to every query: a schema other than <see cref="Sdl"/>, such as <see cref="LargeSchema"/>'s.</summary>
    public string? Answer { get; set; }

    /// <summary>Answers with a web page, as a URL that isn't the endpoint might.</summary>
    public bool AnswersWithPage { get; set; }

    /// <summary>Every request so far, as it arrived: request line, headers, and body.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    public int Count => _requests.Count;

    /// <summary>The fixture's schema as INU reads it from the executor's answer to its introspection query.</summary>
    public static Task<GraphQLSchema> SchemaAsync() => FixtureSchema.Value;

    /// <summary>The executor's answer to a query, as JSON.</summary>
    public static async Task<string> ExecuteAsync(string query)
    {
        var executor = await Executor.Value.ConfigureAwait(false);
        var result = await executor.ExecuteAsync(query).ConfigureAwait(false);
        return result.ToJson();
    }

    private async Task<(int Status, string ContentType, string Body)> AnswerAsync(string request)
    {
        if (AnswersWithPage)
        {
            return (200, "text/html; charset=utf-8", "<!doctype html><html><body>Welcome</body></html>");
        }

        if (RequiredAuthorization is { } required && !request.Contains($"\r\nAuthorization: {required}\r\n", StringComparison.Ordinal))
        {
            return (401, "application/json", """{"errors":[{"message":"The current user is not authorized to access this resource."}]}""");
        }

        if (IntrospectionOff)
        {
            return (200, "application/json", """{"errors":[{"message":"Introspection is not allowed for the current request.","extensions":{"code":"HC0046"}}]}""");
        }

        if (Answer is { } answer)
        {
            return (200, "application/json", answer);
        }

        var body = request[(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        string query;
        try
        {
            using var json = JsonDocument.Parse(body);
            query = json.RootElement.GetProperty("query").GetString() ?? "";
        }
        catch (JsonException)
        {
            return (400, "application/json", """{"errors":[{"message":"The request body isn't JSON."}]}""");
        }

        return (200, "application/graphql-response+json", await ExecuteAsync(query).ConfigureAwait(false));
    }

    private static async Task<IRequestExecutor> BuildAsync() =>
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(Sdl)
            .UseField(_ => context =>
            {
                context.Result = null;
                return default;
            })
            .BuildRequestExecutorAsync()
            .ConfigureAwait(false);

    private static async Task<GraphQLSchema> ReadSchemaAsync()
    {
        using var json = JsonDocument.Parse(await ExecuteAsync(GraphQLIntrospection.Query).ConfigureAwait(false));
        return GraphQLSchema.FromIntrospection(json.RootElement).Schema
            ?? throw new InvalidOperationException("The fixture's introspection answer didn't read as a schema.");
    }
}
