namespace Inu.Core.Http;

/// <summary>
/// Request headers whose values are secrets (PLAN §4.3): never written to history in plain text,
/// and redacted from <c>--json-result</c>. Only <c>-v</c> prints them.
/// </summary>
public static class SensitiveHeaders
{
    /// <summary><c>Authorization</c>, <c>Proxy-Authorization</c>, and <c>Cookie</c>, compared ignoring case.</summary>
    public static IReadOnlySet<string> Default { get; } =
        new HashSet<string>(["Authorization", "Proxy-Authorization", "Cookie"], StringComparer.OrdinalIgnoreCase);
}
