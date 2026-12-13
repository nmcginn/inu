using System.Globalization;
using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.Http;

namespace Inu.Core.Auth;

/// <summary>Where the token a request goes with came from.</summary>
public enum OAuth2TokenSource
{
    /// <summary>The cache's, not expired.</summary>
    Kept,

    /// <summary>Asked for now, with the client's credentials.</summary>
    Fetched,

    /// <summary>Asked for now, with the cache's refresh token.</summary>
    Refreshed,

    /// <summary>The cache's, expired, used because the auth says not to fetch another (Bruno does the same).</summary>
    KeptExpired,

    /// <summary>None: nothing kept, and the auth says not to fetch one, so the request goes without.</summary>
    None,
}

/// <summary>One request sent to the token endpoint, for <c>-v</c>.</summary>
/// <param name="What">"asking for a token" or "refreshing the token", for people.</param>
public sealed record OAuth2Exchange(string What, SendResult Result);

/// <summary>
/// The token a request goes with, or why it can't go. Owns what was sent to the token endpoint,
/// whose bodies are disposed with it.
/// </summary>
public sealed record OAuth2TokenResult : IDisposable
{
    /// <summary>The token to send, or <c>null</c> to send without one (<see cref="OAuth2TokenSource.None"/>) or not at all.</summary>
    public string? Token { get; init; }

    public OAuth2TokenSource Source { get; init; }

    /// <summary>Why the request mustn't be sent: the token endpoint refused, or couldn't be reached. <c>null</c> when it may.</summary>
    public string? Error { get; init; }

    /// <summary>The send was cancelled while asking for a token.</summary>
    public bool Cancelled { get; init; }

    public IReadOnlyList<OAuth2Exchange> Exchanges { get; init; } = [];

    /// <summary>What the user should know that doesn't stop the request: a cache that couldn't be used, an expired token sent anyway.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Succeeded => Error is null && !Cancelled;

    public void Dispose()
    {
        foreach (var exchange in Exchanges)
        {
            exchange.Result.Dispose();
        }
    }
}

/// <summary>
/// OAuth 2.0's client-credentials grant, as <c>@usebruno/requests</c> 0.23.0's <c>getOAuth2Token</c>
/// sends it for <c>@usebruno/cli</c> 4.4.0, and a refresh as Bruno's app sends one (decision 133):
/// a kept token while it's good, then a refresh token when the auth says to use one, then a new
/// token. Every request goes through <see cref="RequestEngine"/> with the request's own proxy,
/// <c>-k</c>, and timeout, and follows no redirect. A failure is a value saying what the endpoint
/// said; the request isn't sent then. Nothing here ever writes a token in a message.
/// </summary>
public static class OAuth2Tokens
{
    /// <summary>The most of a token endpoint's answer read; a token response is a few hundred bytes.</summary>
    public const int MaxResponseBytes = 1024 * 1024;

