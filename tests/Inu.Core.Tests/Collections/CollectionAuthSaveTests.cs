using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.Collections.CollectionEditorTests;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M11d (decision 135): a collection tab's auth (none, inherit, Basic, Bearer, or API key) saved
/// into its file as Bruno writes it, filestore 0.15.0's <c>stringifyRequest</c> for YAML and
/// <c>@usebruno/lang</c> 0.42.0's <c>jsonToBru</c> for <c>.bru</c>: read back as the same auth,
/// with nothing else in the file or the collection changed, and every fixture round-tripping.
/// </summary>
public sealed class CollectionAuthSaveTests
{
    private static readonly PhysicalFileSystem Disk = new();

    /// <summary>Every auth a tab can choose, with fields that need quoting, a variable, and Unicode.</summary>
    private static readonly Dictionary<string, CollectionAuth> Modes = new()
    {
        ["none"] = CollectionAuth.None,
        ["inherit"] = CollectionAuth.Inherit,
        ["basic"] = new("basic") { Username = "admin: \"root\"", Password = "{{adminPassword}}" },
        ["basic without a password"] = new("basic") { Username = "柴犬", Password = "" },
        ["bearer"] = new("bearer") { Token = "{{token}}" },
        ["bearer without a token"] = new("bearer") { Token = "" },
        ["apikey in a header"] = new("apikey") { Key = "X-Api-Key", Value = "#k-123", Placement = "header" },
        ["apikey in the query"] = new("apikey") { Key = "api_key", Value = "{{key}}", Placement = "queryparams" },
    };

    public static async Task<TheoryData<string, string, string>> EveryFixtureRequestInEveryMode()
    {
        var data = new TheoryData<string, string, string>();
        var requests = (await EveryFixtureRequest()).Select(r => r.Data).Concat((await BruWriteTests.EveryBruFixtureRequest()).Select(r => r.Data));
        foreach (var (fixture, file) in requests)
        {
            foreach (var mode in Modes.Keys)
            {
                data.Add(fixture, file, mode);
            }
        }

        return data;
    }

