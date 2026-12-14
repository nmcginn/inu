using System.Text;
using Inu.Cli.History;
using Inu.Core.Auth;
using Inu.Core.Curl;
using Inu.Core.Http;

namespace Inu.Cli.Send;

/// <summary>
/// Getting an OAuth 2.0 token before a request goes (decisions 132, 133), the same way for
/// <c>inu run</c>'s collection auth and <c>inu send --oauth2-profile</c>: the one INU keeps, a
/// refreshed one, or a new one, through the request's own proxy, <c>-k</c>, and timeout. <c>-v</c>
/// shows what was sent to the token endpoint, as it shows the request; nothing prints the
/// endpoint's answer. A token that can't be had stops the request: exit 2, as when the request
/// can't be sent.
/// </summary>
internal static class OAuth2Step
{
    /// <summary>
    /// The token to send, or <c>null</c> to send without one, when <paramref name="ExitCode"/> is
    /// <see cref="ExitCodes.Success"/>; otherwise the request mustn't go and inu exits with it.
    /// </summary>
    public readonly record struct Outcome(string? Token, int ExitCode)
    {
        public bool Ready => ExitCode == ExitCodes.Success;
    }

    /// <param name="hint">Said after a failure, where its fix lies: a profile's place in the window, say.</param>
    public static async Task<Outcome> GetTokenAsync(
        SendArguments parsed, CliHost host, OAuth2ClientCredentials oauth, SendOptions options, string? hint, CancellationToken cancellationToken)
    {
        var engine = new RequestEngine(host.Resolver, host.Time);
        using var token = await OAuth2Tokens.GetAsync(oauth, engine, options, CliHistory.TokenCache(host), host.Time, cancellationToken).ConfigureAwait(false);
        if (token.Cancelled)
        {
            return new Outcome(null, ExitCodes.Cancelled);
        }

        if (parsed.Verbose)
        {
            Text.Write(host.Stderr, Trace(oauth, token));
        }

        foreach (var warning in token.Warnings)
        {
            Text.Warning(host, warning);
        }

        if (token.Error is { } error)
        {
            Text.Error(host, hint is null ? error : $"{error} {hint}");
            return new Outcome(null, ExitCodes.TransportFailure);
        }

        return new Outcome(token.Token, ExitCodes.Success);
    }

    private static string Trace(OAuth2ClientCredentials oauth, OAuth2TokenResult token)
    {
        var text = new StringBuilder();
        if (token.Source is OAuth2TokenSource.Kept or OAuth2TokenSource.KeptExpired)
        {
            text.Append("* OAuth 2.0: using the token INU keeps for ").Append(oauth.TokenUrl).Append('\n');
        }

        foreach (var exchange in token.Exchanges)
        {
            text.Append("* OAuth 2.0: ").Append(exchange.What).Append(" at ").Append(exchange.Result.Exchanges.Count > 0 ? exchange.Result.Exchanges[0].Request.Url : oauth.TokenUrl).Append('\n');
            text.Append(Send.Trace.Verbose(exchange.Result));
        }

        return text.ToString();
    }
}
