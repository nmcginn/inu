using System.Collections.Concurrent;
using Inu.Core.Secrets;

namespace Inu.Testing;

/// <summary>
/// The secret store tests use instead of Keychain or DPAPI (decision 51). Thread-safe, so
/// concurrent saves can share one. <see cref="Refuse"/> makes it behave like a locked or missing store.
/// </summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new(StringComparer.Ordinal);

    /// <summary>When true, every write is refused, as a locked keychain would.</summary>
    public bool Refuse { get; set; }

    public IReadOnlyDictionary<string, string> Contents => _secrets;

    public ValueTask<bool> TrySetAsync(string key, string value, CancellationToken cancellationToken)
    {
        if (Refuse)
        {
            return ValueTask.FromResult(false);
        }

        _secrets[key] = value;
        return ValueTask.FromResult(true);
    }

    public ValueTask<string?> TryGetAsync(string key, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_secrets.TryGetValue(key, out var value) ? value : null);

    public ValueTask DeleteAsync(string key, CancellationToken cancellationToken)
    {
        _secrets.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }
}
