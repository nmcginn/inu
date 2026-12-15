using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Inu.Testing;

/// <summary>
/// A schema the GitHub public schema's size (about 1,000 types; M32's acceptance), generated rather
/// than copied: an introspection answer, as a server sends it, with objects, interfaces, unions,
/// enums, input objects, arguments with defaults, deprecations, Markdown descriptions, and query,
/// mutation, and subscription roots.
/// </summary>
public static class LargeSchema
{
    private static readonly string[] Nouns =
        ["Repository", "Issue", "PullRequest", "Commit", "Organization", "Team", "Project", "Discussion", "Release", "Workflow", "Sponsor", "Package", "Gist", "Label", "Milestone", "Deployment", "Check", "Review", "Comment", "Reaction"];

    private static readonly string[] Words =
        ["id", "name", "title", "body", "createdAt", "updatedAt", "url", "state", "number", "author", "owner", "viewerCanUpdate", "description", "isArchived", "totalCount", "slug"];

    /// <summary>The introspection answer, <c>{"data":{"__schema":…}}</c>, with <paramref name="types"/> types of its own besides the roots and scalars.</summary>
    public static string Introspection(int types)
    {
        var names = Enumerable.Range(0, types).Select(Name).ToList();
        string Kind(int i) => (i % 20) switch
        {
            < 12 => "OBJECT",
            < 15 => "ENUM",
            < 18 => "INPUT_OBJECT",
            18 => "INTERFACE",
            _ => "UNION",
        };

        var objects = Enumerable.Range(0, types).Where(i => Kind(i) == "OBJECT").ToList();
        var interfaces = Enumerable.Range(0, types).Where(i => Kind(i) == "INTERFACE").ToList();
        var inputs = Enumerable.Range(0, types).Where(i => Kind(i) is "ENUM" or "INPUT_OBJECT").ToList();

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartObject("data");
            json.WriteStartObject("__schema");
            json.WriteStartObject("queryType");
            json.WriteString("name", "Query");
            json.WriteEndObject();
            json.WriteStartObject("mutationType");
            json.WriteString("name", "Mutation");
            json.WriteEndObject();
            json.WriteStartObject("subscriptionType");
            json.WriteString("name", "Subscription");
            json.WriteEndObject();
            json.WriteStartArray("types");

            foreach (var scalar in new[] { "String", "Int", "Boolean", "ID", "Float", "DateTime", "URI" })
            {
                json.WriteStartObject();
                json.WriteString("kind", "SCALAR");
                json.WriteString("name", scalar);
                json.WriteString("description", $"The `{scalar}` scalar.");
                json.WriteEndObject();
            }

            foreach (var root in new[] { "Query", "Mutation", "Subscription" })
            {
                json.WriteStartObject();
                json.WriteString("kind", "OBJECT");
                json.WriteString("name", root);
                json.WriteString("description", $"The {root.ToLowerInvariant()} root.");
                json.WriteStartArray("fields");
                foreach (var i in objects.Take(root == "Query" ? 200 : 40))
                {
                    var field = char.ToLowerInvariant(names[i][0]) + names[i][1..];
                    Field(json, root == "Mutation" ? "update" + names[i] : field, $"Look up a **{names[i]}** by `id`. See https://docs.example.test/{field}.", names[i], nonNull: false, deprecated: i % 50 == 0, arguments: [("id", "ID", true, null), ("first", "Int", false, "20")]);
                }

                json.WriteEndArray();
                json.WriteStartArray("interfaces");
                json.WriteEndArray();
                json.WriteEndObject();
            }

            for (var i = 0; i < types; i++)
            {
                json.WriteStartObject();
                json.WriteString("kind", Kind(i));
                json.WriteString("name", names[i]);
                json.WriteString("description", $"A {names[i]}, number {i}.\n\nIts fields are _generated_; see [the guide](https://docs.example.test/types/{i}).");
                switch (Kind(i))
                {
                    case "OBJECT":
                    case "INTERFACE":
                        json.WriteStartArray("fields");
                        for (var f = 0; f < 10; f++)
                        {
                            var target = objects[(i + f + 1) % objects.Count];
                            var leaf = f < 5;
                            Field(
                                json,
                                Words[(i + f) % Words.Length] + (f >= Words.Length ? f.ToString(CultureInfo.InvariantCulture) : ""),
                                f % 3 == 0 ? $"The {Words[(i + f) % Words.Length]} of this {names[i]}." : null,
                                leaf ? "String" : names[target],
                                nonNull: f % 2 == 0,
                                deprecated: f == 9,
                                arguments: leaf ? [] : [("first", "Int", false, "10"), ("orderBy", names[inputs[(i + f) % inputs.Count]], false, null)],
                                list: f == 7);
                        }

                        json.WriteEndArray();
                        json.WriteStartArray("interfaces");
                        if (Kind(i) == "OBJECT" && interfaces.Count > 0)
                        {
                            NamedRef(json, "INTERFACE", names[interfaces[i % interfaces.Count]]);
                        }

                        json.WriteEndArray();
                        if (Kind(i) == "INTERFACE")
                        {
                            json.WriteStartArray("possibleTypes");
                            foreach (var o in objects.Where(o => interfaces[o % interfaces.Count] == i))
                            {
                                NamedRef(json, "OBJECT", names[o]);
                            }

                            json.WriteEndArray();
                        }

                        break;
                    case "UNION":
                        json.WriteStartArray("possibleTypes");
                        for (var m = 0; m < 4; m++)
                        {
                            NamedRef(json, "OBJECT", names[objects[(i + m * 7) % objects.Count]]);
                        }

                        json.WriteEndArray();
                        break;
                    case "ENUM":
                        json.WriteStartArray("enumValues");
                        for (var v = 0; v < 6; v++)
                        {
                            json.WriteStartObject();
                            json.WriteString("name", $"{names[i].ToUpperInvariant()}_{v}");
                            json.WriteString("description", $"Value {v}.");
                            json.WriteBoolean("isDeprecated", v == 5);
                            if (v == 5)
                            {
                                json.WriteString("deprecationReason", "Use the others.");
                            }
                            else
                            {
                                json.WriteNull("deprecationReason");
                            }

                            json.WriteEndObject();
                        }

                        json.WriteEndArray();
                        break;
                    case "INPUT_OBJECT":
                        json.WriteStartArray("inputFields");
                        for (var f = 0; f < 5; f++)
                        {
                            InputValue(json, Words[(i + f) % Words.Length], f == 0 ? "ID" : "String", f == 0, f == 1 ? "\"asc\"" : null);
                        }

                        json.WriteEndArray();
                        break;
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("directives");
            json.WriteStartObject();
            json.WriteString("name", "include");
            json.WriteString("description", "Directs the executor to include this field or fragment only when the `if` argument is true.");
            json.WriteStartArray("locations");
            json.WriteStringValue("FIELD");
            json.WriteStringValue("FRAGMENT_SPREAD");
            json.WriteStringValue("INLINE_FRAGMENT");
            json.WriteEndArray();
            json.WriteStartArray("args");
            InputValue(json, "if", "Boolean", true, null);
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Name(int i) => $"{Nouns[i % Nouns.Length]}{(i / Nouns.Length).ToString(CultureInfo.InvariantCulture)}";

    private static void Field(Utf8JsonWriter json, string name, string? description, string type, bool nonNull, bool deprecated, (string Name, string Type, bool NonNull, string? Default)[] arguments, bool list = false)
    {
        json.WriteStartObject();
        json.WriteString("name", name);
        if (description is null)
        {
            json.WriteNull("description");
        }
        else
        {
            json.WriteString("description", description);
        }

        json.WriteStartArray("args");
        foreach (var (argument, argumentType, required, defaultValue) in arguments)
        {
            InputValue(json, argument, argumentType, required, defaultValue);
        }

        json.WriteEndArray();
        json.WritePropertyName("type");
        TypeRef(json, type, nonNull, list);
        json.WriteBoolean("isDeprecated", deprecated);
        if (deprecated)
        {
            json.WriteString("deprecationReason", "Use something newer.");
        }
        else
        {
            json.WriteNull("deprecationReason");
        }

        json.WriteEndObject();
    }

    private static void InputValue(Utf8JsonWriter json, string name, string type, bool nonNull, string? defaultValue)
    {
        json.WriteStartObject();
        json.WriteString("name", name);
        json.WriteNull("description");
        json.WritePropertyName("type");
        TypeRef(json, type, nonNull, list: false);
        if (defaultValue is null)
        {
            json.WriteNull("defaultValue");
        }
        else
        {
            json.WriteString("defaultValue", defaultValue);
        }

        json.WriteEndObject();
    }

    private static void TypeRef(Utf8JsonWriter json, string name, bool nonNull, bool list)
    {
        json.WriteStartObject();
        if (nonNull)
        {
            json.WriteString("kind", "NON_NULL");
            json.WriteNull("name");
            json.WritePropertyName("ofType");
            TypeRef(json, name, nonNull: false, list);
        }
        else if (list)
        {
            json.WriteString("kind", "LIST");
            json.WriteNull("name");
            json.WritePropertyName("ofType");
            TypeRef(json, name, nonNull: true, list: false);
        }
        else
        {
            json.WriteString("kind", "OBJECT");
            json.WriteString("name", name);
        }

        json.WriteEndObject();
    }

    private static void NamedRef(Utf8JsonWriter json, string kind, string name)
    {
        json.WriteStartObject();
        json.WriteString("kind", kind);
        json.WriteString("name", name);
        json.WriteEndObject();
    }
}
