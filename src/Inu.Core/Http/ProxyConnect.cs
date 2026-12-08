using System.Globalization;
using System.Text;

namespace Inu.Core.Http;

/// <summary>The <c>CONNECT</c> request that opens a tunnel through a proxy, and what to say when the proxy refuses it.</summary>
internal static class ProxyConnect
{
    /// <summary>
    /// <c>CONNECT host:port HTTP/1.1</c> with curl's headers for it: <c>Host</c> naming the target,
    /// the proxy's <c>Proxy-Authorization</c> when it has credentials, and the request's own
    /// <c>User-Agent</c>, if it has one. Nothing else from the request goes to the proxy (decision 56).
    /// </summary>
    public static ProxyTunnel Request(RequestUrl url, RequestSpec request, ProxyServer proxy)
    {
        var host = url.Host.Contains(':', StringComparison.Ordinal) ? $"[{url.Host}]" : url.Host;
        var target = host + ":" + url.Port.ToString(CultureInfo.InvariantCulture);

        var headers = new List<HttpHeader> { new("Host", target) };
        if (proxy.Authorization is { } authorization)
        {
            headers.Add(new HttpHeader("Proxy-Authorization", authorization));
        }

        if (request.Headers.LastOrDefault(h => h.Name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) is { Name: not null } userAgent)
        {
            headers.Add(new HttpHeader("User-Agent", userAgent.Value));
        }

        var head = new StringBuilder(128);
        head.Append("CONNECT ").Append(target).Append(" HTTP/1.1\r\n");
        foreach (var header in headers)
        {
            head.Append(header.Name).Append(": ").Append(header.Value).Append("\r\n");
        }

        head.Append("\r\n");
        return new ProxyTunnel(target, headers, Encoding.UTF8.GetBytes(head.ToString()), null);
    }

    /// <summary>Why the tunnel didn't open, naming the proxy and its answer, and what to try next.</summary>
    public static string Refusal(ProxyServer proxy, string target, RequestUrl url, ReceivedResponse answer)
    {
        var status = answer.ReasonPhrase.Length == 0
            ? answer.StatusCode.ToString(CultureInfo.InvariantCulture)
            : $"{answer.StatusCode.ToString(CultureInfo.InvariantCulture)} {answer.ReasonPhrase}";
        var opening = $"The proxy {proxy.Authority} (from {proxy.SettingName}) answered the CONNECT for {target} with {status}, so nothing was sent to {url.Authority}.";
        var advice = answer.StatusCode switch
        {
            407 when proxy.Authorization is null => " It wants credentials.",
            407 => " It didn't accept the credentials given.",
            403 => " It may not allow connections to this host or port.",
            502 or 503 or 504 => " It couldn't reach the server; check the URL, and whether the proxy can reach that host.",
            _ => "",
        };
        return opening + advice;
    }
}
