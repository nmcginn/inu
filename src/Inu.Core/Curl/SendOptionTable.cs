namespace Inu.Core.Curl;

/// <summary>An option <c>inu send</c> understands.</summary>
public enum SendOption
{
    Request,
    Header,
    Data,
    DataRaw,
    DataBinary,
    User,
    Bearer,
    OAuth2Profile,
    Location,
    Insecure,
    Include,
    Verbose,
    Output,
    MaxTime,
    Proxy,
    NoProxy,
    ProxyUser,
    Compressed,
    Fail,
    Raw,
    JsonResult,
    Force,
    NoSave,
    Help,
}

/// <param name="Letter">The single-letter form, or <c>null</c> for long-only options.</param>
/// <param name="ValueName">What the option takes, for messages; <c>null</c> for a switch.</param>
public sealed record SendOptionSpec(SendOption Id, char? Letter, string LongName, string? ValueName)
{
    public bool TakesValue => ValueName is not null;

    /// <summary><c>-X/--request</c>, or <c>--raw</c> for long-only options.</summary>
    public string Names => Letter is char c ? $"-{c}/{LongName}" : LongName;
}

/// <summary>
/// The curl subset from PLAN §4.3, INU's own output options, and every curl option INU knows it
/// doesn't support, each with the nearest thing that does work (decision 8: refuse by name, never
/// ignore).
/// </summary>
public static class SendOptionTable
{
    public static readonly IReadOnlyList<SendOptionSpec> Supported =
    [
        new(SendOption.Request, 'X', "--request", "<method>"),
        new(SendOption.Header, 'H', "--header", "<header>"),
        new(SendOption.Data, 'd', "--data", "<data>"),
        new(SendOption.DataRaw, null, "--data-raw", "<data>"),
        new(SendOption.DataBinary, null, "--data-binary", "<data>"),
        new(SendOption.User, 'u', "--user", "<user:password>"),
        new(SendOption.Bearer, null, "--bearer", "<token>"),
        new(SendOption.Bearer, null, "--oauth2-bearer", "<token>"),
        new(SendOption.OAuth2Profile, null, "--oauth2-profile", "<name>"),
        new(SendOption.Location, 'L', "--location", null),
        new(SendOption.Insecure, 'k', "--insecure", null),
        new(SendOption.Include, 'i', "--include", null),
        new(SendOption.Verbose, 'v', "--verbose", null),
        new(SendOption.Output, 'o', "--output", "<file>"),
        new(SendOption.MaxTime, 'm', "--max-time", "<seconds>"),
        new(SendOption.Proxy, 'x', "--proxy", "<[http://][user:password@]host[:port]>"),
        new(SendOption.NoProxy, null, "--noproxy", "<hosts>"),
        new(SendOption.ProxyUser, 'U', "--proxy-user", "<user:password>"),
        new(SendOption.Compressed, null, "--compressed", null),
        new(SendOption.Fail, 'f', "--fail", null),
        new(SendOption.Raw, null, "--raw", null),
        new(SendOption.JsonResult, null, "--json-result", null),
        new(SendOption.Force, null, "--force", null),
        new(SendOption.NoSave, null, "--no-save", null),
        new(SendOption.Help, 'h', "--help", null),
    ];

    private static readonly Dictionary<string, SendOptionSpec> ByLong =
        Supported.ToDictionary(o => o.LongName, StringComparer.Ordinal);

    private static readonly Dictionary<char, SendOptionSpec> ByShort =
        Supported.Where(o => o.Letter is not null).ToDictionary(o => o.Letter!.Value);

    /// <summary>
    /// curl options INU doesn't support, keyed by every spelling curl accepts, with what to do instead.
    /// Each hint names a supported option or says plainly that there is no equivalent yet; none
    /// suggests weakening TLS.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Unsupported = BuildUnsupported();

    public static SendOptionSpec? FindLong(string name) => ByLong.GetValueOrDefault(name);

    public static SendOptionSpec? FindShort(char letter) => ByShort.GetValueOrDefault(letter);

    /// <summary>
    /// The sentence that follows "<c>X</c> isn't supported" for an option INU doesn't take: a curated
    /// hint for a curl option, otherwise the closest supported spelling, otherwise a pointer to help.
    /// </summary>
    public static string HintFor(string option)
    {
        if (Unsupported.TryGetValue(option, out var hint))
        {
            return hint;
        }

        if (option.StartsWith("--", StringComparison.Ordinal))
        {
            var nearest = Supported
                .Select(o => (Long: o.LongName, Distance: EditDistance(option, o.LongName)))
                .OrderBy(c => c.Distance)
                .First();
            if (nearest.Distance <= 2)
            {
                return $"Did you mean {nearest.Long}?";
            }
        }
        else if (option.Length == 2 && FindShort(char.ToLowerInvariant(option[1])) is { } lower && lower.Letter != option[1])
        {
            return $"Options are case-sensitive; did you mean -{lower.Letter} ({lower.LongName})?";
        }
        else if (option.Length == 2 && FindShort(char.ToUpperInvariant(option[1])) is { } upper && upper.Letter != option[1])
        {
            return $"Options are case-sensitive; did you mean -{upper.Letter} ({upper.LongName})?";
        }

        return "Run 'inu send --help' for the options inu supports.";
    }

