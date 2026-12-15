using System.Globalization;

namespace Inu.Core.GraphQL;

/// <summary>What a place in the docs pane is.</summary>
public enum GraphQLDocsPlace
{
    /// <summary>The schema's roots, every type, and its directives.</summary>
    Schema,

    /// <summary>A named type: <see cref="GraphQLDocsLocation.Name"/>.</summary>
    Type,

    /// <summary>A field of an object or interface: <see cref="GraphQLDocsLocation.Name"/>'s <see cref="GraphQLDocsLocation.Member"/>.</summary>
    Field,

    /// <summary>A directive the schema defines: <see cref="GraphQLDocsLocation.Name"/>, without its <c>@</c>.</summary>
    Directive,
}

/// <summary>
/// A place in the docs pane (M32): a page, and the row on it to bring into view and select, an
/// argument, an input field, an enum value, or a field of a type. Back and Forward go between these.
/// </summary>
/// <param name="Item">On a type's page, the field, input field, or enum value; on a field's or directive's, the argument.</param>
public sealed record GraphQLDocsLocation(GraphQLDocsPlace Place, string? Name = null, string? Member = null, string? Item = null)
{
    public static GraphQLDocsLocation Schema { get; } = new(GraphQLDocsPlace.Schema);

    public static GraphQLDocsLocation Type(string name, string? item = null) => new(GraphQLDocsPlace.Type, name, null, item);

    public static GraphQLDocsLocation Field(string type, string field, string? argument = null) => new(GraphQLDocsPlace.Field, type, field, argument);

    public static GraphQLDocsLocation Directive(string name, string? argument = null) => new(GraphQLDocsPlace.Directive, name, null, argument);

    /// <summary>The same page, with nothing on it picked out.</summary>
    public GraphQLDocsLocation Page => Item is null ? this : this with { Item = null };

    /// <summary>How it's named in the pane's title and tooltips: <c>Schema</c>, <c>User</c>, <c>Query.users</c>, <c>@include</c>.</summary>
    public override string ToString() => Place switch
    {
        GraphQLDocsPlace.Type => Name!,
        GraphQLDocsPlace.Field => $"{Name}.{Member}",
        GraphQLDocsPlace.Directive => "@" + Name,
        _ => "Schema",
    };
}

/// <summary>How a span of a row is drawn, and whether it goes anywhere.</summary>
public enum GraphQLDocsSpanKind
{
    Text,

    /// <summary>Said in passing: a type's kind, punctuation around a type.</summary>
    Muted,

    /// <summary>A field's, argument's, or value's own name.</summary>
    Name,

    /// <summary>A type's name, which goes to its page.</summary>
    Type,

    /// <summary>Why something is deprecated.</summary>
    Deprecation,

    Emphasis,
    Strong,
    Code,

    /// <summary>A web address in a description: opened in the system browser only when clicked.</summary>
    WebLink,
}

/// <param name="Target">Where clicking it goes in the pane.</param>
/// <param name="Url">A <see cref="GraphQLDocsSpanKind.WebLink"/>'s address, <c>http</c> or <c>https</c> only.</param>
/// <param name="IsStruck">Drawn struck through: a deprecated field's or value's name.</param>
public sealed record GraphQLDocsSpan(string Text, GraphQLDocsSpanKind Kind = GraphQLDocsSpanKind.Text, GraphQLDocsLocation? Target = null, string? Url = null, bool IsStruck = false);

public enum GraphQLDocsRowKind
{
    /// <summary>The page's own name.</summary>
    Title,

    /// <summary>A heading over a list: <c>Fields</c>, <c>Arguments</c>, <c>Values</c>.</summary>
    Section,

    /// <summary>A field, argument, input field, value, type, or directive in a list.</summary>
    Member,

    /// <summary>A description, as Markdown.</summary>
    Description,

    /// <summary>Why something is deprecated.</summary>
    Deprecation,

    /// <summary>Something the pane says about itself: nothing matched, a page that isn't in the schema now.</summary>
    Note,
}

