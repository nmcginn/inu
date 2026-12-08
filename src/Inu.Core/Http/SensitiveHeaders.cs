namespace Inu.Core.Http;

/// <summary>
/// Request headers whose values are secrets (PLAN §4.3), redacted from <c>--json-result</c>, whose
/// output tends to end up in logs; only <c>-v</c> prints them. History, which stays on the user's
/// machine, keeps them as sent (decision 51).
/// </summary>
public static class SensitiveHeaders
{
    /// <summary><c>Authorization</c>, <c>Proxy-Authorization</c>, and <c>Cookie</c>, compared ignoring case.</summary>
    public static IReadOnlySet<string> Default { get; } =
        new HashSet<string>(["Authorization", "Proxy-Authorization", "Cookie"], StringComparer.OrdinalIgnoreCase);
}
