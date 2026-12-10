using System.Globalization;
using System.Text;
using System.Text.Json;
using Inu.Core.Collections.Bru;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Collections;

/// <summary>
/// What a collection request's <c>{{variables}}</c> may come from besides its own files (decision 123):
/// an environment, values given for one run (<c>inu run --env-var</c>), INU's own global variables
/// and secrets' values (decision 127), and the process's environment for <c>{{process.env.NAME}}</c>.
/// Never read from the process or the database by Core itself.
/// </summary>
public sealed record VariableSources
{
    public static VariableSources None { get; } = new();

    /// <summary>The chosen environment, its <c>extends</c> followed; <c>null</c> for none.</summary>
    public ResolvedEnvironment? Environment { get; init; }

    /// <summary>Values for this run, set over the environment's, as Bruno's <c>--env-var name=value</c> sets them.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Overrides { get; init; } = [];

    /// <summary>The environment the front end runs in, for <c>{{process.env.NAME}}</c>; <c>null</c> for none.</summary>
    public Func<string, string?>? ProcessEnvironment { get; init; }

    /// <summary>
    /// INU's global variables, the scope below the collection's, and the values typed in INU for the
    /// environment's secrets (decisions 126, 127), as the settings hold them.
    /// </summary>
    public StoredVariables Stored { get; init; } = StoredVariables.None;
}

/// <summary>
/// Fills in <c>{{name}}</c> as Bruno's <c>interpolate</c> does (<c>@usebruno/common</c> 0.28.0, with
/// <c>@usebruno/cli</c> 4.4.0's scopes), and remembers what it couldn't (decision 123):
/// <list type="bullet">
/// <item>Scopes, lowest first: INU's global variables (decision 126), the collection, the environment
/// (its secrets with the values typed in INU, then <c>--env-var</c>), each folder from the top down,
/// then the request. A later one replaces an earlier one's name.</item>
/// <item>A reference is <c>{{</c>, then anything but <c>}</c>, then <c>}}</c>, matched exactly, spaces and all.
/// A name that isn't set at any scope may be a path into an <c>object</c> variable (<c>{{user.id}}</c>),
/// or <c>process.env.NAME</c>.</item>
/// <item>A value with references in it has them filled in too. A reference back to a variable being
/// filled in is a cycle: it is left as written where the loop closes, and reported, never followed.</item>
/// <item>Undefined names, Bruno's generated values (<c>{{$randomUUID}}</c>, which INU doesn't make),
/// and cycles are left exactly as written.</item>
/// </list>
/// </summary>
public sealed class VariableResolver
{
    private readonly Dictionary<string, Entry> _variables;
    private readonly IReadOnlyDictionary<string, string> _dotEnv;
    private readonly Func<string, string?>? _process;
    private readonly List<string> _undefined = [];
    private readonly List<string> _cycles = [];
    private readonly List<string> _generated = [];
    private readonly List<string> _emptySecrets = [];
    private readonly Stack<string> _filling = new();

    private VariableResolver(Dictionary<string, Entry> variables, IReadOnlyDictionary<string, string> dotEnv, Func<string, string?>? process)
    {
        _variables = variables;
        _dotEnv = dotEnv;
        _process = process;
    }

    /// <summary>The variables a request in <paramref name="folders"/> (top down, the root left out) is filled in with.</summary>
    public static VariableResolver For(
        CollectionTree collection, IReadOnlyList<CollectionFolder> folders, CollectionRequest request, VariableSources sources, IReadOnlyDictionary<string, string> dotEnv)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(dotEnv);
        var resolver = new VariableResolver(new(StringComparer.Ordinal), dotEnv, sources.ProcessEnvironment);
        resolver.Set(sources.Stored.Globals, Scope.Global);
        resolver.Set(collection.Defaults.Variables, Scope.Collection);
        if (sources.Environment is { } environment)
        {
            // A secret's value is kept outside the file, by Bruno and by INU (decision 127).
            var typed = sources.Stored.SecretsFor(collection.Directory, environment.Name);
            resolver.Set(
                environment.Variables.Select(v => v.Secret && typed.TryGetValue(v.Name, out var value) ? v with { Value = value } : v),
                Scope.Environment);
        }

        foreach (var (name, value) in sources.Overrides)
        {
            resolver._variables[name] = new Entry(new CollectionVariable(name, value, true), Scope.Environment);
        }

        foreach (var folder in folders)
        {
            resolver.Set(folder.Defaults.Variables, Scope.Folder);
        }

