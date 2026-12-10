using System.Text;
using Inu.Core.Collections;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Collections.Yaml;
using Inu.Core.Storage;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// Writing a new request file as Bruno writes it (M9, decision 91): strings as the <c>yaml</c>
/// library lays them out, whole files in filestore 0.15.0's shape, and every string read back by
/// INU's own reader as exactly what was written.
/// </summary>
public sealed class OpenCollectionWriterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string Fixtures = OpenCollectionTests.Fixtures;

    /// <summary>
    /// Value positions Bruno's own serializer was seen writing, in a session that ran filestore
    /// 0.15.0 (decision 91): a header value (indented 8) and a body (indented 6).
    /// </summary>
    public static TheoryData<string, string, string> SeenFromBruno => new()
    {
        { "1", "        ", "\"1\"" },
        { "{{authorization}}", "        ", "\"{{authorization}}\"" },
        { "line1\nline2", "        ", "|-\n        line1\n        line2" },
        { "a: b # c", "        ", "\"a: b # c\"" },
        { "", "        ", "\"\"" },
        { "'q'", "        ", "\"'q'\"" },
        { "true", "        ", "\"true\"" },
        { "X-Multi", "        ", "X-Multi" },
        { "{\n  \"a\": 1\n}\n", "      ", "|\n      {\n        \"a\": 1\n      }" },
        { "http://localhost:8080/users?a=1&b=ünï", "    ", "http://localhost:8080/users?a=1&b=ünï" },
    };

    [Theory]
    [MemberData(nameof(SeenFromBruno))]
    public void Strings_are_written_as_Bruno_was_seen_writing_them(string value, string indent, string expected) =>
        Assert.Equal(expected, YamlScalarWriter.Write(value, indent));

    /// <summary>The rest of the library's paths, worked from its source (yaml 2.9.1, stringifyString.js).</summary>
    public static TheoryData<string, string> FromTheLibrarysRules => new()
    {
        // Plain where it reads back as the same string.
        { "abc", "abc" },
        { "a b", "a b" },
        { "-a", "-a" },
        { "a:b", "a:b" },
        { "a#b", "a#b" },
        { "0X1F", "0X1F" },
        { "1_000", "1_000" },
        { "yes", "yes" },
        { "日本", "日本" },
        { "\u00a0", "\u00a0" },
        { "\u2028", "\u2028" },

        // Quoted: what the core schema would read as something else, and indicators.
        { "null", "\"null\"" },
        { "~", "\"~\"" },
        { "FALSE", "\"FALSE\"" },
        { "-1", "\"-1\"" },
        { "0o17", "\"0o17\"" },
        { "0x1F", "\"0x1F\"" },
        { "1e3", "\"1e3\"" },
        { ".5", "\".5\"" },
        { "-.Inf", "\"-.Inf\"" },
        { " a", "\" a\"" },
        { "a ", "\"a \"" },
        { "- a", "\"- a\"" },
        { "-", "\"-\"" },
        { "a:", "\"a:\"" },
        { "#", "\"#\"" },
        { "a #b", "\"a #b\"" },
        { "*/*", "\"*/*\"" },
        { "{a", "\"{a\"" },

        // Single quotes only for double quotes without single ones.
        { "\"a\"", "'\"a\"'" },
        { "it's \"x\"", "it's \"x\"" },
        { "'it's \"x\"'", "\"'it's \\\"x\\\"'\"" },

        // Control characters force double quotes, with YAML's short escapes.
        { "\0", "\"\\0\"" },
        { "a\u0001b", "\"a\\x01b\"" },
        { "\u0007", "\"\\a\"" },
        { "\u000b", "\"\\v\"" },
        { "\u001b[0m", "\"\\e[0m\"" },
        { "\u007f", "\"\u007f\"" },
        { "a\r\nb", "\"a\\r\\nb\"" },
        { "a\\b\u0001", "\"a\\\\b\\x01\"" },

        // Blocks: chomping from how the text ends, an indentation indicator for a leading space.
        { "a\n", "|\n    a" },
        { "a\n\n", "|+\n    a\n" },
        { "a\n\n\n", "|+\n    a\n\n" },
        { "\na", "|-\n    \n    a" },
        { "a\n\nb", "|-\n    a\n\n    b" },
        { "  a\n  b", "|2-\n      a\n      b" },
        { "a\nb \n", "|\n    a\n    b " },

        // Whitespace after the last line break can't be a block.
        { "a\n ", "\"a\\n \"" },
        { "a\n\t", "\"a\\n\\t\"" },

        // Long double-quoted text breaks its lines where it had line breaks, escaping edge spaces.
        { "a long line that needs quotes\r\n and a leading space after it", "\"a long line that needs quotes\\r\n\n    \\ and a leading space after it\"" },
        { "a long line that needs quotes \r\nand trailing space before it", "\"a long line that needs quotes \\r\n\n    and trailing space before it\"" },
        { "\u0001 long enough to break at its newline\n\nand here\n", "\"\\x01 long enough to break at its newline\n\n\n    and here\\n\"" },
    };

    [Theory]
    [MemberData(nameof(FromTheLibrarysRules))]
    public void Strings_follow_the_yaml_librarys_rules(string value, string expected) =>
        Assert.Equal(expected, YamlScalarWriter.Write(value, "    "));

    [Fact]
    public void Lone_surrogates_are_escaped_in_double_quotes()
    {
        // Not theory data: xunit turns a lone surrogate into U+FFFD on its way to the test.
        Assert.Equal("\"\\ud800\"", YamlScalarWriter.Write("\ud800", "    "));
        Assert.Equal("\"a\\udc00b😀\"", YamlScalarWriter.Write("a\udc00b😀", "    "));
    }

    /// <summary>The strings above, and a few hundred built at random from the awkward pieces.</summary>
    public static IEnumerable<string> Corpus()
    {
        foreach (var row in FromTheLibrarysRules.Cast<ITheoryDataRow>().Concat(SeenFromBruno))
        {
            yield return (string)row.GetData()[0]!;
        }

        string[] pieces =
        [
            " ", "  ", "\n", "\n\n", "\t", "\r", ":", ": ", "#", " #", "-", "- ", "?", "\"", "'", "{", "}", "[", "]", ",", "&", "*", "!", "|", ">",
            "%", "@", "`", "\\", "a", "b", "xyz", "1", "0x1F", ".5", "true", "null", "~", "é", "日本", "😀", "\u2028", "\u0085", "\u007f", "\0",
            "\u001b", "---", "...", "{{v}}", "http://h/p?q=1", "\ud800",
        ];
        var random = new Random(0x1d0c);
        for (var n = 0; n < 2000; n++)
        {
            var text = new StringBuilder();
            for (var p = random.Next(8); p > 0; p--)
            {
                text.Append(pieces[random.Next(pieces.Length)]);
            }

            if (random.Next(10) < 3)
            {
                text.Append("a long tail of plain words so the JSON form is over forty characters");
            }

            yield return text.ToString();
        }
    }

    [Fact]
    public void Every_string_INU_writes_reads_back_as_exactly_that_string()
    {
        var failures = new List<string>();
        foreach (var value in Corpus())
        {
            // As a header value and as a body, in a whole file, so a block that keeps its trailing
            // line breaks is followed by the settings block as it always is.
            var file = OpenCollectionWriter.HttpRequest(Request("Scalar", 1, "GET", "http://localhost:8080/") with
            {
                Headers = [new("X-Value", value, true)],
                Body = new CollectionBody(CollectionBodyKind.Text) { Data = value },
            });
            var (read, error) = OpenCollectionReader.ReadRequest("scalar.yml", file);
            if (read is null)
            {
                failures.Add($"{Escape(value)}: {error}\n{file}");
            }
            else if (read.Headers[0].Value != value || read.Body.Data != value)
            {
                failures.Add($"{Escape(value)} read back as {Escape(read.Headers[0].Value)} and {Escape(read.Body.Data)}\n{file}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n\n", failures.Take(10)));
    }

    [Fact]
    public void A_body_that_keeps_its_trailing_line_breaks_has_no_blank_line_added_before_the_settings()
    {
        var written = OpenCollectionWriter.HttpRequest(Request("Kept", 1, "POST", "http://localhost:8080/") with
        {
            Body = new CollectionBody(CollectionBodyKind.Text) { Data = "a\n\n" },
        });

        Assert.Contains("  body:\n    type: text\n    data: |+\n      a\n\nsettings:\n", written, StringComparison.Ordinal);
    }

    private static string Escape(string value) =>
        "\"" + string.Concat(value.Select(c => c is >= ' ' and < '\x7f' ? c.ToString() : $"\\u{(int)c:x4}")) + "\"";

    private static NewHttpRequest Request(string name, int seq, string method, string url) => new()
    {
        Name = name,
        Seq = seq,
        Method = method,
        Url = url,
        FollowRedirects = false,
        MaxRedirects = 50,
    };

    /// <summary>
    /// The requests in <c>fixtures/bruno/saved</c>: one per awkward shape a saved history entry can
    /// take, for the maintainer to open and save in Bruno (fixtures/bruno/README.md).
    /// </summary>
    public static IReadOnlyList<(string File, NewHttpRequest Request)> SavedFixture { get; } =
    [
        ("Health.yml", Request("Health", 1, "GET", "http://localhost:8080/health")),
        ("Create user.yml", Request("Create user", 2, "POST", "http://localhost:8080/users?notify=true") with
        {
            Headers = [new("Authorization", "{{authorization}}", true), new("User-Agent", "inu/0.1.0", true), new("Accept", "*/*", true), new("x-dup", "1", true), new("X-DUP", "2", true), new("Content-Type", "application/json", true)],
            Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{\"name\":\"Ada\",\"tags\":[\"admin\",\"ops\"]}" },
            TimeoutMs = 2500,
            FollowRedirects = true,
        }),
        ("Log in.yml", Request("Log in", 3, "POST", "http://localhost:8080/login") with
        {
            Body = new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = [new("user", "ada", true), new("next", "/home page", true), new("empty", "", true)] },
        }),
        ("Not a form.yml", Request("Not a form", 4, "POST", "http://localhost:8080/login") with
        {
            Headers = [new("Content-Type", "application/x-www-form-urlencoded", true)],
            Body = new CollectionBody(CollectionBodyKind.Text) { Data = "{\"name\":\"Ada\"}" },
        }),
        ("GET with a body.yml", Request("GET with a body", 5, "GET", "http://[::1]:8080/search") with
        {
            Headers = [new("Content-Type", "text/plain", true)],
            Body = new CollectionBody(CollectionBodyKind.Text) { Data = "q=shiba\r\n" },
        }),
        ("Feed.yml", Request("Feed", 6, "PUT", "http://localhost:8080/feed") with
        {
            Body = new CollectionBody(CollectionBodyKind.Xml) { Data = "<feed>\n  <item/>\n</feed>\n\n" },
        }),
        ("Query.yml", Request("Query", 7, "POST", "http://localhost:8080/sparql") with
        {
            Body = new CollectionBody(CollectionBodyKind.Sparql) { Data = "SELECT * WHERE { ?s ?p ?o }" },
        }),
        ("ユーザー取得.yml", Request("ユーザー取得", 8, "PURGE", "http://localhost:8080/ユーザー/取得?名前=犬") with
        {
            Headers = [new("Cookie", "{{cookie}}", true), new("Cookie", "{{cookie2}}", true)],
        }),
        ("1.0.yml", Request("1.0", 9, "GET", "http://localhost:8080/") with
        {
            Headers = [new("X-Empty", "", true), new("X-Bool", "true", true), new("X-Number", "0x1F", true), new("X-On", "on", true), new("X-Comment", "a #b", true), new("X-Quoted", "\"q\"", true)],
        }),
        ("Text.yml", Request("Text", 10, "POST", "http://localhost:8080/notes") with
        {
            Headers = [new("Content-Type", "text/plain; charset=utf-8", true)],
            Body = new CollectionBody(CollectionBodyKind.Text) { Data = "  indented first line\nand a tab\there \n\n\n" },
        }),
        ("Control characters.yml", Request("Control characters", 11, "POST", "http://localhost:8080/raw") with
        {
            Headers = [new("Content-Type", "text/plain", true)],
            Body = new CollectionBody(CollectionBodyKind.Text) { Data = "a line long enough to be broken at its newline\r\n and a bell \u0007 here\n" },
        }),
        // A body that isn't text, under data/ at the root (decision 107), with the type it was sent as and with none.
        ("Upload avatar.yml", Request("Upload avatar", 12, "PUT", "http://localhost:8080/avatar") with
        {
            Headers = [new("Content-Type", "image/png", true)],
            Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("data/Upload avatar.png", "image/png", true)] },
        }),
        ("Raw bytes.yml", Request("Raw bytes", 13, "POST", "http://localhost:8080/raw") with
        {
            Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("data/Raw bytes.bin", "", true)] },
        }),
        // Entries sent without INU's defaults, going without them as Bruno's omitHeaders says (decision 122).
        ("No defaults.yml", Request("No defaults", 14, "GET", "http://localhost:8080/health") with
        {
            Headers = [new("X-Probe", "1", true)],
            OmitHeaders = ["User-Agent", "Accept"],
        }),
        ("No Accept.yml", Request("No Accept", 15, "POST", "http://localhost:8080/events") with
        {
            Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{\"ok\":true}" },
            TimeoutMs = 1000,
            OmitHeaders = ["Accept"],
        }),
    ];

    [Fact]
    public void The_saved_fixture_collection_is_what_INU_writes_for_its_requests()
    {
        var directory = Path.Combine(Fixtures, "saved");
        Assert.Equal(
            SavedFixture.Select(s => s.File).Append("opencollection.yml").Order(StringComparer.Ordinal),
            Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var (file, request) in SavedFixture)
        {
            Assert.Equal(File.ReadAllText(Path.Combine(directory, file)), OpenCollectionWriter.HttpRequest(request));
        }
    }

    [Fact]
    public void A_request_with_Bruno_s_own_settings_is_written_as_the_fixture_Bruno_saved()
    {
        // orders-api/health.yml is Bruno's own output: the maintainer saved it in Bruno and nothing changed (decision 86).
        var expected = File.ReadAllText(Path.Combine(Fixtures, "orders-api", "health.yml"));
        var written = OpenCollectionWriter.HttpRequest(Request("Health", 1, "GET", "http://localhost:8080/health") with
        {
            EncodeUrl = true,
            FollowRedirects = true,
            MaxRedirects = 5,
        });

        Assert.Equal(expected, written);
    }

    [Fact]
    public void A_file_body_is_written_as_the_fixture_Bruno_saved()
    {
        // orders-api/forms/upload-raw.yml is Bruno's own output too (decision 86): two files, one chosen.
        var expected = File.ReadAllText(Path.Combine(Fixtures, "orders-api", "forms", "upload-raw.yml"));
        var written = OpenCollectionWriter.HttpRequest(Request("Upload raw", 3, "PUT", "http://localhost:8080/raw") with
        {
            Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("forms/data/avatar.bin", "image/png", true), new("forms/data/other.bin", "", false)] },
            EncodeUrl = true,
            FollowRedirects = true,
            MaxRedirects = 5,
        });

        Assert.Equal(expected, written);
    }

    [Fact]
    public void A_file_body_with_no_files_has_no_data_and_awkward_paths_are_quoted_as_YAML_needs()
    {
        var none = OpenCollectionWriter.HttpRequest(Request("None", 1, "PUT", "http://localhost:8080/") with { Body = new CollectionBody(CollectionBodyKind.File) });
        var awkward = OpenCollectionWriter.HttpRequest(Request("Awkward", 2, "PUT", "http://localhost:8080/") with
        {
            Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("data/#1: true.bin", "text/plain; charset=\"latin1\"", true)] },
        });

        Assert.Contains("  body:\n    type: file\n\nsettings:", none, StringComparison.Ordinal);
        Assert.Contains("      - filePath: \"data/#1: true.bin\"\n        contentType: text/plain; charset=\"latin1\"\n        selected: true\n", awkward, StringComparison.Ordinal);
        var (back, error) = OpenCollectionReader.ReadRequest("awkward.yml", awkward);
        Assert.Null(error);
        Assert.Equal([new CollectionBodyFile("data/#1: true.bin", "text/plain; charset=\"latin1\"", true)], back!.Body.Files);
    }

    [Fact]
    public void A_whole_request_is_laid_out_as_Bruno_was_seen_writing_it()
    {
        // The whole file filestore 0.15.0 wrote for this request (decision 91).
        var written = OpenCollectionWriter.HttpRequest(Request("Get user", 1, "GET", "http://localhost:8080/users?a=1&b=ünï") with
        {
            Headers =
            [
                new("X-A", "1", true),
                new("Authorization", "{{authorization}}", true),
                new("X-Multi", "line1\nline2", true),
                new("X-Colon", "a: b # c", true),
                new("X-Empty", "", true),
                new("X-Quote", "'q'", true),
                new("X-Bool", "true", true),
            ],
            Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{\n  \"a\": 1\n}\n" },
        });

        Assert.Equal(
            """
            info:
              name: Get user
              type: http
              seq: 1

            http:
              method: GET
              url: http://localhost:8080/users?a=1&b=ünï
              headers:
                - name: X-A
                  value: "1"
                - name: Authorization
                  value: "{{authorization}}"
                - name: X-Multi
                  value: |-
                    line1
                    line2
                - name: X-Colon
                  value: "a: b # c"
                - name: X-Empty
                  value: ""
                - name: X-Quote
                  value: "'q'"
                - name: X-Bool
                  value: "true"
              body:
                type: json
                data: |
                  {
                    "a": 1
                  }

            settings:
              encodeUrl: false
              timeout: 0
              followRedirects: false
              maxRedirects: 50
              forwardAuthorizationHeader: true

            """.ReplaceLineEndings("\n"),
            written);
    }

    [Fact]
    public void A_form_body_is_a_list_of_fields_and_an_empty_form_has_no_data()
    {
        var form = OpenCollectionWriter.HttpRequest(Request("Log in", 2, "POST", "http://localhost:8080/login") with
        {
            Body = new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = [new("user", "ada", true), new("next", "/home page", true), new("empty", "", true)] },
        });
        var empty = OpenCollectionWriter.HttpRequest(Request("Empty", 3, "POST", "http://localhost:8080/form") with
        {
            Body = new CollectionBody(CollectionBodyKind.FormUrlEncoded),
        });

        Assert.Contains("  body:\n    type: form-urlencoded\n    data:\n      - name: user\n        value: ada\n      - name: next\n        value: /home page\n      - name: empty\n        value: \"\"\n\nsettings:", form, StringComparison.Ordinal);
        Assert.Contains("  body:\n    type: form-urlencoded\n\nsettings:", empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_and_settings_take_Bruno_s_fallbacks()
    {
        var written = OpenCollectionWriter.HttpRequest(Request("   ", 0, "", "") with { TimeoutMs = -5, MaxRedirects = -1 });

        Assert.StartsWith("info:\n  name: Untitled Request\n  type: http\n\nhttp:\n  method: GET\n  url: \"\"\n\nsettings:\n  encodeUrl: false\n  timeout: 0\n  followRedirects: false\n  maxRedirects: 5\n", written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_file_written_reads_back_as_the_request_it_was_written_from()
    {
        var opened = await CollectionFormats.OpenAsync(Path.Combine(Fixtures, "saved"), new PhysicalFileSystem(), Token);
        var collection = Assert.IsType<CollectionTree>(opened.Collection);
        Assert.Empty(collection.BrokenFiles);
        var read = collection.Root.Items.OfType<CollectionRequest>().ToDictionary(r => Path.GetFileName(r.Path));
        Assert.Equal(SavedFixture.Count, read.Count);
        foreach (var (file, request) in SavedFixture)
        {
            var back = read[file];
            Assert.Equal(request.Name, back.Name);
            Assert.Equal(request.Seq, back.Seq);
            Assert.Equal(request.Method, back.Method);
            Assert.Equal(request.Url, back.Url);
            Assert.Equal(request.Headers, back.Headers);
            Assert.Equal(request.Body.Kind, back.Body.Kind);
            Assert.Equal(request.Body.Data, back.Body.Data);
            Assert.Equal(request.Body.Fields, back.Body.Fields);
            Assert.Equal(request.Body.Files, back.Body.Files);
            Assert.Equal(new CollectionRequestSettings(request.FollowRedirects, request.MaxRedirects, request.TimeoutMs == 0 ? null : request.TimeoutMs), back.Settings);
            Assert.Equal(request.OmitHeaders, back.OmitHeaders);
            Assert.Equal(CollectionAuth.None, back.Auth);
            Assert.Empty(back.File.UnknownBlocks);
        }
    }
}
