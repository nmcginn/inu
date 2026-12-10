using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>
/// One file under a collection's <c>environments/</c> folder, as read (decision 123). Its name is its
/// file's name without the extension, as Bruno's CLI names it, whatever the file says inside.
/// </summary>
/// <param name="Variables">In file order, disabled ones and secrets included.</param>
public sealed record CollectionEnvironment(string Name, string Path, IReadOnlyList<CollectionVariable> Variables)
{
    /// <summary>The one environment this one extends, when it names one a file could have.</summary>
    public string? Extends { get; init; }

    /// <summary>A list of environments it extends, which Bruno 4.4's CLI reads and doesn't follow.</summary>
    public IReadOnlyList<string>? ExtendsList { get; init; }

    /// <summary>The secret provider an <c>externalSecrets</c> block names, when Bruno knows it.</summary>
    public string? ExternalSecretsType { get; init; }

    /// <summary>The variables that provider would fill in.</summary>
    public IReadOnlyList<string> ExternalSecretNames { get; init; } = [];
}

/// <summary>
/// An environment chosen to send with: its variables after its <c>extends</c> chain is followed,
/// each name once, as Bruno's <c>toVariablesMap</c> makes them, and what INU should say about it.
/// </summary>
/// <param name="Variables">Enabled, named, and the one that wins for each name; a secret's value is empty.</param>
/// <param name="Notes">An <c>extends</c> that couldn't be followed, secrets fetched from a provider, and so on.</param>
public sealed record ResolvedEnvironment(string Name, IReadOnlyList<CollectionVariable> Variables, IReadOnlyList<string> Notes);

/// <summary>A collection's environments (decision 123): listing them, and loading one as Bruno's CLI does with <c>--env</c>.</summary>
public static class CollectionEnvironments
{
    public const string DirectoryName = "environments";

    /// <summary>
    /// The environments a collection has: each file in <c>environments/</c> with the collection's
    /// extension (<c>.yml</c>, or <c>.bru</c>), any case, by name. Empty when the folder isn't there.
    /// </summary>
    public static IReadOnlyList<string> Names(CollectionTree collection, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(fileSystem);
        try
        {
            return [.. Files(collection, fileSystem).Select(System.IO.Path.GetFileNameWithoutExtension).Select(n => n!)
                .Order(StringComparer.OrdinalIgnoreCase).ThenBy(n => n, StringComparer.Ordinal)];
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return [];
        }
    }

