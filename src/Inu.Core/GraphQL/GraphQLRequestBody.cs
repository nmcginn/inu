using System.Text;
using System.Text.Json;
using Inu.Core.Collections;

namespace Inu.Core.GraphQL;

/// <summary>
/// A GraphQL request body read back into its parts: the query, the variables as the body wrote them
/// (<c>null</c> when it had none, or <c>null</c>), and the operation it names, if any.
/// </summary>
public sealed record GraphQLBodyParts(string Query, string? Variables, string? OperationName);

/// <summary>
/// The JSON body a GraphQL request is sent as (PLAN §4.8), one builder for every tab that sends
/// one, so a collection's GraphQL request and a plain GraphQL tab send the same bytes for the same
/// query and variables (M30); and the reverse, telling such a body from any other JSON.
/// </summary>
public static class GraphQLRequestBody
{
    /// <summary>
    /// What Bruno sends for a GraphQL request: <c>JSON.stringify({ query, variables: JSON.parse(variables) })</c>,
    /// with comments taken out of the variables first and empty variables sent as <c>{}</c>.
    /// <c>null</c> when the variables aren't JSON.
    /// </summary>
    public static byte[]? Build(string query, string variables)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(variables);
        var text = variables.Trim().Length == 0 ? "{}" : variables;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var json = new StringBuilder("{\"query\":");
            JavaScriptJson.AppendString(json, query);
            json.Append(",\"variables\":");
            JavaScriptJson.AppendValue(json, document.RootElement);
            json.Append('}');
            return Encoding.UTF8.GetBytes(json.ToString());
        }
    }

    /// <summary>
    /// The parts of <paramref name="body"/> when it is a GraphQL request body: a JSON object with a
    /// string <c>query</c> and, at most, <c>variables</c> (an object or <c>null</c>) and
    /// <c>operationName</c> (a string or <c>null</c>), each once. Anything else, including bytes that
    /// aren't UTF-8 JSON, is <c>null</c>: a body is never taken for GraphQL on a guess.
    /// </summary>
    public static GraphQLBodyParts? Read(ReadOnlyMemory<byte> body)
    {
        var bytes = body.Span;
        if (bytes.StartsWith("﻿"u8))
        {
            return null;
        }

        // Cheap first: a GraphQL body is an object whose first name is one of three, so anything
        // else (a 20 MB JSON document from history, say) is turned away unread.
        if (bytes.IsEmpty || !MightBe(bytes))
        {
            return null;
        }

        // The JSON reader checks a string's UTF-8 only when the string is read, so check it all first.
        if (!System.Text.Unicode.Utf8.IsValid(bytes))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? query = null;
            string? variables = null;
            string? operationName = null;
            bool seenQuery = false, seenVariables = false, seenOperation = false;
            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "query" when !seenQuery && property.Value.ValueKind == JsonValueKind.String:
                        seenQuery = true;
                        query = property.Value.GetString();
                        break;
                    case "variables" when !seenVariables && property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Null:
                        seenVariables = true;
                        variables = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetRawText();
                        break;
                    case "operationName" when !seenOperation && property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                        seenOperation = true;
                        operationName = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetString();
                        break;
                    default:
                        return null;
                }
            }

            return query is null ? null : new GraphQLBodyParts(query, variables, operationName);
        }
    }

    /// <summary>How much of a body's start <see cref="MightBe"/> looks at: enough for any whitespace a person writes, and the first name.</summary>
    public const int PrefixBytes = 256;

    /// <summary>
    /// Whether a body starting with <paramref name="start"/> could be a GraphQL request body: <c>false</c>
    /// only when its start rules it out (not an object, or an object whose first name isn't
    /// <c>query</c>, <c>variables</c>, or <c>operationName</c>), so a store can pass over bodies
    /// without reading them whole. <see cref="Read"/> decides.
    /// </summary>
    public static bool MightBe(ReadOnlySpan<byte> start)
    {
        var i = SkipWhitespace(start, 0);
        if (i == start.Length)
        {
            return true;
        }

        if (start[i] != (byte)'{')
        {
            return false;
        }

        i = SkipWhitespace(start, i + 1);
        if (i == start.Length)
        {
            return true;
        }

        if (start[i] != (byte)'"')
        {
            return false;
        }

        var nameStart = i + 1;
        for (var j = nameStart; j < start.Length; j++)
        {
            switch (start[j])
            {
                case (byte)'\\':
                    // An escaped name (\u0071uery) is still JSON's query: the reader decides.
                    return true;
                case (byte)'"':
                    var name = start[nameStart..j];
                    return name.SequenceEqual("query"u8) || name.SequenceEqual("variables"u8) || name.SequenceEqual("operationName"u8);
            }
        }

        // The name runs past what was looked at.
        return true;
    }

    private static int SkipWhitespace(ReadOnlySpan<byte> bytes, int i)
    {
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            i++;
        }

        return i;
    }

    /// <summary>
    /// What a history row calls a GraphQL request (M31): the operation it runs, as the server picks
    /// it (the one <c>operationName</c> names, or the query's only one), as <c>query GetUser</c>.
    /// <c>null</c> when that operation has no name, or there isn't one to pick. A query that doesn't
    /// read is called by its <c>operationName</c>, if it has one.
    /// </summary>
    public static string? OperationLabel(GraphQLBodyParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (GraphQLParser.Parse(parts.Query).Document is not { } document)
        {
            return parts.OperationName;
        }

        var operation = Chosen(document, parts.OperationName);
        if (operation?.Name is not { } name)
        {
            return null;
        }

        var keyword = operation.Operation switch
        {
            GraphQLOperationType.Mutation => "mutation",
            GraphQLOperationType.Subscription => "subscription",
            _ => "query",
        };
        return $"{keyword} {name.Value}";
    }

    /// <summary>
    /// Whether the server runs the same operation for <paramref name="parts"/> without its
    /// <c>operationName</c>, as a GraphQL request in a collection is sent (Bruno sends none): it has
    /// none, or the query reads and its one operation is the one named.
    /// </summary>
    public static bool RunsTheSameWithoutOperationName(GraphQLBodyParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.OperationName is null)
        {
            return true;
        }

        return GraphQLParser.Parse(parts.Query).Document is { } document
            && document.Operations.Count() == 1
            && Chosen(document, parts.OperationName) is not null;
    }

    /// <summary>The operation the GraphQL spec's GetOperation picks (§6.1), or <c>null</c> where it would raise an error.</summary>
    private static GraphQLOperation? Chosen(GraphQLDocument document, string? operationName)
    {
        if (operationName is not null)
        {
            return document.Operations.FirstOrDefault(o => o.Name?.Value == operationName);
        }

        using var operations = document.Operations.GetEnumerator();
        if (!operations.MoveNext())
        {
            return null;
        }

        var only = operations.Current;
        return operations.MoveNext() ? null : only;
    }
}