    private static async Task<string> SaveAsync(CollectionRequest request, CollectionRequestContent content)
    {
        var result = await CollectionEditor.SaveRequestAsync(request, content, Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        return await File.ReadAllTextAsync(request.Path, Token);
    }

    private static async Task<(string Root, CollectionRequest Request)> OpenRequestAsync(string fixture, string file)
    {
        var root = CopyFixture(fixture);
        return (root, Request(await OpenAsync(root), file));
    }

    /// <summary>A collection of the files given, beside an <c>opencollection.yml</c> or a <c>bruno.json</c>.</summary>
    private static async Task<(string Root, CollectionTree Collection)> CollectionAsync(bool bru, params (string Path, string Text)[] files)
    {
        var root = NewDirectory();
        var marker = bru
            ? ("bruno.json", "{\n  \"version\": \"1\",\n  \"name\": \"c\",\n  \"type\": \"collection\"\n}\n")
            : ("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: c\n");
        foreach (var (path, text) in files.Prepend(marker))
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        return (root, await OpenAsync(root));
    }

    [Theory]
    [MemberData(nameof(EveryFixtureRequestInEveryMode))]
    public async Task Every_auth_a_tab_can_choose_saved_into_every_fixture_request_reads_back_as_that_auth_and_changes_nothing_else(string fixture, string file, string mode)
    {
        var (root, request) = await OpenRequestAsync(fixture, file);
        if (request.Kind is CollectionRequestKind.Grpc or CollectionRequestKind.WebSocket)
        {
            return;
        }

        var original = await File.ReadAllBytesAsync(request.Path, Token);
        var before = Snapshot(root);
        var opened = CollectionRequestContent.Of(request);
        var edited = CollectionEditor.AsSaved(request, opened with { Auth = Modes[mode] });

        await SaveAsync(request, edited);
        var saved = Request(await OpenAsync(root), file);

        Assert.Equal(edited, CollectionRequestContent.Of(saved));
        Assert.Equal(opened with { Auth = edited.Auth }, CollectionRequestContent.Of(saved));
        Assert.Equal((request.Name, request.Seq, request.Docs), (saved.Name, saved.Seq, saved.Docs));
        Assert.Equal((request.HasScripts, request.HasVariables, request.HasAssertions), (saved.HasScripts, saved.HasVariables, saved.HasAssertions));
        Assert.Equal(request.Variables, saved.Variables);
        Assert.Equal(request.OmitHeaders, saved.OmitHeaders);
        Assert.Equal(request.File.UnknownBlocks.Select(u => u.Text), saved.File.UnknownBlocks.Select(u => u.Text));
        AssertOnlyChanged(before, Snapshot(root), file);

        // What a tab can save back: the file's own auth, when INU edits that mode. A mode INU keeps
        // as written (OAuth 2.0) leaves the tab's choices once another is saved over it.
        if (!CollectionAuthModes.IsEditable(request.Auth.Mode))
        {
            return;
        }

        await SaveAsync(saved, opened);
        Assert.Equal(opened, CollectionRequestContent.Of(Request(await OpenAsync(root), file)));
        if (fixture is not ("hand-edited" or "bru-hand-edited"))
        {
            // A file Bruno wrote (or INU, as Bruno writes it) comes back byte for byte.
            Assert.Equal(original, await File.ReadAllBytesAsync(request.Path, Token));
        }
    }

    // ---- YAML, as filestore 0.15.0 writes it ----

    [Fact]
    public async Task A_new_YAML_auth_is_written_as_filestore_writes_it_after_the_body_in_place_of_inherit()
    {
        var (_, request) = await OpenRequestAsync("orders-api", "users/create-user.yml");
        var original = request.File.Source;

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with
        {
            Auth = new("basic") { Username = "admin", Password = "{{adminPassword}}" },
        });

        Assert.Equal(original.Replace("  auth: inherit\n", "  auth:\n    type: basic\n    username: admin\n    password: \"{{adminPassword}}\"\n", StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task A_YAML_request_without_auth_gets_it_after_its_body_and_no_auth_takes_the_key_out_as_Bruno_leaves_it_out()
    {
        var (_, collection) = await CollectionAsync(false, ("r.yml", "info:\n  name: R\n  type: http\n  seq: 1\n\nhttp:\n  method: POST\n  url: http://h/x\n  body:\n    type: text\n    data: hi\n\nsettings:\n  encodeUrl: true\n"));
        var request = Request(collection, "r.yml");

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Auth = new("apikey") { Key = "api_key", Value = "", Placement = "queryparams" } });

        Assert.Equal("info:\n  name: R\n  type: http\n  seq: 1\n\nhttp:\n  method: POST\n  url: http://h/x\n  body:\n    type: text\n    data: hi\n  auth:\n    type: apikey\n    key: api_key\n    value: \"\"\n    placement: query\n\nsettings:\n  encodeUrl: true\n", text);

        var saved = Request(await OpenAsync(collection.Directory), "r.yml");
        Assert.Equal(new CollectionAuth("apikey") { Key = "api_key", Placement = "queryparams" }, saved.Auth);
        text = await SaveAsync(saved, CollectionRequestContent.Of(saved) with { Auth = CollectionAuth.None });
        Assert.Equal(request.File.Source, text);
    }

    [Fact]
    public async Task The_same_YAML_mode_s_fields_change_in_place_keeping_keys_INU_doesn_t_know_and_a_cleared_one_is_written_empty()
    {
        var (_, collection) = await CollectionAsync(false,
            ("r.yml", "info:\n  name: R\n  type: http\n\nhttp:\n  method: GET\n  url: http://h/x\n  auth:\n    type: basic # by hand\n    username: admin\n    x-note: kept\n    password: 'old'\n"),
            ("f.yml", "info:\n  name: F\n  type: http\n\nhttp: { method: GET, url: http://h/y, auth: { type: bearer, token: abc } }\n"));
        var block = Request(collection, "r.yml");
        var flow = Request(collection, "f.yml");

        var text = await SaveAsync(block, CollectionRequestContent.Of(block) with { Auth = new("basic") { Username = "", Password = "n3w, {{pw}}" } });
        var bearer = await SaveAsync(flow, CollectionRequestContent.Of(flow) with { Auth = new("bearer") { Token = "x, y" } });

        Assert.Equal("info:\n  name: R\n  type: http\n\nhttp:\n  method: GET\n  url: http://h/x\n  auth:\n    type: basic # by hand\n    username: \"\"\n    x-note: kept\n    password: n3w, {{pw}}\n", text);
        Assert.Equal("info:\n  name: F\n  type: http\n\nhttp: { method: GET, url: http://h/y, auth: { type: bearer, token: \"x, y\" } }\n", bearer);
        Assert.Equal(new CollectionAuth("bearer") { Token = "x, y" }, Request(await OpenAsync(collection.Directory), "f.yml").Auth);
    }

    [Fact]
    public async Task Another_YAML_mode_replaces_the_whole_auth_in_block_and_flow_style()
    {
        var (_, collection) = await CollectionAsync(false,
            ("r.yml", "info:\n  name: R\n  type: http\n\nhttp:\n  method: GET\n  url: http://h/x\n  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: http://h/token\n\nsettings:\n  timeout: 0\n"),
            ("f.yml", "info:\n  name: F\n  type: http\n\nhttp: { method: GET, url: http://h/y, auth: inherit }\n"));
        var block = Request(collection, "r.yml");
        var flow = Request(collection, "f.yml");

        var text = await SaveAsync(block, CollectionRequestContent.Of(block) with { Auth = new("bearer") { Token = "abc" } });
        var flowText = await SaveAsync(flow, CollectionRequestContent.Of(flow) with { Auth = new("apikey") { Key = "k", Value = "v: 1", Placement = "header" } });

        Assert.Equal("info:\n  name: R\n  type: http\n\nhttp:\n  method: GET\n  url: http://h/x\n  auth:\n    type: bearer\n    token: abc\n\nsettings:\n  timeout: 0\n", text);
        Assert.Equal("info:\n  name: F\n  type: http\n\nhttp: { method: GET, url: http://h/y, auth: { type: apikey, key: \"k\", value: \"v: 1\", placement: header } }\n", flowText);
    }

    // ---- .bru, as jsonToBru writes it ----

    [Fact]
    public async Task A_bru_mode_change_sets_the_method_block_s_auth_and_writes_jsonToBru_s_block_in_place_of_every_other_mode_s()
    {
        var (_, request) = await OpenRequestAsync("bru-orders-api", "users/delete-user.bru");
        var original = request.File.Source;

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Auth = new("apikey") { Key = "X-Key", Value = "{{key}}", Placement = "header" } });

