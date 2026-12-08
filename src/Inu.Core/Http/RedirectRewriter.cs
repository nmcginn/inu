using System.Diagnostics.CodeAnalysis;

namespace Inu.Core.Http;

/// <summary>
/// Works out the next request when following a redirect, the way curl's <c>-L</c> does (decision 29).
/// Every change it makes is to an ordinary <see cref="RequestSpec"/> that the exchange records, so
/// the rewrite is visible rather than silent.
/// </summary>
internal static class RedirectRewriter
{
    private static readonly string[] BodyHeaders = ["Content-Length", "Content-Type", "Transfer-Encoding", "Content-Encoding"];

    /// <summary>Credentials that belong to one origin and must not be handed to another.</summary>
    private static readonly string[] OriginBoundHeaders = ["Authorization", "Cookie", "Proxy-Authorization"];

    public static bool IsRedirect(ReceivedResponse response) =>
        response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.HeaderValues("Location").Any();

    public static bool TryRewrite(
        RequestSpec request,
        RequestUrl url,
        ReceivedResponse response,
        bool keepMethod,
        [NotNullWhen(true)] out RequestSpec? next,
        [NotNullWhen(true)] out RequestUrl? nextUrl,
        [NotNullWhen(false)] out string? error)
    {
        next = null;
        nextUrl = null;
        var location = response.HeaderValues("Location").First();

        if (!Uri.TryCreate(url.WireUrl, UriKind.Absolute, out var current)
            || !Uri.TryCreate(current, location, out var resolved)
            || !RequestUrl.TryParse(resolved.AbsoluteUri, out nextUrl, out _))
        {
            error = $"The server redirected to '{location}', which INU can't follow. The redirect response is shown as received.";
            return false;
        }

        var method = request.Method;
        var dropBody = false;
        if (keepMethod)
        {
            // curl's -X with -L: the method word stays. Where curl switches to GET (a 301 or 302
            // after a request that carried a body, and any 303) it stops sending the body.
            var carriedBody = !request.Body.IsEmpty
                || request.Headers.Any(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                    || h.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase));
            dropBody = response.StatusCode == 303 || (response.StatusCode is 301 or 302 && carriedBody);
        }
        else if (response.StatusCode == 303 && method != "HEAD")
        {
            (method, dropBody) = ("GET", true);
        }
        else if (response.StatusCode is 301 or 302 && method == "POST")
        {
            (method, dropBody) = ("GET", true);
        }

        var crossOrigin = !url.IsSameOrigin(nextUrl);
        var headers = new List<HttpHeader>(request.Headers.Count);
        foreach (var header in request.Headers)
        {
            if (dropBody && BodyHeaders.Any(h => h.Equals(header.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (crossOrigin && OriginBoundHeaders.Any(h => h.Equals(header.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // A Host header names the server; on another origin it has to name the new one.
            headers.Add(crossOrigin && header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase)
                ? header with { Value = nextUrl.Authority }
                : header);
        }

        next = new RequestSpec(method, resolved.AbsoluteUri, headers, dropBody ? ReadOnlyMemory<byte>.Empty : request.Body);
        error = null;
        return true;
    }
}
