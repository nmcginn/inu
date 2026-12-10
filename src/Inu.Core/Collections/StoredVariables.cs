namespace Inu.Core.Collections;

/// <summary>
/// The values typed in INU for one environment's secrets, which Bruno keeps outside the environment's
/// file (decision 127): by the collection's folder, the environment's name, and each secret's name.
/// </summary>
public sealed record EnvironmentSecrets(string Collection, string Environment, IReadOnlyDictionary<string, string> Values)
{
    public bool Equals(EnvironmentSecrets? other) =>
        other is not null
        && string.Equals(Collection, other.Collection, StringComparison.Ordinal)
        && string.Equals(Environment, other.Environment, StringComparison.Ordinal)
        && Values.Count == other.Values.Count
        && Values.All(v => other.Values.TryGetValue(v.Key, out var value) && string.Equals(v.Value, value, StringComparison.Ordinal));

    public override int GetHashCode() => HashCode.Combine(Collection, Environment, Values.Count);
}

/// <summary>
/// The variables INU keeps itself, in its database beside its settings (decisions 100, 126, 127):
/// the global variables, the scope below a collection's, and the values typed in INU for
/// environments' secrets. The desktop app edits them and both front ends fill requests in from
/// them, so a collection tab and <c>inu run</c> send the same bytes.
/// </summary>
public sealed record StoredVariables
{
    public static StoredVariables None { get; } = new();

    /// <summary>INU's global variables, in the order they were typed; disabled ones and secrets included.</summary>
    public IReadOnlyList<CollectionVariable> Globals { get; init; } = [];

    /// <summary>The secrets' values typed in INU, one entry per collection and environment that has any.</summary>
    public IReadOnlyList<EnvironmentSecrets> Secrets { get; init; } = [];

    /// <summary>
    /// The values typed for <paramref name="environment"/>'s secrets in the collection at
    /// <paramref name="collectionDirectory"/>; empty when there are none. The folder is matched as
    /// written, then, when no entry has it exactly, by the one entry that matches it ignoring case
    /// and a trailing separator, so a collection opened as <c>~/API</c> and run from <c>~/api</c>
    /// on a Mac finds its values.
    /// </summary>
    public IReadOnlyDictionary<string, string> SecretsFor(string collectionDirectory, string environment)
    {
        ArgumentNullException.ThrowIfNull(collectionDirectory);
        ArgumentNullException.ThrowIfNull(environment);
        return Find(collectionDirectory, environment)?.Values ?? EmptyValues;
    }

    /// <summary>
    /// These variables with <paramref name="values"/> as the secrets typed for
    /// <paramref name="environment"/> in <paramref name="collectionDirectory"/>, replacing what was
    /// kept for exactly that folder; empty values are left out, and an entry with none goes. Only an
    /// exact match is replaced, so two collections whose folders differ only in case (on Linux) never
    /// share values.
    /// </summary>
    public StoredVariables WithSecrets(string collectionDirectory, string environment, IEnumerable<KeyValuePair<string, string>> values)
    {
        ArgumentNullException.ThrowIfNull(collectionDirectory);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(values);
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            if (name.Length > 0 && value.Length > 0)
            {
                kept[name] = value;
            }
        }

        var others = Secrets.Where(s => !(string.Equals(s.Collection, collectionDirectory, StringComparison.Ordinal) && string.Equals(s.Environment, environment, StringComparison.Ordinal)));
        return this with
        {
            Secrets = kept.Count == 0 ? [.. others] : [.. others, new EnvironmentSecrets(collectionDirectory, environment, kept)],
        };
    }

    private EnvironmentSecrets? Find(string collectionDirectory, string environment)
    {
        var named = Secrets.Where(s => string.Equals(s.Environment, environment, StringComparison.Ordinal)).ToList();
        if (named.FirstOrDefault(s => string.Equals(s.Collection, collectionDirectory, StringComparison.Ordinal)) is { } exact)
        {
            return exact;
        }

        var key = Normal(collectionDirectory);
        var loose = named.Where(s => string.Equals(Normal(s.Collection), key, StringComparison.OrdinalIgnoreCase)).ToList();
        return loose.Count == 1 ? loose[0] : null;
    }

    private static string Normal(string directory) => Path.TrimEndingDirectorySeparator(directory);

    private static readonly IReadOnlyDictionary<string, string> EmptyValues = new Dictionary<string, string>();

    public bool Equals(StoredVariables? other) =>
        other is not null && Globals.SequenceEqual(other.Globals) && Secrets.SequenceEqual(other.Secrets);

    public override int GetHashCode() => HashCode.Combine(Globals.Count, Secrets.Count);
}
