using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M11b (decision 133): a collection request's OAuth 2.0 auth read from both formats as
/// <c>@usebruno/cli</c> 4.4.0 reads it (filestore 0.15.0's <c>toBrunoOAuth2</c>, <c>@usebruno/lang</c>
/// 0.42.0's <c>bruToJson</c>), its client-credentials fields filled in, and the token put where the
/// auth says once a front end has it.
/// </summary>
public sealed class CollectionOAuth2Tests
{
    private const string Root = "opencollection: 1.0.0\ninfo:\n  name: Shop\n";

    private const string BrunoJson = "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n";

    private const string FullYaml =
        """

            type: oauth2
            flow: client_credentials
            accessTokenUrl: "{{auth}}/token"
            refreshTokenUrl: "{{auth}}/refresh"
            credentials:
              clientId: shop-cli
              clientSecret: "{{secret}}"
              placement: basic_auth_header
            scope: orders:read orders:write
            additionalParameters:
              accessTokenRequest:
                - name: audience
                  placement: body
                  value: https://api.test
                - name: X-Tenant
                  placement: header
                  value: "{{tenant}}"
                - name: resource
                  placement: query
                  value: orders
                - name: odd
                  placement: cookie
                  value: 1
                - name: empty
                  placement: body
              refreshTokenRequest:
                - name: audience
                  placement: body
                  value: https://api.test
            tokenConfig:
              id: credentials
              placement:
                header: Bearer
              source: access_token
            settings:
              autoFetchToken: true
              autoRefreshToken: true
        """;

    private static string Yaml(string url, string auth, string headers = "") =>
        $"info:\n  name: r\n  type: http\n\nhttp:\n  method: GET\n  url: \"{url}\"\n{headers}  auth:{(auth.StartsWith('\n') ? auth : " " + auth)}\n";

    private static string Bru(string url, string auth, string blocks) =>
        $"meta {{\n  name: r\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {url}\n  body: none\n  auth: {auth}\n}}\n\n{blocks}";

    private static async Task<CollectionTree> CollectionAsync(params (string Path, string Text)[] files)
    {
        var directory = NewDirectory();
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        var result = await CollectionFormats.OpenAsync(directory, new PhysicalFileSystem(), Token);
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(result.Collection!.BrokenFiles);
        return result.Collection!;
    }

    private static CollectionRequest Find(CollectionTree collection, string fileName)
    {
        static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
            folder.Items.SelectMany(i => i is CollectionFolder child ? All(child) : [i]);
        return All(collection.Root).OfType<CollectionRequest>().Single(r => Path.GetFileName(r.Path) == fileName);
    }