    /// <summary>
    /// The token <paramref name="auth"/> sends with: the one <paramref name="cache"/> keeps while it
    /// hasn't expired, else a refreshed or new one, kept for next time. <paramref name="requestOptions"/>
    /// are the request's: its proxy, certificate check, and timeout apply to each token request too.
    /// </summary>
    public static async Task<OAuth2TokenResult> GetAsync(
        OAuth2ClientCredentials auth,
        RequestEngine engine,
        SendOptions requestOptions,
        IOAuth2TokenCache cache,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(requestOptions);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(time);

        var warnings = new List<string>();
        var exchanges = new List<OAuth2Exchange>();
        var options = TokenOptions(requestOptions);
        OAuth2TokenResult Done(OAuth2TokenSource source, string? token) =>
            new() { Token = token, Source = source, Exchanges = exchanges, Warnings = warnings };
        OAuth2TokenResult Failed(string? error, bool cancelled = false) =>
            new() { Error = cancelled ? null : error, Cancelled = cancelled, Exchanges = exchanges, Warnings = warnings };

        OAuth2CacheRead read;
        try
        {
            read = await cache.GetAsync(auth.Key, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failed(null, cancelled: true);
        }

        if (read.Error is { } readError)
        {
            warnings.Add(readError);
        }

        var kept = read.Token;
        var now = time.GetUtcNow();
        if (kept is not null && !kept.IsExpiredAt(now))
        {
            return Done(OAuth2TokenSource.Kept, kept.AccessToken);
        }

        if (kept is not null)
        {
            if (auth.AutoRefreshToken && kept.RefreshToken is { } refreshToken)
            {
                var refreshUrl = auth.RefreshTokenUrl.Length > 0 ? auth.RefreshTokenUrl : auth.TokenUrl;
                var refreshed = await AskAsync(engine, RefreshRequest(auth, refreshToken), options, "refreshing the token", refreshUrl, In(auth), exchanges, cancellationToken).ConfigureAwait(false);
                if (refreshed.Cancelled)
                {
                    return Failed(null, cancelled: true);
                }

                if (refreshed.Answer is { } answer)
                {
                    // An endpoint that issues no new refresh token leaves the one it was sent in use (RFC 6749 §6).
                    var token = Token(answer, time) with { RefreshToken = answer.RefreshToken ?? refreshToken };
                    await KeepAsync(cache, auth.Key, token, warnings).ConfigureAwait(false);
                    return Done(OAuth2TokenSource.Refreshed, token.AccessToken);
                }

                if (!auth.AutoFetchToken)
                {
                    return Failed($"{refreshed.Error} Its auth doesn't fetch a new token when the old one has expired (autoFetchToken is off), so the request wasn't sent. Get a new token on the request's Auth tab in INU's window, or turn autoFetchToken on{In(auth)}.");
                }

                warnings.Add($"{refreshed.Error} INU asked for a new token instead.");
            }
            else if (!auth.AutoFetchToken)
            {
                warnings.Add(
                    $"the OAuth 2.0 token INU keeps for {auth.TokenUrl} expired at {kept.ExpiresAt!.Value.ToString("u", CultureInfo.InvariantCulture)}, and its auth doesn't fetch a new one (autoFetchToken is off), so it's sent with the expired token, as Bruno sends it. Get a new token on the request's Auth tab in INU's window.");
                return Done(OAuth2TokenSource.KeptExpired, kept.AccessToken);
            }
        }
        else if (!auth.AutoFetchToken)
        {
            warnings.Add(
                $"its OAuth 2.0 auth doesn't fetch a token (autoFetchToken is off) and INU keeps none for {auth.TokenUrl}, so it's sent without one, as Bruno sends it. Get a token on the request's Auth tab in INU's window, or turn autoFetchToken on{In(auth)}.");
            return Done(OAuth2TokenSource.None, null);
        }

        return await FetchAsync(auth, engine, options, cache, time, " The request wasn't sent.", exchanges, warnings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A new token for <paramref name="auth"/>, asked for with the client's credentials whatever the
    /// cache keeps and whatever <c>autoFetchToken</c> says, and kept in place of any kept token: Bruno's
    /// app's Get Access Token, which INU's window offers on a collection tab's Auth (decision 136).
    /// The token request goes as <see cref="GetAsync"/> sends it; a failure says what the endpoint said.
    /// </summary>
    public static Task<OAuth2TokenResult> FetchAsync(
        OAuth2ClientCredentials auth,
        RequestEngine engine,
        SendOptions requestOptions,
        IOAuth2TokenCache cache,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(requestOptions);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(time);
        return FetchAsync(auth, engine, TokenOptions(requestOptions), cache, time, "", [], [], cancellationToken);
    }

    private static async Task<OAuth2TokenResult> FetchAsync(
        OAuth2ClientCredentials auth,
        RequestEngine engine,
        SendOptions options,
        IOAuth2TokenCache cache,
        TimeProvider time,
        string failedSuffix,
        List<OAuth2Exchange> exchanges,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var fetched = await AskAsync(engine, TokenRequest(auth), options, "asking for a token", auth.TokenUrl, In(auth), exchanges, cancellationToken).ConfigureAwait(false);
        if (fetched.Cancelled)
        {
            return new() { Cancelled = true, Exchanges = exchanges, Warnings = warnings };
        }

        if (fetched.Answer is not { } given)
        {
            return new() { Error = fetched.Error + failedSuffix, Exchanges = exchanges, Warnings = warnings };
        }

        var obtained = Token(given, time);
        await KeepAsync(cache, auth.Key, obtained, warnings).ConfigureAwait(false);
        return new() { Token = obtained.AccessToken, Source = OAuth2TokenSource.Fetched, Exchanges = exchanges, Warnings = warnings };
    }

    /// <summary>The request's proxy, <c>-k</c>, and timeout, and nothing else of its options: a token request follows no redirect and adds only Host, User-Agent, and Content-Length.</summary>
    private static SendOptions TokenOptions(SendOptions requestOptions) => requestOptions with
    {
        FollowRedirects = false,
        KeepMethodOnRedirect = false,
        DecodeContent = true,
        DefaultHeaderNames = new HashSet<string>(["Host", "User-Agent", "Content-Length"], StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>
    /// What INU keeps for <paramref name="auth"/>, for a collection tab (decision 136): whether a token
    /// is kept, when it was got and when it expires, in <paramref name="zone"/>'s time, and what the
    /// next send does with it. Never the token itself.
    /// </summary>
    public static string Describe(OAuth2Token? kept, OAuth2ClientCredentials auth, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(zone);
        string At(DateTimeOffset when) => TimeZoneInfo.ConvertTime(when, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        if (kept is null)
        {
            return auth.AutoFetchToken
                ? "INU keeps no token for this auth. The next send asks for one."
                : "INU keeps no token for this auth, and the auth doesn't fetch one (autoFetchToken is off), so it's sent without one until you get one here.";
        }

        var got = $"got {At(kept.ObtainedAt)}";
        var refresh = kept.RefreshToken is null ? "" : " It came with a refresh token.";
        if (kept.ExpiresAt is not { } expires)
        {
            return $"INU keeps a token for this auth, {got}. It doesn't expire: the token endpoint gave no expires_in.{refresh}";
        }

        if (!kept.IsExpiredAt(now))
        {
            return $"INU keeps a token for this auth, {got}. It expires at {At(expires)}.{refresh}";
        }

        var next = auth.AutoRefreshToken && kept.RefreshToken is not null
            ? "The next send refreshes it with its refresh token."
            : auth.AutoFetchToken
                ? "The next send asks for a new one."
                : "The auth doesn't fetch a new one (autoFetchToken is off), so it's sent as it is until you get a new one here.";
        return $"INU keeps a token for this auth, {got}, which expired at {At(expires)}. {next}";
    }

    /// <summary>" in Bruno or the file", or nothing when the caller says where.</summary>
    private static string In(OAuth2ClientCredentials auth) => auth.ChangedIn is { } where ? $" in {where}" : "";

    private static OAuth2Token Token(TokenAnswer answer, TimeProvider time)
    {
        var now = time.GetUtcNow();
        return new OAuth2Token(answer.AccessToken, answer.RefreshToken, now, answer.ExpiresInSeconds is { } seconds ? now.AddSeconds(seconds) : null);
    }

    private static async Task KeepAsync(IOAuth2TokenCache cache, OAuth2TokenKey key, OAuth2Token token, List<string> warnings)
    {
        // Not cancellable: the token was given, and keeping it saves the next send asking again.
        if (await cache.SaveAsync(key, token, CancellationToken.None).ConfigureAwait(false) is { } error)
        {
            warnings.Add(error);
        }
    }

    /// <summary>What the endpoint gave: the token, or why there's none.</summary>
    private readonly record struct Asked(TokenAnswer? Answer, string? Error, bool Cancelled);

    private sealed record TokenAnswer(string AccessToken, string? RefreshToken, double? ExpiresInSeconds);

    private static async Task<Asked> AskAsync(
        RequestEngine engine, RequestSpec request, SendOptions options, string what, string url, string changedIn, List<OAuth2Exchange> exchanges, CancellationToken cancellationToken)
    {
        if (request.Headers.Count == 0)
        {
            return new Asked(null, $"Getting an OAuth 2.0 token failed: its token URL '{url}' isn't one INU can send to. Check its access token URL{changedIn}.", false);
        }

        var result = await engine.SendAsync(request, options, cancellationToken).ConfigureAwait(false);
        exchanges.Add(new OAuth2Exchange(what, result));
        if (result.Outcome == SendOutcome.Cancelled)
        {
            return new Asked(null, null, true);
        }

        var doing = what == "refreshing the token" ? "Refreshing the OAuth 2.0 token" : "Getting an OAuth 2.0 token";
        if (!result.Succeeded)
        {
            return new Asked(null, $"{doing} from {url} failed: {result.ErrorMessage}", false);
        }

        var response = result.Response!;
        var status = $"{response.StatusCode.ToString(CultureInfo.InvariantCulture)} {response.ReasonPhrase}".TrimEnd();
        using var json = ParseObject(response.Body);
        var root = json?.RootElement;
        var error = root is { } r && r.TryGetProperty("error", out var e) ? Describe(e, r) : null;
        if (response.StatusCode is < 200 or >= 300)
        {
            var hint = response.StatusCode is 400 or 401 or 403
                ? " Check the client id, client secret, and scope its auth sends."
                : response.StatusCode is >= 300 and < 400 ? " INU doesn't follow a token endpoint's redirect; give the URL it redirects to." : "";
            return new Asked(null, $"{doing} from {url} failed: it answered {status}{(error is null ? "" : $" ({error})")}.{hint}", false);
        }

        if (error is not null)
        {
            return new Asked(null, $"{doing} from {url} failed: it answered {status} with the error {error}.", false);
        }

        if (root is not { } answer || !answer.TryGetProperty("access_token", out var accessToken) || AsText(accessToken) is not { Length: > 0 } token)
        {
            return new Asked(null, $"{doing} from {url} failed: it answered {status} without an access_token{(root is null ? ", in a body that isn't a JSON object" : "")}.", false);
        }

        var refresh = answer.TryGetProperty("refresh_token", out var refreshToken) && refreshToken.ValueKind == JsonValueKind.String && refreshToken.GetString() is { Length: > 0 } r2 ? r2 : null;
        return new Asked(new TokenAnswer(token, refresh, ExpiresIn(answer)), null, false);
    }

    /// <summary><c>error</c>, and <c>error_description</c> when given: OAuth 2.0's words for why, never a secret.</summary>
    private static string Describe(JsonElement error, JsonElement root)
    {
        var code = AsText(error) ?? error.GetRawText();
        return root.TryGetProperty("error_description", out var description) && AsText(description) is { Length: > 0 } text ? $"{code}: {text}" : code;
    }

    /// <summary>A string as it is, a number as JavaScript's template literal writes it; anything else isn't text.</summary>
    private static string? AsText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };

    /// <summary>
    /// Bruno's <c>expires_in</c>: a number, or text JavaScript's <c>*</c> reads as one; 0, missing, or
    /// anything else never expires, as Bruno's <c>isTokenExpired</c> treats it.
    /// </summary>
    private static double? ExpiresIn(JsonElement answer)
    {
        if (!answer.TryGetProperty("expires_in", out var value))
        {
            return null;
        }

        double seconds;
        if (value.ValueKind == JsonValueKind.Number)
        {
            seconds = value.GetDouble();
        }
        else if (value.ValueKind != JsonValueKind.String || !double.TryParse(value.GetString()!.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
        {
            return null;
        }

        return seconds is > 0 and < 1e12 ? seconds : null;
    }

    private static JsonDocument? ParseObject(MessageBody body)
    {
        if (body.IsEmpty || body.Length > MaxResponseBytes)
        {
            return null;
        }

        try
        {
            var json = JsonDocument.Parse(body.ReadAll());
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                return json;
            }

            json.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The token request, as <c>fetchTokenClientCredentials</c> builds it: <c>POST</c>, Content-Type and
    /// Accept, the client's credentials as Basic auth or in the body, the scope when it isn't blank,
    /// and the extra parameters. INU adds Host and its User-Agent, as it does to every collection
    /// request (decision 83), and Content-Length. A URL INU can't send to gives a request with no headers.
    /// </summary>
    public static RequestSpec TokenRequest(OAuth2ClientCredentials auth)
    {
        ArgumentNullException.ThrowIfNull(auth);
        var data = new List<(string Name, string Value)> { ("grant_type", "client_credentials") };
        if (auth.Scope.Trim().Length > 0)
        {
            data.Add(("scope", auth.Scope));
        }

        if (!auth.CredentialsInHeader)
        {
            data.Add(("client_id", auth.ClientId));
            if (auth.ClientSecret.Trim().Length > 0)
            {
                data.Add(("client_secret", auth.ClientSecret));
            }
        }

        return Build(auth, auth.TokenUrl, data, auth.TokenParameters);
    }

    /// <summary>
    /// A refresh, as Bruno's app's <c>refreshOauth2Token</c> builds it (its CLI never refreshes):
    /// <c>grant_type=refresh_token</c> and the refresh token, the client's credentials as the token
    /// request sends them, and the refresh's extra parameters, to the refresh URL or the token URL.
    /// </summary>
    public static RequestSpec RefreshRequest(OAuth2ClientCredentials auth, string refreshToken)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(refreshToken);
        var data = new List<(string Name, string Value)> { ("grant_type", "refresh_token"), ("refresh_token", refreshToken) };
        if (!auth.CredentialsInHeader)
        {
            data.Add(("client_id", auth.ClientId));
            if (auth.ClientSecret.Trim().Length > 0)
            {
                data.Add(("client_secret", auth.ClientSecret));
            }
        }

        return Build(auth, auth.RefreshTokenUrl.Length > 0 ? auth.RefreshTokenUrl : auth.TokenUrl, data, auth.RefreshParameters);
    }

    private static RequestSpec Build(OAuth2ClientCredentials auth, string url, List<(string Name, string Value)> data, IReadOnlyList<OAuth2Parameter> parameters)
    {
        var headers = new List<HttpHeader>
        {
            new("Content-Type", "application/x-www-form-urlencoded"),
            new("Accept", "application/json"),
        };
        if (auth.CredentialsInHeader)
        {
            headers.Add(new("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.ClientId}:{auth.ClientSecret}"))));
        }

        // applyAdditionalParameters: in order, a disabled or nameless one skipped.
        foreach (var parameter in parameters.Where(p => p.Enabled && p.Name.Length > 0))
        {
            switch (parameter.Placement)
            {
                case OAuth2ParameterPlacement.Header:
                    // axios's headers take a name in any case as the one already set: its value changes, its place and spelling don't.
                    var at = headers.FindIndex(h => h.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase));
                    if (at < 0)
                    {
                        headers.Add(new(parameter.Name, parameter.Value));
                    }
                    else
                    {
                        headers[at] = headers[at] with { Value = parameter.Value };
                    }

                    break;
                case OAuth2ParameterPlacement.Query:
                    url = QueryStrings.Append(url, parameter.Name, parameter.Value);
                    break;
                default:
                    var existing = data.FindIndex(d => d.Name == parameter.Name);
                    if (existing < 0)
                    {
                        data.Add((parameter.Name, parameter.Value));
                    }
                    else
                    {
                        data[existing] = (parameter.Name, parameter.Value);
                    }

                    break;
            }
        }

        var body = Encoding.UTF8.GetBytes(QueryStrings.Stringify(data));
        if (!RequestUrl.TryParse(url, out var parsed, out _))
        {
            return new RequestSpec("POST", url, [], body);
        }

        // A header the parameters set over one INU adds takes its place, as above.
        var sent = new List<HttpHeader> { new("Host", parsed.Authority), new("User-Agent", RequestDefaults.UserAgent) };
        foreach (var header in headers)
        {
            var at = sent.FindIndex(h => h.Name.Equals(header.Name, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                sent.Add(header);
            }
            else
            {
                sent[at] = sent[at] with { Value = header.Value };
            }
        }

        if (!sent.Any(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)))
        {
            sent.Add(new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture)));
        }

        return new RequestSpec("POST", url, sent, body);
    }
}
