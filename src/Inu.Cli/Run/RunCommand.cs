using Inu.Cli.History;
using Inu.Cli.Send;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.Http;

namespace Inu.Cli.Run;

/// <summary>
/// <c>inu run &lt;file&gt; [--env &lt;name&gt;]</c> (PLAN §4.3, decision 123): sends a request from a Bruno
/// collection with its variables filled in, prepared as INU's collection tab prepares it, then
/// prints, saves, and exits exactly as <c>inu send</c> does.
/// </summary>
internal static class RunCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken)
    {
        // --env and --env-var are inu run's own; the rest are inu send's output and transport options.
        string? environment = null;
        var overrides = new List<KeyValuePair<string, string>>();
        var rest = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var (name, inline) = arg.StartsWith("--env", StringComparison.Ordinal) && arg.IndexOf('=', StringComparison.Ordinal) is var eq and > 0
                ? (arg[..eq], arg[(eq + 1)..])
                : (arg, null);
            if (name is not ("--env" or "--env-var"))
            {
                rest.Add(arg);
                continue;
            }

            string value;
            if (inline is not null)
            {
                value = inline;
            }
            else if (i + 1 < args.Count)
            {
                value = args[++i];
            }
            else
            {
                Text.Error(host, name == "--env"
                    ? "--env needs the name of one of the collection's environments, such as --env local."
                    : "--env-var needs a name and a value, such as --env-var token=abc123.");
                return ExitCodes.UsageError;
            }

            if (name == "--env")
            {
                if (environment is not null)
                {
                    Text.Error(host, $"--env is given twice ('{environment}' and '{value}'). A request is sent with one environment.");
                    return ExitCodes.UsageError;
                }

                if (value.Length == 0)
                {
                    Text.Error(host, "--env needs the name of one of the collection's environments, such as --env local.");
                    return ExitCodes.UsageError;
                }

                environment = value;
                continue;
            }

            // Bruno's CLI: the name is everything before the first '=', and can't be empty. The value isn't echoed: it may be a secret.
            var equals = value.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                Text.Error(host, "--env-var takes name=value, such as --env-var token=abc123: the name, '=', then the value, as one argument.");
                return ExitCodes.UsageError;
            }

            overrides.Add(new(value[..equals], value[(equals + 1)..]));
        }

        if (!SendArguments.TryParse(rest, forRun: true, out var parsed, out var usageError))
        {
            Text.Error(host, usageError);
            return ExitCodes.UsageError;
        }

        if (parsed.Help)
        {
            Text.Write(host.Stdout, Help);
            return ExitCodes.Success;
        }

        if (RequestOption(parsed) is { } option)
        {
            Text.Error(host, $"{option} doesn't apply to inu run, which sends the request as its file has it. Change the request in its file (in INU or Bruno), or send it as you want it with inu send.");
            return ExitCodes.UsageError;
        }

        if (parsed.ProxyUser is { } proxyUser && !proxyUser.Contains(':', StringComparison.Ordinal))
        {
            Text.Error(host, SendArguments.ProxyUserWithoutPassword);
            return ExitCodes.UsageError;
        }

        CollectionRunResult prepared;
        string? storedWarning;
        try
        {
            // The same global variables and secrets' values the window fills in (decisions 126, 127).
            (var stored, storedWarning) = await CliHistory.ReadVariablesAsync(host, cancellationToken).ConfigureAwait(false);
            prepared = await CollectionRun.PrepareAsync(
                Path.GetFullPath(parsed.Url!, host.WorkingDirectory),
                environment,
                new VariableSources { Overrides = overrides, ProcessEnvironment = host.GetEnvironmentVariable, Stored = stored },
                host.FileSystem,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExitCodes.Cancelled;
        }

        if (prepared.Request is not { } request)
        {
            Text.Error(host, prepared.Error!);
            return ExitCodes.UsageError;
        }

        if (storedWarning is not null)
        {
            Text.Warning(host, storedWarning);
        }

        // Sending warns about everything filled in differently from Bruno, or not at all (PLAN §4.6).
        foreach (var note in request.Notes)
        {
            Text.Warning(host, note);
        }

        if (request.EmptySecrets.Count > 0)
        {
            Text.Warning(host, $"or give it for this run with --env-var {request.EmptySecrets[0]}=<value>.");
        }

        if (request.UndefinedVariables.Any(v => !v.StartsWith("process.env.", StringComparison.Ordinal)) && environment is null && prepared.Environments.Count > 0)
        {
            var names = prepared.Environments.Select(n => $"'{n}'").ToList();
            Text.Warning(host, $"the collection's environments are {(names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1])}: choose one with --env <name>.");
        }

        var proxy = ProxyEnvironment.Resolve(parsed.ProxyOverrides, host.GetEnvironmentVariable);
        if (proxy is null && parsed.ProxyUser is not null)
        {
            Text.Warning(host, "-U gives a proxy's credentials, but no proxy is set (with -x, or http_proxy, https_proxy, or ALL_PROXY), so they aren't used.");
        }

        var options = request.Options with
        {
            AllowInvalidCertificates = parsed.Insecure,
            TimeoutMs = parsed.MaxTimeGiven ? parsed.TimeoutMs : request.Options.TimeoutMs,
            Proxy = proxy,
        };

        if (request.OAuth2 is { } oauth)
        {
            var (ready, exitCode) = await WithTokenAsync(parsed, host, request, oauth, options, cancellationToken).ConfigureAwait(false);
            if (ready is null)
            {
                return exitCode;
            }

            request = ready;
        }

        return await SendCommand.SendBuiltAsync(
            parsed, host, request.ToRequestSpec(), options, cancellationToken, new ResultSecrets(request.SecretHeaders, request.SecretQueryParameters)).ConfigureAwait(false);
    }

    /// <summary>
    /// The request with its OAuth 2.0 token (decision 133): kept in INU's database, refreshed, or
    /// asked for now through the request's own proxy, <c>-k</c>, and timeout. <c>-v</c> shows what
    /// was sent to the token endpoint, as it shows the request; nothing prints the token's answer.
    /// A token that can't be had stops the request: exit 2, as when the request can't be sent.
    /// </summary>
    private static async Task<(PreparedRequest? Ready, int ExitCode)> WithTokenAsync(
        SendArguments parsed, CliHost host, PreparedRequest request, OAuth2ClientCredentials oauth, SendOptions options, CancellationToken cancellationToken)
    {
        var engine = new RequestEngine(host.Resolver, host.Time);
        using var token = await OAuth2Tokens.GetAsync(oauth, engine, options, CliHistory.TokenCache(host), host.Time, cancellationToken).ConfigureAwait(false);
        if (token.Cancelled)
        {
            return (null, ExitCodes.Cancelled);
        }

        if (parsed.Verbose)
        {
            Text.Write(host.Stderr, TokenTrace(oauth, token));
        }

        foreach (var warning in token.Warnings)
        {
            Text.Warning(host, warning);
        }

        if (token.Error is { } error)
        {
            Text.Error(host, error);
            return (null, ExitCodes.TransportFailure);
        }

        return (request.WithOAuth2Token(token.Token), ExitCodes.Success);
    }

    private static string TokenTrace(OAuth2ClientCredentials oauth, OAuth2TokenResult token)
    {
        var text = new System.Text.StringBuilder();
        if (token.Source is OAuth2TokenSource.Kept or OAuth2TokenSource.KeptExpired)
        {
            text.Append("* OAuth 2.0: using the token INU keeps for ").Append(oauth.TokenUrl).Append('\n');
        }

        foreach (var exchange in token.Exchanges)
        {
            text.Append("* OAuth 2.0: ").Append(exchange.What).Append(" at ").Append((exchange.Result.Exchanges.Count > 0 ? exchange.Result.Exchanges[0].Request.Url : oauth.TokenUrl)).Append('\n');
            text.Append(Trace.Verbose(exchange.Result));
        }

        return text.ToString();
    }

    /// <summary>The first of <c>inu send</c>'s options that would change the request itself, which a file holds for <c>inu run</c>.</summary>
    private static string? RequestOption(SendArguments parsed) =>
        parsed.Method is not null ? "-X/--request"
        : parsed.Headers.Count > 0 ? "-H/--header"
        : parsed.Data.Count > 0 ? parsed.Data[0].Option
        : parsed.User is not null ? "-u/--user"
        : parsed.Bearer is not null ? parsed.BearerSpelling
        : parsed.FollowRedirects ? "-L/--location (the request's followRedirects setting decides)"
        : parsed.Compressed ? "--compressed"
        : null;

    public const string Help =
        """
        Usage: inu run <file> [--env <name>] [--env-var <name=value>]... [options]

        Sends one request from a Bruno collection, a .yml or .bru file, as INU's
        collection tab sends it, with its {{variables}} filled in as Bruno fills them:
        the request's own, then its folders', then the environment's, then the
        collection's, then INU's global variables. {{process.env.NAME}} comes from
        the collection's .env file, then the environment inu runs in. Prints the
        response body to stdout, saves the request to history as sent, and exits as
        'inu send' does.

        An environment's secrets, whose values Bruno keeps outside the file, take the
        values typed for them under Variables in INU's window, as do INU's global
        variables, which are set there too.

        Anything sent differently from Bruno is said on stderr: a variable nothing
        sets (sent as written), variables that refer to each other in a loop, auth
        and scripts INU doesn't apply yet, and a secret with no value (sent empty).
        Basic, Bearer, and API key auth are sent as Bruno sends them, the request's
        own or inherited from its folders and the collection; --json-result leaves
        out their values, an API key's in a header or the URL's query included.

        OAuth 2.0's client credentials grant gets its token from the auth's token
        URL first, through the same proxy and -k, and keeps it in INU's database
        (shared with INU's window) until it expires; a refresh token is used when
        the auth says to. -v shows what was sent to the token endpoint. A token
        endpoint that gives no token stops the request, with what it answered.
        INU_NO_HISTORY=1 keeps no token, so each run asks for one.

        Variables:
              --env <name>             The collection's environment, from its environments/
                                       folder. Without it, no environment is used; the
                                       one chosen in INU's window isn't.
              --env-var <name=value>   Set a variable for this run, over the environment's
                                       and the value kept in INU. Repeat it for more.

        Options, as for 'inu send':
          -i, --include                Print each status line and the response headers to stderr.
          -v, --verbose                Print the request as sent, the response headers, and
                                       timing to stderr. This shows Authorization values.
          -o, --output <file>          Write the body to a file instead of stdout.
          -f, --fail                   On a 4xx or 5xx, write no body and exit 3.
              --raw                    Print JSON exactly as received on a terminal too.
              --force                  Print a binary body to a terminal anyway.
              --json-result            Print one JSON object describing the exchange instead
                                       of the body.
              --no-save                Don't save this request to history.
          -k, --insecure               Accept an invalid TLS certificate.
          -m, --max-time <seconds>     Give up after this long, instead of the request's timeout.
          -x, --proxy, --noproxy, -U   The proxy, as for 'inu send'; without -x, the same
                                       variables curl reads.
          -h, --help                   Print this help.

        The request itself is the file's: -X, -H, -d, -u, --bearer, -L, and
        --compressed are refused. Change the file in INU or Bruno, or use 'inu send'.

        Exit codes: 0 success, 1 usage error (including a file or environment that
        can't be read), 2 transport failure (or no OAuth 2.0 token to be had), 3 HTTP
        4xx or 5xx with -f, 130 cancelled.

        """;
}
