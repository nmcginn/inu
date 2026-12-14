using System.Text.Json;

namespace Inu.Core.GraphQL;

public enum GraphQLTypeKind
{
    Scalar,
    ObjectType,
    Interface,
    Union,
    Enum,
    InputObject,
}

/// <summary>A type reference as introspection gives it: a named type, wrapped in lists and non-nulls.</summary>
public sealed record GraphQLTypeRef(GraphQLTypeRefKind Kind, string? Name, GraphQLTypeRef? OfType)
{
    public static GraphQLTypeRef Named(string name) => new(GraphQLTypeRefKind.Named, name, null);

    /// <summary>The named type inside any lists and non-nulls.</summary>
    public string NamedType => Kind == GraphQLTypeRefKind.Named ? Name! : OfType!.NamedType;

    public bool IsNonNull => Kind == GraphQLTypeRefKind.NonNull;

    /// <summary>Without its outermost <c>!</c>.</summary>
    public GraphQLTypeRef Nullable => IsNonNull ? OfType! : this;

    /// <summary><c>[User!]!</c>, as GraphQL writes it.</summary>
    public override string ToString() => Kind switch
    {
        GraphQLTypeRefKind.NonNull => $"{OfType}!",
        GraphQLTypeRefKind.List => $"[{OfType}]",
        _ => Name!,
    };
}

public enum GraphQLTypeRefKind
{
    Named,
    List,
    NonNull,
}

public sealed record GraphQLFieldDefinition(string Name, string? Description, IReadOnlyList<GraphQLInputValue> Arguments, GraphQLTypeRef Type, bool IsDeprecated, string? DeprecationReason);

/// <summary>An argument, or an input object's field.</summary>
/// <param name="DefaultValue">As the server writes it in GraphQL, or <c>null</c> without one.</param>
public sealed record GraphQLInputValue(string Name, string? Description, GraphQLTypeRef Type, string? DefaultValue)
{
    /// <summary>Must be given: non-null, with no default.</summary>
    public bool IsRequired => Type.IsNonNull && DefaultValue is null;
}

public sealed record GraphQLEnumValue(string Name, string? Description, bool IsDeprecated, string? DeprecationReason);

public sealed record GraphQLDirectiveDefinition(string Name, string? Description, IReadOnlyList<string> Locations, IReadOnlyList<GraphQLInputValue> Arguments);

public sealed class GraphQLNamedType
{
    public required string Name { get; init; }

    public required GraphQLTypeKind Kind { get; init; }

    public string? Description { get; init; }

    /// <summary>An object's or interface's fields, in the server's order.</summary>
    public IReadOnlyList<GraphQLFieldDefinition> Fields { get; init; } = [];

    public IReadOnlyList<GraphQLInputValue> InputFields { get; init; } = [];

    public IReadOnlyList<GraphQLEnumValue> EnumValues { get; init; } = [];

    /// <summary>A union's members, or the objects that implement an interface.</summary>
    public IReadOnlyList<string> PossibleTypes { get; init; } = [];

    public IReadOnlyList<string> Interfaces { get; init; } = [];

    /// <summary>An object, interface, or union: a type that's selected from.</summary>
    public bool IsComposite => Kind is GraphQLTypeKind.ObjectType or GraphQLTypeKind.Interface or GraphQLTypeKind.Union;

    /// <summary>A scalar or enum: a type with no fields.</summary>
    public bool IsLeaf => Kind is GraphQLTypeKind.Scalar or GraphQLTypeKind.Enum;

    /// <summary>A type a variable can hold.</summary>
    public bool IsInput => Kind is GraphQLTypeKind.Scalar or GraphQLTypeKind.Enum or GraphQLTypeKind.InputObject;

    public GraphQLFieldDefinition? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);

    public GraphQLInputValue? InputField(string name) => InputFields.FirstOrDefault(f => f.Name == name);
}

/// <summary>A schema read from an introspection answer (decision 137): what completion and validation check a query against.</summary>
public sealed record GraphQLSchemaResult(GraphQLSchema? Schema, string? Error);

public sealed class GraphQLSchema
{
    private static readonly GraphQLFieldDefinition TypeNameField =
        new("__typename", "The name of the object's type.", [], new GraphQLTypeRef(GraphQLTypeRefKind.NonNull, null, GraphQLTypeRef.Named("String")), false, null);

