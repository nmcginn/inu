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

        // Cheap first: a GraphQL body is an object, so anything else is turned away unread.
        var start = 0;
        while (start < bytes.Length && bytes[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            start++;
        }

        // The JSON reader checks a string's UTF-8 only when the string is read, so check it all first.
        if (start == bytes.Length || bytes[start] != (byte)'{' || !System.Text.Unicode.Utf8.IsValid(bytes))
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
}
