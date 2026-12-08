using System.Globalization;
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

        var outcome = await RequestBuilder.BuildAsync(parsed, host, cancellationToken).ConfigureAwait(false);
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

        // --no-save is accepted now so scripts can use it today; history arrives in M3 and nothing is saved before then.
        var engine = new RequestEngine(host.Resolver, host.Time);
        var result = await engine.SendAsync(built.Request, built.Options, cancellationToken).ConfigureAwait(false);

        try
        {
            return Report(parsed, host, result);
        }
        catch (IOException e)
        {
            // stdout or stderr couldn't be written, such as a redirect to a full disk; curl reports
            // this too (its exit 23). A reader that closes early (`| head`) isn't this: .NET's Unix
            // console stream treats EPIPE as success, so inu ends quietly with 0, as it should.
            TryWriteError(host, $"couldn't write the output ({e.Message}).");
            return ExitCodes.UsageError;
        }
    }

    private static int Report(SendArguments args, CliHost host, SendResult result)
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

        if (args.JsonResult)
        {
            // One line for a pipe (a log or jq); indented for a person at a terminal, unless --raw.
            var json = ResultJson.Write(result);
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
            return result.Outcome == SendOutcome.InvalidRequest ? ExitCodes.UsageError : ExitCodes.TransportFailure;
        }

        var response = result.Response!;
        if (args.Fail && response.StatusCode >= 400)
        {
            // curl's -f prints no body for an error status, so neither does inu.
            Text.Error(host, $"the server answered {Trace.StatusLine(response)}, and -f treats a 4xx or 5xx as a failure. The body wasn't written.");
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
        var body = response.Body.Span;
        if (!host.StdoutIsTerminal)
        {
            // A pipe or a file gets the body byte for byte, whatever it is (PLAN §4.3).
            host.Stdout.Write(body);
            host.Stdout.Flush();
            return ExitCodes.Success;
        }

        if (MediaTypes.IsBinary(body) && !force)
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

        if (!raw && MediaTypes.IsJson(response.HeaderValues("Content-Type").FirstOrDefault())
            && JsonPrettyPrinter.TryFormat(body, UseColor(host), out var pretty))
        {
            host.Stdout.Write(pretty.WrittenSpan);
        }
        else
        {
            host.Stdout.Write(body);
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
            file.Write(response.Body.Span);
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
            _ => message,
        };
    }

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
              --compressed             Ask for {RequestBuilder.AcceptEncoding}, and decode the body.
          -L, --location               Follow redirects, up to 50.
          -k, --insecure               Accept an invalid TLS certificate.
          -m, --max-time <seconds>     Give up after this long.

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
              --no-save                Don't save to history. (Nothing is saved yet.)
          -h, --help                   Print this help.

        Like curl, inu sends Host, User-Agent: {RequestDefaults.UserAgent}, and Accept: */*
        unless -H replaces or removes them; -v shows every header sent. Any curl option not
        listed here is refused by name.

        Exit codes: 0 success, 1 usage error, 2 transport failure (DNS, connect, TLS,
        timeout), 3 HTTP 4xx or 5xx with -f, 130 cancelled with Ctrl+C.

        """;
}
