namespace Inu.Core.Secrets;

/// <summary>
/// A secret store that keeps nothing. Until the Keychain and DPAPI stores land (roadmap), this is
/// what both front ends use, so a sensitive header's value is withheld from history rather than
/// written in plain text (decision 51).
/// </summary>
public sealed class UnavailableSecretStore : ISecretStore
{
    public ValueTask<bool> TrySetAsync(string key, string value, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    public ValueTask<string?> TryGetAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);

    public ValueTask DeleteAsync(string key, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
