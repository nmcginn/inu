using System.Globalization;

namespace Inu.Core.Http;

/// <summary>
/// What both front ends say when a proxy, not the server, answered: the same words in
/// <c>inu send</c>'s warning and the GUI's response pane (M18). How to give credentials is each
/// front end's own to add, because they set them differently (<c>-U</c>, or the GUI's setting).
/// </summary>
public static class ProxyAnswers
{
    /// <summary>
    /// A proxy answered an <c>http://</c> request with 407 (decision 56). The response is the
    /// proxy's, though it arrives as a completed send; this says so, naming the proxy and the
    /// setting it came from, never its password.
    /// </summary>
    /// <param name="credentialsGiven">The request carried <c>Proxy-Authorization</c>: see <see cref="CarriesCredentials"/>.</param>
    public static string NotPassedOn(string authority, string settingName, string httpVersion, int statusCode, string reasonPhrase, bool credentialsGiven)
    {
        var status = statusCode.ToString(CultureInfo.InvariantCulture);
        var statusLine = reasonPhrase.Length == 0 ? $"{httpVersion} {status}" : $"{httpVersion} {status} {reasonPhrase}";
        return $"The proxy {authority} (from {settingName}) answered {statusLine}, so the request didn't reach the server. "
            + (credentialsGiven ? "It didn't accept the credentials given." : "It wants credentials.");
    }

    /// <summary>
    /// Whether a request to a proxy carried credentials: the <c>Proxy-Authorization</c> the engine
    /// added from the proxy's address or <c>-U</c>, or one the user wrote. The recorded request has
    /// it either way, so a history entry answers the same as the send did.
    /// </summary>
    public static bool CarriesCredentials(IEnumerable<HttpHeader> headers) =>
        headers.Any(h => h.Name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase));
}