/// <summary>
/// One row of the pane, which is a virtualised list: only the rows on screen are drawn, so a page
/// of a thousand types costs what's shown.
/// </summary>
/// <param name="Target">Where Enter on the row goes: a member's own page, or the type it names.</param>
/// <param name="Key">The member the row belongs to, which a location's <see cref="GraphQLDocsLocation.Item"/> picks out.</param>
public sealed record GraphQLDocsRow(GraphQLDocsRowKind Kind, IReadOnlyList<GraphQLDocsSpan> Spans, GraphQLDocsLocation? Target = null, int Indent = 0, string? Key = null)
{
    /// <summary>The row as plain text, as a screen reader and the tests read it.</summary>
    public string Text => string.Concat(Spans.Select(s => s.Text));

    public override string ToString() => Text;
}

/// <summary>A search's rows, and how many matches there were before any were left out.</summary>
public sealed record GraphQLDocsSearchResult(IReadOnlyList<GraphQLDocsRow> Rows, int Matches);

/// <summary>
/// The schema documentation pane's content (M32, PLAN §4.8), as GraphiQL's and Bruno's documentation
/// explorer shows it: the schema's roots, every type, and its directives; a type's kind, description,
/// fields with their arguments and types, enum values, input fields, interfaces, and possible types;
/// a field's or directive's arguments with types and defaults. Deprecated fields and values are
/// struck through, with the reason. Built off the UI thread, as rows a virtualised list draws.
/// </summary>
public static class GraphQLDocs
{
    /// <summary>The most rows a search lists; the rest are counted, and typing more narrows them.</summary>
    public const int SearchRowLimit = 500;

    /// <summary>Where the caret is in a query, as a place in the pane, or <c>null</c> when it isn't on something the schema documents.</summary>
    public static GraphQLDocsLocation? At(string text, int offset, GraphQLSchema schema) => GraphQLCompletions.Locate(text, offset, schema);

    /// <summary>The rows of <paramref name="location"/>'s page.</summary>
    public static IReadOnlyList<GraphQLDocsRow> Page(GraphQLSchema schema, GraphQLDocsLocation location)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(location);
        var rows = new List<GraphQLDocsRow>();
        switch (location.Place)
        {
            case GraphQLDocsPlace.Type when schema.Type(location.Name!) is { } type:
                TypePage(rows, schema, type);
                break;
            case GraphQLDocsPlace.Field when schema.Type(location.Name!) is { } parent && parent.Field(location.Member!) is { } field:
                FieldPage(rows, parent, field);
                break;
            case GraphQLDocsPlace.Directive when schema.Directive(location.Name!) is { } directive:
                DirectivePage(rows, directive);
                break;
            case GraphQLDocsPlace.Schema:
                SchemaPage(rows, schema);
                break;
            default:
                // A place from before the schema was fetched again, or from another endpoint's.
                rows.Add(new(GraphQLDocsRowKind.Title, [new(location.ToString())]));
                rows.Add(new(GraphQLDocsRowKind.Note, [new($"The schema has no {What(location)} now. It may have been renamed or removed since it was last fetched.")]));
                rows.Add(new(GraphQLDocsRowKind.Member, [new("Schema", GraphQLDocsSpanKind.Type, GraphQLDocsLocation.Schema)], GraphQLDocsLocation.Schema));
                break;
        }

