namespace Inu.Testing;

/// <summary>
/// One request and one environment, and whether the send goes through the proxy: run against both
/// <c>inu send</c> and the GUI, so the same request goes the same way from either (decision 63, M18).
/// </summary>
/// <param name="Name">The case's name, a theory's data.</param>
/// <param name="Environment">The proxy variables; <c>{proxy}</c> stands for the loopback proxy's address.</param>
/// <param name="Https">An <c>https://</c> URL, which goes through a <c>CONNECT</c> tunnel; otherwise <c>http://</c>.</param>
/// <param name="Host">The URL's host: <c>localhost</c> or <c>127.0.0.1</c>. Both reach the loopback server.</param>
/// <param name="ThroughProxy">Whether the proxy should see the request.</param>
public sealed record ProxyEnvironmentCase(string Name, IReadOnlyDictionary<string, string> Environment, bool Https, string Host, bool ThroughProxy)
{
    /// <summary>The environment with the proxy's address filled in.</summary>
    public Dictionary<string, string> With(LoopbackProxy proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        return Environment.ToDictionary(e => e.Key, e => e.Value.Replace("{proxy}", proxy.Address, StringComparison.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>The URL to send, on the loopback server's port for the scheme, to its echo endpoint.</summary>
    public string Url(LoopbackServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return Https ? $"https://{Host}:{server.HttpsPort}/echo" : $"http://{Host}:{server.HttpPort}/echo";
    }

    /// <summary>What the proxy saw first: absolute form for <c>http://</c>, <c>CONNECT</c> for <c>https://</c>.</summary>
    public string ExpectedHeadStart(LoopbackServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return Https ? $"CONNECT {Host}:{server.HttpsPort} HTTP/1.1\r\n" : $"GET {Url(server)} HTTP/1.1\r\n";
    }

    public override string ToString() => Name;
}

/// <summary>The cases, from curl's precedence and <c>no_proxy</c> matching (decision 56).</summary>
public static class ProxyEnvironmentCases
{
    public static IReadOnlyList<ProxyEnvironmentCase> All { get; } =
    [
        Case("http_proxy for an http URL", Https: false, "127.0.0.1", ThroughProxy: true, ("http_proxy", "{proxy}")),
        Case("https_proxy for an https URL", Https: true, "localhost", ThroughProxy: true, ("https_proxy", "http://{proxy}/")),
        Case("HTTPS_PROXY for an https URL", Https: true, "localhost", ThroughProxy: true, ("HTTPS_PROXY", "{proxy}")),
        Case("all_proxy for an http URL", Https: false, "127.0.0.1", ThroughProxy: true, ("all_proxy", "{proxy}")),
        Case("ALL_PROXY for an https URL", Https: true, "localhost", ThroughProxy: true, ("ALL_PROXY", "{proxy}")),
        Case("https_proxy alone leaves an http URL direct", Https: false, "127.0.0.1", ThroughProxy: false, ("https_proxy", "{proxy}")),
        Case("http_proxy alone leaves an https URL direct", Https: true, "localhost", ThroughProxy: false, ("http_proxy", "{proxy}")),
        Case("uppercase HTTP_PROXY is never read", Https: false, "127.0.0.1", ThroughProxy: false, ("HTTP_PROXY", "{proxy}")),
        Case("an empty http_proxy wins over ALL_PROXY", Https: false, "127.0.0.1", ThroughProxy: false, ("http_proxy", ""), ("ALL_PROXY", "{proxy}")),
        Case("no_proxy naming the host goes direct", Https: true, "localhost", ThroughProxy: false, ("https_proxy", "{proxy}"), ("no_proxy", "example.test, .LOCALHOST")),
        Case("NO_PROXY with a CIDR range goes direct", Https: false, "127.0.0.1", ThroughProxy: false, ("http_proxy", "{proxy}"), ("NO_PROXY", "127.0.0.0/8")),
        Case("no_proxy naming localhost doesn't match the IP", Https: false, "127.0.0.1", ThroughProxy: true, ("http_proxy", "{proxy}"), ("no_proxy", "localhost")),
        Case("no_proxy star goes direct", Https: true, "localhost", ThroughProxy: false, ("https_proxy", "{proxy}"), ("no_proxy", "*")),
        Case("lowercase no_proxy wins over NO_PROXY", Https: false, "127.0.0.1", ThroughProxy: true, ("http_proxy", "{proxy}"), ("no_proxy", "other.test"), ("NO_PROXY", "127.0.0.1")),
    ];

    public static IEnumerable<string> Names => All.Select(c => c.Name);

    public static ProxyEnvironmentCase Named(string name) => All.Single(c => c.Name == name);

    private static ProxyEnvironmentCase Case(string name, bool Https, string host, bool ThroughProxy, params (string Name, string Value)[] variables) =>
        new(name, variables.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal), Https, host, ThroughProxy);
}
