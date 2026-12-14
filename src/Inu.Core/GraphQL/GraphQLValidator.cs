using System.Globalization;

namespace Inu.Core.GraphQL;

/// <summary>
/// Checks a query as graphql-js's validation does (spec §5), with its messages, so what INU's
/// editor underlines is what the server would refuse. Without a schema only the document's own
/// rules apply: syntax, fragments, variables, and names. With one, fields, arguments, values,
/// directives, and fragment types are checked against it too (decision 137).
/// </summary>
/// <remarks>
/// Not checked: whether fields of the same name in one selection can be merged (graphql-js's
/// OverlappingFieldsCanBeMerged), a subscription's single root field, and a directive used twice in
/// one place. A server still refuses those, saying why.
/// </remarks>
public static class GraphQLValidator
{
    /// <summary>
    /// Every problem in <paramref name="text"/>, in the order they're found. A text with nothing
    /// but spaces and comments has none: an empty editor isn't an error.
    /// </summary>
    public static IReadOnlyList<GraphQLDiagnostic> Validate(string text, GraphQLSchema? schema)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsBlank(text))
        {
            return [];
        }

        var parsed = GraphQLParser.Parse(text);
        if (parsed.Document is not { } document)
        {
            return [parsed.Error!];
        }

        var validation = new Validation(text, document, schema);
        validation.Run();
        return validation.Diagnostics;
    }

    private static bool IsBlank(string text)
    {
        var at = 0;
        GraphQLToken token;
        do
        {
            token = GraphQLLexer.Next(text, ref at);
        }
        while (token.Kind == GraphQLTokenKind.Comment);

        return token.Kind == GraphQLTokenKind.End;
    }

    /// <summary>
    /// graphql-js's "Did you mean" list: the options within about 40% of the input's length in edits,
    /// nearest first, case differences counting as one edit; at most five.
    /// </summary>
    public static IReadOnlyList<string> Suggestions(string input, IEnumerable<string> options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        var threshold = (int)Math.Floor(input.Length * 0.4) + 1;
        return options
            .Distinct(StringComparer.Ordinal)
            .Select(o => (Option: o, Distance: Distance(input, o, threshold)))
            .Where(o => o.Distance is not null)
            .OrderBy(o => o.Distance)
            .ThenBy(o => o.Option, StringComparer.Ordinal)
            .Take(5)
            .Select(o => o.Option)
            .ToList();
    }

    /// <summary>" Did you mean "a", "b", or "c"?", or nothing.</summary>
    internal static string DidYouMean(IReadOnlyList<string> suggestions, string prefix = "")
    {
        if (suggestions.Count == 0)
        {
            return "";
        }

        var quoted = suggestions.Select(s => $"\"{prefix}{s}\"").ToList();
        var list = quoted.Count switch
        {
            1 => quoted[0],
            2 => $"{quoted[0]} or {quoted[1]}",
            _ => $"{string.Join(", ", quoted.Take(quoted.Count - 1))}, or {quoted[^1]}",
        };
        return $" Did you mean {list}?";
    }

    /// <summary>Optimal string alignment distance, as graphql-js's LexicalDistance; <c>null</c> past <paramref name="threshold"/>.</summary>
    private static int? Distance(string a, string b, int threshold)
    {
        if (a == b)
        {
            return 0;
        }

        var x = a.ToLowerInvariant();
        var y = b.ToLowerInvariant();
        if (x == y)
        {
            return 1;
        }

        if (Math.Abs(x.Length - y.Length) > threshold)
        {
            return null;
        }

        var rows = new int[3][];
        for (var r = 0; r < 3; r++)
        {
            rows[r] = new int[y.Length + 1];
        }

        for (var j = 0; j <= y.Length; j++)
        {
            rows[0][j] = j;
        }

        for (var i = 1; i <= x.Length; i++)
        {
            var upper = rows[(i - 1) % 3];
            var current = rows[i % 3];
            var smallest = current[0] = i;
            for (var j = 1; j <= y.Length; j++)
            {
                var cost = x[i - 1] == y[j - 1] ? 0 : 1;
                var value = Math.Min(Math.Min(upper[j] + 1, current[j - 1] + 1), upper[j - 1] + cost);
                if (i > 1 && j > 1 && x[i - 1] == y[j - 2] && x[i - 2] == y[j - 1])
                {
                    value = Math.Min(value, rows[(i - 2) % 3][j - 2] + 1);
                }

                current[j] = value;
                smallest = Math.Min(smallest, value);
            }

            if (smallest > threshold)
            {
                return null;
            }
        }

        var distance = rows[x.Length % 3][y.Length];
        return distance <= threshold ? distance : null;
    }

    private sealed class Validation(string text, GraphQLDocument document, GraphQLSchema? schema)
    {
        private readonly GraphQLText _lines = new(text);
        private readonly Dictionary<string, GraphQLFragmentDefinition> _fragments = new(StringComparer.Ordinal);

        /// <summary>What each operation and fragment uses directly: variables (with the type expected where each is used) and fragments.</summary>
        private readonly Dictionary<GraphQLDefinition, Uses> _uses = [];

        public List<GraphQLDiagnostic> Diagnostics { get; } = [];

        private sealed class Uses
        {
            public List<(GraphQLVariableValue Node, GraphQLTypeRef? Expected, bool HasDefault)> Variables { get; } = [];

            public List<GraphQLFragmentSpread> Spreads { get; } = [];
        }

        private void Report(int start, int length, string message) => Diagnostics.Add(_lines.Diagnostic(start, Math.Max(length, 1), message));

        private void Report(GraphQLName name, string message) => Report(name.Start, name.End - name.Start, message);

        private string Source(int start, int end)
        {
            var source = text[start..end];
            return source.Length > 60 ? source[..57] + "…" : source;
        }

        public void Run()
        {
            OperationNames();
            FragmentNames();
            foreach (var definition in document.Definitions)
            {
                var uses = new Uses();
                _uses[definition] = uses;
                switch (definition)
                {
                    case GraphQLOperation operation:
                        Operation(operation, uses);
                        break;
                    case GraphQLFragmentDefinition fragment:
                        Fragment(fragment, uses);
                        break;
                }
            }

            KnownFragments();
            FragmentCycles();
            UnusedFragments();
            foreach (var operation in document.Operations)
            {
                Variables(operation);
            }

            Diagnostics.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        private void OperationNames()
        {
            var operations = document.Operations.ToList();
            if (operations.Count > 1)
            {
                foreach (var anonymous in operations.Where(o => o.Name is null))
                {
                    Report(anonymous.Keyword, "This anonymous operation must be the only defined operation.");
                }
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var operation in operations)
            {
                if (operation.Name is { } name && !seen.Add(name.Value))
                {
                    Report(name, $"There can be only one operation named \"{name.Value}\".");
                }
            }
        }

        private void FragmentNames()
        {
            foreach (var fragment in document.Fragments)
            {
                if (!_fragments.TryAdd(fragment.Name.Value, fragment))
                {
                    Report(fragment.Name, $"There can be only one fragment named \"{fragment.Name.Value}\".");
                }
            }
        }

        private void KnownFragments()
        {
            foreach (var spread in _uses.Values.SelectMany(u => u.Spreads))
            {
                if (!_fragments.ContainsKey(spread.Name.Value))
                {
                    Report(spread.Name, $"Unknown fragment \"{spread.Name.Value}\".{DidYouMean(Suggestions(spread.Name.Value, _fragments.Keys))}");
                }
            }
        }

        private void UnusedFragments()
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var operation in document.Operations)
            {
                Reach(operation, used);
            }

            foreach (var fragment in document.Fragments)
            {
                if (!used.Contains(fragment.Name.Value))
                {
                    Report(fragment.Name, $"Fragment \"{fragment.Name.Value}\" is never used.");
                }
            }
        }

        /// <summary>Every fragment <paramref name="definition"/> spreads, directly or through others.</summary>
        private void Reach(GraphQLDefinition definition, HashSet<string> reached)
        {
            foreach (var spread in _uses[definition].Spreads)
            {
                if (reached.Add(spread.Name.Value) && _fragments.TryGetValue(spread.Name.Value, out var fragment))
                {
                    Reach(fragment, reached);
                }
            }
        }

        /// <summary>graphql-js's NoFragmentCycles: each cycle reported once, at the spread that closes it.</summary>
        private void FragmentCycles()
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var path = new List<GraphQLFragmentSpread>();
            var pathIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var fragment in document.Fragments)
            {
                Detect(fragment);
            }

            void Detect(GraphQLFragmentDefinition fragment)
            {
                if (!visited.Add(fragment.Name.Value))
                {
                    return;
                }

                pathIndex[fragment.Name.Value] = path.Count;
                foreach (var spread in _uses[fragment].Spreads)
                {
                    if (!_fragments.TryGetValue(spread.Name.Value, out var target))
                    {
                        continue;
                    }

                    if (pathIndex.TryGetValue(spread.Name.Value, out var cycleStart))
                    {
                        var via = path.Skip(cycleStart).Select(s => $"\"{s.Name.Value}\"").ToList();
                        Report(spread.Name, via.Count == 0
                            ? $"Cannot spread fragment \"{spread.Name.Value}\" within itself."
                            : $"Cannot spread fragment \"{spread.Name.Value}\" within itself via {string.Join(", ", via)}.");
                        continue;
                    }

                    path.Add(spread);
                    Detect(target);
                    path.RemoveAt(path.Count - 1);
                }

                pathIndex.Remove(fragment.Name.Value);
            }
        }

        /// <summary>Undefined, unused, and wrongly typed variables, through every fragment the operation spreads.</summary>
        private void Variables(GraphQLOperation operation)
        {
            var defined = new Dictionary<string, GraphQLVariableDefinition>(StringComparer.Ordinal);
            foreach (var definition in operation.Variables)
            {
                if (!defined.TryAdd(definition.Variable.Value, definition))
                {
                    Report(definition.Variable, $"There can be only one variable named \"${definition.Variable.Value}\".");
                }
            }

            var definitions = new List<GraphQLDefinition> { operation };
            var reached = new HashSet<string>(StringComparer.Ordinal);
            Reach(operation, reached);
            definitions.AddRange(reached.Select(n => _fragments.GetValueOrDefault(n)).OfType<GraphQLFragmentDefinition>());

            var used = new HashSet<string>(StringComparer.Ordinal);
            var reported = new HashSet<GraphQLVariableValue>(ReferenceEqualityComparer.Instance);
            foreach (var (node, expected, hasDefault) in definitions.SelectMany(d => _uses[d].Variables))
            {
                used.Add(node.Name.Value);
                if (!defined.TryGetValue(node.Name.Value, out var definition))
                {
                    if (reported.Add(node))
                    {
                        var by = operation.Name is { } name ? $" by operation \"{name.Value}\"" : "";
                        Report(node.Start, node.End - node.Start, $"Variable \"${node.Name.Value}\" is not defined{by}.");
                    }

                    continue;
                }

                if (expected is null || schema is null)
                {
                    continue;
                }

                // A type the schema doesn't have is said where it's written, and not again here.
                var type = TypeRef(definition.Type);
                if (type is null || schema.Type(type.NamedType) is null)
                {
                    continue;
                }

                // A nullable variable with a default can go where a non-null value is expected only
                // if the place has a default of its own or the variable's default isn't null (spec §5.8.5).
                var position = expected;
                if (position.IsNonNull && !type.IsNonNull && (hasDefault || definition.DefaultValue is { } and not GraphQLNullValue))
                {
                    position = position.Nullable;
                }

                if (!IsSubType(type, position) && reported.Add(node))
                {
                    Report(node.Start, node.End - node.Start, $"Variable \"${node.Name.Value}\" of type \"{type}\" used in position expecting type \"{expected}\".");
                }
            }

            foreach (var definition in operation.Variables)
            {
                if (!used.Contains(definition.Variable.Value))
                {
                    var name = operation.Name is { } n ? $" in operation \"{n.Value}\"" : "";
                    Report(definition.Variable, $"Variable \"${definition.Variable.Value}\" is never used{name}.");
                }
            }
        }

        private static bool IsSubType(GraphQLTypeRef sub, GraphQLTypeRef super)
        {
            if (super.IsNonNull)
            {
                return sub.IsNonNull && IsSubType(sub.OfType!, super.OfType!);
            }

            if (sub.IsNonNull)
            {
                return IsSubType(sub.OfType!, super);
            }

            if (super.Kind == GraphQLTypeRefKind.List)
            {
                return sub.Kind == GraphQLTypeRefKind.List && IsSubType(sub.OfType!, super.OfType!);
            }

            return sub.Kind == GraphQLTypeRefKind.Named && sub.Name == super.Name;
        }

        private static GraphQLTypeRef? TypeRef(GraphQLTypeNode node) => node switch
        {
            GraphQLNamedTypeNode named => GraphQLTypeRef.Named(named.Name.Value),
            GraphQLListTypeNode list => TypeRef(list.ItemType) is { } item ? new GraphQLTypeRef(GraphQLTypeRefKind.List, null, item) : null,
            GraphQLNonNullTypeNode nonNull => TypeRef(nonNull.Type) is { } inner ? new GraphQLTypeRef(GraphQLTypeRefKind.NonNull, null, inner) : null,
            _ => null,
        };

        private void Operation(GraphQLOperation operation, Uses uses)
        {
            var location = operation.Operation switch
            {
                GraphQLOperationType.Mutation => "MUTATION",
                GraphQLOperationType.Subscription => "SUBSCRIPTION",
                _ => "QUERY",
            };
            foreach (var variable in operation.Variables)
            {
                VariableDefinition(variable, uses);
            }

            Directives(operation.Directives, location, uses);
            GraphQLNamedType? root = null;
            if (schema is not null)
            {
                root = schema.RootType(operation.Operation);
                if (root is null)
                {
                    var kind = location.ToLowerInvariant();
                    Report(operation.Keyword, $"Schema is not configured to execute {kind} operation: this server takes no {kind}s.");
                }
            }

            SelectionSet(operation.SelectionSet, root, uses);
        }

        private void VariableDefinition(GraphQLVariableDefinition variable, Uses uses)
        {
            Directives(variable.Directives, "VARIABLE_DEFINITION", uses);
            if (schema is null)
            {
                return;
            }

            var named = variable.Type.NamedType;
            if (schema.Type(named.Value) is not { } type)
            {
                Report(named, $"Unknown type \"{named.Value}\".{DidYouMean(Suggestions(named.Value, schema.Types.Where(t => t.IsInput).Select(t => t.Name)))}");
                return;
            }

            if (!type.IsInput)
            {
                Report(variable.Type.Start, variable.Type.End - variable.Type.Start, $"Variable \"${variable.Variable.Value}\" cannot be non-input type \"{variable.Type}\".");
                return;
            }

            if (variable.DefaultValue is { } value && TypeRef(variable.Type) is { } typeRef)
            {
                Value(value, typeRef, uses, hasDefault: false);
            }
        }

        private void Fragment(GraphQLFragmentDefinition fragment, Uses uses)
        {
            Directives(fragment.Directives, "FRAGMENT_DEFINITION", uses);
            SelectionSet(fragment.SelectionSet, TypeCondition(fragment.TypeCondition), uses);
        }

        /// <summary>The type a fragment conditions on, when it's known and composite; said otherwise.</summary>
        private GraphQLNamedType? TypeCondition(GraphQLName condition)
        {
            if (schema is null)
            {
                return null;
            }

            if (schema.Type(condition.Value) is not { } type)
            {
                Report(condition, $"Unknown type \"{condition.Value}\".{DidYouMean(Suggestions(condition.Value, schema.Types.Where(t => t.IsComposite).Select(t => t.Name)))}");
                return null;
            }

            if (!type.IsComposite)
            {
                Report(condition, $"Fragment cannot condition on non composite type \"{condition.Value}\".");
                return null;
            }

            return type;
        }

        private void SelectionSet(GraphQLSelectionSet set, GraphQLNamedType? parent, Uses uses)
        {
            foreach (var selection in set.Selections)
            {
                switch (selection)
                {
                    case GraphQLField field:
                        Field(field, parent, uses);
                        break;
                    case GraphQLFragmentSpread spread:
                        uses.Spreads.Add(spread);
                        Directives(spread.Directives, "FRAGMENT_SPREAD", uses);
                        if (parent is not null && schema is not null && _fragments.TryGetValue(spread.Name.Value, out var target)
                            && schema.Type(target.TypeCondition.Value) is { IsComposite: true } condition && !GraphQLSchema.Overlap(parent, condition))
                        {
                            Report(spread.Name, $"Fragment \"{spread.Name.Value}\" cannot be spread here as objects of type \"{parent.Name}\" can never be of type \"{condition.Name}\".");
                        }

                        break;
                    case GraphQLInlineFragment inline:
                        Directives(inline.Directives, "INLINE_FRAGMENT", uses);
                        var type = parent;
                        if (inline.TypeCondition is { } name)
                        {
                            type = TypeCondition(name);
                            if (type is not null && parent is not null && !GraphQLSchema.Overlap(parent, type))
                            {
                                Report(name, $"Fragment cannot be spread here as objects of type \"{parent.Name}\" can never be of type \"{type.Name}\".");
                            }
                        }

                        SelectionSet(inline.SelectionSet, type, uses);
                        break;
                }
            }
        }

        private void Field(GraphQLField field, GraphQLNamedType? parent, Uses uses)
        {
            Directives(field.Directives, "FIELD", uses);
            var definition = parent is null || schema is null ? null : schema.Field(parent, field.Name.Value);
            if (parent is not null && definition is null)
            {
                var options = GraphQLSchema.FieldsOf(parent).Select(f => f.Name);
                Report(field.Name, $"Cannot query field \"{field.Name.Value}\" on type \"{parent.Name}\".{DidYouMean(Suggestions(field.Name.Value, options))}");
            }

            Arguments(field.Arguments, definition?.Arguments, definition is null ? null : $"field \"{parent!.Name}.{definition.Name}\"", uses);
            if (definition is not null)
            {
                foreach (var required in definition.Arguments.Where(a => a.IsRequired && field.Arguments.All(g => g.Name.Value != a.Name)))
                {
                    Report(field.Name, $"Field \"{definition.Name}\" argument \"{required.Name}\" of type \"{required.Type}\" is required, but it was not provided.");
                }
            }

            var type = definition is null ? null : schema!.Type(definition.Type.NamedType);
            if (type is not null)
            {
                if (type.IsLeaf && field.SelectionSet is { } extra)
                {
                    Report(extra.Start, 1, $"Field \"{field.Name.Value}\" must not have a selection since type \"{definition!.Type}\" has no subfields.");
                }
                else if (type.IsComposite && field.SelectionSet is null)
                {
                    Report(field.Name, $"Field \"{field.Name.Value}\" of type \"{definition!.Type}\" must have a selection of subfields. Did you mean \"{field.Name.Value} {{ ... }}\"?");
                }
            }

            if (field.SelectionSet is { } selections)
            {
                SelectionSet(selections, type is { IsComposite: true } ? type : null, uses);
            }
        }

        private void Directives(IReadOnlyList<GraphQLDirective> directives, string location, Uses uses)
        {
            foreach (var directive in directives)
            {
                var name = directive.Name.Value;
                var definition = schema?.Directive(name);
                if (schema is not null)
                {
                    if (definition is null)
                    {
                        Report(directive.Name, $"Unknown directive \"@{name}\".{DidYouMean(Suggestions(name, schema.Directives.Select(d => d.Name)), "@")}");
                    }
                    else if (!definition.Locations.Contains(location))
                    {
                        Report(directive.Name, $"Directive \"@{name}\" may not be used on {location}.");
                    }
                }

                Arguments(directive.Arguments, definition?.Arguments, definition is null ? null : $"directive \"@{name}\"", uses);
                if (definition is not null)
                {
                    foreach (var required in definition.Arguments.Where(a => a.IsRequired && directive.Arguments.All(g => g.Name.Value != a.Name)))
                    {
                        Report(directive.Name, $"Directive \"@{name}\" argument \"{required.Name}\" of type \"{required.Type}\" is required, but it was not provided.");
                    }
                }
            }
        }

        /// <param name="definitions">The arguments the field or directive takes, or <c>null</c> when it isn't known.</param>
        private void Arguments(IReadOnlyList<GraphQLArgument> arguments, IReadOnlyList<GraphQLInputValue>? definitions, string? owner, Uses uses)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var argument in arguments)
            {
                if (!seen.Add(argument.Name.Value))
                {
                    Report(argument.Name, $"There can be only one argument named \"{argument.Name.Value}\".");
                }

                var definition = definitions?.FirstOrDefault(d => d.Name == argument.Name.Value);
                if (definitions is not null && definition is null)
                {
                    Report(argument.Name, $"Unknown argument \"{argument.Name.Value}\" on {owner}.{DidYouMean(Suggestions(argument.Name.Value, definitions.Select(d => d.Name)))}");
                }

                if (definition is null)
                {
                    Variables(argument.Value, uses);
                    continue;
                }

                Value(argument.Value, definition.Type, uses, hasDefault: definition.DefaultValue is not null);
            }
        }

        /// <summary>The variables a value uses, where nothing says what type it should be.</summary>
        private static void Variables(GraphQLValue value, Uses uses)
        {
            switch (value)
            {
                case GraphQLVariableValue variable:
                    uses.Variables.Add((variable, null, false));
                    break;
                case GraphQLListValue list:
                    foreach (var item in list.Items)
                    {
                        Variables(item, uses);
                    }

                    break;
                case GraphQLObjectValue obj:
                    foreach (var field in obj.Fields)
                    {
                        Variables(field.Value, uses);
                    }

                    break;
            }
        }

        /// <summary>graphql-js's ValuesOfCorrectType for a literal, and where each variable is used.</summary>
        private void Value(GraphQLValue value, GraphQLTypeRef expected, Uses uses, bool hasDefault)
        {
            switch (value)
            {
                case GraphQLVariableValue variable:
                    uses.Variables.Add((variable, expected, hasDefault));
                    return;
                case GraphQLPlaceholderValue:
                    return;
            }

            if (expected.IsNonNull)
            {
                if (value is GraphQLNullValue)
                {
                    Report(value.Start, value.End - value.Start, $"Expected value of type \"{expected}\", found null.");
                    return;
                }

                Value(value, expected.OfType!, uses, hasDefault: false);
                return;
            }

            if (value is GraphQLNullValue)
            {
                return;
            }

            if (expected.Kind == GraphQLTypeRefKind.List)
            {
                if (value is GraphQLListValue list)
                {
                    foreach (var item in list.Items)
                    {
                        Value(item, expected.OfType!, uses, hasDefault: false);
                    }
                }
                else
                {
                    // One value where a list is expected is a list of one (spec §3.11).
                    Value(value, expected.OfType!, uses, hasDefault: false);
                }

                return;
            }

            if (schema?.Type(expected.Name!) is not { } type)
            {
                Variables(value, uses);
                return;
            }

            var shown = Source(value.Start, value.End);
            switch (type.Kind)
            {
                case GraphQLTypeKind.InputObject:
                    InputObject(value, type, uses, shown);
                    return;
                case GraphQLTypeKind.Enum:
                    Enum(value, type, shown);
                    return;
                case GraphQLTypeKind.Scalar:
                    Scalar(value, type.Name, shown);
                    return;
                default:
                    return;
            }
        }

        private void InputObject(GraphQLValue value, GraphQLNamedType type, Uses uses, string shown)
        {
            if (value is not GraphQLObjectValue obj)
            {
                Report(value.Start, value.End - value.Start, $"Expected value of type \"{type.Name}\", found {shown}.");
                Variables(value, uses);
                return;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in obj.Fields)
            {
                if (!seen.Add(field.Name.Value))
                {
                    Report(field.Name, $"There can be only one input field named \"{field.Name.Value}\".");
                }

                if (type.InputField(field.Name.Value) is not { } definition)
                {
                    Report(field.Name, $"Field \"{field.Name.Value}\" is not defined by type \"{type.Name}\".{DidYouMean(Suggestions(field.Name.Value, type.InputFields.Select(f => f.Name)))}");
                    Variables(field.Value, uses);
                    continue;
                }

                Value(field.Value, definition.Type, uses, hasDefault: definition.DefaultValue is not null);
            }

            foreach (var required in type.InputFields.Where(f => f.IsRequired && !seen.Contains(f.Name)))
            {
                Report(obj.Start, 1, $"Field \"{type.Name}.{required.Name}\" of required type \"{required.Type}\" was not provided.");
            }
        }

        private void Enum(GraphQLValue value, GraphQLNamedType type, string shown)
        {
            var names = type.EnumValues.Select(v => v.Name);
            switch (value)
            {
                case GraphQLEnumValueNode named when type.EnumValues.Any(v => v.Name == named.Value):
                    return;
                case GraphQLEnumValueNode named:
                    Report(value.Start, value.End - value.Start, $"Value \"{named.Value}\" does not exist in \"{type.Name}\" enum.{DidYouMean(Suggestions(named.Value, names))}");
                    return;
                case GraphQLStringValue text when type.EnumValues.Any(v => v.Name == text.Value):
                    Report(value.Start, value.End - value.Start, $"Enum \"{type.Name}\" cannot represent non-enum value: {shown}. Did you mean the enum value \"{text.Value}\"?");
                    return;
                default:
                    Report(value.Start, value.End - value.Start, $"Enum \"{type.Name}\" cannot represent non-enum value: {shown}.");
                    return;
            }
        }

        /// <summary>The five scalars every schema has; a custom scalar takes any literal, as only its server knows what it accepts.</summary>
        private void Scalar(GraphQLValue value, string name, string shown)
        {
            string? problem = name switch
            {
                "Int" => value switch
                {
                    GraphQLNumberValue { IsFloat: false } n when int.TryParse(n.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) => null,
                    GraphQLNumberValue { IsFloat: false } => $"Int cannot represent non 32-bit signed integer value: {shown}",
                    _ => $"Int cannot represent non-integer value: {shown}",
                },
                "Float" => value is GraphQLNumberValue ? null : $"Float cannot represent non numeric value: {shown}",
                "String" => value is GraphQLStringValue ? null : $"String cannot represent a non string value: {shown}",
                "Boolean" => value is GraphQLBooleanValue ? null : $"Boolean cannot represent a non boolean value: {shown}",
                "ID" => value is GraphQLStringValue or GraphQLNumberValue { IsFloat: false } ? null : $"ID cannot represent a non-string and non-integer value: {shown}",
                _ => null,
            };
            if (problem is not null)
            {
                Report(value.Start, value.End - value.Start, problem + ".");
            }
        }
    }
}
