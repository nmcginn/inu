using Inu.Core.Storage;

namespace Inu.Core.Curl;

/// <summary>A pasted curl command read: the request <c>inu send</c> would build from it, or why there isn't one.</summary>
/// <param name="Built">The request, with its options; <c>null</c> with <paramref name="Error"/>, or when cancelled.</param>
/// <param name="Notes">
/// Everything about the command that a tab doesn't do as a terminal would, one sentence each:
/// an option it doesn't apply, a shell variable kept as written, a pipe left out, and the CLI's own
/// warnings. Never silent (decision 8).
/// </param>
/// <param name="Dialect">The shell whose quoting it was read with.</param>
public sealed record PastedCurl(BuiltRequest? Built, string? Error, IReadOnlyList<string> Notes, ShellDialect Dialect, bool Cancelled = false);

/// <summary>
/// A curl command pasted into INU's window, read into the request <c>inu send</c> would send for
/// the same arguments (decisions 41, 138): split as its shell would split it, parsed by the same
/// curl-subset parser, refused by name for the same options, and built by the same builder. What
/// only the terminal does (where the body goes, the exit code, the proxy) is said in the notes.
/// </summary>
public static class CurlPaste
{
    /// <summary>
    /// Reads <paramref name="text"/> as <paramref name="dialect"/> would, or as
    /// <see cref="ShellWords.Detect"/> guesses when it's <c>null</c>. Only a full path is read for
    /// <c>@file</c>, through <paramref name="files"/>; <c>@-</c> is refused, since a paste has no stdin.
    /// </summary>
    public static async Task<PastedCurl> ReadAsync(string text, ShellDialect? dialect, IFileSystem files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(files);
        var chosen = dialect ?? ShellWords.Detect(text);
        if (text.Trim().Length == 0)
        {
            return Refused("Paste a curl command, such as curl https://api.example.com/health, to open it in a tab.");
        }

        var command = ShellWords.Split(text, chosen);
        if (command.Error is { } splitError)
        {
            return Refused(splitError);
        }

        var words = command.Words.ToList();
        // A prompt copied with the command, as documentation often shows it.
        if (words.Count > 0 && words[0] is "$" or "%" or "PS>")
        {
            words.RemoveAt(0);
        }

        var arguments = ArgumentsAfterProgram(words);
        if (arguments is null)
        {
            var first = words.Count == 0 ? "nothing" : $"'{(words[0].Length > 40 ? words[0][..39] + "…" : words[0])}'";
            return Refused($"This starts with {first}, not curl. Paste a curl command, such as curl https://api.example.com/health.");
        }

        if (!SendArguments.TryParse(arguments, ArgumentsFor.Paste, out var parsed, out var parseError))
        {
            return Refused(parseError);
        }

        if (parsed.Help)
        {
            return Refused("--help asks curl for its help rather than sending a request. Take it out to open the request.");
        }

        if (parsed.OAuth2Profile is not null)
        {
            // A tab has no place to keep a profile's token or get a new one when it expires.
            return Refused("--oauth2-profile is inu send's, and a tab can't use a profile yet. Send it with inu send, or take it out and add -H 'Authorization: Bearer <token>' with a token you have.");
        }

        var inputs = new CurlInputs { Files = files, WorkingDirectory = null, Stdin = null };
        var outcome = await RequestBuilder.BuildAsync(parsed, inputs, cancellationToken).ConfigureAwait(false);
        if (outcome.Cancelled)
        {
            return new PastedCurl(null, null, [], chosen, Cancelled: true);
        }

        if (outcome.Built is not { } built)
        {
            return Refused(Sentence(outcome.Error!));
        }

        var notes = new List<string>();
        if (dialect is null && chosen != ShellDialect.Posix)
        {
            notes.Add(chosen == ShellDialect.PowerShell
                ? "Read with PowerShell's quoting, since its lines end in a backtick."
                : "Read with Command Prompt's quoting, since it uses ^ as Command Prompt does.");
        }

        notes.AddRange(command.Notes);
        notes.AddRange(NotApplied(parsed));
        notes.AddRange(built.Notes.Select(Sentence));
        return new PastedCurl(built, null, notes, chosen);

        PastedCurl Refused(string error) => new(null, error, [], chosen);
    }

