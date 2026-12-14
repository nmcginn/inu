using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Inu.Cli.Send;
using Inu.Core;
using Inu.Core.Curl;
using Inu.Core.Http;

namespace Inu.Cli.Tests;

/// <summary>
/// The golden cases in fixtures/curl: each command line, as the named shell delivers it to inu,
/// builds exactly the expected request (fixtures/curl/README.md).
/// </summary>
public sealed class CurlFixtureTests
{
    private static readonly string FixtureDirectory = Path.Combine(AppContext.BaseDirectory, "fixtures", "curl");

    public static TheoryData<string> Fixtures() => new(FixtureNames());

    public static TheoryData<string> BashFixtures() => new(FixtureNames().Where(name => name.EndsWith(".bash", StringComparison.Ordinal)));

    private static IEnumerable<string> FixtureNames() =>
        Directory.GetFiles(FixtureDirectory, "*.json").Select(path => Path.GetFileNameWithoutExtension(path)).Order(StringComparer.Ordinal);

    [Fact]
    public void There_are_fixtures_for_every_shell_the_plan_names()
    {
        var shells = FixtureNames().Select(name =>
        {
            using var fixture = Load(name);
            return fixture.RootElement.GetProperty("shell").GetString();
        }).ToHashSet();

        Assert.Superset(new HashSet<string?> { "bash", "pwsh-7.3", "windows-powershell-5.1", "cmd" }, shells);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Each_fixture_builds_exactly_its_expected_request(string name)
    {
        using var fixture = Load(name);
        var root = fixture.RootElement;
        var expect = root.GetProperty("expect");
        var argv = root.GetProperty("argv").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal("send", argv[0]);

        var workingDirectory = TempDirectory.CreateEmpty();
        if (root.TryGetProperty("files", out var files))
        {
            foreach (var file in files.EnumerateObject())
            {
                await File.WriteAllBytesAsync(Path.Combine(workingDirectory, file.Name), Encoding.UTF8.GetBytes(file.Value.GetString()!), TestContext.Current.CancellationToken);
            }
        }

        var stdin = root.TryGetProperty("stdin", out var stdinText) ? Encoding.UTF8.GetBytes(stdinText.GetString()!) : [];
        var host = new CliHost
        {
            Stdout = Stream.Null,
            Stderr = Stream.Null,
            Stdin = new MemoryStream(stdin),
            WorkingDirectory = workingDirectory,
            HistoryDirectory = null, // only parses; nothing is sent or saved
        };

        Assert.True(SendArguments.TryParse(argv[1..], out var parsed, out var parseError), parseError);
        var outcome = await StdinRequest.BuildAsync(parsed, host, TestContext.Current.CancellationToken);
        Assert.True(outcome.Built is not null, outcome.Error);
        var built = outcome.Built;

        var request = built.Request;
        Assert.Equal(expect.GetProperty("method").GetString(), request.Method);
        Assert.Equal(expect.GetProperty("url").GetString(), request.Url);
        var expectedHeaders = expect.GetProperty("headers").EnumerateArray()
            .Select(h => h.GetString()!.Replace("{version}", ProductInfo.Version, StringComparison.Ordinal))
            .ToList();
        Assert.Equal(expectedHeaders, request.Headers.Select(h => h.ToString()).ToList());
        var expectedBody = expect.TryGetProperty("body", out var body) ? body.GetString()! : "";
        Assert.Equal(Encoding.UTF8.GetBytes(expectedBody), request.Body.ToArray());

        var options = built.Options;
        Assert.Equal(Flag(expect, "followRedirects"), options.FollowRedirects);
        Assert.Equal(Flag(expect, "keepMethodOnRedirect"), options.KeepMethodOnRedirect);
        Assert.Equal(Flag(expect, "allowInvalidCertificates"), options.AllowInvalidCertificates);
        Assert.Equal(Flag(expect, "decodeContent"), options.DecodeContent);
        Assert.Equal(expect.TryGetProperty("timeoutMs", out var timeout) ? timeout.GetInt32() : null, options.TimeoutMs);

        var expectedWarnings = expect.TryGetProperty("warnings", out var warnings)
            ? warnings.EnumerateArray().Select(w => w.GetString()!).ToList()
            : [];
        if (expectedWarnings.Count == 0)
        {
            Assert.Empty(built.Notes);
        }

        foreach (var warning in expectedWarnings)
        {
            Assert.Contains(built.Notes, note => note.Contains(warning, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(BashFixtures))]
    public async Task Each_bash_fixtures_argv_is_what_bash_makes_of_its_command_line(string name)
    {
        using var fixture = Load(name);
        var root = fixture.RootElement;
        Assert.Equal("bash", root.GetProperty("shell").GetString());
        Assert.SkipWhen(OperatingSystem.IsWindows(), "bash isn't on Windows runners' PATH reliably.");

        // Everything after "inu" is handed to printf instead, which prints each argument NUL-terminated.
        var commandLine = root.GetProperty("commandLine").GetString()!;
        var start = commandLine.IndexOf("inu send", StringComparison.Ordinal);
        var arguments = commandLine[(start + "inu".Length)..];

        var startInfo = new ProcessStartInfo("bash") { RedirectStandardOutput = true, UseShellExecute = false };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("printf '%s\\0'" + arguments);
        using var bash = Process.Start(startInfo)!;
        using var output = new MemoryStream();
        await bash.StandardOutput.BaseStream.CopyToAsync(output, TestContext.Current.CancellationToken);
        await bash.WaitForExitAsync(TestContext.Current.CancellationToken);

        var fromBash = Encoding.UTF8.GetString(output.ToArray()).Split('\0')[..^1];
        var expected = root.GetProperty("argv").EnumerateArray().Select(a => a.GetString()!).ToArray();
        Assert.Equal(expected, fromBash);
    }

    private static bool Flag(JsonElement expect, string name) =>
        expect.TryGetProperty(name, out var value) && value.GetBoolean();

    private static JsonDocument Load(string name) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(FixtureDirectory, name + ".json")));
}
