using System.Collections.Concurrent;
using System.Text;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Tests.Http;
using Inu.Testing;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Auth;

/// <summary>
/// M11b (decision 133): the client-credentials token request's bytes as Bruno's CLI 4.4.0 sends
/// them, the token kept and reused until it expires, a refresh token used when the auth says to,
/// and every way the token endpoint can fail said with what it answered, never with a secret.
/// A fake token endpoint on loopback stands in for the authorization server; a hand-moved clock
/// stands in for time passing.
/// </summary>
public sealed class OAuth2TokenTests(ServerFixture fixture)
{
    private static readonly string Ua = RequestDefaults.UserAgent;

    private LoopbackServer Server => fixture.Server;

    private string Host => $"127.0.0.1:{Server.HttpPort}";

    private static OAuth2ClientCredentials Auth(string tokenUrl, bool inHeader = false) => new()
    {
        TokenUrl = tokenUrl,
        ClientId = "shop cli",
        ClientSecret = "s3cr+é",
        Scope = "orders:read orders:write",
        CredentialsInHeader = inHeader,
        HeaderPrefix = "Bearer",
    };

    private static Task<OAuth2TokenResult> GetAsync(OAuth2ClientCredentials auth, IOAuth2TokenCache cache, TimeProvider? time = null, SendOptions? options = null, IHostResolver? resolver = null) =>
        OAuth2Tokens.GetAsync(auth, Send.Engine(resolver), options ?? SendOptions.Default, cache, time ?? TimeProvider.System, Token);

