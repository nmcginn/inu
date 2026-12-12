using Inu.Core.Auth;
using Inu.Core.Http;

namespace Inu.Core.Tests.Auth;

/// <summary>
/// M11c (decision 132): an OAuth 2.0 profile asks with the same client-credentials grant a
/// collection's auth does and shares its token; <c>--oauth2-profile</c> finds a profile by its
/// name, or says which ones there are; and the window keeps nothing <c>inu send</c> couldn't use.
/// </summary>
public sealed class OAuth2ProfileTests
{
    private static OAuth2Profile Profile(string name = "staging", string tokenUrl = "https://auth.example.test/token", string clientId = "shop") => new()
    {
        Name = name,
        TokenUrl = tokenUrl,
        ClientId = clientId,
        ClientSecret = "s3cr3t",
        Scope = "orders:read",
    };

    [Fact]
    public void A_profile_asks_for_a_client_credentials_token_for_Authorization_Bearer_and_fetches_whenever_none_is_good()
    {
        var auth = Profile() with { CredentialsInHeader = true };

        var grant = auth.ToClientCredentials();

        Assert.Equal(
            new OAuth2ClientCredentials
            {
                TokenUrl = "https://auth.example.test/token",
                ClientId = "shop",
                ClientSecret = "s3cr3t",
                Scope = "orders:read",
                CredentialsInHeader = true,
                TokenPlacement = OAuth2TokenPlacement.Header,
                HeaderPrefix = "Bearer",
                AutoFetchToken = true,
                AutoRefreshToken = false,
                From = "the OAuth 2.0 profile 'staging'",
                ChangedIn = null,
            },
            grant);
        // The same request as a collection's auth with the same fields, so the endpoint sees one client either way.
        var collection = grant with { From = null, ChangedIn = "Bruno or the file" };
        Assert.Equal(OAuth2Tokens.TokenRequest(collection), OAuth2Tokens.TokenRequest(grant), RequestComparer.Instance);
    }

    [Fact]
    public void A_profile_and_a_collection_with_the_same_token_URL_client_and_scope_share_one_token()
    {
        var collection = new OAuth2ClientCredentials
        {
            TokenUrl = "https://auth.example.test/token",
            ClientId = "shop",
            ClientSecret = "another secret is the same client",
            Scope = "orders:read",
            TokenPlacement = OAuth2TokenPlacement.Query,
        };

        Assert.Equal(collection.Key, Profile().ToClientCredentials().Key);
        Assert.NotEqual(collection.Key, (Profile() with { Scope = "orders:write" }).ToClientCredentials().Key);
    }

    [Fact]
    public void A_name_is_found_as_spelled_then_as_the_one_profile_it_matches_ignoring_case()
    {
        IReadOnlyList<OAuth2Profile> profiles = [Profile("Staging"), Profile("prod"), Profile("PROD")];

        Assert.Equal("Staging", OAuth2Profiles.Find(profiles, "staging")?.Name);
        Assert.Equal("Staging", OAuth2Profiles.Find(profiles, "Staging")?.Name);
        Assert.Equal("PROD", OAuth2Profiles.Find(profiles, "PROD")?.Name);
        Assert.Null(OAuth2Profiles.Find(profiles, "Prod"));
        Assert.Null(OAuth2Profiles.Find(profiles, "dev"));
        Assert.Null(OAuth2Profiles.Find([], "staging"));
    }

    [Fact]
    public void An_unknown_name_lists_the_profiles_there_are_and_says_where_they_re_made()
    {
        const string where = "under Settings → OAuth 2.0 profiles in INU's window";

        Assert.Equal(
            "there's no OAuth 2.0 profile called 'x': INU has none yet. Add one under Settings → OAuth 2.0 profiles in INU's window, then give its name to --oauth2-profile.",
            OAuth2Profiles.Unknown([], "x"));
        Assert.Equal($"there's no OAuth 2.0 profile called 'x'. INU has 'staging', {where}.", OAuth2Profiles.Unknown([Profile()], "x"));
        Assert.Equal($"there's no OAuth 2.0 profile called 'x'. INU has 'a', 'b' and 'c', {where}.", OAuth2Profiles.Unknown([Profile("a"), Profile("b"), Profile("c")], "x"));
        Assert.Equal(
            $"there's no OAuth 2.0 profile called 'Prod'. Several match it ignoring case; give the name spelled exactly. INU has 'prod' and 'PROD', {where}.",
            OAuth2Profiles.Unknown([Profile("prod"), Profile("PROD")], "Prod"));
    }

    public static TheoryData<OAuth2Profile[], string> Unusable() => new()
    {
        { [Profile(name: "")], "Profile 1 has no name. Give it the name inu send --oauth2-profile will use, or remove it." },
        { [Profile(), Profile(name: "  ")], "Profile 2 has no name. Give it the name inu send --oauth2-profile will use, or remove it." },
        { [Profile(name: " staging")], "The profile ' staging' starts or ends with a space, which a shell drops unless it's quoted. Take the space out." },
        { [Profile(), Profile(name: "Staging")], "Two profiles are called 'Staging' (ignoring case), so --oauth2-profile couldn't tell them apart. Rename one." },
        { [Profile(tokenUrl: "")], "The profile 'staging' has no token URL: the address it asks for a token at, such as https://auth.example.com/oauth/token." },
        { [Profile(tokenUrl: "auth.example.test/token")], "The profile 'staging''s token URL can't be used: " },
        { [Profile(tokenUrl: "ftp://auth.example.test/token")], "The profile 'staging''s token URL can't be used: " },
        { [Profile(clientId: "")], "The profile 'staging' has no client id. The token endpoint needs it to know the client." },
    };

    [Theory]
    [MemberData(nameof(Unusable))]
    public void What_inu_send_couldn_t_use_is_refused_naming_the_profile_and_never_its_secret(OAuth2Profile[] profiles, string problem)
    {
        var said = OAuth2Profiles.Problem(profiles);

        Assert.NotNull(said);
        Assert.StartsWith(problem, said, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Profiles_inu_send_can_use_pass_with_no_secret_or_scope_and_Unicode_or_IPv6_in_the_URL()
    {
        Assert.Null(OAuth2Profiles.Problem([]));
        Assert.Null(OAuth2Profiles.Problem(
        [
            Profile() with { ClientSecret = "", Scope = "" },
            Profile("dev box", "http://[::1]:8080/token"),
            Profile("柴", "https://auth.example.test/トークン?realm=dev"),
        ]));
    }

    private sealed class RequestComparer : IEqualityComparer<RequestSpec>
    {
        public static RequestComparer Instance { get; } = new();

        public bool Equals(RequestSpec? x, RequestSpec? y) =>
            x is not null && y is not null && x.Method == y.Method && x.Url == y.Url && x.Headers.SequenceEqual(y.Headers) && x.Body.Span.SequenceEqual(y.Body.Span);

        public int GetHashCode(RequestSpec obj) => obj.Url.GetHashCode(StringComparison.Ordinal);
    }
}
