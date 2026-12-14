using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Inu.Core.Curl;

namespace Inu.Core.Tests.Curl;

/// <summary>
/// A pasted command is split into exactly the arguments its shell would hand curl (decision 138),
/// for bash and zsh, PowerShell 7.3, and Command Prompt, without running anything.
/// </summary>
public sealed class ShellWordsTests
{
    private static readonly string FixtureDirectory = Path.Combine(AppContext.BaseDirectory, "fixtures", "curl");

    public static TheoryData<string> ShellFixtures() => new(
        Directory.GetFiles(FixtureDirectory, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !name!.EndsWith(".windows-powershell-5.1", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)!);

    [Theory]
    [MemberData(nameof(ShellFixtures))]
    public void Every_curl_fixtures_command_line_splits_into_its_argv_as_its_shell_would(string name)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(FixtureDirectory, name + ".json")));
        var root = fixture.RootElement;
        var dialect = DialectOf(root.GetProperty("shell").GetString()!);
        var argv = root.GetProperty("argv").EnumerateArray().Select(a => a.GetString()!).ToList();

        // Where stdin is piped in (printf … | inu send), the command pasted is the one after the pipe.
        var commandLine = root.GetProperty("commandLine").GetString()!;
        var command = ShellWords.Split(commandLine[commandLine.IndexOf("inu send", StringComparison.Ordinal)..], dialect);

        Assert.Null(command.Error);
        Assert.Equal(["inu", .. argv], command.Words);
    }

    [Fact]
    public void A_PowerShell_command_keeps_the_double_quotes_Windows_PowerShell_5_1_would_strip()
    {
        // PowerShell 7.3 passes the argument as written; INU reads the paste as 7.3 does.
        var command = ShellWords.Split("""curl.exe -H 'Content-Type: application/json' -d '{"name":"shiba"}' https://api.example.com/items""", ShellDialect.PowerShell);

        Assert.Equal(["curl.exe", "-H", "Content-Type: application/json", "-d", """{"name":"shiba"}""", "https://api.example.com/items"], command.Words);
    }

    public static TheoryData<string> BashCommandLines() => new(
        """curl 'http://localhost:8080/a b' -H "X-A: \"q\" \$HOME \\ \`" -H 'X-B: $HOME'""",
        """curl --data-raw $'tab\there\nnl \x41\101é \'q\' \\ \e[0m \?' http://x/""",
        "curl \\\n  -H 'A: 1' \\\n  -H 'B: 2' \\\n  http://localhost:8080/",
        """curl a'b'"c"d\ e f\\g h\"i""",
        """curl '' "" x""",
        "curl http://x/#frag # a comment, not an argument",
        """curl -d 'it'\''s' http://x/""",
        """curl "a\qb" 'c\d' e\\f "g\\h" "i\$j" "k\`l" """,
        "curl $\"translated\" \t -H\t'tab: separated'",
        "curl -d \"two\nlines\" -d 'and\nmore' http://x/",
        "curl -d \"joined\\\nhere\" http://x/",
        "curl -H 'Accept: */*' -H \"Cookie: a=1; b=2\" 'http://x/?a=1&b=2'",
        "curl -d '{\"emoji\":\"🐕\",\"日本\":\"犬\"}' 'http://[::1]:8080/путь?q=é'");

    [Theory]
    [MemberData(nameof(BashCommandLines))]
    public async Task A_pasted_bash_command_splits_into_exactly_the_words_bash_makes(string commandLine)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "bash isn't on Windows runners' PATH reliably.");

        var command = ShellWords.Split(commandLine, ShellDialect.Posix);

        Assert.Null(command.Error);
        Assert.Equal(await BashWordsAsync(commandLine), command.Words);
    }

    [Fact]
    public void A_bash_variable_is_kept_as_written_and_said()
    {
        var command = ShellWords.Split("curl -H \"Authorization: Bearer $TOKEN\" -H \"X-User: ${USER_ID}\" $BASE/items", ShellDialect.Posix);

        Assert.Equal(["curl", "-H", "Authorization: Bearer $TOKEN", "-H", "X-User: ${USER_ID}", "$BASE/items"], command.Words);
        var note = Assert.Single(command.Notes);
        Assert.Contains("$TOKEN, ${USER_ID}, $BASE are filled in by a shell", note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("curl -H \"Authorization: Bearer $(cat token.txt)\" http://x/", "$(…)")]
    [InlineData("curl -H \"Authorization: Bearer `cat token.txt`\" http://x/", "`…`")]
    [InlineData("curl -H Authorization:$(cat token.txt) http://x/", "$(…)")]
    public void A_bash_command_substitution_is_refused_since_it_would_run_a_program(string commandLine, string form)
    {
        var command = ShellWords.Split(commandLine, ShellDialect.Posix);

        Assert.Contains($"uses {form}, which runs another command", command.Error, StringComparison.Ordinal);
        Assert.Empty(command.Words);
    }

    [Theory]
    [InlineData("curl -s http://x/ | jq .", "| jq .")]
    [InlineData("curl http://x/ > out.json", "> out.json")]
    [InlineData("curl http://x/ 2>/dev/null", "2>/dev/null")]
    [InlineData("curl http://x/ && echo done", "&& echo done")]
    [InlineData("curl http://x/?a=1&b=2", "&b=2")]
    [InlineData("curl http://x/; curl http://y/", "; curl http://y/")]
    [InlineData("curl http://x/\ncurl http://y/", "curl http://y/")]
    public void The_command_ends_where_bashs_would_and_whatever_follows_is_said_not_run(string commandLine, string rest)
    {
        var command = ShellWords.Split(commandLine, ShellDialect.Posix);

        Assert.Equal("curl", command.Words[0]);
        Assert.DoesNotContain(command.Words, w => w.Contains('y', StringComparison.Ordinal) || w.Contains("jq", StringComparison.Ordinal) || w.Contains("out", StringComparison.Ordinal) || w == "2");
        var note = Assert.Single(command.Notes);
        Assert.Contains($"'{rest}' after it isn't run", note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("curl -d 'unclosed http://x/", "'…' quote that starts on line 1")]
    [InlineData("curl \\\n -d \"unclosed http://x/", "\"…\" quote that starts on line 2")]
    [InlineData("curl --data-raw $'unclosed", "$'…' quote")]
    public void An_unclosed_quote_says_where_it_starts(string commandLine, string expected)
    {
        var command = ShellWords.Split(commandLine, ShellDialect.Posix);

        Assert.Contains(expected, command.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_line_endings_from_the_clipboard_read_as_the_command_was_written()
    {
        var lf = "curl \\\n  -H 'A: 1' \\\n  --data-raw 'x\ny' \\\n  http://x/";

        Assert.Equal(ShellWords.Split(lf, ShellDialect.Posix).Words, ShellWords.Split(lf.ReplaceLineEndings("\r\n"), ShellDialect.Posix).Words);
    }

    [Fact]
    public void PowerShell_reads_backtick_continuations_doubled_quotes_and_its_escapes()
    {
        const string commandLine = "curl.exe 'https://api.example.com/items' `\n  -H 'X-Note: it''s' `\n  -H \"X-Tab: a`tb\" `\n  --data-raw \"{`\"a`\": 1, \"\"b\"\": `\"`$notAVariable`\"}\"";

        var command = ShellWords.Split(commandLine, ShellDialect.PowerShell);

        Assert.Null(command.Error);
        Assert.Equal(["curl.exe", "https://api.example.com/items", "-H", "X-Note: it's", "-H", "X-Tab: a\tb", "--data-raw", """{"a": 1, "b": "$notAVariable"}"""], command.Words);
        Assert.Empty(command.Notes);
    }

    [Fact]
    public void A_PowerShell_variable_is_kept_as_written_and_said()
    {
        var command = ShellWords.Split("curl.exe -H \"Authorization: Bearer $env:TOKEN\" https://x/", ShellDialect.PowerShell);

        Assert.Equal(["curl.exe", "-H", "Authorization: Bearer $env:TOKEN", "https://x/"], command.Words);
        Assert.Contains("$env:TOKEN is filled in by a shell", Assert.Single(command.Notes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("curl.exe -H \"Authorization: Bearer $(Get-Content token.txt)\" https://x/")]
    [InlineData("curl.exe (Get-Url) -d x")]
    public void A_PowerShell_subexpression_is_refused(string commandLine)
    {
        Assert.Contains("runs another command", ShellWords.Split(commandLine, ShellDialect.PowerShell).Error, StringComparison.Ordinal);
    }

    [Fact]
    public void PowerShells_call_operator_and_pipes_are_read_as_PowerShell_reads_them()
    {
        var command = ShellWords.Split("& curl.exe https://x/ | ConvertFrom-Json", ShellDialect.PowerShell);

        Assert.Equal(["curl.exe", "https://x/"], command.Words);
        Assert.Contains("'| ConvertFrom-Json' after it isn't run", Assert.Single(command.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void A_Chrome_style_Command_Prompt_copy_reads_through_both_cmd_and_the_C_runtime()
    {
        // As Chrome's "Copy as cURL (cmd)" writes it: every argument in ^"…^", each quote inside
        // as \^", each character cmd.exe treats specially behind a caret, and a newline in the body
        // as a caret followed by an empty line.
        const string commandLine =
            "curl ^\"http://localhost:8080/api?a=1^&b=2^\" ^\n" +
            "  -H ^\"Content-Type: application/json^\" ^\n" +
            "  --data-raw ^\"^{^\\^\"name^\\^\":^\\^\"shiba 100^% ^& co^\\^\",^\\^\"path^\\^\":^\\^\"^%^HOME^%^\\^\"^}^\" ^\n" +
            "  --data-raw ^\"two^\n\nlines^\" ^\n" +
            "  --compressed";

        Assert.Equal(ShellDialect.Cmd, ShellWords.Detect(commandLine));
        var command = ShellWords.Split(commandLine, ShellDialect.Cmd);

        Assert.Null(command.Error);
        Assert.Equal(
            ["curl", "http://localhost:8080/api?a=1&b=2", "-H", "Content-Type: application/json", "--data-raw", """{"name":"shiba 100% & co","path":"%HOME%"}""", "--data-raw", "two\nlines", "--compressed"],
            command.Words);
        Assert.Empty(command.Notes);
    }

    [Theory]
    [InlineData("""curl "a\"b" c\d "e\\" "f""g" h""", new[] { "curl", "a\"b", "c\\d", "e\\", "f\"g", "h" })]
    [InlineData("""curl "" x""", new[] { "curl", "", "x" })]
    [InlineData("""curl -d "{\"a\":\"b c\"}" http://x/""", new[] { "curl", "-d", "{\"a\":\"b c\"}", "http://x/" })]
    public void Command_Prompt_splits_arguments_by_the_C_runtimes_rules(string commandLine, string[] expected)
    {
        Assert.Equal(expected, ShellWords.Split(commandLine, ShellDialect.Cmd).Words);
    }

    [Fact]
    public void In_Command_Prompt_an_unquoted_ampersand_ends_the_command_and_a_variable_is_said()
    {
        var command = ShellWords.Split("curl -H \"Authorization: Bearer %TOKEN%\" http://x/?a=1&b=2", ShellDialect.Cmd);

        Assert.Equal(["curl", "-H", "Authorization: Bearer %TOKEN%", "http://x/?a=1"], command.Words);
        Assert.Contains(command.Notes, n => n.Contains("%TOKEN% is filled in by a shell", StringComparison.Ordinal));
        Assert.Contains(command.Notes, n => n.Contains("'&b=2' after it isn't run", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("curl https://x/ \\\n  -H 'A: 1'", ShellDialect.Posix)]
    [InlineData("curl https://x/ -H 'A: 1'", ShellDialect.Posix)]
    [InlineData("curl.exe https://x/ `\n  -H 'A: 1'", ShellDialect.PowerShell)]
    [InlineData("curl.exe https://x/ `  \r\n  -H 'A: 1'", ShellDialect.PowerShell)]
    [InlineData("curl https://x/ ^\n  -H \"A: 1\"", ShellDialect.Cmd)]
    [InlineData("curl ^\"https://x/^\"", ShellDialect.Cmd)]
    public void The_shell_is_told_by_its_line_continuations(string commandLine, ShellDialect expected)
    {
        Assert.Equal(expected, ShellWords.Detect(commandLine));
    }

    internal static ShellDialect DialectOf(string shell) => shell switch
    {
        "bash" => ShellDialect.Posix,
        "pwsh-7.3" => ShellDialect.PowerShell,
        "cmd" => ShellDialect.Cmd,
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "No dialect reads this shell's fixtures."),
    };

    /// <summary>What bash itself makes of the command: the whole command, program and all, is handed to printf, one NUL-terminated word each.</summary>
    private static async Task<string[]> BashWordsAsync(string commandLine)
    {
        var startInfo = new ProcessStartInfo("bash") { RedirectStandardOutput = true, UseShellExecute = false };
        startInfo.Environment["LC_ALL"] = "C.UTF-8";
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("printf '%s\\0' " + commandLine);
        using var bash = Process.Start(startInfo)!;
        using var output = new MemoryStream();
        await bash.StandardOutput.BaseStream.CopyToAsync(output, TestContext.Current.CancellationToken);
        await bash.WaitForExitAsync(TestContext.Current.CancellationToken);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\0')[..^1];
    }
}
