using System.Text;
using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.Collections.CollectionEditorTests;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M9's Save (decisions 105 and 117): a collection tab's edits written into the request's own
/// file, each part that changed in place and nothing else, so Bruno's files and hand-edited ones
/// keep every byte INU didn't change, and a file changed since it was read is never overwritten.
/// </summary>
public sealed class CollectionSaveTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static async Task<(string Root, CollectionTree Collection, CollectionRequest Request)> OpenRequestAsync(string fixture, string file)
    {
        var root = CopyFixture(fixture);
        var collection = await OpenAsync(root);
        return (root, collection, Request(collection, file));
    }

    private static async Task<string> SaveAsync(CollectionRequest request, CollectionRequestContent content)
    {
        var result = await CollectionEditor.SaveRequestAsync(request, content, Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        return await File.ReadAllTextAsync(request.Path, Token);
    }

    /// <summary>The request as the file now reads, after a save.</summary>
    private static async Task<CollectionRequest> ReadAgainAsync(string root, string file) => Request(await OpenAsync(root), file);

    /// <summary>Every change a tab can make to a request that Bruno wrote, short of changing its body's type.</summary>
    private static CollectionRequestContent EditEverything(CollectionRequestContent content) => content with
    {
        Method = content.Method == "PUT" ? "PATCH" : "PUT",
        Url = content.Url + "/edited?page=2",
        Headers = [.. content.Headers.Select((h, i) => i == 0 ? h with { Value = h.Value + " edited", Enabled = !h.Enabled } : h), new CollectionHeader("X-Added", "it's: new", true)],
        Params = [.. content.Params, new CollectionParam("page", "2", CollectionParamKind.Query, true), new CollectionParam("off", "", CollectionParamKind.Query, false)],
        Body = content.Body.Kind switch
        {
            CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql => content.Body with { Data = content.Body.Data + "\nline two" },
            CollectionBodyKind.FormUrlEncoded => content.Body with { Fields = [.. content.Body.Fields.Skip(1), new CollectionFormField("added", "a & b", false)] },
            CollectionBodyKind.GraphQL => content.Body with { GraphQLQuery = content.Body.GraphQLQuery + " # edited", GraphQLVariables = "{\"first\": 2}" },
            _ => content.Body,
        },
        Settings = content.Settings with { TimeoutMs = 2500, FollowRedirects = !content.Settings.FollowRedirects },
    };

    public static async Task<TheoryData<string, string>> EveryBrunoWrittenRequest()
    {
        var data = new TheoryData<string, string>();
        foreach (var (collection, file) in (await EveryFixtureRequest()).Select(row => row.Data))
        {
            if (collection != "hand-edited")
            {
                data.Add(collection, file);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryBrunoWrittenRequest))]
    public async Task Every_edit_to_a_Bruno_written_request_reads_back_as_saved_and_saving_the_original_back_restores_the_file_byte_for_byte(string fixture, string file)
    {
        var (root, _, request) = await OpenRequestAsync(fixture, file);
        if (request.Kind is CollectionRequestKind.Grpc or CollectionRequestKind.WebSocket)
        {
            return;
        }

        var original = await File.ReadAllBytesAsync(request.Path, Token);
        var before = Snapshot(root);
        var opened = CollectionRequestContent.Of(request);
        var edited = EditEverything(opened);

        await SaveAsync(request, edited);
        var saved = await ReadAgainAsync(root, file);
        Assert.Equal(edited, CollectionRequestContent.Of(saved));
        Assert.Equal(request.Name, saved.Name);
        Assert.Equal(request.Seq, saved.Seq);
        Assert.Equal(request.Auth, saved.Auth);
        Assert.Equal(request.Docs, saved.Docs);
        Assert.Equal(request.File.UnknownBlocks.Select(u => u.Text), saved.File.UnknownBlocks.Select(u => u.Text));
        AssertOnlyChanged(before, Snapshot(root), file);

        await SaveAsync(saved, opened);
        Assert.Equal(original, await File.ReadAllBytesAsync(request.Path, Token));
    }

    [Theory]
    [InlineData("flow-and-comments.yml")]
    [InlineData("unknown-keys.yml")]
    [InlineData("crlf.yml")]
    [InlineData("bom.yml")]
    [InlineData("ユーザー/取得.yml")]
    public async Task Every_edit_to_a_hand_edited_request_reads_back_as_saved_and_keeps_its_comments_line_endings_and_unknown_blocks(string file)
    {
        var (root, _, request) = await OpenRequestAsync("hand-edited", file);
        var originalBytes = await File.ReadAllBytesAsync(request.Path, Token);
        var original = request.File.Source;
        var edited = EditEverything(CollectionRequestContent.Of(request));

        var text = await SaveAsync(request, edited);
        var saved = await ReadAgainAsync(root, file);
        Assert.Equal(edited, CollectionRequestContent.Of(saved));
        Assert.Equal(request.File.UnknownBlocks.Select(u => (u.KeyPath, u.Text)), saved.File.UnknownBlocks.Select(u => (u.KeyPath, u.Text)));
        Assert.Equal(request.OmitHeaders, saved.OmitHeaders);
        foreach (var comment in original.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.TrimStart().StartsWith('#')))
        {
            Assert.Contains(comment, text, StringComparison.Ordinal);
        }

        var crlf = original.Contains("\r\n", StringComparison.Ordinal);
        Assert.Equal(crlf, text.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n', StringComparison.Ordinal) == false);
        var bytes = await File.ReadAllBytesAsync(request.Path, Token);
        Assert.Equal(originalBytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
    }

    [Fact]
    public async Task Changing_the_URL_changes_only_the_URL_s_value_and_every_other_byte_stays()
    {
        var (_, _, request) = await OpenRequestAsync("hand-edited", "flow-and-comments.yml");
        var original = request.File.Source;

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Url = "http://localhost:8080/items/{{id}}" });

        Assert.Equal(original.Replace("url: 'http://localhost:8080/items/1?q=a b'", "url: http://localhost:8080/items/{{id}}", StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task A_changed_row_keeps_keys_INU_doesn_t_know_and_rows_added_and_removed_change_only_their_own_lines()
    {
        var root = Directory.CreateDirectory(NewDirectory()).FullName;
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\ninfo:\n  name: C\n", Token);
        var path = Path.Join(root, "r.yml");
        await File.WriteAllTextAsync(path, """
            info:
              name: R
              type: http
              seq: 1

            http:
              method: GET
              url: http://localhost/
              headers:
                # who asks
                - name: A
                  value: one
                  description: kept
                - name: B
                  value: two
                - name: C
                  value: three
                  disabled: true

            settings:
              encodeUrl: true

            """.ReplaceLineEndings("\n"), Token);
        var request = Request(await OpenAsync(root), "r.yml");

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with
        {
            Headers =
            [
                new CollectionHeader("A", "uno", false),
                new CollectionHeader("C", "three", true),
                new CollectionHeader("D", "four", true),
            ],
        });

        Assert.Equal("""
            info:
              name: R
              type: http
              seq: 1

            http:
              method: GET
              url: http://localhost/
              headers:
                # who asks
                - name: A
                  value: uno
                  description: kept
                  disabled: true
                - name: C
                  value: three
                - name: D
                  value: four

            settings:
              encodeUrl: true

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public async Task A_flow_list_is_changed_in_place_keeping_its_line_breaks_and_its_items_as_written()
    {
        var (root, _, request) = await OpenRequestAsync("hand-edited", "flow-and-comments.yml");
        var original = request.File.Source;
        var headers = request.Headers.ToList();

        // The first two removed, one in the middle removed, one changed, and one added at the end.
        var now = headers.Skip(2).Where(h => h.Name != "X-Bool").Select(h => h.Name == "X-Empty" ? h with { Value = "filled", Enabled = false } : h).Append(new CollectionHeader("X-Added", "a, b", true)).ToList();
        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Headers = now });

        var expected = original
            .Replace("    { name: Accept, value: \"*/*\" },\n    { name: X-Single, value: 'it''s' },\n", "", StringComparison.Ordinal)
            .Replace("    { name: X-Bool, value: TRUE },\n", "", StringComparison.Ordinal)
            .Replace("{ name: X-Empty, value: }", "{ name: X-Empty, value: filled, disabled: true }", StringComparison.Ordinal)
            .Replace("value: \"tab\\there\\u00e9\" }\n", "value: \"tab\\there\\u00e9\" },\n    { name: \"X-Added\", value: \"a, b\" }\n", StringComparison.Ordinal);
        Assert.Equal(expected, text);
        Assert.Equal(now, (await ReadAgainAsync(root, "flow-and-comments.yml")).Headers);
    }

    [Fact]
    public async Task Removing_every_header_takes_the_headers_block_out_as_Bruno_leaves_it_out()
    {
        var (root, _, request) = await OpenRequestAsync("orders-api", "users/create-user.yml");

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Headers = [] });

        Assert.DoesNotContain("headers:", text, StringComparison.Ordinal);
        Assert.Contains("  url: \"{{baseUrl}}/users?notify=true\"\n  params:\n", text, StringComparison.Ordinal);
        Assert.Empty((await ReadAgainAsync(root, "users/create-user.yml")).Headers);
    }

    [Fact]
    public async Task A_new_body_type_is_written_as_Bruno_writes_it_and_no_body_takes_the_block_out()
    {
        var (root, _, request) = await OpenRequestAsync("orders-api", "users/create-user.yml");
        var form = new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = [new CollectionFormField("name", "Ada", true), new CollectionFormField("off", "1", false)] };

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = form });

        Assert.Contains("""
              body:
                type: form-urlencoded
                data:
                  - name: name
                    value: Ada
                  - name: off
                    value: "1"
                    disabled: true
              auth: inherit
            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);

        var saved = await ReadAgainAsync(root, "users/create-user.yml");
        text = await SaveAsync(saved, CollectionRequestContent.Of(saved) with { Body = CollectionBody.None });
        Assert.DoesNotContain("body:", text, StringComparison.Ordinal);
        Assert.Contains("      disabled: true\n  params:\n    - name: notify\n      value: \"true\"\n      type: query\n  auth: inherit\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_added_to_a_request_without_one_goes_after_its_headers_and_params()
    {
        var (root, _, request) = await OpenRequestAsync("orders-api", "users/delete-user.yml");

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{\n  \"why\": \"gone\"\n}" } });

        Assert.Contains("  url: http://localhost:8080/users/42\n  body:\n    type: json\n    data: |-\n      {\n        \"why\": \"gone\"\n      }\n  auth:\n", text, StringComparison.Ordinal);
        Assert.Equal("{\n  \"why\": \"gone\"\n}", (await ReadAgainAsync(root, "users/delete-user.yml")).Body.Data);
    }

    [Fact]
    public async Task A_GraphQL_query_and_its_variables_are_changed_in_place()
    {
        var (root, _, request) = await OpenRequestAsync("orders-api", "graphql/me.yml");
        var original = request.File.Source;
        var body = request.Body with { GraphQLQuery = "{ me { id } }" };

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = body });

        var queryStart = original.IndexOf("    query: |-", StringComparison.Ordinal);
        var variablesStart = original.IndexOf("    variables:", StringComparison.Ordinal);
        Assert.Equal(original[..queryStart] + "    query: \"{ me { id } }\"\n" + original[variablesStart..], text);
        Assert.Equal(body, (await ReadAgainAsync(root, "graphql/me.yml")).Body);
    }

    [Fact]
    public async Task Settings_are_set_where_they_are_and_a_file_without_a_settings_block_gets_one_before_its_end_marker()
    {
        var (root, _, request) = await OpenRequestAsync("hand-edited", "flow-and-comments.yml");
        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Settings = new CollectionRequestSettings(true, 3, null) });
        Assert.EndsWith("settings:\n  # Bruno reads only the strings, trimmed: 7, \"\", and ~ are nothing to it.\n  omitHeaders: [\" user-agent \", accept, 7, \"\", ~]\n  followRedirects: true\n  maxRedirects: 3\n  timeout: 0\n...\n", text, StringComparison.Ordinal);

        var path = Path.Join(root, "bare.yml");
        await File.WriteAllTextAsync(path, "info: { name: Bare, type: http }\nhttp: { method: GET, url: \"http://localhost/\" }\n...\n", Token);
        var bare = Request(await OpenAsync(root), "bare.yml");
        text = await SaveAsync(bare, CollectionRequestContent.Of(bare) with
        {
            Settings = new CollectionRequestSettings(false, null, 1000),
            Headers = [new CollectionHeader("X-Flow", "a, b {c}", true)],
        });

        Assert.Equal("info: { name: Bare, type: http }\nhttp: { method: GET, url: \"http://localhost/\", headers: [{ name: \"X-Flow\", value: \"a, b {c}\" }] }\n\nsettings:\n  timeout: 1000\n  followRedirects: false\n...\n", text);
        var saved = Request(await OpenAsync(root), "bare.yml");
        Assert.Equal(new CollectionRequestSettings(false, null, 1000), saved.Settings);
        Assert.Equal([new CollectionHeader("X-Flow", "a, b {c}", true)], saved.Headers);
    }

    [Fact]
    public async Task Save_leaves_omitHeaders_as_written_through_every_edit_and_saving_the_original_back_restores_the_file()
    {
        var root = Directory.CreateDirectory(NewDirectory()).FullName;
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\ninfo:\n  name: c\n", Token);
        // As filestore 0.15.0 writes a request whose settings leave out two of Bruno's defaults.
        var omit = "  omitHeaders:\n    - User-Agent\n    - Accept-Encoding\n";
        var original = "info:\n  name: r\n  type: http\n  seq: 1\n\nhttp:\n  method: POST\n  url: http://localhost:8080/r\n  headers:\n    - name: X-One\n      value: \"1\"\n  body:\n    type: json\n    data: \"{}\"\n  auth: inherit\n\n"
            + "settings:\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n  forwardAuthorizationHeader: true\n" + omit;
        var path = Path.Join(root, "r.yml");
        await File.WriteAllTextAsync(path, original, Token);
        var request = Request(await OpenAsync(root), "r.yml");
        Assert.Equal(["User-Agent", "Accept-Encoding"], request.OmitHeaders);

        var edited = EditEverything(CollectionRequestContent.Of(request));
        var text = await SaveAsync(request, edited);

        Assert.Contains("  forwardAuthorizationHeader: true\n" + omit, text, StringComparison.Ordinal);
        var saved = await ReadAgainAsync(root, "r.yml");
        Assert.Equal(edited, CollectionRequestContent.Of(saved));
        Assert.Equal(["User-Agent", "Accept-Encoding"], saved.OmitHeaders);

        await SaveAsync(saved, CollectionRequestContent.Of(request));
        Assert.Equal(original, await File.ReadAllTextAsync(path, Token));
    }

    [Fact]
    public async Task A_file_changed_on_disk_since_it_was_read_is_never_overwritten()
    {
        var (_, _, request) = await OpenRequestAsync("orders-api", "health.yml");
        var outside = request.File.Source.Replace("seq: 1", "seq: 7", StringComparison.Ordinal);
        await File.WriteAllTextAsync(request.Path, outside, Token);

        var result = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request) with { Method = "HEAD" }, Disk, Token);

        Assert.False(result.Succeeded);
        Assert.Contains("has changed on disk since INU read it", result.Error, StringComparison.Ordinal);
        Assert.Equal(outside, await File.ReadAllTextAsync(request.Path, Token));
    }

    [Theory]
    [InlineData("method", "is one word")]
    [InlineData("url", "on one line")]
    [InlineData("header", "but no name")]
    [InlineData("multipart", "multipart form")]
    public async Task What_no_request_file_can_hold_is_refused_and_the_file_stays_as_it_was(string what, string because)
    {
        var (_, _, request) = await OpenRequestAsync("orders-api", "health.yml");
        var original = request.File.Source;
        var content = CollectionRequestContent.Of(request);
        content = what switch
        {
            "method" => content with { Method = "GE T" },
            "url" => content with { Url = "http://a/\nb" },
            "header" => content with { Headers = [new CollectionHeader("", "orphan", true)] },
            _ => content with { Body = new CollectionBody(CollectionBodyKind.MultipartForm) },
        };

        var result = await CollectionEditor.SaveRequestAsync(request, content, Disk, Token);

        Assert.False(result.Succeeded);
        Assert.Contains(because, result.Error, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(request.Path, Token));
    }

    [Fact]
    public async Task Saving_what_the_file_already_holds_writes_nothing()
    {
        var (_, _, request) = await OpenRequestAsync("orders-api", "health.yml");
        var written = File.GetLastWriteTimeUtc(request.Path);
        File.SetLastWriteTimeUtc(request.Path, written.AddDays(-1));

        var result = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request), Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(written.AddDays(-1), File.GetLastWriteTimeUtc(request.Path));
    }

    [Theory]
    [InlineData("http://h/users/:id?a=1&b", "a=1;b=;:id=")]
    [InlineData("{{baseUrl}}/Users(:userId)/orders/:order#top", ":userId=;:order=")]
    [InlineData("http://h/x?q=a=b&&z", "q=a=b;=;z=")]
    [InlineData("http://h:8080", "")]
    public void The_parameters_follow_the_URL_s_query_and_path_names_as_Bruno_s_pane_does(string url, string expected)
    {
        var parameters = CollectionParams.FollowUrl([], url);

        Assert.Equal(expected, string.Join(';', parameters.Select(p => (p.Kind == CollectionParamKind.Path ? ":" : "") + p.Name + "=" + p.Value)));
    }

    [Fact]
    public void Path_values_and_disabled_query_parameters_are_kept_and_a_URL_that_still_matches_leaves_the_table_as_it_is()
    {
        IReadOnlyList<CollectionParam> table =
        [
            new("id", "42", CollectionParamKind.Path, true),
            new("off", "x", CollectionParamKind.Query, false),
            new("page", "1", CollectionParamKind.Query, true),
        ];

        Assert.Same(table, CollectionParams.FollowUrl(table, "http://other/users/:id?page=1"));

        var changed = CollectionParams.FollowUrl(table, "http://h/users/:id/orders/:order?page=2");
        Assert.Equal(
            [
                new CollectionParam("page", "2", CollectionParamKind.Query, true),
                new CollectionParam("id", "42", CollectionParamKind.Path, true),
                new CollectionParam("order", "", CollectionParamKind.Path, true),
                new CollectionParam("off", "x", CollectionParamKind.Query, false),
            ],
            changed);
    }

    [Fact]
    public void Editing_a_query_parameter_writes_the_enabled_ones_after_the_URL_s_first_question_mark()
    {
        IReadOnlyList<CollectionParam> table =
        [
            new("a", "1", CollectionParamKind.Query, true),
            new("id", "42", CollectionParamKind.Path, true),
            new("flag", "", CollectionParamKind.Query, true),
            new("off", "x", CollectionParamKind.Query, false),
        ];

        Assert.Equal("{{host}}/u/:id?a=1&flag", CollectionParams.UrlWithQuery("{{host}}/u/:id?old=1", table));
        Assert.Equal("http://h/u", CollectionParams.UrlWithQuery("http://h/u?a=1", [table[3]]));
    }

    [Fact]
    public async Task An_edited_request_prepares_as_it_would_send_with_what_its_folders_give_it()
    {
        var (_, collection, request) = await OpenRequestAsync("orders-api", "users/get-user.yml");
        var content = CollectionRequestContent.Of(request) with { Headers = [.. request.Headers, new CollectionHeader("X-Tab", "1", true)] };

        var prepared = await CollectionRequestPreparer.PrepareAsync(collection, request.WithContent(content), Disk, Token);

        var headers = prepared.Request!.Headers.Select(h => h.Name).ToList();
        Assert.Contains("X-Tab", headers);
        var folderHeaders = Request(collection, "users/get-user.yml").Parent!.Defaults.Headers.Where(h => h.Enabled).Select(h => h.Name);
        Assert.All(folderHeaders, name => Assert.Contains(name, headers, StringComparer.OrdinalIgnoreCase));
    }
}
