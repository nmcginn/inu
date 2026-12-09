using System.IO.Compression;
using System.Text;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// PLAN §4.3's output rules: stdout carries the body and nothing else. Piped, it is the server's
/// bytes exactly, whatever they are. On a terminal, JSON is indented and coloured, <c>--raw</c>
/// keeps it exact, and a binary body is held back unless <c>-o</c> or <c>--force</c> says otherwise.
/// </summary>
public sealed class BodyOutputTests(ServerFixture fixture)
{
    private LoopbackServer Server => fixture.Server;

    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89,
    ];

    // "café crème" in Latin-1 (é = 0xE9, è = 0xE8): not valid UTF-8, and no NUL.
    private static readonly byte[] Latin1 = Encoding.Latin1.GetBytes("café crème\n");

    // 犬 (dog), 柴 (shiba), and halfwidth katakana in Shift_JIS: lead and trail bytes, no NUL.
    private static readonly byte[] ShiftJis = [0x8C, 0xA2, 0x8E, 0xC5, 0x20, 0xBC, 0xCA, 0xDE, 0x0A];

    public static TheoryData<string> Bodies() => ["json", "png", "latin1", "shift-jis", "empty", "gzip-as-json"];

    private (string Path, byte[] Body) Serve(string kind)
    {
        var path = $"/body/{kind}";
        var (body, type) = kind switch
        {
            "json" => ("{\"name\":\"柴\",\"n\":1.0e3,\"esc\":\"\\u00e9\\/\"}"u8.ToArray(), "application/json"),
            "png" => (Png, "image/png"),
            "latin1" => (Latin1, "text/plain; charset=iso-8859-1"),
            "shift-jis" => (ShiftJis, "text/plain; charset=shift_jis"),
            "empty" => ([], "text/plain"),
            "gzip-as-json" => (Gzip("{\"compressed\":true}"u8.ToArray()), "application/json"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        Server.RouteBytes(path, body, ("Content-Type", type));
        return (path, body);
    }

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task Piped_stdout_is_byte_identical_to_the_body_the_server_sent(string kind)
    {
        var (path, body) = Serve(kind);

        var run = await CliRun.OfAsync("send", Server.Url(path));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(body, run.StdoutBytes);
    }

    [Theory]
    [InlineData(204)]
    [InlineData(304)]
    public async Task A_bodyless_status_prints_nothing_at_all(int status)
    {
        var run = await CliRun.OfAsync("send", Server.Url($"/status/{status}"));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
    }

    [Fact]
    public async Task A_20_MB_single_line_json_body_is_piped_byte_for_byte()
    {
        var body = LargeJson(20 * 1024 * 1024);
        Server.RouteBytes("/body/large-json", body, ("Content-Type", "application/json"));

        var run = await CliRun.OfAsync("send", Server.Url("/body/large-json"));

        Assert.Equal(0, run.ExitCode);
        Assert.True(body.AsSpan().SequenceEqual(run.StdoutBytes), "The 20 MB body changed on its way to stdout.");
    }

    [Fact]
    public async Task A_gzip_body_is_printed_as_received_without_compressed_and_decoded_with_it()
    {
        var plain = "{\"dog\":\"shiba\"}"u8.ToArray();
        var gzipped = Gzip(plain);
        Server.RouteBytes("/body/gzip-encoded", gzipped, ("Content-Type", "application/json"), ("Content-Encoding", "gzip"));

        var raw = await CliRun.OfAsync("send", Server.Url("/body/gzip-encoded"));
        var decoded = await CliRun.OfAsync("send", "--compressed", Server.Url("/body/gzip-encoded"));

        Assert.Equal(gzipped, raw.StdoutBytes);
        Assert.Equal(plain, decoded.StdoutBytes);
    }

    [Fact]
    public async Task Json_on_a_terminal_is_indented_and_coloured_with_every_token_kept_as_sent()
    {
        var (path, _) = Serve("json");

        var run = await Cli.Terminal.RunAsync("send", Server.Url(path));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            "{\n  \e[34;1m\"name\"\e[0m: \e[32m\"柴\"\e[0m,\n  \e[34;1m\"n\"\e[0m: 1.0e3,\n  \e[34;1m\"esc\"\e[0m: \e[32m\"\\u00e9\\/\"\e[0m\n}\n",
            run.Stdout);
    }

    [Theory]
    [InlineData("NO_COLOR", "1")]
    [InlineData("TERM", "dumb")]
    public async Task No_color_or_a_dumb_terminal_gets_indented_json_without_colour(string variable, string value)
    {
        var (path, _) = Serve("json");

        var run = await (Cli.Terminal with { Environment = new Dictionary<string, string> { [variable] = value } }).RunAsync("send", Server.Url(path));

        Assert.Equal("{\n  \"name\": \"柴\",\n  \"n\": 1.0e3,\n  \"esc\": \"\\u00e9\\/\"\n}\n", run.Stdout);
    }

    [Fact]
    public async Task A_terminal_that_cant_render_colour_gets_indented_json_without_it()
    {
        var (path, _) = Serve("json");

        var run = await (Cli.Terminal with { StdoutSupportsColor = false }).RunAsync("send", Server.Url(path));

        Assert.DoesNotContain("\e[", run.Stdout, StringComparison.Ordinal);
        Assert.StartsWith("{\n  \"name\"", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_prints_json_exactly_as_received_even_on_a_terminal()
    {
        var (path, body) = Serve("json");

        var run = await Cli.Terminal.RunAsync("send", "--raw", Server.Url(path));

        Assert.Equal(body, run.StdoutBytes);
    }

    [Fact]
    public async Task Text_that_isnt_json_prints_exactly_as_received_on_a_terminal()
    {
        var (path, body) = Serve("shift-jis");

        var run = await Cli.Terminal.RunAsync("send", Server.Url(path));

        Assert.Equal(body, run.StdoutBytes);
    }

    [Fact]
    public async Task Malformed_json_prints_exactly_as_received_on_a_terminal()
    {
        var body = "{\"truncated\": [1, 2"u8.ToArray();
        Server.RouteBytes("/body/bad-json", body, ("Content-Type", "application/json"));

        var run = await Cli.Terminal.RunAsync("send", Server.Url("/body/bad-json"));

        Assert.Equal(body, run.StdoutBytes);
    }

    [Theory]
    [InlineData("png", "image/png")]
    [InlineData("gzip-as-json", "application/json")]
    public async Task A_binary_body_headed_to_a_terminal_is_refused_without_o_or_force(string kind, string type)
    {
        var (path, body) = Serve(kind);

        var run = await Cli.Terminal.RunAsync("send", Server.Url(path));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains($"inu: the response body is binary ({body.Length} bytes, {type}) and stdout is a terminal", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("Use -o <file> to save it, or --force to print it anyway.", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gzip_encoded_body_on_a_terminal_suggests_compressed()
    {
        Server.RouteBytes("/body/gzip-tty", Gzip("{}"u8.ToArray()), ("Content-Type", "application/json"), ("Content-Encoding", "gzip"));

        var run = await Cli.Terminal.RunAsync("send", Server.Url("/body/gzip-tty"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.EndsWith("where it would print as garbage. It is gzip-encoded: add --compressed to decode it, -o <file> to save it, or --force to print it anyway.\n", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--force")]
    [InlineData("-o", "-")]
    public async Task Force_or_output_dash_prints_a_binary_body_to_a_terminal(params string[] flags)
    {
        var (path, body) = Serve("png");

        var run = await Cli.Terminal.RunAsync(["send", .. flags, Server.Url(path)]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(body, run.StdoutBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Output_writes_the_exact_body_to_a_file_and_nothing_to_stdout(bool terminal)
    {
        var (path, body) = Serve("png");
        var directory = TempDirectory.CreateEmpty();

        var run = await ((terminal ? Cli.Terminal : Cli.Piped) with { WorkingDirectory = directory }).RunAsync("send", "-o", "dog.png", Server.Url(path));

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(directory, "dog.png"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Output_to_json_stays_exact_even_from_a_terminal()
    {
        var (path, body) = Serve("json");
        var directory = TempDirectory.CreateEmpty();

        await (Cli.Terminal with { WorkingDirectory = directory }).RunAsync("send", "-o", "body.json", Server.Url(path));

        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Combine(directory, "body.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Output_to_a_directory_that_doesnt_exist_fails_with_exit_1_and_says_why()
    {
        var (path, _) = Serve("json");

        var run = await CliRun.OfAsync("send", "-o", "no/such/dir/body.json", Server.Url(path));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("couldn't write the body to 'no/such/dir/body.json'", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stdout_that_cant_be_written_ends_with_exit_1_and_a_message()
    {
        var (path, _) = Serve("json");
        using var stderr = new MemoryStream();
        var host = new CliHost
        {
            Stdout = new FullDiskStream(),
            Stderr = stderr,
            WorkingDirectory = TempDirectory.CreateEmpty(),
            HistoryDirectory = TempDirectory.CreateEmpty(),
            Resolver = FakeHostResolver.Loopback(),
        };

        var exitCode = await CliApp.RunAsync(["send", Server.Url(path)], host, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.UsageError, exitCode);
        Assert.Contains("inu: couldn't write the output (No space left on device).", Encoding.UTF8.GetString(stderr.ToArray()), StringComparison.Ordinal);
    }

    internal static byte[] LargeJson(int sizeBytes)
    {
        var builder = new StringBuilder(sizeBytes + 64).Append('[');
        for (var i = 0; builder.Length < sizeBytes - 64; i++)
        {
            builder.Append(i == 0 ? "" : ",").Append("{\"id\":").Append(i).Append(",\"name\":\"shiba\",\"good\":true}");
        }

        return Encoding.UTF8.GetBytes(builder.Append(']').ToString());
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>A stdout redirected to a file on a full disk.</summary>
    private sealed class FullDiskStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("No space left on device");

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("No space left on device");
    }
}
