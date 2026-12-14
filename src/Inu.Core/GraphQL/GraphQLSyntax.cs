namespace Inu.Core.GraphQL;

/// <summary>
/// A GraphQL executable document as written (spec §2): operations and fragments, each node with
/// where it is in the text (UTF-16 offsets, as the editor counts), so a problem can be shown on
/// exactly the characters it's about.
/// </summary>
public sealed record GraphQLDocument(IReadOnlyList<GraphQLDefinition> Definitions)
{
    public IEnumerable<GraphQLOperation> Operations => Definitions.OfType<GraphQLOperation>();

    public IEnumerable<GraphQLFragmentDefinition> Fragments => Definitions.OfType<GraphQLFragmentDefinition>();
}

public enum GraphQLOperationType
{
    Query,
    Mutation,
    Subscription,
}

/// <summary>A name as written, and where.</summary>
public sealed record GraphQLName(string Value, int Start, int End);

public abstract record GraphQLDefinition(int Start, int End);

/// <param name="Name">Absent in the <c>{ … }</c> shorthand and in an anonymous <c>query { … }</c>.</param>
/// <param name="Keyword">Where <c>query</c>, <c>mutation</c>, or <c>subscription</c> is written; the opening brace for the shorthand.</param>
public sealed record GraphQLOperation(
    GraphQLOperationType Operation,
    GraphQLName? Name,
    IReadOnlyList<GraphQLVariableDefinition> Variables,
    IReadOnlyList<GraphQLDirective> Directives,
    GraphQLSelectionSet SelectionSet,
    GraphQLName Keyword,
    int Start,
    int End) : GraphQLDefinition(Start, End);

public sealed record GraphQLFragmentDefinition(
    GraphQLName Name,
    GraphQLName TypeCondition,
    IReadOnlyList<GraphQLDirective> Directives,
    GraphQLSelectionSet SelectionSet,
    int Start,
    int End) : GraphQLDefinition(Start, End);

/// <param name="Variable">The variable's name, without its <c>$</c>; its <see cref="GraphQLName.Start"/> is the <c>$</c>'s.</param>
public sealed record GraphQLVariableDefinition(GraphQLName Variable, GraphQLTypeNode Type, GraphQLValue? DefaultValue, IReadOnlyList<GraphQLDirective> Directives);

public sealed record GraphQLSelectionSet(IReadOnlyList<GraphQLSelection> Selections, int Start, int End);

public abstract record GraphQLSelection(int Start, int End);

public sealed record GraphQLField(
    GraphQLName? Alias,
    GraphQLName Name,
    IReadOnlyList<GraphQLArgument> Arguments,
    IReadOnlyList<GraphQLDirective> Directives,
    GraphQLSelectionSet? SelectionSet,
    int Start,
    int End) : GraphQLSelection(Start, End)
{
    /// <summary>The key it answers under: its alias, or its name.</summary>
    public string ResponseKey => (Alias ?? Name).Value;
}

public sealed record GraphQLFragmentSpread(GraphQLName Name, IReadOnlyList<GraphQLDirective> Directives, int Start, int End) : GraphQLSelection(Start, End);

public sealed record GraphQLInlineFragment(GraphQLName? TypeCondition, IReadOnlyList<GraphQLDirective> Directives, GraphQLSelectionSet SelectionSet, int Start, int End) : GraphQLSelection(Start, End);

public sealed record GraphQLArgument(GraphQLName Name, GraphQLValue Value);

/// <param name="Name">Without its <c>@</c>; its <see cref="GraphQLName.Start"/> is the <c>@</c>'s.</param>
public sealed record GraphQLDirective(GraphQLName Name, IReadOnlyList<GraphQLArgument> Arguments);

/// <summary>A type as a variable definition writes it: <c>ID</c>, <c>[ID!]</c>, <c>ID!</c>.</summary>
public abstract record GraphQLTypeNode(int Start, int End)
{
    /// <summary>The named type inside any lists and non-nulls.</summary>
    public abstract GraphQLName NamedType { get; }
}

public sealed record GraphQLNamedTypeNode(GraphQLName Name) : GraphQLTypeNode(Name.Start, Name.End)
{
    public override GraphQLName NamedType => Name;

    public override string ToString() => Name.Value;
}

public sealed record GraphQLListTypeNode(GraphQLTypeNode ItemType, int Start, int End) : GraphQLTypeNode(Start, End)
{
    public override GraphQLName NamedType => ItemType.NamedType;

    public override string ToString() => $"[{ItemType}]";
}

public sealed record GraphQLNonNullTypeNode(GraphQLTypeNode Type, int Start, int End) : GraphQLTypeNode(Start, End)
{
    public override GraphQLName NamedType => Type.NamedType;

    public override string ToString() => $"{Type}!";
}

/// <summary>A value as written (spec §2.9).</summary>
public abstract record GraphQLValue(int Start, int End);

/// <param name="Name">Without its <c>$</c>.</param>
public sealed record GraphQLVariableValue(GraphQLName Name, int Start, int End) : GraphQLValue(Start, End);

/// <summary>An Int or a Float, as written.</summary>
public sealed record GraphQLNumberValue(string Text, bool IsFloat, int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLStringValue(string Value, int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLBooleanValue(bool Value, int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLNullValue(int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLEnumValueNode(string Value, int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLListValue(IReadOnlyList<GraphQLValue> Items, int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLObjectValue(IReadOnlyList<GraphQLObjectField> Fields, int Start, int End) : GraphQLValue(Start, End);

public sealed record GraphQLObjectField(GraphQLName Name, GraphQLValue Value);

/// <summary>A Bruno <c>{{variable}}</c> where a value goes: filled in before sending, so any value it becomes is taken on trust.</summary>
public sealed record GraphQLPlaceholderValue(string Text, int Start, int End) : GraphQLValue(Start, End);

/// <summary>A problem with a query, on exactly the characters it's about.</summary>
/// <param name="Line">From 1.</param>
/// <param name="Column">From 1, in UTF-16 characters, as the editor counts them.</param>
public sealed record GraphQLDiagnostic(int Start, int Length, int Line, int Column, string Message)
{
    /// <summary>"3:5 Cannot query field …", as the editor lists it.</summary>
    public override string ToString() => $"{Line}:{Column} {Message}";
}