    private readonly Dictionary<string, GraphQLNamedType> _types;

    private GraphQLSchema(Dictionary<string, GraphQLNamedType> types, string? queryType, string? mutationType, string? subscriptionType, IReadOnlyList<GraphQLDirectiveDefinition> directives)
    {
        _types = types;
        QueryType = queryType;
        MutationType = mutationType;
        SubscriptionType = subscriptionType;
        Directives = directives;
    }

    public string? QueryType { get; }

    public string? MutationType { get; }

    public string? SubscriptionType { get; }

    public IReadOnlyList<GraphQLDirectiveDefinition> Directives { get; }

    /// <summary>Every type, in the server's order.</summary>
    public IEnumerable<GraphQLNamedType> Types => _types.Values;

    public GraphQLNamedType? Type(string name) => _types.GetValueOrDefault(name);

    public GraphQLDirectiveDefinition? Directive(string name) => Directives.FirstOrDefault(d => d.Name == name);

    /// <summary>The type an operation starts from, or <c>null</c> when the schema has no such root.</summary>
    public GraphQLNamedType? RootType(GraphQLOperationType operation) => (operation switch
    {
        GraphQLOperationType.Mutation => MutationType,
        GraphQLOperationType.Subscription => SubscriptionType,
        _ => QueryType,
    }) is { } name ? Type(name) : null;

    /// <summary>
    /// A field of <paramref name="type"/> by name, with the meta-fields every server answers:
    /// <c>__typename</c> on any composite type, and <c>__schema</c> and <c>__type</c> on the query root.
    /// </summary>
    public GraphQLFieldDefinition? Field(GraphQLNamedType type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (name == "__typename" && type.IsComposite)
        {
            return TypeNameField;
        }

        if (type.Name == QueryType && name is "__schema" or "__type")
        {
            return name == "__schema"
                ? new("__schema", "Access the current type schema of this server.", [], new GraphQLTypeRef(GraphQLTypeRefKind.NonNull, null, GraphQLTypeRef.Named("__Schema")), false, null)
                : new("__type", "Request the type information of a single type.", [new GraphQLInputValue("name", null, new GraphQLTypeRef(GraphQLTypeRefKind.NonNull, null, GraphQLTypeRef.Named("String")), null)], GraphQLTypeRef.Named("__Type"), false, null);
        }

        return type.Field(name);
    }

    /// <summary>The fields a selection on <paramref name="type"/> can ask for: its own, then <c>__typename</c>.</summary>
    public static IEnumerable<GraphQLFieldDefinition> FieldsOf(GraphQLNamedType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        foreach (var field in type.Fields)
        {
            yield return field;
        }

        if (type.IsComposite)
        {
            yield return TypeNameField;
        }
    }

    /// <summary>The object types a value of <paramref name="type"/> can be: itself, an interface's implementations, a union's members.</summary>
    public static IReadOnlySet<string> PossibleObjects(GraphQLNamedType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == GraphQLTypeKind.ObjectType ? new HashSet<string>([type.Name], StringComparer.Ordinal) : new HashSet<string>(type.PossibleTypes, StringComparer.Ordinal);
    }

    /// <summary>Whether a fragment on <paramref name="condition"/> can ever apply inside a selection on <paramref name="parent"/>.</summary>
    public static bool Overlap(GraphQLNamedType parent, GraphQLNamedType condition) =>
        PossibleObjects(parent).Overlaps(PossibleObjects(condition));

    /// <summary>
    /// Reads the answer to <see cref="GraphQLIntrospection.Query"/>: <c>{"data": {"__schema": …}}</c>,
    /// or the errors the server gave instead. Never throws for what a server sends.
    /// </summary>
    public static GraphQLSchemaResult FromIntrospection(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new(null, "the answer isn't a JSON object");
        }

