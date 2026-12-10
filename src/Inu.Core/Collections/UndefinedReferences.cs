using System.Collections.Concurrent;

namespace Inu.Core.Collections;

/// <summary>
/// A <c>{{reference}}</c> in one of a request's fields that, filled in, leaves something nothing sets
/// (decision 128).
/// </summary>
/// <param name="Start">Where its opening braces are in the field's text.</param>
/// <param name="Length">Its length, both pairs of braces included.</param>
/// <param name="Undefined">
/// The names nothing sets that filling it in meets, as <see cref="VariableResolver.Undefined"/> reports
/// them: its own, or, for a variable whose value refers to one, that one's.
/// </param>
public sealed record UndefinedReference(int Start, int Length, IReadOnlyList<string> Undefined);

/// <summary>
/// Which references a front end marks where a request is written (PLAN §4.6, decision 128): the ones
/// whose filling in leaves a name nothing sets, so marking every field's finds exactly the names the
/// request's notes say aren't set. Worked out from the variables a request was prepared with, which
/// reading the environment and <c>.env</c> made off the UI thread; asking about a field's text only
/// looks names up, each once, so a view can ask for every line it draws. Safe to use from any thread.
/// </summary>
public sealed class UndefinedReferences
{
    /// <summary>Nothing to mark: a request whose text isn't filled in, as a history tab's isn't.</summary>
    public static UndefinedReferences None { get; } = new(null);

    private readonly VariableResolver? _resolver;
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _byPlaceholder = new(StringComparer.Ordinal);

    internal UndefinedReferences(VariableResolver? resolver) => _resolver = resolver;

    /// <summary>
    /// The references in <paramref name="text"/> to mark, left to right, matched exactly as
    /// <see cref="VariableResolver.Resolve"/> matches them.
    /// </summary>
    public IReadOnlyList<UndefinedReference> In(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_resolver is not { } resolver || !text.Contains("{{", StringComparison.Ordinal))
        {
            return [];
        }

        List<UndefinedReference>? found = null;
        var i = 0;
        while (VariableResolver.NextReference(text, i) is var (start, end) && start >= 0)
        {
            var undefined = _byPlaceholder.GetOrAdd(text[(start + 2)..(end - 2)], static (placeholder, r) => r.UndefinedFilling(placeholder), resolver);
            if (undefined.Count > 0)
            {
                (found ??= []).Add(new UndefinedReference(start, end - start, undefined));
            }

            i = end;
        }

        return found ?? (IReadOnlyList<UndefinedReference>)[];
    }
}
