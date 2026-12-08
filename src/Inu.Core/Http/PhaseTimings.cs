namespace Inu.Core.Http;

/// <summary>
/// Where the time went in one hop, each phase measured, never estimated. A phase is <c>null</c>
/// when it didn't happen (no DNS for an IP literal, no TLS for <c>http://</c>) or didn't finish
/// because the hop failed first.
/// </summary>
/// <param name="Dns">Resolving the host name: the proxy's, when the hop goes through one.</param>
/// <param name="Connect">The TCP connect (to the proxy, when there is one), including any addresses that refused first.</param>
/// <param name="Tls">The TLS handshake.</param>
/// <param name="Send">Writing the request head and body.</param>
/// <param name="Wait">From the last byte sent to the first byte of the response (time to first byte).</param>
/// <param name="Download">From the first response byte to the last.</param>
/// <param name="Total">The whole hop, from start to the end of the body or the failure.</param>
public sealed record PhaseTimings(
    TimeSpan? Dns,
    TimeSpan? Connect,
    TimeSpan? Tls,
    TimeSpan? Send,
    TimeSpan? Wait,
    TimeSpan? Download,
    TimeSpan Total)
{
    /// <summary>
    /// Opening a <c>CONNECT</c> tunnel through a proxy: from writing the <c>CONNECT</c> to the end of the
    /// proxy's answer. <c>null</c> when the hop didn't use a tunnel (decision 56).
    /// </summary>
    public TimeSpan? Tunnel { get; init; }
}