        var schema = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("__schema", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        if (schema.ValueKind != JsonValueKind.Object)
        {
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var messages = errors.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null)
                    .OfType<string>()
                    .Take(3)
                    .ToList();
                var said = messages.Count == 0 ? "" : $": \"{string.Join("\"; \"", messages)}\"";
                return new(null, $"it answered with {(errors.GetArrayLength() == 1 ? "an error" : "errors")} instead of a schema{said}");
            }

            return new(null, "the answer has no data.__schema");
        }

        var types = new Dictionary<string, GraphQLNamedType>(StringComparer.Ordinal);
        if (schema.TryGetProperty("types", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (ReadType(item) is { } type)
                {
                    types[type.Name] = type;
                }
            }
        }

        if (types.Count == 0)
        {
            return new(null, "the answer's schema has no types");
        }

        var directives = schema.TryGetProperty("directives", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Select(ReadDirective).OfType<GraphQLDirectiveDefinition>().ToList()
            : [];
        return new(new GraphQLSchema(types, RootName(schema, "queryType"), RootName(schema, "mutationType"), RootName(schema, "subscriptionType"), directives), null);
    }

    private static string? RootName(JsonElement schema, string property) =>
        schema.TryGetProperty(property, out var root) && root.ValueKind == JsonValueKind.Object ? Text(root, "name") : null;

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static List<JsonElement> Items(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray()] : [];

    private static GraphQLNamedType? ReadType(JsonElement item)
    {
        if (Text(item, "name") is not { } name || Text(item, "kind") is not { } kind)
        {
            return null;
        }

        GraphQLTypeKind? typeKind = kind switch
        {
            "SCALAR" => GraphQLTypeKind.Scalar,
            "OBJECT" => GraphQLTypeKind.ObjectType,
            "INTERFACE" => GraphQLTypeKind.Interface,
            "UNION" => GraphQLTypeKind.Union,
            "ENUM" => GraphQLTypeKind.Enum,
            "INPUT_OBJECT" => GraphQLTypeKind.InputObject,
            _ => null,
        };
        if (typeKind is null)
        {
            return null;
        }

        return new GraphQLNamedType
        {
            Name = name,
            Kind = typeKind.Value,
            Description = Text(item, "description"),
            Fields = Items(item, "fields").Select(ReadField).OfType<GraphQLFieldDefinition>().ToList(),
            InputFields = Items(item, "inputFields").Select(ReadInputValue).OfType<GraphQLInputValue>().ToList(),
            EnumValues = Items(item, "enumValues")
                .Select(v => Text(v, "name") is { } value ? new GraphQLEnumValue(value, Text(v, "description"), Flag(v, "isDeprecated"), Text(v, "deprecationReason")) : null)
                .OfType<GraphQLEnumValue>()
                .ToList(),
            PossibleTypes = Items(item, "possibleTypes").Select(t => Text(t, "name")).OfType<string>().ToList(),
            Interfaces = Items(item, "interfaces").Select(t => Text(t, "name")).OfType<string>().ToList(),
        };
    }

    private static GraphQLFieldDefinition? ReadField(JsonElement field) =>
        Text(field, "name") is { } name && field.TryGetProperty("type", out var type) && ReadTypeRef(type) is { } typeRef
            ? new GraphQLFieldDefinition(name, Text(field, "description"), Items(field, "args").Select(ReadInputValue).OfType<GraphQLInputValue>().ToList(), typeRef, Flag(field, "isDeprecated"), Text(field, "deprecationReason"))
            : null;

    private static GraphQLInputValue? ReadInputValue(JsonElement value) =>
        Text(value, "name") is { } name && value.TryGetProperty("type", out var type) && ReadTypeRef(type) is { } typeRef
            ? new GraphQLInputValue(name, Text(value, "description"), typeRef, Text(value, "defaultValue"))
            : null;

    private static GraphQLDirectiveDefinition? ReadDirective(JsonElement directive) =>
        Text(directive, "name") is { } name
            ? new GraphQLDirectiveDefinition(name, Text(directive, "description"), Items(directive, "locations").Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()!).ToList(), Items(directive, "args").Select(ReadInputValue).OfType<GraphQLInputValue>().ToList())
            : null;

    private static GraphQLTypeRef? ReadTypeRef(JsonElement type)
    {
        if (type.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        switch (Text(type, "kind"))
        {
            case "NON_NULL":
            case "LIST":
                return type.TryGetProperty("ofType", out var inner) && ReadTypeRef(inner) is { } of
                    ? new GraphQLTypeRef(Text(type, "kind") == "LIST" ? GraphQLTypeRefKind.List : GraphQLTypeRefKind.NonNull, null, of)
                    : null;
            default:
                return Text(type, "name") is { } name ? GraphQLTypeRef.Named(name) : null;
        }
    }
}
