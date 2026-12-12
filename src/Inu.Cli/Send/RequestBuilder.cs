using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Inu.Core.Http;

namespace Inu.Cli.Send;

/// <summary>The request <c>inu send</c> will make, and anything worth telling the user before it goes.</summary>
/// <param name="TokenHeaderIndex">
/// Where <c>--oauth2-profile</c>'s <c>Authorization</c> header is in <see cref="RequestSpec.Headers"/>,
/// waiting for its token; <c>null</c> without one.
/// </param>
internal sealed record BuiltRequest(RequestSpec Request, SendOptions Options, IReadOnlyList<string> Notes, int? TokenHeaderIndex = null)
{
    /// <summary>
    /// The request with <c>Authorization: Bearer &lt;token&gt;</c> where <c>--oauth2-profile</c> put
    /// its header: after Host, where curl puts <c>-u</c>'s and <c>--oauth2-bearer</c>'s.
    /// </summary>
    public RequestSpec WithBearerToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var at = TokenHeaderIndex ?? throw new InvalidOperationException("The request has no place for a token.");
        var headers = Request.Headers.ToList();
        headers[at] = new HttpHeader("Authorization", "Bearer " + token);
        return Request with { Headers = headers };
    }
}

/// <summary>A built request, or why there isn't one: a usage error, or Ctrl+C while reading stdin.</summary>
internal sealed record BuildOutcome(BuiltRequest? Built, string? Error, bool Cancelled)
{
    public static BuildOutcome Failed(string error) => new(null, error, Cancelled: false);
}

/// <summary>
/// Turns parsed arguments into exactly the request curl would send for them (decision 33): curl's
/// default headers in curl's order, <c>-H</c>'s rules for replacing, removing, and emptying a
/// header, and <c>-d</c>'s rules for bodies. Every header the request will carry is in the
/// <see cref="RequestSpec"/>; the engine adds nothing (decision 27), and <c>-v</c> shows them all.
/// </summary>
internal static class RequestBuilder
{
    /// <summary>The codings the engine decodes, in curl's order, for <c>--compressed</c>.</summary>
    public const string AcceptEncoding = "deflate, gzip, br";

    public const string FormContentType = "application/x-www-form-urlencoded";

    public static async Task<BuildOutcome> BuildAsync(SendArguments args, CliHost host, CancellationToken cancellationToken)
    {
        // `@-` waits on stdin, possibly a terminal the user hasn't typed into, and a console read
        // blocks its thread whatever API is used (the console stream's ReadAsync completes
        // synchronously). So the read gets a background thread of its own, rather than holding a
        // pool thread for as long as the user takes to type, and inu waits on it under the token:
        // Ctrl+C ends inu at once, abandoning the read.
        var usesStdin = args.Headers.Contains("@-") || args.Data.Any(d => d.Kind != DataKind.Raw && d.Value == "@-");
        var stdin = ReadOnlyMemory<byte>.Empty;
        if (usesStdin)
        {
            try
            {
                stdin = await ReadToEndOnOwnThread(host.Stdin).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new BuildOutcome(null, null, Cancelled: true);
            }
            catch (IOException e)
            {
                return BuildOutcome.Failed($"couldn't read the body from stdin for @- ({e.Message}).");
            }
        }

        return TryBuild(args, new Inputs(host.WorkingDirectory, stdin, host.GetEnvironmentVariable), out var built, out var error)
            ? new BuildOutcome(built, null, Cancelled: false)
            : BuildOutcome.Failed(error);
    }

