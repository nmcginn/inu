using System.Globalization;
using Inu.Cli.History;
using Inu.Core.Auth;
using Inu.Core.Curl;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.Cli.Send;

/// <summary>
/// <c>inu send</c>: parse curl-style arguments, send through Core's engine, and print under
/// PLAN §4.3's rules. stdout carries only the body (or <c>--json-result</c>'s object); what
/// inu says about the exchange (-i, -v, warnings, errors) goes to stderr.
/// </summary>
internal static class SendCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken)
    {
        if (!SendArguments.TryParse(args, out var parsed, out var usageError))
        {
            Text.Error(host, usageError);
            return ExitCodes.UsageError;
        }

        if (parsed.Help)
        {
            Text.Write(host.Stdout, Help);
            return ExitCodes.Success;
        }

        // The profile is found before anything else is read, so a name typed wrong costs nothing (decision 132).
        OAuth2Profile? profile = null;
        if (parsed.OAuth2Profile is { } profileName)
        {
            IReadOnlyList<OAuth2Profile> profiles;
            string? readError;
            try
            {
                (profiles, readError) = await CliHistory.ReadOAuth2ProfilesAsync(host, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return ExitCodes.Cancelled;
            }

            if (readError is not null)
            {
                Text.Error(host, $"{readError} So the OAuth 2.0 profile '{profileName}' can't be used, and the request wasn't sent.");
                return ExitCodes.UsageError;
            }

            profile = OAuth2Profiles.Find(profiles, profileName);
            if (profile is null)
            {
                Text.Error(host, OAuth2Profiles.Unknown(profiles, profileName));
                return ExitCodes.UsageError;
            }
        }

        var outcome = await StdinRequest.BuildAsync(parsed, host, cancellationToken).ConfigureAwait(false);
        if (outcome.Cancelled)
        {
            return ExitCodes.Cancelled;
        }

        if (outcome.Built is not { } built)
        {
            Text.Error(host, outcome.Error!);
            return ExitCodes.UsageError;
        }

        foreach (var note in built.Notes)
        {
            Text.Warning(host, note);
        }

        var request = built.Request;
        if (profile is not null)
        {
            var token = await OAuth2Step.GetTokenAsync(
                parsed, host, profile.ToClientCredentials(), built.Options, $"The profile '{profile.Name}' is under Settings → OAuth 2.0 profiles in INU's window.", cancellationToken).ConfigureAwait(false);
            if (!token.Ready)
            {
                return token.ExitCode;
            }

            request = built.WithBearerToken(token.Token!);
        }

        return await SendBuiltAsync(parsed, host, request, built.Options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a request that is ready to go, prints under PLAN §4.3's rules as <paramref name="parsed"/>'s
    /// output options say, and saves it to history: what <c>inu send</c> and <c>inu run</c> share, so
    /// both print, save, and exit the same way.
    /// </summary>
    /// <param name="secrets">What <c>--json-result</c> leaves out beyond the usual headers: an auth's API key (decision 131).</param>
    public static async Task<int> SendBuiltAsync(
        SendArguments parsed, CliHost host, RequestSpec request, SendOptions options, CancellationToken cancellationToken, ResultSecrets? secrets = null)
    {
        // A body over 8 MB goes to a temporary file, not memory (decision 69). Any file a power cut
        // left behind goes first; with nothing there, that is one check that the folder is missing.
        var spill = SpillSettings.ForTempDirectory(host.TempDirectory, host.FileSystem);
        spill.RemoveLeftovers();
        var engine = new RequestEngine(host.Resolver, host.Time, spill);
        var startedAt = host.Time.GetUtcNow();

        // Disposed last, after printing and saving: that removes any temporary file the body is in.
        using var result = await engine.SendAsync(request, options, cancellationToken).ConfigureAwait(false);

        var save = !parsed.NoSave && !CliHistory.DisabledByEnvironment(host);
        var record = new HistoryRecord
        {
            Request = request,
            Options = options,
            Result = result,
            StartedAt = startedAt,
            Source = HistorySource.Cli,
        };

        // Saving never delays the body (PLAN §4.9): it happens after printing. The exception is
        // --json-result, whose object carries the new entry's id, so there it comes first (decision 52).
        SaveOutcome? saved = null;
        if (save && parsed.JsonResult)
        {
            saved = await SaveAsync(host, record).ConfigureAwait(false);
        }

        int exitCode;
        try
        {
            exitCode = Report(parsed, host, result, saved?.Result.Id, secrets ?? ResultSecrets.None);
        }
        catch (IOException e)
        {
            // stdout or stderr couldn't be written, such as a redirect to a full disk; curl reports
            // this too (its exit 23). A reader that closes early (`| head`) isn't this: .NET's Unix
            // console stream treats EPIPE as success, so inu ends quietly with 0, as it should.
            TryWriteError(host, $"couldn't write the output ({e.Message}).");
            exitCode = ExitCodes.UsageError;
        }

        if (save && !parsed.JsonResult)
        {
            saved = await SaveAsync(host, record).ConfigureAwait(false);
        }

        // After Ctrl+C, inu prints nothing more, but the cancelled send is still recorded (PLAN §4.2).
        if (saved is not null && result.Outcome != SendOutcome.Cancelled)
        {
            ReportSave(parsed, host, saved);
        }

        return exitCode;
    }

    /// <summary>
    /// Not cancellable: by the time it runs the request has happened, and a cancelled send is
    /// recorded too. A second Ctrl+C still ends the process at once.
    /// </summary>
    private static async Task<SaveOutcome> SaveAsync(CliHost host, HistoryRecord record)
    {
        var (store, settingsWarning) = await CliHistory.OpenForSaveAsync(host, record).ConfigureAwait(false);
        return store is null
            ? new SaveOutcome(new HistorySaveResult(null, CliHistory.NoDirectory), null)
            : new SaveOutcome(await store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false), settingsWarning);
    }

    /// <summary>How saving went, and a warning about the settings file when it couldn't be read for this send.</summary>
    private sealed record SaveOutcome(HistorySaveResult Result, string? SettingsWarning);

    /// <summary>
    /// A failed save is a warning, never a failed request (PLAN §4.4), and is all that is said then.
    /// A saved one may carry one warning about the settings file (decision 97). With -v, where it went (decision 47).
    /// </summary>
    private static void ReportSave(SendArguments args, CliHost host, SaveOutcome saved)
    {
        try
        {
            if (saved.Result.Error is { } error)
            {
                Text.Warning(host, $"this request wasn't saved to history: {error} The response is unaffected; --no-save or INU_NO_HISTORY=1 skips saving.");
                return;
            }

            if (saved.SettingsWarning is { } warning)
            {
                Text.Warning(host, warning);
            }

            if (args.Verbose)
            {
                Text.Write(host.Stderr, $"* Saved to history as {saved.Result.Id}\n");
            }
        }
        catch (IOException)
        {
            // stderr is gone; the exit code already says how the request went.
        }
    }

    private static int Report(SendArguments args, CliHost host, SendResult result, string? historyId, ResultSecrets secrets)
    {
        if (result.Outcome == SendOutcome.Cancelled)
        {
            // Ctrl+C: the user knows. Print nothing more and exit the way a shell expects.
            return ExitCodes.Cancelled;
        }

        if (args.Verbose)
        {
            Text.Write(host.Stderr, Trace.Verbose(result));
        }
        else if (args.Include)
        {
            Text.Write(host.Stderr, Trace.Include(result));
        }

        // Without -i or -v, a success prints nothing to stderr, as with curl (decision 40).

        if (result.Response is { DecodingNote: { } decodingNote })
        {
            Text.Warning(host, decodingNote);
        }

        // A 407 to an http:// request through a proxy is the proxy's answer, not the server's, and
        // the body on stdout would otherwise pass for the server's (decision 56).
        if (result.Succeeded && result.Exchanges[^1] is { Proxy: { } proxy, Response: { StatusCode: 407 } answer } last)
        {
            var given = ProxyAnswers.CarriesCredentials(last.Request.Headers);
            Text.Warning(
                host,
                ProxyAnswers.NotPassedOn(proxy.Authority, proxy.SettingName, answer.HttpVersion, answer.StatusCode, answer.ReasonPhrase, given)
                + (given ? " Check them; " : " ") + ProxyCredentialsHint);
        }

        if (args.JsonResult)
        {
            // One line for a pipe (a log or jq); indented for a person at a terminal, unless --raw.
            var json = ResultJson.Write(result, historyId, secrets);
            if (host.StdoutIsTerminal && !args.Raw && JsonPrettyPrinter.TryFormat(json, UseColor(host), out var pretty))
            {
                host.Stdout.Write(pretty.WrittenSpan);
            }
            else
            {
                host.Stdout.Write(json);
            }

            host.Stdout.Flush();
        }

        if (!result.Succeeded)
        {
            Text.Error(host, Explain(result));
            // A body that couldn't be written to its temporary file is a local write failure, like an
            // unwritable -o, not a transport one (decision 70).
            return result.Outcome is SendOutcome.InvalidRequest or SendOutcome.TempFileFailed ? ExitCodes.UsageError : ExitCodes.TransportFailure;
        }

        var response = result.Response!;
        if (args.Fail && HttpStatus.IsError(response.StatusCode))
        {
            // curl's -f prints no body for an error status, so neither does inu.
            // A proxy's 407 is the proxy's answer; the warning above already named it.
            var who = result.Exchanges[^1].Proxy is { } via && response.StatusCode == 407 ? $"the proxy {via.Authority}" : "the server";
            Text.Error(host, $"{who} answered {Trace.StatusLine(response)}, and -f treats a 4xx or 5xx as a failure. The body wasn't written.");
            return ExitCodes.HttpError;
        }

        if (args.OutputPath is { } path && path != "-")
        {
            return WriteToFile(host, path, response);
        }

        if (args.JsonResult)
        {
            return ExitCodes.Success;
        }

        // `-o -` is curl's way of saying "stdout, even if it's a terminal", the same as --force.
        var force = args.Force || args.OutputPath == "-";
        return WriteToStdout(host, response, raw: args.Raw, force: force);
    }

    private static int WriteToStdout(CliHost host, ReceivedResponse response, bool raw, bool force)
    {
        // A body over 8 MB is in a temporary file, and every path here reads it a part at a time (decision 69).
        var body = response.Body;
        if (!host.StdoutIsTerminal)
        {
            // A pipe or a file gets the body byte for byte, whatever it is (PLAN §4.3).
            body.CopyTo(host.Stdout);
            host.Stdout.Flush();
            return ExitCodes.Success;
        }

        if (MediaTypes.IsBinary(body, CancellationToken.None) && !force)
        {
            var size = body.Length.ToString("N0", CultureInfo.InvariantCulture);
            var type = response.HeaderValues("Content-Type").FirstOrDefault();
            var described = type is null ? $"{size} bytes" : $"{size} bytes, {type}";
            var advice = response.Decoding == ContentDecoding.Skipped
                ? $"It is {string.Join(", ", response.HeaderValues("Content-Encoding"))}-encoded: add --compressed to decode it, -o <file> to save it, or --force to print it anyway."
                : "Use -o <file> to save it, or --force to print it anyway.";
            Text.Error(host, $"the response body is binary ({described}) and stdout is a terminal, where it would print as garbage. {advice}");
            return ExitCodes.UsageError;
        }

        if (raw || !MediaTypes.IsJson(response.HeaderValues("Content-Type").FirstOrDefault())
            || !JsonPrettyPrinter.TryWrite(body, UseColor(host), host.Stdout))
        {
            body.CopyTo(host.Stdout);
        }

        host.Stdout.Flush();
        return ExitCodes.Success;
    }

    private static int WriteToFile(CliHost host, string path, ReceivedResponse response)
    {
        var fullPath = Path.GetFullPath(path, host.WorkingDirectory);
        try
        {
            using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
            response.Body.CopyTo(file);
            return ExitCodes.Success;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Text.Error(host, $"couldn't write the body to '{path}' ({e.Message}). Check the directory exists and you can write to it.");
            return ExitCodes.UsageError;
        }
    }

    /// <summary>https://no-color.org: any non-empty NO_COLOR turns colour off; so does TERM=dumb.</summary>
    private static bool UseColor(CliHost host) =>
        host.StdoutSupportsColor
        && string.IsNullOrEmpty(host.GetEnvironmentVariable("NO_COLOR"))
        && host.GetEnvironmentVariable("TERM") != "dumb";

    /// <summary>The engine's message, plus the CLI's spelling of the fix where the engine can't know it.</summary>
    private static string Explain(SendResult result)
    {
        var message = result.ErrorMessage ?? $"the request failed ({result.Outcome}).";
        return result.Outcome switch
        {
            SendOutcome.TimedOut => message + " (-m sets the limit in seconds.)",
            SendOutcome.TunnelFailed when result.Exchanges[^1].Tunnel?.Response?.StatusCode == 407 => message + " " + ProxyCredentialsHint,
            _ => message,
        };
    }

    private const string ProxyCredentialsHint =
        "-U user:password sets the proxy's credentials, or put them in its address: http://user:password@host:port.";

    private static void TryWriteError(CliHost host, string message)
    {
        try
        {
            Text.Error(host, message);
        }
        catch (IOException)
        {
            // stderr is gone too; the exit code is all that's left.
        }
    }

    public static readonly string Help =
        $"""
        Usage: inu send [options] <url>

        Sends one HTTP request the way curl would and prints the response body to stdout,
        exactly as it arrived. Like curl, it prints nothing else unless asked (-i, -v) or
        something goes wrong.

        Request:
          -X, --request <method>       Method. GET by default, or POST when there is a body.
                                       Like curl, it is used for every redirect hop too.
          -H, --header <header>        Add a header, sent exactly as typed: 'Name: value'.
                                       'Name:' removes a default header, 'Name;' sends one
                                       with an empty value, and @file reads one header per
                                       line from a file.
          -d, --data <data>            Body. @file reads a file without its line breaks.
                                       Sets Content-Type: {RequestBuilder.FormContentType}
                                       unless -H gives one. Repeats are joined with '&'.
              --data-raw <data>        Body, with no @file handling.
              --data-binary <data>     Body. @file reads a file exactly; @- reads stdin.
          -u, --user <user:password>   Basic auth.
              --bearer <token>         Bearer auth: Authorization: Bearer <token>. curl's
                                       --oauth2-bearer is the same option.
              --oauth2-profile <name>  OAuth 2.0 client credentials: get a token with the
                                       profile of this name, under Settings in INU's window,
                                       and send Authorization: Bearer <token>. The token is
                                       kept in INU's database, shared with the window, until
                                       it expires; the token request goes through the same
                                       proxy, -k, and -m, and -v shows it.
              --compressed             Ask for {RequestBuilder.AcceptEncoding}, and decode the body.
          -L, --location               Follow redirects, up to 50.
          -k, --insecure               Accept an invalid TLS certificate.
          -m, --max-time <seconds>     Give up after this long.

        Proxy:
          -x, --proxy <[http://][user:password@]host[:port]>
                                       Send through this HTTP proxy (port 1080 if none is
                                       given, as in curl). https:// URLs go through a CONNECT
                                       tunnel. Overrides the environment; -x "" uses none.
              --noproxy <hosts>        Hosts to reach directly, comma-separated: a name also
                                       covers its subdomains, an IP may have a /prefix, and
                                       * means all. Replaces no_proxy.
          -U, --proxy-user <user:password>
                                       The proxy's credentials (Basic auth).
        Without -x, inu reads the variables curl reads: http_proxy (lowercase only),
        https_proxy or HTTPS_PROXY, ALL_PROXY or all_proxy, and no_proxy or NO_PROXY.
        SOCKS and https:// proxies aren't supported yet.

        Output:
          -i, --include                Print each status line and the response headers to stderr.
          -v, --verbose                Print the request as sent, the response headers, and
                                       timing to stderr. This shows Authorization values.
          -o, --output <file>          Write the body to a file instead of stdout.
          -f, --fail                   On a 4xx or 5xx, write no body and exit 3.
              --raw                    Print JSON exactly as received on a terminal too.
              --force                  Print a binary body to a terminal anyway.
              --json-result            Print one JSON object describing the request, the
                                       response's status and headers, and timing, instead of
                                       the body.
              --no-save                Don't save this request to history. INU_NO_HISTORY=1
                                       does the same for every request.
          -h, --help                   Print this help.

        Like curl, inu sends Host, User-Agent: {RequestDefaults.UserAgent}, and Accept: */*
        unless -H replaces or removes them; -v shows every header sent. Any curl option not
        listed here is refused by name.

        Each request is saved to history, which 'inu history' lists, exactly as sent,
        Authorization included. History stays on this machine; --json-result still leaves
        out Authorization, Cookie, and Proxy-Authorization values. Bodies over 8 MB keep
        their first 8 MB unless INU's setting 'Keep history bodies over 8 MB whole' is on;
        INU_HISTORY_FULL_BODIES=1 or =0 decides instead for one run.

        A response body over 8 MB is held in a temporary file in the inu folder under
        TMPDIR (TEMP on Windows) while inu runs, not in memory, and removed when it ends.

        Exit codes: 0 success, 1 usage error (an unknown --oauth2-profile included),
        2 transport failure (DNS, connect, TLS, timeout, or no OAuth 2.0 token to be
        had), 3 HTTP 4xx or 5xx with -f, 130 cancelled with Ctrl+C.

        """;
}
