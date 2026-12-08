namespace Inu.Core.Secrets;

/// <summary>
/// Where secret values live instead of the history database: the OS secret store (Keychain on
/// macOS, DPAPI on Windows, PLAN §4.4 and §4.6), or an in-memory fake in tests (decision 51).
/// </summary>
/// <remarks>
/// Every member reports failure as a value, never an exception, and never puts the secret in a
/// message: a store that is missing, locked, or refuses a write just answers <c>false</c> or
/// <c>null</c>, and the caller withholds the value rather than writing it anywhere else.
/// </remarks>
public interface ISecretStore
{
    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/>, replacing any value there.</summary>
    /// <returns><c>false</c> when the value wasn't stored; the caller must not keep it some other way.</returns>
    ValueTask<bool> TrySetAsync(string key, string value, CancellationToken cancellationToken);

    /// <summary>The value under <paramref name="key"/>, or <c>null</c> if there is none or the store can't be read.</summary>
    ValueTask<string?> TryGetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Removes the value under <paramref name="key"/>, if any. Best effort.</summary>
    ValueTask DeleteAsync(string key, CancellationToken cancellationToken);
}