    private static async Task<PreparedRequest> PrepareAsync(CollectionTree collection, string fileName, VariableSources? sources = null)
    {
        var result = await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, fileName), new PhysicalFileSystem(), sources ?? VariableSources.None, Token);
        Assert.Null(result.Error);
        return result.Request!;
    }

    private static VariableSources Overrides(params (string Name, string Value)[] values) =>
        VariableSources.None with { Overrides = [.. values.Select(v => new KeyValuePair<string, string>(v.Name, v.Value))] };

    [Fact]
    public async Task A_YAML_client_credentials_auth_is_read_as_filestore_reads_it()
    {
        var collection = await CollectionAsync(("opencollection.yml", Root), ("r.yml", Yaml("http://api.test/x", FullYaml)));

        var oauth = Find(collection, "r.yml").Auth.OAuth2;

        Assert.Equal(
            new CollectionOAuth2("client_credentials")
            {
                AccessTokenUrl = "{{auth}}/token",
                RefreshTokenUrl = "{{auth}}/refresh",
                ClientId = "shop-cli",
                ClientSecret = "{{secret}}",
                CredentialsPlacement = "basic_auth_header",
                Scope = "orders:read orders:write",
                TokenPlacement = "header",
                TokenHeaderPrefix = "Bearer",
                AutoFetchToken = true,
                AutoRefreshToken = true,
                // reverseAdditionalParameters: a placement it doesn't know is a header; a missing value is empty.
                TokenParameters =
                [
                    new("audience", "https://api.test", true, OAuth2ParameterPlacement.Body),
                    new("X-Tenant", "{{tenant}}", true, OAuth2ParameterPlacement.Header),
                    new("resource", "orders", true, OAuth2ParameterPlacement.Query),
                    new("odd", "1", true, OAuth2ParameterPlacement.Header),
                    new("empty", "", true, OAuth2ParameterPlacement.Body),
                ],
                RefreshParameters = [new("audience", "https://api.test", true, OAuth2ParameterPlacement.Body)],
            },
            oauth);
    }

    [Theory]
    // No tokenConfig.placement: Bruno's CLI fills it in as "" and places the token nowhere.
    [InlineData("", null, null, null, true, false)]
    [InlineData("\n    tokenConfig:\n      placement:\n        query: tok", "url", null, "tok", true, false)]
    [InlineData("\n    tokenConfig:\n      placement:\n        header:", "header", "", null, true, false)]
    // settings' switches as written: autoFetchToken with no value is JavaScript's null, which is off.
    [InlineData("\n    settings:\n      autoFetchToken:\n      autoRefreshToken: true", null, null, null, false, true)]
    [InlineData("\n    settings:\n      autoFetchToken: false", null, null, null, false, false)]
    public async Task A_YAML_auth_s_token_placement_and_switches_are_what_filestore_leaves(
        string extra, string? placement, string? prefix, string? key, bool autoFetch, bool autoRefresh)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml("http://api.test/x", "\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://auth.test/token" + extra)));

        var oauth = Find(collection, "r.yml").Auth.OAuth2!;

        Assert.Equal((placement, prefix, key, autoFetch, autoRefresh), (oauth.TokenPlacement, oauth.TokenHeaderPrefix, oauth.TokenQueryKey, oauth.AutoFetchToken, oauth.AutoRefreshToken));
        Assert.Null(oauth.CredentialsPlacement);
        Assert.Null(oauth.ClientId);
    }

    [Theory]
    [InlineData("resource_owner_password_credentials", "password")]
    [InlineData("authorization_code", "authorization_code")]
    [InlineData("implicit", "implicit")]
    [InlineData("device_code", null)]
    public async Task A_YAML_flow_is_Bruno_s_grant_type(string flow, string? grant)
    {
        var collection = await CollectionAsync(("opencollection.yml", Root), ("r.yml", Yaml("http://api.test/x", $"\n    type: oauth2\n    flow: {flow}")));

        Assert.Equal(grant, Find(collection, "r.yml").Auth.OAuth2!.GrantType);
    }

    [Fact]
    public async Task A_bru_client_credentials_auth_is_read_as_bruToJson_reads_it_defaults_and_extra_parameters_included()
    {
        var collection = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("full.bru", Bru("http://api.test/x", "oauth2", """
                auth:oauth2 {
                  grant_type: client_credentials
                  access_token_url: {{auth}}/token
                  refresh_token_url:
                  client_id: shop-cli
                  client_secret: {{secret}}
                  scope: orders:read
                  credentials_placement: basic_auth_header
                  credentials_id: credentials
                  token_source: access_token
                  token_placement: url
                  token_query_key: tok
                  auto_fetch_token: false
                  auto_refresh_token: true
                }

                auth:oauth2:additional_params:access_token_req:body {
                  audience: https://api.test
                  ~off: 1
                }

                auth:oauth2:additional_params:access_token_req:headers {
                  X-Tenant: {{tenant}}
                }

                auth:oauth2:additional_params:access_token_req:body {
                  second: 2
                }

                auth:oauth2:additional_params:refresh_token_req:queryparams {
                  r: 1
                }

                """)),
            ("bare.bru", Bru("http://api.test/x", "oauth2", "auth:oauth2 {\n  grant_type: client_credentials\n  auto_fetch_token: yes\n  auto_refresh_token: 1\n}\n")));

        Assert.Equal(
            new CollectionOAuth2("client_credentials")
            {
                AccessTokenUrl = "{{auth}}/token",
                RefreshTokenUrl = "",
                ClientId = "shop-cli",
                ClientSecret = "{{secret}}",
                CredentialsPlacement = "basic_auth_header",
                Scope = "orders:read",
                TokenPlacement = "url",
                TokenHeaderPrefix = "",
                TokenQueryKey = "tok",
                AutoFetchToken = false,
                AutoRefreshToken = true,
                // getOauth2AdditionalParameters: the headers' blocks, then the query's, then the body's, two blocks of a name both kept.
                TokenParameters =
                [
                    new("X-Tenant", "{{tenant}}", true, OAuth2ParameterPlacement.Header),
                    new("audience", "https://api.test", true, OAuth2ParameterPlacement.Body),
                    new("off", "1", false, OAuth2ParameterPlacement.Body),
                    new("second", "2", true, OAuth2ParameterPlacement.Body),
                ],
                RefreshParameters = [new("r", "1", true, OAuth2ParameterPlacement.Query)],
            },
            Find(collection, "full.bru").Auth.OAuth2);

        // bruToJson's defaults: credentials in the body, the token in the header with no prefix or as
        // access_token; a switch that isn't JSON is its default, and JSON's 1 is truthy.
        Assert.Equal(
            new CollectionOAuth2("client_credentials")
            {
                AccessTokenUrl = "",
                RefreshTokenUrl = "",
                ClientId = "",
                ClientSecret = "",
                Scope = "",
                CredentialsPlacement = "body",
                TokenPlacement = "header",
                TokenHeaderPrefix = "",
                TokenQueryKey = "access_token",
                AutoFetchToken = true,
                AutoRefreshToken = true,
            },
            Find(collection, "bare.bru").Auth.OAuth2);
    }

    [Fact]
    public async Task A_later_bru_oauth2_block_with_no_grant_Bruno_knows_leaves_the_earlier_one_as_lodash_s_merge_does()
    {
        var collection = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("r.bru", Bru("http://api.test/x", "oauth2", "auth:oauth2 {\n  grant_type: client_credentials\n  client_id: first\n}\n\nauth:oauth2 {\n  grant_type: magic\n  client_id: second\n}\n")),
            ("s.bru", Bru("http://api.test/x", "oauth2", "auth:oauth2 {\n  grant_type: password\n  client_id: first\n}\n\nauth:oauth2 {\n  grant_type: client_credentials\n  client_id: second\n}\n")));

        Assert.Equal("first", Find(collection, "r.bru").Auth.OAuth2!.ClientId);
        Assert.Equal(("client_credentials", "second"), (Find(collection, "s.bru").Auth.OAuth2!.GrantType, Find(collection, "s.bru").Auth.OAuth2!.ClientId));
    }

    [Fact]
    public async Task The_hand_edited_bru_fixture_s_oauth2_request_reads_its_header_parameter()
    {
        var opened = await CollectionFormats.OpenAsync(Path.Combine(OpenCollectionTests.Fixtures, "bru-hand-edited"), new PhysicalFileSystem(), Token);

        var oauth = Find(opened.Collection!, "custom-method.bru").Auth.OAuth2!;

        Assert.Equal(("client_credentials", "http://localhost:8080/token", "", "inu", "{{clientSecret}}"), (oauth.GrantType, oauth.AccessTokenUrl, oauth.RefreshTokenUrl, oauth.ClientId, oauth.ClientSecret));
        Assert.Equal(("body", "header", "Bearer", true, false), (oauth.CredentialsPlacement, oauth.TokenPlacement, oauth.TokenHeaderPrefix, oauth.AutoFetchToken, oauth.AutoRefreshToken));
        Assert.Equal([new OAuth2Parameter("X-Tenant", "inu", true, OAuth2ParameterPlacement.Header)], oauth.TokenParameters);
    }

    [Fact]
    public async Task The_oauth2_api_fixture_prepares_the_collection_s_grant_and_a_folder_s_with_the_environment_filled_in()
    {
        var root = Path.Combine(OpenCollectionTests.Fixtures, "oauth2-api");
        var collection = (await CollectionFormats.OpenAsync(root, new PhysicalFileSystem(), Token)).Collection!;
        var (environment, error) = await CollectionEnvironments.LoadAsync(collection, "local", new PhysicalFileSystem(), Token);
        Assert.Null(error);
        var sources = Overrides(("clientSecret", "s3cr3t")) with { Environment = environment };

        var orders = await PrepareAsync(collection, "list-orders.yml", sources);
        var reports = await PrepareAsync(collection, "daily.yml", sources);

        Assert.Empty(orders.Notes);
        Assert.Equal(
            ("http://localhost:8080/token", "inu-fixtures", "s3cr3t", "orders:read orders:write", true, OAuth2TokenPlacement.Header, "Bearer", true, "the collection"),
            (orders.OAuth2!.TokenUrl, orders.OAuth2.ClientId, orders.OAuth2.ClientSecret, orders.OAuth2.Scope, orders.OAuth2.CredentialsInHeader, orders.OAuth2.TokenPlacement, orders.OAuth2.HeaderPrefix, orders.OAuth2.AutoRefreshToken, orders.OAuth2.From));
        Assert.Equal([new OAuth2Parameter("audience", "orders-api", true, OAuth2ParameterPlacement.Body)], orders.OAuth2.TokenParameters);
        Assert.Empty(reports.Notes);
        Assert.Equal(("inu-reports", false, OAuth2TokenPlacement.Query, "access_token", "", "the folder 'Reports'"), (reports.OAuth2!.ClientId, reports.OAuth2.CredentialsInHeader, reports.OAuth2.TokenPlacement, reports.OAuth2.QueryKey, reports.OAuth2.Scope, reports.OAuth2.From));
        Assert.Equal("http://localhost:8080/reports/daily?format=csv&access_token=t", reports.WithOAuth2Token("t").Url);
    }

    [Fact]
    public async Task An_inherited_client_credentials_grant_is_prepared_with_every_field_filled_in_and_no_note()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("users/folder.yml", $"info:\n  name: Users\n  type: folder\nrequest:\n  auth:{FullYaml}\n"),
            ("users/r.yml", Yaml("http://api.test/x", "inherit")));

        var prepared = await PrepareAsync(collection, "r.yml", Overrides(("auth", "http://auth.test"), ("secret", "s3cr3t"), ("tenant", "acme")));

        Assert.Empty(prepared.Notes);
        Assert.DoesNotContain(prepared.Headers, h => h.Name == "Authorization");
        Assert.Equal(
            new OAuth2ClientCredentials
            {
                TokenUrl = "http://auth.test/token",
                RefreshTokenUrl = "http://auth.test/refresh",
                ClientId = "shop-cli",
                ClientSecret = "s3cr3t",
                Scope = "orders:read orders:write",
                CredentialsInHeader = true,
                TokenPlacement = OAuth2TokenPlacement.Header,
                HeaderPrefix = "Bearer",
                QueryKey = "",
                AutoFetchToken = true,
                AutoRefreshToken = true,
                TokenParameters =
                [
                    new("audience", "https://api.test", true, OAuth2ParameterPlacement.Body),
                    new("X-Tenant", "acme", true, OAuth2ParameterPlacement.Header),
                    new("resource", "orders", true, OAuth2ParameterPlacement.Query),
                    new("odd", "1", true, OAuth2ParameterPlacement.Header),
                    new("empty", "", true, OAuth2ParameterPlacement.Body),
                ],
                RefreshParameters = [new("audience", "https://api.test", true, OAuth2ParameterPlacement.Body)],
                From = "the folder 'Users'",
            },
            prepared.OAuth2);
    }

    public static TheoryData<string, string> NotSent => new()
    {
        { "\n    type: oauth2\n    flow: client_credentials\n    credentials:\n      clientId: c\n    tokenConfig:\n      placement:\n        header: Bearer", "Its OAuth 2.0 auth has no access token URL, so Bruno can't get a token and sends it without one, and so does INU. Give it one in Bruno or the file." },
        { "\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://auth.test/t\n    tokenConfig:\n      placement:\n        header: Bearer", "Its OAuth 2.0 auth has no client id, so Bruno can't get a token and sends it without one, and so does INU. Give it one in Bruno or the file." },
        { "\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://auth.test/t\n    credentials:\n      clientId: c", "Its OAuth 2.0 auth doesn't say where its token goes, so Bruno sends it without the token, and so does INU, without asking for one. Choose header or URL in Bruno, or set its token placement in the file." },
        { "\n    type: oauth2\n    flow: resource_owner_password_credentials", "Its OAuth 2.0 auth gets a token with the password grant, which INU doesn't apply yet, so it's sent without one. Add an Authorization header to send a token." },
        { "\n    type: oauth2\n    flow: authorization_code", "Its OAuth 2.0 auth gets a token with the authorization code grant, which needs a browser: Bruno's CLI sends it without a token, and so does INU. Add an Authorization header to send one." },
        { "\n    type: oauth2\n    flow: implicit", "Its OAuth 2.0 auth gets a token with the implicit grant, which needs a browser: Bruno's CLI sends it without a token, and so does INU. Add an Authorization header to send one." },
        { "\n    type: oauth2", "Its OAuth 2.0 auth names no grant type Bruno knows, so Bruno sends it without a token, and so does INU. Choose client credentials in Bruno, or set its grant in the file." },
    };

    [Theory]
    [MemberData(nameof(NotSent))]
    public async Task An_OAuth2_auth_Bruno_s_CLI_gets_no_token_for_is_sent_without_one_and_said(string auth, string note)
    {
        var collection = await CollectionAsync(("opencollection.yml", Root), ("r.yml", Yaml("http://api.test/x", auth)));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal([note], prepared.Notes);
        Assert.Null(prepared.OAuth2);
        Assert.DoesNotContain(prepared.Headers, h => h.Name == "Authorization");
    }

    [Fact]
    public async Task A_bru_token_placement_neither_header_nor_url_names_what_it_says()
    {
        var collection = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("r.bru", Bru("http://api.test/x", "oauth2", "auth:oauth2 {\n  grant_type: client_credentials\n  access_token_url: http://auth.test/t\n  client_id: c\n  token_placement: cookie\n}\n")));

        var prepared = await PrepareAsync(collection, "r.bru");

        Assert.Equal(["Its OAuth 2.0 auth doesn't say where its token goes ('cookie' is neither header nor url), so Bruno sends it without the token, and so does INU, without asking for one. Choose header or URL in Bruno, or set its token placement in the file."], prepared.Notes);
    }

    private static async Task<PreparedRequest> HeaderPlacedAsync(string prefix, string headers = "")
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(
                "http://api.test/x",
                $"\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://auth.test/t\n    credentials:\n      clientId: c\n    tokenConfig:\n      placement:\n        header: \"{prefix}\"",
                headers)));
        return await PrepareAsync(collection, "r.yml");
    }

    [Fact]
    public async Task The_token_goes_after_the_request_s_own_headers_with_its_prefix_as_Bruno_s_assignment_puts_it()
    {
        var prepared = await HeaderPlacedAsync("Bearer", "  headers:\n    - name: X-Own\n      value: \"1\"\n");

        var sent = prepared.WithOAuth2Token("tok-1");

        Assert.Equal(
            ["Host: api.test", "User-Agent: " + Inu.Core.Http.RequestDefaults.UserAgent, "Accept: */*", "X-Own: 1", "Authorization: Bearer tok-1"],
            sent.ToRequestSpec().Headers.Select(h => $"{h.Name}: {h.Value}"));
        Assert.Equal(PreparedHeaderRole.Auth, sent.Headers.Single(h => h.Name == "Authorization").Role);
        Assert.Equal(["Authorization"], sent.SecretHeaders);
        Assert.Null(sent.OAuth2);
    }

    [Fact]
    public async Task With_no_prefix_the_header_is_the_token_alone_trimmed_as_Bruno_trims_it()
    {
        var prepared = await HeaderPlacedAsync("");

        Assert.Equal("tok-1", prepared.WithOAuth2Token("tok-1").Headers.Single(h => h.Name == "Authorization").Value);
    }

    [Fact]
    public async Task The_token_replaces_the_request_s_own_Authorization_headers_in_the_first_one_s_place_and_says_so()
    {
        var prepared = await HeaderPlacedAsync(
            "Token",
            "  headers:\n    - name: authorization\n      value: mine\n    - name: X-Between\n      value: \"1\"\n    - name: AUTHORIZATION\n      value: also mine\n");

        var sent = prepared.WithOAuth2Token("tok-1").ToRequestSpec();

        Assert.Equal(["Its OAuth 2.0 auth sends Authorization in place of the request's own Authorization header, as Bruno does."], prepared.Notes);
        Assert.Equal(["Host", "User-Agent", "Accept", "Authorization", "X-Between"], sent.Headers.Select(h => h.Name));
        Assert.Equal("Token tok-1", sent.Headers.Single(h => h.Name == "Authorization").Value);
    }

    [Fact]
    public async Task No_token_sends_the_request_as_it_was_its_own_Authorization_header_included()
    {
        var prepared = await HeaderPlacedAsync("Bearer", "  headers:\n    - name: Authorization\n      value: mine\n");

        var sent = prepared.WithOAuth2Token(null);

        Assert.Null(sent.OAuth2);
        Assert.Equal("mine", sent.Headers.Single(h => h.Name == "Authorization").Value);
        Assert.Empty(sent.SecretHeaders);
    }

    [Fact]
    public async Task A_token_in_the_query_is_set_as_URLSearchParams_set_sets_it_and_named_a_secret()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(
                "http://api.test/x?a=1&tok=old&b=%20#frag",
                "\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://auth.test/t\n    credentials:\n      clientId: c\n    tokenConfig:\n      placement:\n        query: tok")));
        var prepared = await PrepareAsync(collection, "r.yml");

        var sent = prepared.WithOAuth2Token("a/b c");

        Assert.Equal("http://api.test/x?a=1&tok=a%2Fb+c&b=%20#frag", sent.Url);
        Assert.Equal(["tok"], sent.SecretQueryParameters);
        Assert.DoesNotContain(sent.Headers, h => h.Name == "Authorization");
    }

    [Fact]
    public async Task A_collection_tab_shows_where_the_token_comes_from_among_its_read_only_rows()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("users/folder.yml", $"info:\n  name: Users\n  type: folder\nrequest:\n  auth:{FullYaml}\n"),
            ("users/r.yml", Yaml("http://api.test/x", "inherit")));

        var row = CollectionRequestPreparer.InheritedHeaders(collection, Find(collection, "r.yml")).Single(r => r.IsAuth);

        Assert.Equal(("Authorization", "Bearer <token from {{auth}}/token>", "OAuth 2.0 auth, Users"), (row.Name, row.Value, row.From));
    }

    [Fact]
    public async Task A_change_to_the_OAuth2_auth_changes_what_the_request_sends()
    {
        var a = await HeaderPlacedAsync("Bearer");
        var b = await HeaderPlacedAsync("Token");

        Assert.False(a.SendsSameAs(b));
        Assert.True(a.SendsSameAs(await HeaderPlacedAsync("Bearer")));
    }
}
