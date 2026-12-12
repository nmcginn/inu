using Inu.Core.Http;

namespace Inu.Core.Auth;

/// <summary>
/// A named OAuth 2.0 client-credentials client, kept in INU's database beside its settings and
/// edited under Settings in the window (decision 132), for <c>inu send --oauth2-profile &lt;name&gt;</c>.
/// Its fields are used as typed: a profile isn't in a collection, so nothing fills in
/// <c>{{variables}}</c>. The secret is kept as typed, as settings keep a proxy's credentials (decision 100).
/// </summary>
public sealed record OAuth2Profile
{
    /// <summary>What <c>--oauth2-profile</c> names it by.</summary>
    public required string Name { get; init; }

    public required string TokenUrl { get; init; }

    public required string ClientId { get; init; }

    public string ClientSecret { get; init; } = "";

    /// <summary>Sent as <c>scope</c> when it isn't blank.</summary>
    public string Scope { get; init; } = "";

    /// <summary>
    /// The client's id and secret as Basic auth (Bruno's <c>basic_auth_header</c>); otherwise as
    /// <c>client_id</c> and <c>client_secret</c> in the body, Bruno's default.
    /// </summary>
    public bool CredentialsInHeader { get; init; }

    /// <summary>
    /// The grant to ask with: the token request <see cref="OAuth2Tokens"/> sends for a collection
    /// request's client credentials, its token for <c>Authorization: Bearer</c>, fetched whenever
    /// none is kept or the kept one has expired. A refresh token isn't used: a client-credentials
    /// client asks again with its credentials (RFC 6749 §4.4.3). The token cache's key is the token
    /// URL, client id, and scope, so a collection with the same client shares the token (decision 132).
    /// </summary>
    public OAuth2ClientCredentials ToClientCredentials() => new()
    {
        TokenUrl = TokenUrl,
        ClientId = ClientId,
        ClientSecret = ClientSecret,
        Scope = Scope,
        CredentialsInHeader = CredentialsInHeader,
        TokenPlacement = OAuth2TokenPlacement.Header,
        HeaderPrefix = "Bearer",
        AutoFetchToken = true,
        AutoRefreshToken = false,
        From = $"the OAuth 2.0 profile '{Name}'",
        ChangedIn = null,
    };
}

/// <summary>Finding a profile by name, and what the window refuses to keep.</summary>
public static class OAuth2Profiles
{
    /// <summary>
    /// The profile called <paramref name="name"/>: the one spelled exactly so, else the only one
    /// that matches ignoring case; <c>null</c> when there is no such profile, or several match only
    /// ignoring case.
    /// </summary>
    public static OAuth2Profile? Find(IReadOnlyList<OAuth2Profile> profiles, string name)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(name);
        if (profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal)) is { } exact)
        {
            return exact;
        }

        var loose = profiles.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return loose.Count == 1 ? loose[0] : null;
    }

    /// <summary>
    /// Why <paramref name="profiles"/> can't be kept as they are, naming the profile, or <c>null</c>
    /// when they can: each needs a name no other has (ignoring case, since <c>--oauth2-profile</c>
    /// matches that way), a token URL INU can send to, and a client id, without which Bruno asks for
    /// no token either. The secret and scope may be empty. Nothing here repeats the secret.
    /// </summary>
    public static string? Problem(IReadOnlyList<OAuth2Profile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            var which = profile.Name.Trim().Length == 0 ? $"Profile {i + 1}" : $"The profile '{profile.Name}'";
            if (profile.Name.Trim().Length == 0)
            {
                return $"{which} has no name. Give it the name inu send --oauth2-profile will use, or remove it.";
            }

            if (profile.Name != profile.Name.Trim())
            {
                return $"{which} starts or ends with a space, which a shell drops unless it's quoted. Take the space out.";
            }

            if (!names.Add(profile.Name))
            {
                return $"Two profiles are called '{profile.Name}' (ignoring case), so --oauth2-profile couldn't tell them apart. Rename one.";
            }

            if (profile.TokenUrl.Trim().Length == 0)
            {
                return $"{which} has no token URL: the address it asks for a token at, such as https://auth.example.com/oauth/token.";
            }

            if (!RequestUrl.TryParse(profile.TokenUrl, out _, out var urlError))
            {
                return $"{which}'s token URL can't be used: {urlError}";
            }

            if (profile.ClientId.Length == 0)
            {
                return $"{which} has no client id. The token endpoint needs it to know the client.";
            }
        }

        return null;
    }

    /// <summary>
    /// What <c>--oauth2-profile</c> says when <paramref name="name"/> isn't one of
    /// <paramref name="profiles"/>: the names there are, or that there are none, and where they're made.
    /// </summary>
    public static string Unknown(IReadOnlyList<OAuth2Profile> profiles, string name)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(name);
        const string where = "Settings → OAuth 2.0 profiles in INU's window";
        if (profiles.Count == 0)
        {
            return $"there's no OAuth 2.0 profile called '{name}': INU has none yet. Add one under {where}, then give its name to --oauth2-profile.";
        }

        var names = profiles.Select(p => $"'{p.Name}'").ToList();
        var listed = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        var ambiguous = profiles.Count(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) > 1
            ? " Several match it ignoring case; give the name spelled exactly."
            : "";
        return $"there's no OAuth 2.0 profile called '{name}'.{ambiguous} INU has {listed}, under {where}.";
    }
}