    private static Dictionary<string, string> BuildUnsupported()
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);

        void Add(string hint, params string[] names)
        {
            foreach (var name in names)
            {
                table.Add(name, hint);
            }
        }

        // Output-only flags. inu has no progress meter, so these would change nothing, but whether
        // to accept them as no-ops is the maintainer's call (see the roadmap's open questions).
        Add("inu has no progress meter and always shows errors, so remove it.", "-s", "--silent");
        Add("inu always shows errors, so remove it.", "-S", "--show-error");
        Add("inu has no progress meter, so remove it.", "-#", "--progress-bar", "--no-progress-meter");
        Add("inu never expands [] or {} in a URL, so remove it.", "-g", "--globoff");
        Add("inu prints the body once all of it has arrived, so remove it.", "-N", "--no-buffer");

        Add("To send a HEAD request and see its headers, use -X HEAD -i.", "-I", "--head");
        Add("Put the data in the URL's query string instead, and drop -d.", "-G", "--get");
        Add("Use -H 'User-Agent: <value>' instead.", "-A", "--user-agent");
        Add("Use -H 'Referer: <url>' instead.", "-e", "--referer");
        Add("Use -H 'Cookie: name=value' instead; cookie files aren't supported yet.", "-b", "--cookie");
        Add("inu doesn't keep a cookie jar yet; -i shows any Set-Cookie headers.", "-c", "--cookie-jar", "-j", "--junk-session-cookies");
        Add("Multipart forms aren't supported yet. Send a prepared body with --data-binary @file and set its Content-Type with -H.", "-F", "--form", "--form-string");
        Add("URL-encode the value yourself and use -d.", "--data-urlencode");
        Add("curl's --json <data> isn't supported yet. Send the body with -d and add -H 'Content-Type: application/json' -H 'Accept: application/json'. "
            + "For inu's own summary of the exchange as JSON, use --json-result.", "--json");
        Add("Use -d, which is the same thing in curl.", "--data-ascii");
        Add("Use -X PUT --data-binary @<file> instead.", "-T", "--upload-file");
        Add("Use -o <file> to choose where the body goes.", "-O", "--remote-name", "--remote-name-all", "-J", "--remote-header-name", "--output-dir");
        Add("Create the directory first, then use -o.", "--create-dirs");
        Add("Use --json-result, which prints the status, headers, and timing as one JSON object.", "-w", "--write-out");
        Add("Use -i, which prints the response headers to stderr.", "-D", "--dump-header");
        Add("Use -v, which prints the request, the response headers, and timing to stderr.", "--trace", "--trace-ascii", "--trace-time");
        Add("Redirect stderr with 2> instead.", "--stderr");
        Add("Use -m <seconds>, which limits the whole request, connecting included.", "--connect-timeout");
        Add("-L follows up to 50 redirects, curl's default cap; a different cap isn't supported yet.", "--max-redirs");
        Add("Use -L; on a redirect to another host inu drops Authorization, as curl does without this flag.", "--location-trusted");
        Add("Use -L, which rewrites methods on redirects the way curl does by default.", "--post301", "--post302", "--post303");
        Add("Use -L, which follows redirects as curl's -L does.", "--follow");
        Add("Use -f; inu prints no body for a 4xx or 5xx with -f, and exits 3.", "--fail-with-body", "--fail-early");
        Add("inu sends a request once; retry from your shell if you need to.", "--retry", "--retry-delay", "--retry-max-time", "--retry-connrefused", "--retry-all-errors");
        Add("inu speaks HTTP/1.1 only, so remove it.", "-0", "--http1.0", "--http1.1", "--http2", "--http2-prior-knowledge", "--http3", "--http3-only");
        Add("SOCKS proxies aren't supported yet; use an HTTP proxy with -x http://host:port.",
            "--socks4", "--socks4a", "--socks5", "--socks5-hostname", "--socks5-basic", "--socks5-gssapi", "--socks5-gssapi-nec", "--socks5-gssapi-service", "--proxy-service-name");
        Add("inu tunnels https:// URLs through a proxy with CONNECT, as curl does without -p; forcing a tunnel for http:// isn't supported yet.", "-p", "--proxytunnel");
        Add("Chaining proxies isn't supported; use -x with the first proxy.", "--preproxy");
        Add("Headers only for the proxy aren't supported yet; -H headers go to the server, and -U sets the proxy's credentials.", "--proxy-header", "--suppress-connect-headers");
        Add("-U already sends Basic auth to the proxy, so remove it.", "--proxy-basic");
        Add("Only Basic proxy auth (-U user:password) is supported.", "--proxy-digest", "--proxy-ntlm", "--proxy-negotiate", "--proxy-anyauth");
        Add("HTTPS proxies (https://) aren't supported yet, so their TLS options aren't either; use the proxy's http:// address with -x.",
            "--proxy-insecure", "--proxy-cacert", "--proxy-capath", "--proxy-cert", "--proxy-cert-type", "--proxy-key", "--proxy-key-type", "--proxy-pass",
            "--proxy-ciphers", "--proxy-tls13-ciphers", "--proxy-tlsv1", "--proxy-tlsauthtype", "--proxy-tlsuser", "--proxy-tlspassword",
            "--proxy-ssl-allow-beast", "--proxy-ssl-auto-client-cert", "--proxy-pinnedpubkey", "--proxy-crlfile", "--proxy-http2");
        Add("inu speaks HTTP/1.1 to a proxy, so remove it.", "--proxy1.0");
        Add("The PROXY protocol header isn't supported.", "--haproxy-protocol", "--haproxy-clientip");
        Add("inu sends the path exactly as typed already, so remove it.", "--path-as-is");
        Add("-u already sends Basic auth, so remove it.", "--basic");
        Add("Only Basic (-u user:password), Bearer (--bearer <token>), and OAuth 2.0 client credentials (--oauth2-profile <name>) auth are supported; for anything else, set -H 'Authorization: <scheme> <credentials>' yourself.", "--digest", "--ntlm", "--negotiate", "--anyauth", "--aws-sigv4");
        Add("Use -u user:password instead.", "-n", "--netrc", "--netrc-file", "--netrc-optional");
        Add("Use -H 'Range: bytes=<from>-<to>' instead.", "-r", "--range");
        Add("Use -H 'If-Modified-Since: <date>' instead.", "-z", "--time-cond");
        Add("Give the URL on its own, without --url.", "--url");
        Add("Write the options on the command line instead.", "-K", "--config", "-q", "--disable");
        Add("Run 'inu --version' instead.", "-V", "--version");
        Add("Run 'inu send --help' instead.", "-M", "--manual");
        Add("Run inu send once per request instead.", "-:", "--next", "-Z", "--parallel", "--parallel-max");
        Add("Use your shell's variables instead.", "--variable", "--expand-url", "--expand-data", "--expand-header");
        Add("inu uses the addresses in the order the resolver returns them; this choice isn't supported yet.", "-4", "--ipv4", "-6", "--ipv6");
        Add("Pinning a host to an address isn't supported yet.", "--resolve", "--connect-to");
        Add("Client certificates and custom CA files aren't supported yet.", "-E", "--cert", "--cert-type", "--key", "--key-type", "--cacert", "--capath", "--pinnedpubkey", "--crlfile");
        Add("Choosing TLS versions or ciphers isn't supported yet.", "-1", "--tlsv1", "--tlsv1.0", "--tlsv1.1", "--tlsv1.2", "--tlsv1.3", "--tls-max", "--ciphers", "--ssl-no-revoke", "--ssl-revoke-best-effort");
        Add("inu opens a new connection for each request, so this isn't needed; remove it.", "--keepalive-time", "--no-keepalive", "--tcp-nodelay", "--tcp-fastopen");
        Add("Unix sockets and network interfaces aren't supported yet.", "--unix-socket", "--abstract-unix-socket", "--interface", "--local-port");
        Add("Use -H 'Transfer-Encoding: chunked' to send a chunked body.", "--tr-encoding");
        Add("Use -H 'If-None-Match: <etag>' instead.", "--etag-compare", "--etag-save");
        Add("Resuming a download isn't supported; inu fetches the whole body.", "-C", "--continue-at");
        Add("Use -H 'Expect: 100-continue' or -H 'Expect:' to choose this yourself.", "--expect100-timeout");
        Add("inu has no rate limiting, so remove it.", "--limit-rate", "-Y", "--speed-limit", "-y", "--speed-time");
        Add("Use -i or -v to see the response headers; inu always reads Content-Length.", "--ignore-content-length");
        Add("Use -o <file> or --force instead.", "-B", "--use-ascii");

        return table;
    }

    private static int EditDistance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