        resolver.Set(request.Variables, Scope.Request);
        return resolver;
    }

    private void Set(IEnumerable<CollectionVariable> variables, Scope scope)
    {
        foreach (var variable in variables)
        {
            if (variable.Enabled && variable.Name.Length > 0)
            {
                _variables[variable.Name] = new Entry(variable, scope);
            }
        }
    }

    /// <summary>References left as written because nothing sets them, as typed between the braces, in the order met.</summary>
    public IReadOnlyList<string> Undefined => _undefined;

    /// <summary>Each loop met, as <c>a → b → a</c>.</summary>
    public IReadOnlyList<string> Cycles => _cycles;

    /// <summary>Bruno's generated values met (<c>$randomUUID</c>), which INU leaves as written.</summary>
    public IReadOnlyList<string> Generated => _generated;

    /// <summary>The environment's secrets that were used with no value, because none was typed in INU or given for the run.</summary>
    public IReadOnlyList<string> EmptySecrets => _emptySecrets;

    /// <summary>
    /// The names nothing sets that filling in <paramref name="placeholder"/> meets, in the order met:
    /// itself, or ones its value refers to. Records nothing on this resolver.
    /// </summary>
    internal IReadOnlyList<string> UndefinedFilling(string placeholder)
    {
        // Its own lists and stack, over the same variables, so probing never changes what this one reports.
        var probe = new VariableResolver(_variables, _dotEnv, _process);
        probe.Fill(placeholder);
        return probe._undefined;
    }

    /// <summary><paramref name="text"/> with every reference that can be filled in, filled in.</summary>
    public string Resolve(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains("{{", StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        var i = 0;
        while (NextReference(text, i) is var (start, end) && start >= 0)
        {
            result.Append(text, i, start - i);
            var placeholder = text[(start + 2)..(end - 2)];
            result.Append(Fill(placeholder) ?? text[start..end]);
            i = end;
        }

        result.Append(text, i, text.Length - i);
        return result.ToString();
    }

    /// <summary>
    /// The first match of Bruno's <c>/\{\{([^}]+)\}\}/</c> from <paramref name="from"/>: its start,
    /// and just after its closing braces; (-1, -1) when there is none.
    /// </summary>
    internal static (int Start, int End) NextReference(string text, int from)
    {
        for (var p = text.IndexOf("{{", from, StringComparison.Ordinal); p >= 0; p = text.IndexOf("{{", p + 1, StringComparison.Ordinal))
        {
            var close = text.IndexOf('}', p + 2);
            if (close < 0)
            {
                break;
            }

            if (close > p + 2 && close + 1 < text.Length && text[close + 1] == '}')
            {
                return (p, close + 2);
            }
        }

        return (-1, -1);
    }

    private string? Fill(string placeholder)
    {
        if (!_variables.ContainsKey(placeholder) && IsGenerated(placeholder))
        {
            Add(_generated, placeholder);
            return null;
        }

        if (Lookup(placeholder) is not { } value)
        {
            Add(_undefined, placeholder);
            return null;
        }

        if (_filling.Contains(placeholder))
        {
            var path = _filling.Reverse().SkipWhile(n => n != placeholder).Append(placeholder);
            Add(_cycles, string.Join(" → ", path));
            return null;
        }

        if (NextReference(value, 0).Start < 0)
        {
            return value;
        }

        _filling.Push(placeholder);
        try
        {
            return Resolve(value);
        }
        finally
        {
            _filling.Pop();
        }
    }

    /// <summary>The text Bruno puts in for <paramref name="placeholder"/>, or <c>null</c> when it's not set (lodash's <c>get</c>).</summary>
    private string? Lookup(string placeholder)
    {
        if (_variables.TryGetValue(placeholder, out var entry))
        {
            if (entry.Scope == Scope.Environment && entry.Variable.Secret && entry.Variable.Value.Length == 0)
            {
                Add(_emptySecrets, placeholder);
            }

            return Text(entry.Variable);
        }

        var dot = placeholder.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return null;
        }

        var segments = placeholder.Split('.');
        if (segments is ["process", "env", var name])
        {
            return _dotEnv.TryGetValue(name, out var fromFile) ? fromFile : _process?.Invoke(name);
        }

        // A path into an object variable: {{user.address.city}}.
        if (!_variables.TryGetValue(segments[0], out var root) || root.Variable.Type != VariableType.Json || ParseObject(root.Variable.Value) is not { } document)
        {
            return null;
        }

        using (document)
        {
            var element = document.RootElement;
            foreach (var segment in segments.Skip(1))
            {
                if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(segment, out var property))
                {
                    element = property;
                }
                else if (element.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < element.GetArrayLength())
                {
                    element = element[index];
                }
                else
                {
                    return null;
                }
            }

            return JsonText(element);
        }
    }

    /// <summary>
    /// A variable's value as Bruno's <c>parseValueByDataType</c> makes it, then as text: a number as
    /// JavaScript writes it, an object as <c>JSON.stringify</c> writes it, and the text as written when
    /// it isn't what its type says.
    /// </summary>
    internal static string Text(CollectionVariable variable)
    {
        var value = variable.Value;
        switch (variable.Type)
        {
            case VariableType.Number:
                var trimmed = JsText.Trim(value);
                if (trimmed.Length == 0)
                {
                    return value;
                }

                var number = JsText.Number(trimmed);
                return double.IsNaN(number) ? value : double.IsFinite(number) ? YamlCoreSchema.FormatNumber(number) : number > 0 ? "Infinity" : "-Infinity";
            case VariableType.Json:
                using (var document = ParseObject(value))
                {
                    return document is null ? value : JsonText(document.RootElement);
                }

            default:
                // A boolean is "true" or "false" either way, and anything else stays as written.
                return value;
        }
    }

    /// <summary><c>JSON.parse</c> of the trimmed text, when that is an object or an array.</summary>
    private static JsonDocument? ParseObject(string value)
    {
        try
        {
            var document = JsonDocument.Parse(JsText.Trim(value));
            if (document.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string JsonText(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return element.GetString()!;
            case JsonValueKind.Null:
                return "null";
            default:
                var text = new StringBuilder();
                JavaScriptJson.AppendValue(text, element);
                return text.ToString();
        }
    }

    /// <summary><c>{{$name}}</c>, which Bruno's <c>prepareMock</c> treats as a generated value: <c>\$(\w+)</c>.</summary>
    private static bool IsGenerated(string placeholder) =>
        placeholder.Length > 1 && placeholder[0] == '$' && placeholder.AsSpan(1).IndexOfAnyExcept(WordCharacters) < 0;

    private static readonly System.Buffers.SearchValues<char> WordCharacters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    private static void Add(List<string> list, string item)
    {
        if (!list.Contains(item))
        {
            list.Add(item);
        }
    }

    private enum Scope
    {
        Global,
        Collection,
        Environment,
        Folder,
        Request,
    }

    private sealed record Entry(CollectionVariable Variable, Scope Scope);
}