        Assert.Equal(
            original.Replace("  auth: basic\n", "  auth: apikey\n", StringComparison.Ordinal)
                .Replace("auth:basic {\n  username: admin\n  password: {{adminPassword}}\n}", "auth:apikey {\n  key: X-Key\n  value: {{key}}\n  placement: header\n}", StringComparison.Ordinal),
            text);
    }

    [Fact]
    public async Task A_bru_mode_change_with_nothing_typed_writes_no_block_and_none_takes_every_auth_block_out_as_Bruno_does()
    {
        var (_, collection) = await CollectionAsync(true, ("r.bru", "meta {\n  name: R\n  type: http\n  seq: 1\n}\n\nget {\n  url: http://h/x\n  body: none\n  auth: bearer\n}\n\nauth:basic {\n  username: stale\n  password: \n}\n\nauth:bearer {\n  token: abc\n}\n\nsettings {\n  timeout: 0\n}\n"));
        var request = Request(collection, "r.bru");

        var basic = await SaveAsync(request, CollectionRequestContent.Of(request) with { Auth = new("basic") { Username = "", Password = "" } });
        Assert.Equal("meta {\n  name: R\n  type: http\n  seq: 1\n}\n\nget {\n  url: http://h/x\n  body: none\n  auth: basic\n}\n\nsettings {\n  timeout: 0\n}\n", basic);

        var saved = Request(await OpenAsync(collection.Directory), "r.bru");
        Assert.Equal(new CollectionAuth("basic") { Username = "", Password = "" }, saved.Auth);
        var none = await SaveAsync(saved, CollectionRequestContent.Of(saved) with { Auth = CollectionAuth.None });
        Assert.Equal(basic.Replace("auth: basic", "auth: none", StringComparison.Ordinal), none);
    }

    [Fact]
    public async Task The_same_bru_mode_s_fields_are_set_where_Bruno_reads_them_and_another_mode_s_block_stays()
    {
        var (_, collection) = await CollectionAsync(true, ("r.bru", "meta {\n  name: R\n}\n\nget {\n  url: http://h/x\n  auth: apikey\n}\n\nauth:bearer {\n  token: kept\n}\n\nauth:apikey {\n  key: old\n}\n\nauth:apikey {\n  key: k\n  key: second\n  value: \n}\n"));
        var request = Request(collection, "r.bru");
        Assert.Equal(new CollectionAuth("apikey") { Key = "k", Value = "", Placement = "" }, request.Auth);

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Auth = new("apikey") { Key = "X-Key", Value = "v", Placement = "queryparams" } });

        Assert.Equal("meta {\n  name: R\n}\n\nget {\n  url: http://h/x\n  auth: apikey\n}\n\nauth:bearer {\n  token: kept\n}\n\nauth:apikey {\n  key: old\n}\n\nauth:apikey {\n  key: X-Key\n  key: second\n  value: v\n  placement: queryparams\n}\n", text);
    }

    [Theory]
    [InlineData("a line break", "pa\nss", "can't hold a line break in the Basic Auth's password")]
    [InlineData("spaces at an end", "pass ", "can't keep spaces at the start or end of the Basic Auth's password")]
    public async Task An_auth_field_a_bru_file_can_t_hold_is_refused_by_name_and_the_file_stays_as_it_was(string what, string password, string because)
    {
        var (_, request) = await OpenRequestAsync("bru-orders-api", "users/delete-user.bru");
        var original = await File.ReadAllBytesAsync(request.Path, Token);

        var result = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request) with { Auth = new("basic") { Username = "admin", Password = password } }, Disk, Token);

        Assert.False(result.Succeeded, what);
        Assert.Contains(because, result.Error, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllBytesAsync(request.Path, Token));
    }

    // ---- Both ----

    [Fact]
    public async Task A_mode_INU_doesn_t_edit_is_never_written_and_saving_another_request_part_leaves_it_as_written()
    {
        var (_, request) = await OpenRequestAsync("bru-hand-edited", "custom-method.bru");
        var original = request.File.Source;

        var refused = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request) with { Auth = new("digest") }, Disk, Token);
        Assert.False(refused.Succeeded);
        Assert.Contains("Digest Auth", refused.Error, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(request.Path, Token));

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Url = "http://[::1]:8080/cache/all" });
        var url = original.IndexOf("url: http://[::1]:8080/cache\n", StringComparison.Ordinal);
        Assert.Equal(original.Insert(url + "url: http://[::1]:8080/cache".Length, "/all"), text);
        Assert.Equal(request.Auth, Request(await OpenAsync(Path.GetDirectoryName(request.Path)!), "custom-method.bru").Auth);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_tab_holds_compares_with_its_file_in_the_file_s_own_terms_so_an_untouched_auth_has_nothing_to_save(bool bru)
    {
        var (_, collection) = await CollectionAsync(bru, bru
            ? ("r.bru", "meta {\n  name: R\n}\n\nget {\n  url: http://h/x\n  auth: apikey\n}\n")
            : ("r.yml", "info:\n  name: R\n  type: http\n\nhttp:\n  method: GET\n  url: http://h/x\n  auth:\n    type: apikey\n    value: \"\"\n    placement: cookie\n"));
        var request = Request(collection, bru ? "r.bru" : "r.yml");
        var original = request.File.Source;

        // As a tab holds it: every field a string, the placement the file says.
        var asTyped = CollectionRequestContent.Of(request) with
        {
            Auth = new("apikey") { Key = "", Value = "", Placement = request.Auth.Placement ?? "" },
        };

        Assert.Equal(CollectionRequestContent.Of(request), CollectionEditor.AsSaved(request, asTyped));
        Assert.Equal(original, await SaveAsync(request, asTyped));
    }
}
