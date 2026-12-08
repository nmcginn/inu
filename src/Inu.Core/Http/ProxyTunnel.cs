namespace Inu.Core.Http;

/// <summary>
/// The <c>CONNECT</c> exchange that opened a tunnel through a proxy for an <c>https://</c> hop,
/// recorded like any other exchange so <c>-v</c>, <c>--json-result</c>, and history show it (decision 56).
/// </summary>
/// <param name="Target">What the tunnel was opened to: <c>host:port</c>, IPv6 bracketed.</param>
/// <param name="Headers">The <c>CONNECT</c> request's header lines, in wire order, <c>Proxy-Authorization</c> included.</param>
/// <param name="RequestHead">The exact bytes of the <c>CONNECT</c> request written to the proxy.</param>
/// <param name="Response">The proxy's answer, or <c>null</c> if none arrived. A 2xx opened the tunnel; anything else
/// ended the hop with <see cref="SendOutcome.TunnelFailed"/>, and its body, if any, is kept here.</param>
public sealed record ProxyTunnel(
    string Target,
    IReadOnlyList<HttpHeader> Headers,
    ReadOnlyMemory<byte> RequestHead,
    ReceivedResponse? Response);