        return rows;
    }

    /// <summary>The index of the row <paramref name="location"/> picks out, or -1 for the top of the page.</summary>
    public static int Focus(IReadOnlyList<GraphQLDocsRow> rows, GraphQLDocsLocation location)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(location);
        if (location.Item is not { } item)
        {
            return -1;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Kind == GraphQLDocsRowKind.Member && rows[i].Key == item)
            {
                return i;
            }
        }

        return -1;
    }

    private static string What(GraphQLDocsLocation location) => location.Place switch
    {
        GraphQLDocsPlace.Type => $"type “{location.Name}”",
        GraphQLDocsPlace.Field => $"field “{location.Member}” on “{location.Name}”",
        _ => $"directive “@{location.Name}”",
    };

    /// <summary>
    /// Every type, field, input field, and enum value whose name holds <paramref name="text"/>,
    /// ignoring case, listed by type: the types named by it first (exactly, then starting with it,
    /// then holding it), then the types with only a member that matches, each alphabetical. The
    /// schema's own introspection types are left out unless the search starts with <c>__</c>.
    /// </summary>
    public static GraphQLDocsSearchResult Search(GraphQLSchema schema, string text, int rowLimit = SearchRowLimit)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        var rows = new List<GraphQLDocsRow>();
        if (text.Length == 0)
        {
            return new(rows, 0);
        }

        var introspection = text.StartsWith("__", StringComparison.Ordinal);
        var groups = new List<(int Rank, GraphQLNamedType Type, List<(string Name, GraphQLDocsLocation Target, bool Deprecated)> Members)>();
        foreach (var type in schema.Types)
        {
            if (!introspection && type.Name.StartsWith("__", StringComparison.Ordinal))
            {
                continue;
            }

            var members = new List<(string, GraphQLDocsLocation, bool)>();
            foreach (var field in type.Fields)
            {
                if (Holds(field.Name, text))
                {
                    members.Add((field.Name, GraphQLDocsLocation.Field(type.Name, field.Name), field.IsDeprecated));
                }
            }

            foreach (var input in type.InputFields)
            {
                if (Holds(input.Name, text))
                {
                    members.Add((input.Name, GraphQLDocsLocation.Type(type.Name, input.Name), false));
                }
            }

            foreach (var value in type.EnumValues)
            {
                if (Holds(value.Name, text))
                {
                    members.Add((value.Name, GraphQLDocsLocation.Type(type.Name, value.Name), value.IsDeprecated));
                }
            }

            var rank = string.Equals(type.Name, text, StringComparison.OrdinalIgnoreCase) ? 0
                : type.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
                : Holds(type.Name, text) ? 2
                : 3;
            if (rank < 3 || members.Count > 0)
            {
                groups.Add((rank, type, members));
            }
        }

        groups.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : StringComparer.OrdinalIgnoreCase.Compare(a.Type.Name, b.Type.Name) is var c and not 0 ? c : string.CompareOrdinal(a.Type.Name, b.Type.Name));
        var matches = groups.Sum(g => (g.Rank < 3 ? 1 : 0) + g.Members.Count);
        foreach (var (_, type, members) in groups)
        {
            if (rows.Count >= rowLimit)
            {
                break;
            }

            var target = GraphQLDocsLocation.Type(type.Name);
            rows.Add(new(GraphQLDocsRowKind.Member, [new(type.Name, GraphQLDocsSpanKind.Type, target), new(" " + KindWord(type.Kind), GraphQLDocsSpanKind.Muted)], target, Key: type.Name));
            foreach (var (name, member, deprecated) in members)
            {
                if (rows.Count >= rowLimit)
                {
                    break;
                }

                rows.Add(new(GraphQLDocsRowKind.Member, [new(name, GraphQLDocsSpanKind.Name, member, IsStruck: deprecated)], member, Indent: 1, Key: name));
            }
        }

        if (matches == 0)
        {
            rows.Add(new(GraphQLDocsRowKind.Note, [new($"Nothing in the schema is named with “{text}”.")]));
        }
        else if (rows.Count >= rowLimit)
        {
            rows.Add(new(GraphQLDocsRowKind.Note, [new($"The first {rowLimit.ToString(CultureInfo.InvariantCulture)} rows of {matches.ToString(CultureInfo.InvariantCulture)} matches are listed. Type more of the name to narrow them.")]));
        }

        return new(rows, matches);
    }

    private static bool Holds(string name, string text) => name.Contains(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>The word SDL writes a type with.</summary>
    public static string KindWord(GraphQLTypeKind kind) => kind switch
    {
        GraphQLTypeKind.ObjectType => "type",
        GraphQLTypeKind.InputObject => "input",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static void SchemaPage(List<GraphQLDocsRow> rows, GraphQLSchema schema)
    {
        var types = schema.Types.Where(t => !t.Name.StartsWith("__", StringComparison.Ordinal)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
        rows.Add(new(GraphQLDocsRowKind.Title, [new("Schema"), new($" {Count(types.Count, "type")}", GraphQLDocsSpanKind.Muted)]));
        rows.Add(new(GraphQLDocsRowKind.Section, [new("Root types")]));
        Root(rows, schema, "query", schema.QueryType);
        Root(rows, schema, "mutation", schema.MutationType);
        Root(rows, schema, "subscription", schema.SubscriptionType);
        if (schema.SubscriptionType is not null)
        {
            // Decision 144: listed, since the schema has them, but INU doesn't send them in v1.
            rows.Add(new(GraphQLDocsRowKind.Note, [new("Subscriptions are listed here, but INU doesn't send them.")], Indent: 1));
        }

        rows.Add(new(GraphQLDocsRowKind.Section, [new($"All types ({types.Count.ToString(CultureInfo.InvariantCulture)})")]));
        foreach (var type in types)
        {
            var target = GraphQLDocsLocation.Type(type.Name);
            rows.Add(new(GraphQLDocsRowKind.Member, [new(type.Name, GraphQLDocsSpanKind.Type, target), new(" " + KindWord(type.Kind), GraphQLDocsSpanKind.Muted)], target, Key: type.Name));
        }

        if (schema.Directives.Count > 0)
        {
            rows.Add(new(GraphQLDocsRowKind.Section, [new($"Directives ({schema.Directives.Count.ToString(CultureInfo.InvariantCulture)})")]));
            foreach (var directive in schema.Directives)
            {
                var target = GraphQLDocsLocation.Directive(directive.Name);
                var spans = new List<GraphQLDocsSpan> { new("@" + directive.Name, GraphQLDocsSpanKind.Name, target) };
                Arguments(spans, directive.Arguments);
                rows.Add(new(GraphQLDocsRowKind.Member, spans, target, Key: "@" + directive.Name));
                Description(rows, directive.Description, 1, "@" + directive.Name);
            }
        }
    }

    private static void Root(List<GraphQLDocsRow> rows, GraphQLSchema schema, string operation, string? name)
    {
        if (name is null)
        {
            return;
        }

        var target = GraphQLDocsLocation.Type(name);
        var spans = new List<GraphQLDocsSpan> { new(operation, GraphQLDocsSpanKind.Name), new(": ", GraphQLDocsSpanKind.Muted), new(name, GraphQLDocsSpanKind.Type, target) };
        rows.Add(new(GraphQLDocsRowKind.Member, spans, target, Key: name));
        Description(rows, schema.Type(name)?.Description, 1, name);
    }

    private static void TypePage(List<GraphQLDocsRow> rows, GraphQLSchema schema, GraphQLNamedType type)
    {
        rows.Add(new(GraphQLDocsRowKind.Title, [new(KindWord(type.Kind) + " ", GraphQLDocsSpanKind.Muted), new(type.Name, GraphQLDocsSpanKind.Strong)]));
        Description(rows, type.Description, 0, null);

        if (type.Interfaces.Count > 0)
        {
            rows.Add(new(GraphQLDocsRowKind.Section, [new("Implements")]));
            TypeLinks(rows, schema, type.Interfaces);
        }

        if (type.Kind is GraphQLTypeKind.ObjectType or GraphQLTypeKind.Interface)
        {
            rows.Add(new(GraphQLDocsRowKind.Section, [new($"Fields ({type.Fields.Count.ToString(CultureInfo.InvariantCulture)})")]));
            foreach (var field in type.Fields)
            {
                var target = GraphQLDocsLocation.Field(type.Name, field.Name);
                var spans = new List<GraphQLDocsSpan> { new(field.Name, GraphQLDocsSpanKind.Name, target, IsStruck: field.IsDeprecated) };
                Arguments(spans, field.Arguments);
                spans.Add(new(": ", GraphQLDocsSpanKind.Muted));
                TypeRef(spans, field.Type);
                rows.Add(new(GraphQLDocsRowKind.Member, spans, target, Key: field.Name));
                Deprecation(rows, field.IsDeprecated, field.DeprecationReason, field.Name);
                Description(rows, field.Description, 1, field.Name);
            }
        }

        if (type.Kind is GraphQLTypeKind.Interface or GraphQLTypeKind.Union)
        {
            rows.Add(new(GraphQLDocsRowKind.Section, [new(type.Kind == GraphQLTypeKind.Union ? "Possible types" : "Implemented by")]));
            if (type.PossibleTypes.Count == 0)
            {
                rows.Add(new(GraphQLDocsRowKind.Note, [new("None.")], Indent: 1));
            }

            TypeLinks(rows, schema, type.PossibleTypes);
        }

        if (type.Kind == GraphQLTypeKind.Enum)
        {
            rows.Add(new(GraphQLDocsRowKind.Section, [new($"Values ({type.EnumValues.Count.ToString(CultureInfo.InvariantCulture)})")]));
            foreach (var value in type.EnumValues)
            {
                rows.Add(new(GraphQLDocsRowKind.Member, [new(value.Name, GraphQLDocsSpanKind.Name, IsStruck: value.IsDeprecated)], Key: value.Name));
                Deprecation(rows, value.IsDeprecated, value.DeprecationReason, value.Name);
                Description(rows, value.Description, 1, value.Name);
            }
        }

        if (type.Kind == GraphQLTypeKind.InputObject)
        {
            rows.Add(new(GraphQLDocsRowKind.Section, [new($"Input fields ({type.InputFields.Count.ToString(CultureInfo.InvariantCulture)})")]));
            InputValues(rows, type.InputFields);
        }
    }

    private static void FieldPage(List<GraphQLDocsRow> rows, GraphQLNamedType parent, GraphQLFieldDefinition field)
    {
        rows.Add(new(GraphQLDocsRowKind.Title, [new(parent.Name, GraphQLDocsSpanKind.Type, GraphQLDocsLocation.Type(parent.Name, field.Name)), new(".", GraphQLDocsSpanKind.Muted), new(field.Name, GraphQLDocsSpanKind.Strong, IsStruck: field.IsDeprecated)], GraphQLDocsLocation.Type(parent.Name, field.Name)));
        Deprecation(rows, field.IsDeprecated, field.DeprecationReason, null, indent: 0);
        Description(rows, field.Description, 0, null);
        rows.Add(new(GraphQLDocsRowKind.Section, [new("Type")]));
        var type = new List<GraphQLDocsSpan>();
        TypeRef(type, field.Type);
        rows.Add(new(GraphQLDocsRowKind.Member, type, GraphQLDocsLocation.Type(field.Type.NamedType), Key: field.Type.NamedType));
        rows.Add(new(GraphQLDocsRowKind.Section, [new($"Arguments ({field.Arguments.Count.ToString(CultureInfo.InvariantCulture)})")]));
        if (field.Arguments.Count == 0)
        {
            rows.Add(new(GraphQLDocsRowKind.Note, [new("None.")], Indent: 1));
        }

        InputValues(rows, field.Arguments);
    }

    private static void DirectivePage(List<GraphQLDocsRow> rows, GraphQLDirectiveDefinition directive)
    {
        rows.Add(new(GraphQLDocsRowKind.Title, [new("directive ", GraphQLDocsSpanKind.Muted), new("@" + directive.Name, GraphQLDocsSpanKind.Strong)]));
        Description(rows, directive.Description, 0, null);
        rows.Add(new(GraphQLDocsRowKind.Section, [new("Where it goes")]));
        rows.Add(new(GraphQLDocsRowKind.Member, [new(string.Join(", ", directive.Locations), GraphQLDocsSpanKind.Code)]));
        rows.Add(new(GraphQLDocsRowKind.Section, [new($"Arguments ({directive.Arguments.Count.ToString(CultureInfo.InvariantCulture)})")]));
        if (directive.Arguments.Count == 0)
        {
            rows.Add(new(GraphQLDocsRowKind.Note, [new("None.")], Indent: 1));
        }

        InputValues(rows, directive.Arguments);
    }

    /// <summary>Arguments or input fields as a list: <c>first: Int = 10</c>, each with its description.</summary>
    private static void InputValues(List<GraphQLDocsRow> rows, IReadOnlyList<GraphQLInputValue> values)
    {
        foreach (var value in values)
        {
            var spans = new List<GraphQLDocsSpan> { new(value.Name, GraphQLDocsSpanKind.Name), new(": ", GraphQLDocsSpanKind.Muted) };
            TypeRef(spans, value.Type);
            if (value.DefaultValue is { } defaultValue)
            {
                spans.Add(new(" = ", GraphQLDocsSpanKind.Muted));
                spans.Add(new(defaultValue, GraphQLDocsSpanKind.Code));
            }

            rows.Add(new(GraphQLDocsRowKind.Member, spans, GraphQLDocsLocation.Type(value.Type.NamedType), Key: value.Name));
            Description(rows, value.Description, 1, value.Name);
        }
    }

    /// <summary><c>(first: Int = 10, after: String)</c> after a field's or directive's name, each type a link.</summary>
    private static void Arguments(List<GraphQLDocsSpan> spans, IReadOnlyList<GraphQLInputValue> arguments)
    {
        if (arguments.Count == 0)
        {
            return;
        }

        spans.Add(new("(", GraphQLDocsSpanKind.Muted));
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            spans.Add(new((i == 0 ? "" : ", ") + argument.Name, GraphQLDocsSpanKind.Text));
            spans.Add(new(": ", GraphQLDocsSpanKind.Muted));
            TypeRef(spans, argument.Type);
            if (argument.DefaultValue is { } defaultValue)
            {
                spans.Add(new(" = " + defaultValue, GraphQLDocsSpanKind.Muted));
            }
        }

        spans.Add(new(")", GraphQLDocsSpanKind.Muted));
    }

    /// <summary><c>[User!]!</c>, its named type a link and the wrapping muted.</summary>
    private static void TypeRef(List<GraphQLDocsSpan> spans, GraphQLTypeRef type)
    {
        var written = type.ToString();
        var name = type.NamedType;
        var at = written.IndexOf(name, StringComparison.Ordinal);
        if (at > 0)
        {
            spans.Add(new(written[..at], GraphQLDocsSpanKind.Muted));
        }

        spans.Add(new(name, GraphQLDocsSpanKind.Type, GraphQLDocsLocation.Type(name)));
        if (at + name.Length < written.Length)
        {
            spans.Add(new(written[(at + name.Length)..], GraphQLDocsSpanKind.Muted));
        }
    }

    private static void TypeLinks(List<GraphQLDocsRow> rows, GraphQLSchema schema, IEnumerable<string> names)
    {
        foreach (var name in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var target = GraphQLDocsLocation.Type(name);
            var kind = schema.Type(name) is { } type ? " " + KindWord(type.Kind) : "";
            rows.Add(new(GraphQLDocsRowKind.Member, [new(name, GraphQLDocsSpanKind.Type, target), new(kind, GraphQLDocsSpanKind.Muted)], target, Indent: 1, Key: name));
        }
    }

    private static void Description(List<GraphQLDocsRow> rows, string? description, int indent, string? key)
    {
        if (GraphQLMarkdown.Spans(description) is { Count: > 0 } spans)
        {
            rows.Add(new(GraphQLDocsRowKind.Description, spans, Indent: indent, Key: key));
        }
    }

    private static void Deprecation(List<GraphQLDocsRow> rows, bool deprecated, string? reason, string? key, int indent = 1)
    {
        if (deprecated)
        {
            var spans = new List<GraphQLDocsSpan> { new("Deprecated", GraphQLDocsSpanKind.Deprecation) };
            if (!string.IsNullOrWhiteSpace(reason))
            {
                spans.Add(new(": ", GraphQLDocsSpanKind.Deprecation));
                spans.AddRange(GraphQLMarkdown.Spans(reason).Select(s => s.Kind == GraphQLDocsSpanKind.Text ? s with { Kind = GraphQLDocsSpanKind.Deprecation } : s));
            }

            rows.Add(new(GraphQLDocsRowKind.Deprecation, spans, Indent: indent, Key: key));
        }
    }

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count.ToString(CultureInfo.InvariantCulture)} {what}s";
}