    private static Task<byte[]> ReadToEndOnOwnThread(Stream stream)
    {
        var done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Thread(() =>
        {
            try
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                done.TrySetResult(copy.ToArray());
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                done.TrySetException(new IOException(e.Message, e));
            }
        })
        {
            IsBackground = true,
            Name = "inu stdin",
        };
        reader.Start();
        return done.Task;
    }

    /// <summary>Where <c>@file</c> paths resolve, stdin (already read if <c>@-</c> was used), and the environment, for proxies.</summary>
    private sealed record Inputs(string WorkingDirectory, ReadOnlyMemory<byte> Stdin, Func<string, string?> Environment);

    private static bool TryBuild(
        SendArguments args,
        Inputs inputs,
        [NotNullWhen(true)] out BuiltRequest? built,
        [NotNullWhen(false)] out string? error)
    {
        built = null;
        var notes = new List<string>();

        var url = args.Url!;
        if (!url.Contains("://", StringComparison.Ordinal))
        {
            // curl guesses http:// for a URL without a scheme. inu does the same, out loud (decision 28).
            url = "http://" + url;
            notes.Add($"no scheme given, so sending to {url}");
        }

        if (!RequestUrl.TryParse(url, out var parsedUrl, out var urlError))
        {
            error = urlError;
            return false;
        }

        if (!TryReadCustomHeaders(args, inputs, out var custom, out error))
        {
            return false;
        }

        ReadOnlyMemory<byte> body = ReadOnlyMemory<byte>.Empty;
        var hasData = args.Data.Count > 0;
        if (hasData && !TryReadBody(args, inputs, out body, out error))
        {
            return false;
        }

        string? authorization = null;
        if (args.User is { } user)
        {
            if (!user.Contains(':', StringComparison.Ordinal))
            {
                error = SendArguments.UserWithoutPassword;
                return false;
            }

            authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user));
        }

        if (args.Bearer is { } token)
        {
            // curl would pick one of the two by its own rules; saying so beats sending one the user didn't mean.
            if (authorization is not null)
            {
                error = $"-u and {args.BearerSpelling} both set the Authorization header. Give one: -u user:password for Basic auth, or {args.BearerSpelling} <token> for a Bearer token.";
                return false;
            }

            if (token.Length == 0)
            {
                error = $"{args.BearerSpelling} needs a token, such as {args.BearerSpelling} eyJhbGciOi…; it was given an empty one.";
                return false;
            }

            authorization = "Bearer " + token;
        }

        if (args.OAuth2Profile is not null)
        {
            // A token got only to be dropped, or two auths with one of them silently lost: neither is what was asked for.
            var other = args.User is not null ? "-u" : args.Bearer is not null ? args.BearerSpelling : null;
            if (other is not null)
            {
                error = $"{other} and --oauth2-profile both set the Authorization header. Give one: --oauth2-profile <name> gets a token with a profile kept in INU, {(other == "-u" ? "-u user:password sends Basic auth" : $"{other} <token> sends a token you have")}.";
                return false;
            }

            if (custom.Any(c => c.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
            {
                error = "-H 'Authorization…' and --oauth2-profile both set the Authorization header. Give one: --oauth2-profile <name> sends 'Authorization: Bearer <token>' with the profile's token, or -H sets the header as you type it.";
                return false;
            }

            // Filled in once the token is got, which happens with these options (its proxy, -k, and -m).
            authorization = "Bearer";
        }

        // A -H with a default's name replaces it (sent in the -H position, as curl does) or, with no
        // value, removes it; either way the default doesn't go out.
        var named = new HashSet<string>(custom.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var headers = new List<HttpHeader>();

        // A default never shares a name with a -H header (one replaces the other), so names say
        // which headers inu added; the engine needs that on a redirect (decision 46).
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddDefault(string name, string value)
        {
            if (!named.Contains(name))
            {
                headers.Add(new HttpHeader(name, value));
                defaults.Add(name);
            }
        }

        AddDefault("Host", parsedUrl.Authority);
        int? tokenHeaderIndex = null;
        if (authorization is not null)
        {
            tokenHeaderIndex = args.OAuth2Profile is null ? null : headers.Count;
            AddDefault("Authorization", authorization);
        }

        AddDefault("User-Agent", RequestDefaults.UserAgent);
        AddDefault("Accept", "*/*");
        if (args.Compressed)
        {
            AddDefault("Accept-Encoding", AcceptEncoding);
        }

        headers.AddRange(custom.Where(c => !c.Remove).Select(c => new HttpHeader(c.Name, c.Value) { Separator = c.Separator }));

        if (hasData)
        {
            // curl frames a body with Content-Length unless the user chose chunked framing.
            if (!named.Contains("Transfer-Encoding"))
            {
                AddDefault("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture));
            }

            AddDefault("Content-Type", FormContentType);
        }

        if (args.ProxyUser is { } proxyUser && !proxyUser.Contains(':', StringComparison.Ordinal))
        {
            error = SendArguments.ProxyUserWithoutPassword;
            return false;
        }

        var proxy = ProxyEnvironment.Resolve(args.ProxyOverrides, inputs.Environment);
        if (proxy is null && args.ProxyUser is not null)
        {
            // Credentials for a proxy that isn't there would otherwise vanish without a word.
            notes.Add("-U gives a proxy's credentials, but no proxy is set (with -x, or http_proxy, https_proxy, or ALL_PROXY), so they aren't used.");
        }

        var method = args.Method ?? (hasData ? "POST" : "GET");
        var options = new SendOptions
        {
            FollowRedirects = args.FollowRedirects,
            // curl's -X names the method for every hop, redirects included (decision 39).
            KeepMethodOnRedirect = args.Method is not null,
            DefaultHeaderNames = defaults,
            TimeoutMs = args.TimeoutMs,
            AllowInvalidCertificates = args.Insecure,
            DecodeContent = args.Compressed,
            Proxy = proxy,
        };

        if (LooksLikeMangledJson(headers, body))
        {
            notes.Add(
                "the body isn't valid JSON, but its Content-Type says it is. It is sent as written. "
                + "Windows PowerShell 5.1 strips the double quotes from an argument like '{\"a\":1}'; "
                + "if that's your shell, write them as \\\" or put the body in a file and use --data-binary @file.");
        }

        built = new BuiltRequest(new RequestSpec(method, url, headers, body), options, notes, tokenHeaderIndex);
        error = null;
        return true;
    }

    /// <param name="Separator">The colon and any spaces or tabs after it, exactly as typed.</param>
    private readonly record struct CustomHeader(string Name, string Separator, string Value, bool Remove);

    private static bool TryReadCustomHeaders(
        SendArguments args,
        Inputs inputs,
        out List<CustomHeader> headers,
        [NotNullWhen(false)] out string? error)
    {
        headers = [];
        foreach (var arg in args.Headers)
        {
            if (arg.StartsWith('@'))
            {
                // curl 7.55+: -H @file reads one header per line.
                if (!TryReadInput(arg[1..], inputs, "-H", out var bytes, out error))
                {
                    return false;
                }

                var lines = Encoding.UTF8.GetString(bytes.Span).Split('\n');
                foreach (var line in lines.Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0))
                {
                    if (!TryParseHeader(line, $"a line in {arg}", out var fromFile, out error))
                    {
                        return false;
                    }

                    headers.Add(fromFile);
                }

                continue;
            }

            if (!TryParseHeader(arg, "-H", out var header, out error))
            {
                return false;
            }

            headers.Add(header);
        }

        error = null;
        return true;
    }

    /// <summary>
    /// curl's <c>-H</c> forms: <c>Name: value</c> sends it, <c>Name:</c> removes it, and
    /// <c>Name;</c> sends it as <c>Name:</c>, with an empty value. Like curl, the line goes out as
    /// typed: <c>X:1</c> stays <c>X:1</c>, and spaces after the colon or the value are kept (decision 38).
    /// </summary>
    private static bool TryParseHeader(string text, string source, out CustomHeader header, [NotNullWhen(false)] out string? error)
    {
        header = default;
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0)
        {
            var value = text[(colon + 1)..].TrimStart(' ', '\t');
            var separator = text[colon..^value.Length];
            header = new CustomHeader(text[..colon], separator, value, Remove: value.Length == 0);
            error = null;
            return true;
        }

        if (colon < 0 && text.Length > 1 && text[^1] == ';' && text.IndexOf(';', StringComparison.Ordinal) == text.Length - 1)
        {
            // curl turns the semicolon into a colon and sends nothing after it.
            header = new CustomHeader(text[..^1], ":", "", Remove: false);
            error = null;
            return true;
        }

        // The text isn't echoed: a mistyped header may well be a token.
        error = colon == 0
            ? $"{source} has no header name before its colon. Write it as 'Name: value'."
            : $"{source} needs a colon between the header's name and value, as in 'Accept: application/json'. "
              + "Use 'Name:' to remove a default header, or 'Name;' to send one with an empty value.";
        return false;
    }

    private static bool TryReadBody(SendArguments args, Inputs inputs, out ReadOnlyMemory<byte> body, [NotNullWhen(false)] out string? error)
    {
        var buffer = new MemoryStream();
        foreach (var data in args.Data)
        {
            if (buffer.Length > 0)
            {
                // curl joins repeated data options with '&', as for form fields.
                buffer.WriteByte((byte)'&');
            }

            if (data.Kind != DataKind.Raw && data.Value.StartsWith('@'))
            {
                if (!TryReadInput(data.Value[1..], inputs, data.Option, out var bytes, out error))
                {
                    body = default;
                    return false;
                }

                if (data.Kind == DataKind.Data)
                {
                    // curl's -d @file drops every CR and LF; --data-binary keeps the file exact.
                    foreach (var b in bytes.Span)
                    {
                        if (b is not ((byte)'\r' or (byte)'\n'))
                        {
                            buffer.WriteByte(b);
                        }
                    }
                }
                else
                {
                    buffer.Write(bytes.Span);
                }

                continue;
            }

            buffer.Write(Encoding.UTF8.GetBytes(data.Value));
        }

        body = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        error = null;
        return true;
    }

    /// <summary>Reads <c>@-</c> from stdin, or a file relative to the working directory.</summary>
    private static bool TryReadInput(string name, Inputs inputs, string option, out ReadOnlyMemory<byte> bytes, [NotNullWhen(false)] out string? error)
    {
        if (name == "-")
        {
            bytes = inputs.Stdin;
            error = null;
            return true;
        }

        if (name.Length == 0)
        {
            bytes = default;
            error = $"{option} @ needs a file name after the @, or @- for stdin.";
            return false;
        }

        try
        {
            bytes = File.ReadAllBytes(Path.GetFullPath(name, inputs.WorkingDirectory));
            error = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            bytes = default;
            error = $"couldn't read '{name}' for {option} ({e.Message}). Check the path; it is relative to the current directory.";
            return false;
        }
    }

    private static bool LooksLikeMangledJson(List<HttpHeader> headers, ReadOnlyMemory<byte> body)
    {
        if (body.IsEmpty || !headers.Any(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && MediaTypes.IsJson(h.Value)))
        {
            return false;
        }

        return !JsonPrettyPrinter.IsValid(body.Span);
    }
}
