using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Inu.Core.Curl;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Core.Tests.Curl;

/// <summary>
/// A curl command pasted into INU's window builds exactly the request <c>inu send</c> builds from
/// the same arguments (decisions 41, 138), refuses what it refuses by the same names, and says
/// everything a tab does differently from a terminal.
/// </summary>
public sealed class CurlPasteTests
{
    private static readonly string FixtureDirectory = Path.Combine(AppContext.BaseDirectory, "fixtures", "curl");

    /// <summary>A fully qualified directory on every platform, written with forward slashes so a POSIX command can hold it unquoted.</summary>
    private static readonly string Root = OperatingSystem.IsWindows() ? "C:/fixture/" : "/fixture/";

    public static TheoryData<string> PastableFixtures() => new(
        Directory.GetFiles(FixtureDirectory, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !name!.EndsWith(".windows-powershell-5.1", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)!);

    [Theory]
    [MemberData(nameof(PastableFixtures))]
    public async Task Every_curl_fixture_pasted_builds_what_inu_send_builds_from_its_argv(string name)
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(FixtureDirectory, name + ".json"), TestContext.Current.CancellationToken));
        var root = fixture.RootElement;
        var commandLine = root.GetProperty("commandLine").GetString()!;
        var argv = root.GetProperty("argv").EnumerateArray().Select(a => a.GetString()!).Skip(1).ToList();
        var files = new MapFileSystem();
        if (root.TryGetProperty("files", out var fileList))
        {
            foreach (var file in fileList.EnumerateObject())
            {
                // A pasted command's @file needs a full path; the fixture's are relative to its directory.
                files.Add(Root + file.Name, file.Value.GetString()!);
                commandLine = commandLine.Replace("@" + file.Name, "@" + Root + file.Name, StringComparison.Ordinal);
            }
        }

        var dialect = ShellWordsTests.DialectOf(root.GetProperty("shell").GetString()!);
        var pasted = await CurlPaste.ReadAsync("curl" + commandLine[(commandLine.IndexOf("inu send", StringComparison.Ordinal) + "inu send".Length)..], dialect, files, TestContext.Current.CancellationToken);

        if (root.TryGetProperty("stdin", out _))
        {
            // There's no stdin to read from a window.
            Assert.Null(pasted.Built);
            Assert.Contains("@- reads from stdin, which a pasted command doesn't have", pasted.Error, StringComparison.Ordinal);
            return;
        }

        Assert.True(pasted.Built is not null, pasted.Error);
        Assert.True(SendArguments.TryParse(argv, out var parsed, out var parseError), parseError);
        var fromCli = await RequestBuilder.BuildAsync(parsed, new CurlInputs { Files = files, WorkingDirectory = Root, Stdin = ReadOnlyMemory<byte>.Empty }, TestContext.Current.CancellationToken);
        AssertSameRequest(fromCli.Built!, pasted.Built);
    }

    [Fact]
    public async Task A_pasted_command_starting_inu_send_reads_as_one_starting_curl()
    {
        var asCurl = await Paste("curl -H 'X-A: 1' -d 'x=1' https://api.example.com/items");
        var asInu = await Paste("inu send -H 'X-A: 1' -d 'x=1' https://api.example.com/items");
        var asPath = await Paste("/usr/bin/curl -H 'X-A: 1' -d 'x=1' https://api.example.com/items");
        var asPrompt = await Paste("$ curl -H 'X-A: 1' -d 'x=1' https://api.example.com/items");

        AssertSameRequest(asCurl.Built!, asInu.Built!);
        AssertSameRequest(asCurl.Built!, asPath.Built!);
        AssertSameRequest(asCurl.Built!, asPrompt.Built!);
    }

    [Fact]
    public async Task A_pasted_command_sends_curls_default_headers_in_curls_order_and_the_users_as_typed()
    {
        var pasted = await Paste("curl -X GET 'http://[::1]:8080/путь?q=é' -H 'x-lower: a' -H 'X-Dup: 1' -H 'X-Dup: 2' -H 'Accept:' -H 'X-Spaced:   b ' --data-raw '{\"get\":\"with a body\"}'");

        var request = pasted.Built!.Request;
        Assert.Equal("GET", request.Method);
        Assert.Equal("http://[::1]:8080/путь?q=é", request.Url);
        Assert.Equal(
            ["Host: [::1]:8080", $"User-Agent: {RequestDefaults.UserAgent}", "x-lower: a", "X-Dup: 1", "X-Dup: 2", "X-Spaced:   b ", "Content-Length: 21", "Content-Type: application/x-www-form-urlencoded"],
            request.Headers.Select(h => h.ToString()));
        Assert.Equal("{\"get\":\"with a body\"}"u8.ToArray(), request.Body.ToArray());
        Assert.True(pasted.Built.Options.KeepMethodOnRedirect);
    }

    [Theory]
    [InlineData("curl -F 'file=@a.png' http://x/", "-F isn't supported. Multipart forms aren't supported yet.")]
    [InlineData("curl -b 'session=abc' http://x/", "-b isn't supported. Use -H 'Cookie: name=value' instead")]
    [InlineData("curl --json '{}' http://x/", "--json isn't supported.")]
    [InlineData("curl -sS http://x/", "-s (in '-sS') isn't supported.")]
    [InlineData("curl --user=a:b http://x/", "--user=<value> isn't understood")]
    public async Task An_option_inu_send_refuses_is_refused_by_name_with_the_same_words(string commandLine, string expected)
    {
        var pasted = await Paste(commandLine);

        Assert.Null(pasted.Built);
        Assert.StartsWith(expected, pasted.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_only_a_terminal_does_with_the_response_is_said_one_note_each()
    {
        var pasted = await Paste("curl -v -i -o out.json -f --raw --json-result --force --no-save -x http://proxy:3128 --noproxy localhost -U u:p http://x/");

        Assert.NotNull(pasted.Built);
        Assert.Equal(
        [
            "-x, --noproxy, -U aren't used: a tab sends through the proxy chosen under Settings, as every tab does.",
            "-o isn't used: the response is shown here, and Save to file above its body writes it to a file.",
            "-f only changes inu send's exit code; a tab shows a 4xx or 5xx response as it came back.",
            "--raw isn't used: choose Raw above the response to see its body as it came.",
            "--json-result isn't used: the tab shows the status, headers, and timing itself.",
            "--force isn't needed: a tab shows a binary body as a hex dump.",
            "--no-save isn't used: INU's window saves every request it sends to history.",
        ], pasted.Notes);
        Assert.Null(pasted.Built.Options.Proxy);
    }

    [Fact]
    public async Task The_options_a_tab_holds_carry_over()
    {
        var pasted = await Paste("curl -L -k -m 2.5 --compressed -u admin:secret http://x/");

        var options = pasted.Built!.Options;
        Assert.True(options.FollowRedirects);
        Assert.True(options.AllowInvalidCertificates);
        Assert.Equal(2500, options.TimeoutMs);
        Assert.True(options.DecodeContent);
        Assert.Contains(pasted.Built.Request.Headers, h => h.ToString() == "Authorization: Basic YWRtaW46c2VjcmV0");
        Assert.Contains(pasted.Built.Request.Headers, h => h.ToString() == "Accept-Encoding: deflate, gzip, br");
        Assert.Empty(pasted.Notes);
    }

    [Fact]
    public async Task A_shell_variable_and_what_follows_a_pipe_are_said_and_the_request_still_opens()
    {
        var pasted = await Paste("curl -H \"Authorization: Bearer $TOKEN\" http://x/ | jq .");

        Assert.Contains(pasted.Built!.Request.Headers, h => h.ToString() == "Authorization: Bearer $TOKEN");
        Assert.Contains(pasted.Notes, n => n.StartsWith("$TOKEN is filled in by a shell", StringComparison.Ordinal));
        Assert.Contains(pasted.Notes, n => n.Contains("'| jq .' after it isn't run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_PowerShell_or_Command_Prompt_paste_says_which_quoting_it_was_read_with_unless_chosen()
    {
        var detected = await Paste("curl.exe https://x/ `\n  -H 'A: 1'");
        var chosen = await CurlPaste.ReadAsync("curl.exe https://x/ `\n  -H 'A: 1'", ShellDialect.PowerShell, new MapFileSystem(), TestContext.Current.CancellationToken);
        var cmd = await Paste("curl ^\"https://x/^\"");

        Assert.Equal(ShellDialect.PowerShell, detected.Dialect);
        Assert.Contains("Read with PowerShell's quoting, since its lines end in a backtick.", detected.Notes);
        Assert.Empty(chosen.Notes);
        Assert.Equal(ShellDialect.Cmd, cmd.Dialect);
        Assert.Contains("Read with Command Prompt's quoting, since it uses ^ as Command Prompt does.", cmd.Notes);
    }

    [Theory]
    [InlineData("", "Paste a curl command")]
    [InlineData("   \n ", "Paste a curl command")]
    [InlineData("wget https://x/", "This starts with 'wget', not curl.")]
    [InlineData("inu history", "This starts with 'inu', not curl.")]
    [InlineData("curl", "The curl command has no URL.")]
    [InlineData("curl http://x/ http://y/", "The curl command has two URLs, 'http://x/' and 'http://y/', and a tab sends one.")]
    [InlineData("curl --help", "--help asks curl for its help")]
    [InlineData("curl --oauth2-profile staging http://x/", "--oauth2-profile is inu send's, and a tab can't use a profile yet.")]
    [InlineData("curl -d @body.json http://x/", "-d @body.json names a file relative to the directory the command was written for")]
    [InlineData("curl -H @- http://x/", "-H @- reads from stdin, which a pasted command doesn't have.")]
    [InlineData("curl -u admin http://x/", "-u needs the user and password together")]
    [InlineData("curl 'http://x/", "The '…' quote that starts on line 1 is never closed.")]
    public async Task What_cant_be_opened_says_why_and_what_to_do(string commandLine, string expected)
    {
        var pasted = await Paste(commandLine);

        Assert.Null(pasted.Built);
        Assert.Contains(expected, pasted.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_named_by_its_full_path_is_read_exactly_or_its_failure_said()
    {
        var files = new MapFileSystem();
        files.Add(Root + "body.bin", "line1\r\nline2\n");

        var read = await CurlPaste.ReadAsync($"curl --data-binary @{Root}body.bin http://x/", ShellDialect.Posix, files, TestContext.Current.CancellationToken);
        var missing = await CurlPaste.ReadAsync($"curl --data-binary @{Root}gone.bin http://x/", ShellDialect.Posix, files, TestContext.Current.CancellationToken);

        Assert.Equal("line1\r\nline2\n"u8.ToArray(), read.Built!.Request.Body.ToArray());
        Assert.StartsWith($"Couldn't read '{Root}gone.bin' for --data-binary", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_large_pasted_body_is_kept_byte_for_byte()
    {
        var body = string.Concat(Enumerable.Repeat("{\"k\":\"vé\"},", 400_000));

        var pasted = await Paste($"curl --data-raw '{body}' -H 'Content-Type: application/json' http://x/");

        Assert.Equal(Encoding.UTF8.GetBytes(body), pasted.Built!.Request.Body.ToArray());
        Assert.Contains(pasted.Notes, n => n == "The body isn't valid JSON, but its Content-Type says it is. It is sent as written.");
    }

    [Fact]
    public async Task Reading_a_slow_file_stops_when_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        var files = new MapFileSystem { WaitForCancel = true };
        var reading = CurlPaste.ReadAsync($"curl -d @{Root}slow.txt http://x/", ShellDialect.Posix, files, cancel.Token);

        var clock = Stopwatch.StartNew();
        await cancel.CancelAsync();
        var pasted = await reading.WaitAsync(TestContext.Current.CancellationToken);
        Timings.Check(CiBudgets.Cancel, clock.Elapsed);

        Assert.True(pasted.Cancelled);
        Assert.Null(pasted.Built);
        Assert.Null(pasted.Error);
    }

    private static Task<PastedCurl> Paste(string commandLine) =>
        CurlPaste.ReadAsync(commandLine, dialect: null, new MapFileSystem(), TestContext.Current.CancellationToken);

    private static void AssertSameRequest(BuiltRequest expected, BuiltRequest actual)
    {
        Assert.Equal(expected.Request.Method, actual.Request.Method);
        Assert.Equal(expected.Request.Url, actual.Request.Url);
        Assert.Equal(expected.Request.Headers.Select(h => h.Name + h.Separator + h.Value), actual.Request.Headers.Select(h => h.Name + h.Separator + h.Value));
        Assert.Equal(expected.Request.Body.ToArray(), actual.Request.Body.ToArray());
        Assert.Equal(expected.Options.FollowRedirects, actual.Options.FollowRedirects);
        Assert.Equal(expected.Options.KeepMethodOnRedirect, actual.Options.KeepMethodOnRedirect);
        Assert.Equal(expected.Options.AllowInvalidCertificates, actual.Options.AllowInvalidCertificates);
        Assert.Equal(expected.Options.TimeoutMs, actual.Options.TimeoutMs);
        Assert.Equal(expected.Options.DecodeContent, actual.Options.DecodeContent);
        Assert.Equal(expected.Options.DefaultHeaderNames.Order(StringComparer.OrdinalIgnoreCase), actual.Options.DefaultHeaderNames.Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Files by full path, read only: all a pasted command's <c>@file</c> needs.</summary>
    private sealed class MapFileSystem : IFileSystem
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

        public bool WaitForCancel { get; init; }

        public void Add(string path, string text) => _files[path] = Encoding.UTF8.GetBytes(text);

        public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken)
        {
            if (WaitForCancel)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return _files.TryGetValue(path.Replace('\\', '/'), out var bytes) ? bytes : throw new FileNotFoundException($"Could not find file '{path}'.");
        }

        public void CreateDirectory(string path) => throw new NotSupportedException();

        public bool FileExists(string path) => _files.ContainsKey(path);

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Stream CreateFile(string path) => throw new NotSupportedException();

        public IReadableFile OpenRead(string path) => throw new NotSupportedException();

        public ITemporaryFile CreateTemporaryFile(string directory) => throw new NotSupportedException();

        public IReadOnlyList<string> ListFiles(string directory) => throw new NotSupportedException();

        public IReadOnlyList<FileStamp> ListFileStamps(string directory) => throw new NotSupportedException();

        public IReadOnlyList<string> ListDirectories(string directory) => throw new NotSupportedException();

        public void Move(string source, string destination) => throw new NotSupportedException();

        public void Replace(string source, string destination) => throw new NotSupportedException();

        public void DeleteFile(string path) => throw new NotSupportedException();

        public void DeleteEmptyDirectory(string path) => throw new NotSupportedException();
    }
}