    private static IEnumerable<string> Files(CollectionTree collection, IFileSystem fileSystem) =>
        fileSystem.ListFiles(System.IO.Path.Join(collection.Directory, DirectoryName))
            .Where(f => string.Equals(System.IO.Path.GetExtension(f), collection.RequestExtension, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads the environment <paramref name="name"/> and follows its <c>extends</c> as Bruno's CLI
    /// does (<c>resolveEnvironmentInheritance</c>, then <c>toVariablesMap</c>), or says why it
    /// can't: there is no such environment (naming the ones there are), or its file can't be read
    /// (with the line). Throws only for cancellation.
    /// </summary>
    public static async Task<(ResolvedEnvironment? Environment, string? Error)> LoadAsync(
        CollectionTree collection, string name, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fileSystem);

        List<string> files;
        try
        {
            files = [.. Files(collection, fileSystem)];
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return (null, $"Couldn't list {System.IO.Path.Join(collection.Directory, DirectoryName)}: {e.Message}");
        }

        string NameOf(string file) => System.IO.Path.GetFileNameWithoutExtension(file);
        var path = files.FirstOrDefault(f => NameOf(f) == name);
        if (path is null)
        {
            // Bruno's CLI opens environments/<name>.yml, which on Windows and macOS finds any case.
            var others = files.Where(f => string.Equals(NameOf(f), name, StringComparison.OrdinalIgnoreCase)).ToList();
            path = others.Count == 1 ? others[0] : null;
        }

        if (path is null)
        {
            var names = Names(collection, fileSystem);
            return (null, names.Count == 0
                ? $"The collection '{collection.Name}' has no environments: there are no {collection.RequestExtension} files in {System.IO.Path.Join(collection.Directory, DirectoryName)}."
                : $"The collection '{collection.Name}' has no environment '{name}'. It has {Join(names.Select(n => $"'{n}'"))}.");
        }

        var (target, error) = await ReadAsync(collection, path, fileSystem, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return (null, error);
        }

        target = target with { Name = NameOf(path) };
        var notes = new List<string>();
        var inherited = new List<CollectionEnvironment>();
        if (target.Extends is not null)
        {
            // environmentsIn: every sibling that reads, under its file's name; one that doesn't read is skipped.
            var siblings = new List<CollectionEnvironment>();
            foreach (var file in files)
            {
                var (sibling, _) = await ReadAsync(collection, file, fileSystem, cancellationToken).ConfigureAwait(false);
                if (sibling is not null)
                {
                    siblings.Add(sibling with { Name = NameOf(file) });
                }
            }

            // getInheritedEnvironments: up the chain until a name isn't there or comes round again.
            var walked = new List<string> { target.Name };
            var current = target;
            while (current.Extends is { } parentName)
            {
                var parent = siblings.FirstOrDefault(s => s.Name == parentName);
                if (parent is null)
                {
                    notes.Add($"The environment '{current.Name}' extends '{parentName}', which isn't one of the collection's environments, so nothing is inherited from it, as in Bruno.");
                    break;
                }

                var cycle = walked.IndexOf(parent.Name);
                if (cycle >= 0)
                {
                    notes.Add($"The environments extend each other in a loop ({string.Join(" → ", walked.Skip(cycle).Append(parent.Name))}), so INU stopped where it closes, as Bruno does.");
                    break;
                }

                walked.Add(parent.Name);
                inherited.Add(parent);
                current = parent;
            }

            inherited.Reverse();
        }
        else if (target.ExtendsList is { } list)
        {
            notes.Add($"The environment '{target.Name}' extends a list ({Join(list.Select(n => $"'{n}'"))}), which Bruno's CLI doesn't follow, so neither does INU: only its own variables are used.");
        }

        if (target.ExternalSecretsType is { } provider && target.ExternalSecretNames.Count > 0)
        {
            notes.Add($"Bruno fetches {Join(target.ExternalSecretNames)} from {provider}. INU doesn't fetch external secrets, so they aren't defined.");
        }

        return (new ResolvedEnvironment(target.Name, Merge(inherited, target), notes), null);
    }

    /// <summary>
    /// <c>resolveEnvironmentInheritance</c> with merge, then <c>toVariablesMap</c>: the ancestors'
    /// enabled variables, root first, later ones replacing earlier ones of the same name (secrets
    /// and others kept apart), less any name the environment sets itself; then its own. Then each
    /// enabled, named variable in that order sets its name, except that once a name has been a
    /// secret, a later variable that isn't one doesn't replace it.
    /// </summary>
    private static List<CollectionVariable> Merge(List<CollectionEnvironment> ancestors, CollectionEnvironment target)
    {
        var plain = new Dictionary<string, CollectionVariable>(StringComparer.Ordinal);
        var plainOrder = new List<string>();
        var secret = new Dictionary<string, CollectionVariable>(StringComparer.Ordinal);
        var secretOrder = new List<string>();
        foreach (var variable in ancestors.SelectMany(a => a.Variables).Where(v => v.Enabled))
        {
            var (map, order) = variable.Secret ? (secret, secretOrder) : (plain, plainOrder);
            if (!map.ContainsKey(variable.Name))
            {
                order.Add(variable.Name);
            }

            map[variable.Name] = variable;
        }

        foreach (var own in target.Variables.Where(v => v.Enabled))
        {
            if (own.Secret ? secret.Remove(own.Name) : plain.Remove(own.Name))
            {
                (own.Secret ? secretOrder : plainOrder).Remove(own.Name);
            }
        }

        var all = plainOrder.Select(n => plain[n]).Concat(secretOrder.Select(n => secret[n])).Concat(target.Variables);
        var result = new List<CollectionVariable>();
        var secretNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in all)
        {
            if (variable.Name.Length == 0 || !variable.Enabled)
            {
                continue;
            }

            if (variable.Secret)
            {
                secretNames.Add(variable.Name);
            }
            else if (secretNames.Contains(variable.Name))
            {
                continue;
            }

            result.RemoveAll(v => v.Name == variable.Name);
            result.Add(variable);
        }

        return result;
    }

    private static async Task<(CollectionEnvironment? Environment, string? Error)> ReadAsync(
        CollectionTree collection, string path, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var (text, readError) = await DirectoryLayout.ReadTextAsync(fileSystem, path, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return (null, $"Couldn't read the environment {path}: {readError}");
        }

        var (environment, error) = collection.RequestExtension == BruFormat.RequestExtension
            ? BruEnvironmentReader.Read(path, text)
            : OpenCollectionReader.ReadEnvironment(path, text);
        return environment is null ? (null, $"Bruno can't read the environment {path} either: {error}") : (environment, null);
    }

    /// <summary>
    /// <c>validatedEnvironmentName</c>: the name trimmed, when a file could be called it (not empty,
    /// at most 255 characters, no <c>&lt;&gt;:"/\|?*</c> or control characters, not a Windows device
    /// name, not starting with a space or hyphen, not ending with a dot or space); <c>null</c> otherwise.
    /// </summary>
    public static string? ValidName(string? reference)
    {
        var name = reference?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 255)
        {
            return null;
        }

        static bool Invalid(char c) => c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || c < 0x20;
        var upper = name.ToUpperInvariant();
        var device = upper is "CON" or "PRN" or "AUX" or "NUL"
            || (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(upper[3]));
        if (device || name.Any(Invalid) || char.IsWhiteSpace(name[0]) || name[0] == '-' || name[^1] == '.' || char.IsWhiteSpace(name[^1]))
        {
            return null;
        }

        return name;
    }

    private static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            _ => string.Join(", ", list.Take(list.Count - 1)) + ", and " + list[^1],
        };
    }
}