    /// <summary>
    /// Whether <paramref name="text"/> starts as a curl command would (<c>curl</c>, <c>curl.exe</c>,
    /// or <c>inu send</c>, perhaps after a <c>$</c> prompt): cheap, for offering what's on the
    /// clipboard without reading all of it.
    /// </summary>
    public static bool LooksLikeCurl(string? text)
    {
        if (text is null)
        {
            return false;
        }

        var start = text.AsSpan().TrimStart();
        if (start.StartsWith("$ ", StringComparison.Ordinal))
        {
            start = start[2..].TrimStart();
        }

        foreach (var program in (ReadOnlySpan<string>)["curl", "curl.exe", "inu send"])
        {
            if (start.StartsWith(program, StringComparison.OrdinalIgnoreCase)
                && (start.Length == program.Length || char.IsWhiteSpace(start[program.Length])))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The arguments after <c>curl</c> (<c>curl.exe</c>, or a path to either), or after
    /// <c>inu send</c>; <c>null</c> when the command is neither.
    /// </summary>
    private static List<string>? ArgumentsAfterProgram(List<string> words)
    {
        if (words.Count == 0)
        {
            return null;
        }

        var program = ProgramName(words[0]);
        if (program is "curl" or "curl.exe")
        {
            return words[1..];
        }

        if (program is "inu" or "inu.exe" && words.Count > 1 && words[1] == "send")
        {
            return words[2..];
        }

        return null;
    }

    private static string ProgramName(string word)
    {
        var slash = Math.Max(word.LastIndexOf('/'), word.LastIndexOf('\\'));
        return word[(slash + 1)..].ToLowerInvariant();
    }

    /// <summary>
    /// The options that change only what the terminal does with the response, or that a tab does
    /// its own way: each said, so none is dropped without a word. <c>-i</c> and <c>-v</c> aren't,
    /// since a tab always shows the headers and timing they ask for.
    /// </summary>
    private static IEnumerable<string> NotApplied(SendArguments parsed)
    {
        var proxy = new[]
        {
            parsed.Proxy is not null ? parsed.ProxySpelling ?? "-x" : null,
            parsed.NoProxy is not null ? "--noproxy" : null,
            parsed.ProxyUser is not null ? "-U" : null,
        }.OfType<string>().ToList();
        if (proxy.Count > 0)
        {
            yield return $"{string.Join(", ", proxy)} {(proxy.Count == 1 ? "isn't" : "aren't")} used: a tab sends through the proxy chosen under Settings, as every tab does.";
        }

        if (parsed.OutputPath is not null)
        {
            yield return "-o isn't used: the response is shown here, and Save to file above its body writes it to a file.";
        }

        if (parsed.Fail)
        {
            yield return "-f only changes inu send's exit code; a tab shows a 4xx or 5xx response as it came back.";
        }

        if (parsed.Raw)
        {
            yield return "--raw isn't used: choose Raw above the response to see its body as it came.";
        }

        if (parsed.JsonResult)
        {
            yield return "--json-result isn't used: the tab shows the status, headers, and timing itself.";
        }

        if (parsed.Force)
        {
            yield return "--force isn't needed: a tab shows a binary body as a hex dump.";
        }

        if (parsed.NoSave)
        {
            yield return "--no-save isn't used: INU's window saves every request it sends to history.";
        }
    }

    /// <summary>The CLI's messages follow "inu: warning: ", in lower case; in a tab each is a sentence of its own.</summary>
    private static string Sentence(string message) =>
        message.Length == 0 ? message : char.ToUpperInvariant(message[0]) + message[1..];
}