    private static string Body(string raw) => raw[(raw.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];

    [Fact]
    public async Task The_token_request_sends_the_client_s_credentials_in_the_body_as_qs_encodes_them()
    {
        var endpoint = new FakeTokenEndpoint(Server);

        using var result = await GetAsync(Auth(endpoint.Url), new MemoryCache());

        Assert.Equal(("tok-1", OAuth2TokenSource.Fetched), (result.Token, result.Source));
        var body = "grant_type=client_credentials&scope=orders%3Aread%20orders%3Awrite&client_id=shop%20cli&client_secret=s3cr%2B%C3%A9";
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {Ua}\r\nContent-Type: application/x-www-form-urlencoded\r\nAccept: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}",
            endpoint.Requests.Single());
    }

    [Fact]
    public async Task The_token_request_sends_the_client_s_credentials_as_Basic_auth_when_the_auth_says_basic_auth_header()
    {
        var endpoint = new FakeTokenEndpoint(Server);

        using var result = await GetAsync(Auth(endpoint.Url, inHeader: true), new MemoryCache());

        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("shop cli:s3cr+é"));
        var body = "grant_type=client_credentials&scope=orders%3Aread%20orders%3Awrite";
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {Ua}\r\nContent-Type: application/x-www-form-urlencoded\r\nAccept: application/json\r\nAuthorization: Basic {basic}\r\nContent-Length: {body.Length}\r\n\r\n{body}",
            endpoint.Requests.Single());
    }

    [Fact]
    public async Task A_blank_scope_and_secret_are_left_out_as_Bruno_leaves_them()
    {
        var endpoint = new FakeTokenEndpoint(Server);

        using var result = await GetAsync(Auth(endpoint.Url) with { Scope = "  ", ClientSecret = " " }, new MemoryCache());

        Assert.Equal("grant_type=client_credentials&client_id=shop%20cli", Body(endpoint.Requests.Single()));
    }

    [Fact]
    public async Task Extra_parameters_go_in_the_headers_query_and_body_as_applyAdditionalParameters_puts_them()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var auth = Auth(endpoint.Url + "?v=1") with
        {
            TokenParameters =
            [
                new("X-Tenant", "acme", true, OAuth2ParameterPlacement.Header),
                // axios takes a header in any case as the one already set: its value changes, not its place or spelling.
                new("accept", "application/jwt", true, OAuth2ParameterPlacement.Header),
                new("resource", "a b/c", true, OAuth2ParameterPlacement.Query),
                new("audience", "https://api.test", true, OAuth2ParameterPlacement.Body),
                // An existing key keeps its place; an integer-like one comes first, as JavaScript orders an object's keys.
                new("scope", "other", true, OAuth2ParameterPlacement.Body),
                new("10", "ten", true, OAuth2ParameterPlacement.Body),
                new("off", "x", false, OAuth2ParameterPlacement.Body),
                new("", "nameless", true, OAuth2ParameterPlacement.Header),
            ],
        };

        using var result = await GetAsync(auth, new MemoryCache());

        var raw = endpoint.Requests.Single();
        Assert.StartsWith($"POST {endpoint.Path}?v=1&resource=a+b%2Fc HTTP/1.1\r\n", raw, StringComparison.Ordinal);
        Assert.Contains("\r\nContent-Type: application/x-www-form-urlencoded\r\nAccept: application/jwt\r\nX-Tenant: acme\r\nContent-Length: ", raw, StringComparison.Ordinal);
        Assert.Equal("10=ten&grant_type=client_credentials&scope=other&client_id=shop%20cli&client_secret=s3cr%2B%C3%A9&audience=https%3A%2F%2Fapi.test", Body(raw));
        Assert.DoesNotContain("nameless", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_token_is_reused_until_it_expires_and_a_new_one_asked_for_after()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cache = new MemoryCache();
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
        var auth = Auth(endpoint.Url);

        using var first = await GetAsync(auth, cache, clock);
        clock.Advance(TimeSpan.FromSeconds(3600));
        using var second = await GetAsync(auth, cache, clock);
        clock.Advance(TimeSpan.FromSeconds(1));
        using var third = await GetAsync(auth, cache, clock);

        Assert.Equal(("tok-1", OAuth2TokenSource.Fetched), (first.Token, first.Source));
        // Bruno's isTokenExpired: expired only once the time is past created_at + expires_in.
        Assert.Equal(("tok-1", OAuth2TokenSource.Kept), (second.Token, second.Source));
        Assert.Empty(second.Exchanges);
        Assert.Equal(("tok-2", OAuth2TokenSource.Fetched), (third.Token, third.Source));
        Assert.Equal(2, endpoint.Count);
    }

    [Fact]
    public async Task A_token_is_kept_by_its_token_url_client_id_and_scope()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cache = new MemoryCache();
        var auth = Auth(endpoint.Url);

        using var a = await GetAsync(auth, cache);
        using var otherSecret = await GetAsync(auth with { ClientSecret = "rotated", HeaderPrefix = "Token" }, cache);
        using var otherScope = await GetAsync(auth with { Scope = "orders:read" }, cache);
        using var otherClient = await GetAsync(auth with { ClientId = "web" }, cache);

        Assert.Equal(["tok-1", "tok-1", "tok-2", "tok-3"], new[] { a, otherSecret, otherScope, otherClient }.Select(r => r.Token));
    }

    [Fact]
    public async Task A_token_with_no_expires_in_never_expires_as_Bruno_treats_it()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = n => (200, FakeTokenEndpoint.Token($"tok-{n}")) };
        var cache = new MemoryCache();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);

        using var first = await GetAsync(Auth(endpoint.Url), cache, clock);
        clock.Advance(TimeSpan.FromDays(400));
        using var later = await GetAsync(Auth(endpoint.Url), cache, clock);

        Assert.Equal((OAuth2TokenSource.Kept, "tok-1"), (later.Source, later.Token));
        Assert.Null(cache.Saved.Single().Value.ExpiresAt);
    }

    [Fact]
    public async Task An_expired_token_is_refreshed_with_its_refresh_token_at_the_refresh_url_when_the_auth_says_to()
    {
        var endpoint = new FakeTokenEndpoint(Server)
        {
            Answer = n => (200, n == 1 ? FakeTokenEndpoint.Token("tok-1", 60, "ref-1") : FakeTokenEndpoint.Token("tok-2", 60)),
        };
        var refresh = new FakeTokenEndpoint(Server)
        {
            Answer = n => (200, FakeTokenEndpoint.Token($"refreshed-{n}", 60)),
        };
        var cache = new MemoryCache();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var auth = Auth(endpoint.Url) with
        {
            RefreshTokenUrl = refresh.Url,
            AutoRefreshToken = true,
            RefreshParameters = [new("audience", "api", true, OAuth2ParameterPlacement.Body)],
        };

        using var first = await GetAsync(auth, cache, clock);
        clock.Advance(TimeSpan.FromSeconds(61));
        using var second = await GetAsync(auth, cache, clock);
        clock.Advance(TimeSpan.FromSeconds(61));
        using var third = await GetAsync(auth, cache, clock);

        Assert.Equal([("tok-1", OAuth2TokenSource.Fetched), ("refreshed-1", OAuth2TokenSource.Refreshed), ("refreshed-2", OAuth2TokenSource.Refreshed)], new[] { first, second, third }.Select(r => (r.Token, r.Source)));
        Assert.Equal(1, endpoint.Count);
        // Bruno's app's refreshOauth2Token; an answer with no new refresh token leaves the one sent in use.
        Assert.All(refresh.Requests, r => Assert.Equal("grant_type=refresh_token&refresh_token=ref-1&client_id=shop%20cli&client_secret=s3cr%2B%C3%A9&audience=api", Body(r)));
        Assert.Equal("ref-1", cache.Saved.Single().Value.RefreshToken);
    }

    [Fact]
    public async Task Without_auto_refresh_an_expired_token_with_a_refresh_token_is_replaced_by_a_new_one()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = n => (200, FakeTokenEndpoint.Token($"tok-{n}", 60, "ref")) };
        var cache = new MemoryCache();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);

        using var first = await GetAsync(Auth(endpoint.Url), cache, clock);
        clock.Advance(TimeSpan.FromMinutes(2));
        using var second = await GetAsync(Auth(endpoint.Url), cache, clock);

        Assert.Equal(("tok-2", OAuth2TokenSource.Fetched), (second.Token, second.Source));
        Assert.StartsWith("grant_type=client_credentials&", Body(endpoint.Requests[1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_refresh_falls_back_to_a_new_token_and_says_so()
    {
        var endpoint = new FakeTokenEndpoint(Server)
        {
            Answer = n => n == 2 ? (400, "{\"error\":\"invalid_grant\"}") : (200, FakeTokenEndpoint.Token($"tok-{n}", 60, "ref")),
        };
        var cache = new MemoryCache();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var auth = Auth(endpoint.Url) with { AutoRefreshToken = true };

        using var first = await GetAsync(auth, cache, clock);
        clock.Advance(TimeSpan.FromMinutes(2));
        using var second = await GetAsync(auth, cache, clock);

        Assert.Equal(("tok-3", OAuth2TokenSource.Fetched), (second.Token, second.Source));
        Assert.Equal(["refreshing the token", "asking for a token"], second.Exchanges.Select(e => e.What));
        Assert.Equal([$"Refreshing the OAuth 2.0 token from {endpoint.Url} failed: it answered 400 Bad Request (invalid_grant). Check the client id, client secret, and scope its auth sends. INU asked for a new token instead."], second.Warnings);
    }

    [Fact]
    public async Task A_refused_refresh_with_auto_fetch_off_stops_the_request()
    {
        var endpoint = new FakeTokenEndpoint(Server)
        {
            Answer = n => n == 2 ? (401, "{\"error\":\"invalid_grant\",\"error_description\":\"Token is not active\"}") : (200, FakeTokenEndpoint.Token("tok-1", 60, "ref")),
        };
        var cache = new MemoryCache();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var auth = Auth(endpoint.Url) with { AutoRefreshToken = true };

        using var first = await GetAsync(auth, cache, clock);
        clock.Advance(TimeSpan.FromMinutes(2));
        using var second = await GetAsync(auth with { AutoFetchToken = false }, cache, clock);

        Assert.False(second.Succeeded);
        Assert.Null(second.Token);
        Assert.Equal(
            $"Refreshing the OAuth 2.0 token from {endpoint.Url} failed: it answered 401 Unauthorized (invalid_grant: Token is not active). Check the client id, client secret, and scope its auth sends. Its auth doesn't fetch a new token when the old one has expired (autoFetchToken is off), so the request wasn't sent. Get a new token on the request's Auth tab in INU's window, or turn autoFetchToken on in Bruno or the file.",
            second.Error);
        Assert.Equal(2, endpoint.Count);
    }

    [Fact]
    public async Task With_auto_fetch_off_nothing_is_asked_for_an_expired_token_is_sent_as_Bruno_sends_it_and_none_is_none()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cache = new MemoryCache();
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
        var off = Auth(endpoint.Url) with { AutoFetchToken = false };

        using var none = await GetAsync(off, cache, clock);
        using var fetched = await GetAsync(off with { AutoFetchToken = true }, cache, clock);
        clock.Advance(TimeSpan.FromHours(2));
        using var expired = await GetAsync(off, cache, clock);

        Assert.Equal((null, OAuth2TokenSource.None), (none.Token, none.Source));
        Assert.True(none.Succeeded);
        Assert.Equal([$"its OAuth 2.0 auth doesn't fetch a token (autoFetchToken is off) and INU keeps none for {endpoint.Url}, so it's sent without one, as Bruno sends it. Get a token on the request's Auth tab in INU's window, or turn autoFetchToken on in Bruno or the file."], none.Warnings);
        Assert.Equal(("tok-1", OAuth2TokenSource.KeptExpired), (expired.Token, expired.Source));
        Assert.Equal([$"the OAuth 2.0 token INU keeps for {endpoint.Url} expired at 2026-12-11 10:00:00Z, and its auth doesn't fetch a new one (autoFetchToken is off), so it's sent with the expired token, as Bruno sends it. Get a new token on the request's Auth tab in INU's window."], expired.Warnings);
        Assert.Equal(1, endpoint.Count);
    }

    public static TheoryData<int, string, string> Refusals => new()
    {
        { 401, "{\"error\":\"invalid_client\",\"error_description\":\"Client authentication failed\"}", "it answered 401 Unauthorized (invalid_client: Client authentication failed). Check the client id, client secret, and scope its auth sends." },
        { 500, "<html>oops</html>", "it answered 500 Internal Server Error." },
        { 302, "", "it answered 302 Found. INU doesn't follow a token endpoint's redirect; give the URL it redirects to." },
        { 200, "{\"token_type\":\"Bearer\"}", "it answered 200 OK without an access_token." },
        { 200, "access_token=t", "it answered 200 OK without an access_token, in a body that isn't a JSON object." },
        { 200, "{\"error\":\"temporarily_unavailable\"}", "it answered 200 OK with the error temporarily_unavailable." },
        { 200, "{\"access_token\":\"\"}", "it answered 200 OK without an access_token." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_token_endpoint_that_gives_no_token_stops_the_request_with_what_it_answered_and_never_the_secret(int status, string body, string said)
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (status, body) };
        var cache = new MemoryCache();

        using var result = await GetAsync(Auth(endpoint.Url), cache);

        Assert.False(result.Succeeded);
        Assert.Equal($"Getting an OAuth 2.0 token from {endpoint.Url} failed: {said} The request wasn't sent.", result.Error);
        Assert.DoesNotContain("s3cr", result.Error, StringComparison.Ordinal);
        Assert.Empty(cache.Saved);
    }

    [Fact]
    public async Task A_token_endpoint_that_can_t_be_reached_is_said_with_the_engine_s_words()
    {
        using var result = await GetAsync(Auth("http://127.0.0.1:9/token"), new MemoryCache());

        Assert.False(result.Succeeded);
        Assert.StartsWith("Getting an OAuth 2.0 token from http://127.0.0.1:9/token failed: Couldn't connect to 127.0.0.1:9", result.Error, StringComparison.Ordinal);
        Assert.EndsWith(" The request wasn't sent.", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_url_INU_can_t_send_to_is_said_before_anything_is_sent()
    {
        using var result = await GetAsync(Auth("{{auth}}/token"), new MemoryCache());

        Assert.Equal("Getting an OAuth 2.0 token failed: its token URL '{{auth}}/token' isn't one INU can send to. Check its access token URL in Bruno or the file. The request wasn't sent.", result.Error);
        Assert.Empty(result.Exchanges);
    }

    [Fact]
    public async Task Cancelling_while_the_token_endpoint_says_nothing_is_cancelled_not_a_failure()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));

        using var result = await OAuth2Tokens.GetAsync(Auth(Server.Url("/never")), Send.Engine(), SendOptions.Default, new MemoryCache(), TimeProvider.System, cancel.Token);

        Assert.True(result.Cancelled);
        Assert.Null(result.Error);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task The_token_request_goes_through_the_request_s_proxy()
    {
        await using var proxy = LoopbackProxy.Start();
        var endpoint = new FakeTokenEndpoint(Server);
        var options = new SendOptions { Proxy = new ProxySettings { Http = new ConfiguredProxy($"http://{proxy.Address}", "-x") } };

        using var result = await GetAsync(Auth(endpoint.Url), new MemoryCache(), options: options);

        Assert.Equal("tok-1", result.Token);
        Assert.StartsWith($"POST {endpoint.Url} HTTP/1.1\r\n", proxy.Heads.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_https_token_endpoint_s_certificate_is_checked_unless_the_request_accepts_invalid_ones()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var url = Server.HttpsUrl(endpoint.Path);
        var resolver = FakeHostResolver.Loopback("localhost");

        using var checkedResult = await GetAsync(Auth(url), new MemoryCache(), resolver: resolver);
        using var insecure = await GetAsync(Auth(url), new MemoryCache(), options: new SendOptions { AllowInvalidCertificates = true }, resolver: resolver);

        Assert.False(checkedResult.Succeeded);
        Assert.Contains("certificate", checkedResult.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("tok-1", insecure.Token);
    }

    [Fact]
    public async Task A_token_that_can_t_be_kept_is_still_used_and_said()
    {
        var endpoint = new FakeTokenEndpoint(Server);

        using var result = await GetAsync(Auth(endpoint.Url), new MemoryCache { SaveError = "the disk is full." });

        Assert.Equal("tok-1", result.Token);
        Assert.Equal(["the disk is full."], result.Warnings);
    }

    [Fact]
    public async Task The_database_keeps_a_token_across_stores_and_drops_expired_ones_that_can_t_be_refreshed()
    {
        var directory = NewDirectory();
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
        var options = new Inu.Core.History.HistoryStoreOptions { Directory = directory };
        var now = clock.GetUtcNow();
        var a = new OAuth2TokenKey("http://auth.test/t", "a", "");
        var b = new OAuth2TokenKey("http://auth.test/t", "b", "");
        var c = new OAuth2TokenKey("http://auth.test/t", "c", "s");

        var store = new OAuth2TokenStore(options, clock);
        Assert.Equal(new OAuth2CacheRead(null, null), await store.GetAsync(a, Token));
        Assert.Null(await store.SaveAsync(a, new OAuth2Token("short", null, now, now.AddMinutes(1)), Token));
        Assert.Null(await store.SaveAsync(b, new OAuth2Token("short-with-refresh", "ref", now, now.AddMinutes(1)), Token));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(await store.SaveAsync(c, new OAuth2Token("new", null, clock.GetUtcNow(), null), Token));

        var again = new OAuth2TokenStore(options, clock);
        Assert.Null((await again.GetAsync(a, Token)).Token);
        Assert.Equal(new OAuth2Token("short-with-refresh", "ref", now, now.AddMinutes(1)), (await again.GetAsync(b, Token)).Token);
        Assert.Equal(new OAuth2Token("new", null, clock.GetUtcNow(), null), (await again.GetAsync(c, Token)).Token);
    }

    [Fact]
    public async Task An_unwritable_history_directory_is_a_message_not_an_exception()
    {
        var file = Path.Combine(NewDirectory(), "not-a-directory");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "", Token);
        var store = new OAuth2TokenStore(new Inu.Core.History.HistoryStoreOptions { Directory = file }, TimeProvider.System);

        var saved = await store.SaveAsync(new OAuth2TokenKey("u", "c", ""), new OAuth2Token("t", null, DateTimeOffset.UnixEpoch, null), Token);

        Assert.NotNull(saved);
        Assert.StartsWith("couldn't keep the OAuth 2.0 token in ", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("\"t\"", saved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Getting_a_token_asks_anew_whatever_is_kept_and_whatever_autoFetchToken_says_and_keeps_it()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var auth = Auth(endpoint.Url) with { AutoFetchToken = false };
        var cache = new MemoryCache();
        var now = DateTimeOffset.UtcNow;
        cache.Saved[auth.Key] = new OAuth2Token("still-good", "ref", now, now.AddHours(1));

        using var result = await OAuth2Tokens.FetchAsync(auth, Send.Engine(), SendOptions.Default, cache, TimeProvider.System, Token);

        Assert.Equal(("tok-1", OAuth2TokenSource.Fetched, true), (result.Token, result.Source, result.Succeeded));
        Assert.StartsWith("grant_type=client_credentials&", Body(endpoint.Requests.Single()), StringComparison.Ordinal);
        Assert.Equal("tok-1", cache.Saved[auth.Key].AccessToken);
        Assert.Null(cache.Saved[auth.Key].RefreshToken);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task Getting_a_token_the_endpoint_refuses_says_what_it_answered_and_leaves_the_kept_one()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (401, "{\"error\":\"invalid_client\"}") };
        var auth = Auth(endpoint.Url);
        var cache = new MemoryCache();
        var kept = new OAuth2Token("kept", null, DateTimeOffset.UtcNow, null);
        cache.Saved[auth.Key] = kept;

        using var result = await OAuth2Tokens.FetchAsync(auth, Send.Engine(), SendOptions.Default, cache, TimeProvider.System, Token);

        Assert.False(result.Succeeded);
        Assert.Equal($"Getting an OAuth 2.0 token from {endpoint.Url} failed: it answered 401 Unauthorized (invalid_client). Check the client id, client secret, and scope its auth sends.", result.Error);
        Assert.DoesNotContain("s3cr", result.Error, StringComparison.Ordinal);
        Assert.Same(kept, cache.Saved[auth.Key]);
    }

    [Fact]
    public async Task Cancelling_a_token_being_got_is_cancelled_not_a_failure()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));

        using var result = await OAuth2Tokens.FetchAsync(Auth(Server.Url("/never")), Send.Engine(), SendOptions.Default, new MemoryCache(), TimeProvider.System, cancel.Token);

        Assert.True(result.Cancelled);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task The_database_forgets_one_token_and_forgetting_where_none_is_kept_makes_nothing()
    {
        var directory = NewDirectory();
        var options = new Inu.Core.History.HistoryStoreOptions { Directory = directory };
        var store = new OAuth2TokenStore(options, TimeProvider.System);
        var a = new OAuth2TokenKey("http://auth.test/t", "a", "");
        var b = new OAuth2TokenKey("http://auth.test/t", "b", "");

        Assert.Null(await store.ForgetAsync(a, Token));
        Assert.False(Directory.Exists(directory));

        Assert.Null(await store.SaveAsync(a, new OAuth2Token("ta", null, DateTimeOffset.UtcNow, null), Token));
        Assert.Null(await store.SaveAsync(b, new OAuth2Token("tb", null, DateTimeOffset.UtcNow, null), Token));
        Assert.Null(await store.ForgetAsync(a, Token));
        Assert.Null(await store.ForgetAsync(a, Token));

        var again = new OAuth2TokenStore(options, TimeProvider.System);
        Assert.Null((await again.GetAsync(a, Token)).Token);
        Assert.Equal("tb", (await again.GetAsync(b, Token)).Token!.AccessToken);
    }

    [Fact]
    public async Task Forgetting_in_a_database_that_isn_t_one_is_a_message_not_an_exception()
    {
        var directory = Directory.CreateDirectory(NewDirectory()).FullName;
        var options = new Inu.Core.History.HistoryStoreOptions { Directory = directory };
        var store = new OAuth2TokenStore(options, TimeProvider.System);
        await File.WriteAllTextAsync(store.DatabasePath, new string('x', 4096), Token);

        var forgot = await store.ForgetAsync(new OAuth2TokenKey("u", "c", ""), Token);

        Assert.NotNull(forgot);
        Assert.StartsWith($"couldn't forget the OAuth 2.0 token kept in '{store.DatabasePath}': ", forgot, StringComparison.Ordinal);
    }

    public static TheoryData<string, bool, bool, string> Descriptions => new()
    {
        { "none", true, false, "INU keeps no token for this auth. The next send asks for one." },
        { "none", false, false, "INU keeps no token for this auth, and the auth doesn't fetch one (autoFetchToken is off), so it's sent without one until you get one here." },
        { "good", true, false, "INU keeps a token for this auth, got 2026-12-13 10:00:00. It expires at 2026-12-13 11:00:00. It came with a refresh token." },
        { "forever", true, false, "INU keeps a token for this auth, got 2026-12-13 10:00:00. It doesn't expire: the token endpoint gave no expires_in." },
        { "expired", true, true, "INU keeps a token for this auth, got 2026-12-13 10:00:00, which expired at 2026-12-13 11:00:00. The next send refreshes it with its refresh token." },
        { "expired", true, false, "INU keeps a token for this auth, got 2026-12-13 10:00:00, which expired at 2026-12-13 11:00:00. The next send asks for a new one." },
        { "expired", false, false, "INU keeps a token for this auth, got 2026-12-13 10:00:00, which expired at 2026-12-13 11:00:00. The auth doesn't fetch a new one (autoFetchToken is off), so it's sent as it is until you get a new one here." },
        { "expired-no-refresh", true, true, "INU keeps a token for this auth, got 2026-12-13 10:00:00, which expired at 2026-12-13 11:00:00. The next send asks for a new one." },
    };

    [Theory]
    [MemberData(nameof(Descriptions))]
    public void What_is_kept_is_said_with_when_it_expires_and_what_the_next_send_does_never_the_token(string kept, bool autoFetch, bool autoRefresh, string said)
    {
        var got = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
        var token = kept switch
        {
            "good" => new OAuth2Token("secret-token", "secret-refresh", got, got.AddHours(1)),
            "forever" => new OAuth2Token("secret-token", null, got, null),
            "expired" => new OAuth2Token("secret-token", "secret-refresh", got, got.AddHours(1)),
            "expired-no-refresh" => new OAuth2Token("secret-token", null, got, got.AddHours(1)),
            _ => null,
        };
        var now = kept.StartsWith("expired", StringComparison.Ordinal) ? got.AddHours(2) : got.AddMinutes(5);

        var text = OAuth2Tokens.Describe(token, Auth("http://auth.test/t") with { AutoFetchToken = autoFetch, AutoRefreshToken = autoRefresh }, now, TimeZoneInfo.Utc);

        Assert.Equal(said, text);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Times_are_said_in_the_local_time_zone()
    {
        var got = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("Test+9", TimeSpan.FromHours(9), "Test+9", "Test+9");

        var text = OAuth2Tokens.Describe(new OAuth2Token("t", null, got, got.AddHours(1)), Auth("http://auth.test/t"), got, tokyo);

        Assert.Equal("INU keeps a token for this auth, got 2026-12-13 19:00:00. It expires at 2026-12-13 20:00:00.", text);
    }

    /// <summary>A cache in memory: what was saved, and an error to give instead when a test wants one.</summary>
    private sealed class MemoryCache : IOAuth2TokenCache
    {
        public ConcurrentDictionary<OAuth2TokenKey, OAuth2Token> Saved { get; } = new();

        public string? SaveError { get; init; }

        public Task<OAuth2CacheRead> GetAsync(OAuth2TokenKey key, CancellationToken cancellationToken) =>
            Task.FromResult(new OAuth2CacheRead(Saved.GetValueOrDefault(key), null));

        public Task<string?> SaveAsync(OAuth2TokenKey key, OAuth2Token token, CancellationToken cancellationToken)
        {
            if (SaveError is null)
            {
                Saved[key] = token;
            }

            return Task.FromResult(SaveError);
        }

        public Task<string?> ForgetAsync(OAuth2TokenKey key, CancellationToken cancellationToken)
        {
            Saved.TryRemove(key, out _);
            return Task.FromResult<string?>(null);
        }
    }
}
