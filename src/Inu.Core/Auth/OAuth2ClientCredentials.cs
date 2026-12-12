using Inu.Core.Collections;

namespace Inu.Core.Auth;

/// <summary>Where a request's OAuth 2.0 token goes.</summary>
public enum OAuth2TokenPlacement
{
    /// <summary><c>Authorization: &lt;prefix&gt; &lt;token&gt;</c>, trimmed, as Bruno's CLI writes it.</summary>
    Header,

    /// <summary>A query parameter, set as <c>URLSearchParams.set</c> sets it.</summary>
    Query,
}

/// <summary>What the token cache keeps a token under (decision 133): the token URL, the client's id, and the scope, as sent.</summary>
public readonly record struct OAuth2TokenKey(string TokenUrl, string ClientId, string Scope);

/// <summary>
/// An OAuth 2.0 client-credentials grant with every field filled in, ready to ask for a token
/// (decision 133). Bruno's CLI fills each field in as text, so a missing one is empty here.
/// </summary>
public sealed record OAuth2ClientCredentials
{
    public required string TokenUrl { get; init; }

    /// <summary>Where a refresh token is sent; empty to send it to <see cref="TokenUrl"/>.</summary>
    public string RefreshTokenUrl { get; init; } = "";

    public required string ClientId { get; init; }

    public string ClientSecret { get; init; } = "";

    public string Scope { get; init; } = "";

    /// <summary>The client's id and secret as Basic auth; otherwise as <c>client_id</c> and <c>client_secret</c> in the body.</summary>
    public bool CredentialsInHeader { get; init; }

    public OAuth2TokenPlacement TokenPlacement { get; init; }

    /// <summary>What goes before the token in <c>Authorization</c>: <c>Bearer</c>, or nothing.</summary>
    public string HeaderPrefix { get; init; } = "";

    /// <summary>The query parameter the token goes in.</summary>
    public string QueryKey { get; init; } = "access_token";

    public bool AutoFetchToken { get; init; } = true;

    public bool AutoRefreshToken { get; init; }

    /// <summary>The token request's extra parameters, filled in; disabled ones are kept and not sent.</summary>
    public IReadOnlyList<OAuth2Parameter> TokenParameters { get; init; } = [];

    /// <summary>A refresh request's extra parameters, filled in.</summary>
    public IReadOnlyList<OAuth2Parameter> RefreshParameters { get; init; } = [];

    /// <summary>Where it came from, for people: "the folder 'Users'", or <c>null</c> for the request's own.</summary>
    public string? From { get; init; }

    /// <summary>
    /// Where a person changes the auth, for the end of a message that says to: Bruno or the
    /// collection's file. <c>null</c> when the caller says it, as <c>inu send</c> does for a profile.
    /// </summary>
    public string? ChangedIn { get; init; } = "Bruno or the file";

    public OAuth2TokenKey Key => new(TokenUrl, ClientId, Scope);

    public bool Equals(OAuth2ClientCredentials? other) =>
        other is not null
        && TokenUrl == other.TokenUrl
        && RefreshTokenUrl == other.RefreshTokenUrl
        && ClientId == other.ClientId
        && ClientSecret == other.ClientSecret
        && Scope == other.Scope
        && CredentialsInHeader == other.CredentialsInHeader
        && TokenPlacement == other.TokenPlacement
        && HeaderPrefix == other.HeaderPrefix
        && QueryKey == other.QueryKey
        && AutoFetchToken == other.AutoFetchToken
        && AutoRefreshToken == other.AutoRefreshToken
        && TokenParameters.SequenceEqual(other.TokenParameters)
        && RefreshParameters.SequenceEqual(other.RefreshParameters)
        && From == other.From
        && ChangedIn == other.ChangedIn;

    public override int GetHashCode() => HashCode.Combine(TokenUrl, ClientId, Scope, TokenPlacement, TokenParameters.Count);
}

/// <summary>
/// A token the endpoint gave, as INU keeps it. <see cref="ExpiresAt"/> is <c>null</c> when the
/// answer had no <c>expires_in</c>, which Bruno takes as never expiring.
/// </summary>
public sealed record OAuth2Token(string AccessToken, string? RefreshToken, DateTimeOffset ObtainedAt, DateTimeOffset? ExpiresAt)
{
    /// <summary>Bruno's test: expired once the time is past <c>created_at + expires_in</c>.</summary>
    public bool IsExpiredAt(DateTimeOffset now) => ExpiresAt is { } expires && now > expires;
}
