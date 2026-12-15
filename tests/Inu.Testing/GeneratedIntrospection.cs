using System.Globalization;
using System.Text.Json;

namespace Inu.Testing;

/// <summary>
/// An introspection answer of any size, as a server sends it (<c>{"data":{"__schema":…}}</c>): a
/// <c>Query</c> root with a field for each generated object type, and each type with fields that
/// take arguments, carry descriptions, and point at the next types. For what M33 keeps: a schema
/// the GitHub public schema's size, about 1,000 types, written and read back.
/// </summary>
public static class GeneratedIntrospection
{
    public static byte[] Answer(int types, int fieldsPerType = 12)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartObject("data");
            json.WriteStartObject("__schema");
            json.WriteStartObject("queryType");
            json.WriteString("name", "Query");
            json.WriteEndObject();
            json.WriteNull("mutationType");
            json.WriteNull("subscriptionType");
            json.WriteStartArray("types");

            foreach (var scalar in new[] { "String", "Int", "Boolean", "ID" })
            {
                json.WriteStartObject();
                json.WriteString("kind", "SCALAR");
                json.WriteString("name", scalar);
                json.WriteString("description", $"The built-in `{scalar}` scalar.");
                json.WriteEndObject();
            }

            json.WriteStartObject();
            json.WriteString("kind", "OBJECT");
            json.WriteString("name", "Query");
            json.WriteStartArray("fields");
            for (var i = 0; i < types; i++)
            {
                Field(json, $"type{Number(i)}", Name(i), "Finds one by its id.", withArgument: true);
            }

            json.WriteEndArray();
            json.WriteStartArray("interfaces");
            json.WriteEndArray();
            json.WriteEndObject();

            for (var i = 0; i < types; i++)
            {
                json.WriteStartObject();
                json.WriteString("kind", "OBJECT");
                json.WriteString("name", Name(i));
                json.WriteString("description", $"Generated type {Number(i)}, with **{fieldsPerType}** fields and a link to the next.");
                json.WriteStartArray("fields");
                Field(json, "id", "ID", "Its id.", withArgument: false, nonNull: true);
                for (var f = 1; f < fieldsPerType; f++)
                {
                    var points = f % 3 == 0;
                    Field(json, $"field{Number(f)}", points ? Name((i + f) % types) : "String", $"Field {Number(f)} of {Name(i)}.", withArgument: f % 2 == 0, deprecated: f == fieldsPerType - 1);
                }

                json.WriteEndArray();
                json.WriteStartArray("interfaces");
                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("directives");
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    public static string Name(int i) => $"Generated{Number(i)}";

    private static string Number(int i) => i.ToString(CultureInfo.InvariantCulture);

    private static void Field(Utf8JsonWriter json, string name, string type, string description, bool withArgument, bool nonNull = false, bool deprecated = false)
    {
        json.WriteStartObject();
        json.WriteString("name", name);
        json.WriteString("description", description);
        json.WriteStartArray("args");
        if (withArgument)
        {
            json.WriteStartObject();
            json.WriteString("name", "first");
            json.WriteString("description", "How many.");
            TypeRef(json, "Int", nonNull: false);
            json.WriteString("defaultValue", "10");
            json.WriteEndObject();
        }

        json.WriteEndArray();
        TypeRef(json, type, nonNull);
        json.WriteBoolean("isDeprecated", deprecated);
        if (deprecated)
        {
            json.WriteString("deprecationReason", "Use `id`.");
        }
        else
        {
            json.WriteNull("deprecationReason");
        }

        json.WriteEndObject();
    }

    private static void TypeRef(Utf8JsonWriter json, string name, bool nonNull)
    {
        json.WriteStartObject("type");
        if (nonNull)
        {
            json.WriteString("kind", "NON_NULL");
            json.WriteNull("name");
            json.WriteStartObject("ofType");
        }

        json.WriteString("kind", name is "String" or "Int" or "Boolean" or "ID" ? "SCALAR" : "OBJECT");
        json.WriteString("name", name);
        json.WriteNull("ofType");
        if (nonNull)
        {
            json.WriteEndObject();
        }

        json.WriteEndObject();
    }
}
