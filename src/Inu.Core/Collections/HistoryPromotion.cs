using System.Text;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.Core.Collections;

/// <summary>
/// A history entry as a new collection request (decision 91), the notes a person should read
/// about it, and the secret values left out of it.
/// </summary>
/// <param name="SecretValues">
/// Each variable written in place of a secret header's value, and that value. Kept in memory only,
/// so the saved request can be compared with the one sent; never written anywhere.
/// </param>
/// <param name="DataFile">
/// A body that isn't UTF-8 text, to write as a file under the collection's <c>data/</c> folder
/// (decision 107). <see cref="Request"/>'s body is then a <c>file</c> body whose path the saver
/// fills in with <see cref="WithDataFilePath"/>, once it knows which name is free.
/// </param>
public sealed record PromotedRequest(NewHttpRequest Request, IReadOnlyList<string> Notes, IReadOnlyDictionary<string, string> SecretValues, PromotedDataFile? DataFile = null)
{
    /// <summary>
    /// A GraphQL request whose body Bruno builds its own way from the query and variables sent (M31):
    /// the same query and variables, other bytes, which a note already says.
    /// </summary>
    public bool RebuildsGraphQLBody { get; init; }

    /// <summary>The request with its <c>file</c> body naming <paramref name="relativePath"/>, relative to the collection's root as Bruno reads it.</summary>
    public PromotedRequest WithDataFilePath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (DataFile is null)
        {
            throw new InvalidOperationException("Only a request whose body isn't text has a data file.");
        }

        return this with
        {
            Request = Request with { Body = DataFile.Body(relativePath) },
        };
    }
}

/// <summary>
/// The bytes of a body to keep in a file of its own, and the <c>Content-Type</c> it was sent with
/// (empty when none was): one that isn't text, or text a <c>.bru</c> file can't hold exactly
/// (<see cref="IsText"/>, with <see cref="Reason"/> saying why; decision 121).
/// </summary>
public sealed record PromotedDataFile(ReadOnlyMemory<byte> Bytes, string ContentType)
{
    /// <summary>Whether the body is UTF-8 text the collection's format couldn't keep exactly, rather than bytes that aren't text.</summary>
    public bool IsText { get; init; }

    /// <summary>For text, what the format couldn't keep, for the note.</summary>
    public string? Reason { get; init; }

    /// <summary>The extension its file gets: one a person's tools recognise for its <c>Content-Type</c>, or <c>.bin</c>.</summary>
    public string Extension => HistoryPromotion.ExtensionFor(ContentType);

    internal CollectionBody Body(string relativePath) =>
        new(CollectionBodyKind.File) { Files = [new CollectionBodyFile(relativePath, ContentType, true)] };
}

/// <summary>A promoted request, or why the entry can't be saved into a collection.</summary>
public sealed record PromoteResult(PromotedRequest? Promoted, string? Error);

/// <summary>
/// Turns the request a history entry sent into a request file's contents, keeping every byte that
/// a collection file can keep (decision 91):
/// <list type="bullet">
/// <item>The headers INU adds to every collection request anyway (<c>Host</c> for the URL,
/// <c>User-Agent</c>, <c>Accept: */*</c>, and the body type's own <c>Content-Type</c>) are left out
/// where they were sent in the place INU would add them, so the file isn't pinned to one host or
/// one version of INU; anywhere else, they are written as rows, to keep the order sent. A
/// <c>Content-Length</c> that fits the body is always left out.</item>
/// <item>The body type is the one whose bytes are exactly the bytes sent: a form when the body
/// encodes back to itself, JSON, XML, or SPARQL by its <c>Content-Type</c>, otherwise text. A body
/// that isn't UTF-8 is a <c>file</c> body, its bytes written under the collection's <c>data/</c>
/// folder by the saver (decision 107).</item>
/// <item>A request sent without <c>User-Agent</c> or <c>Accept</c> names them in Bruno's
/// <c>omitHeaders</c>, so the saved request goes without them too (decision 122).</item>
/// <item>The value of <c>Authorization</c>, <c>Proxy-Authorization</c>, and <c>Cookie</c> becomes a
/// variable reference, never plain text (decision 51).</item>
/// </list>
/// </summary>
public static class HistoryPromotion
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <param name="holds">
    /// Whether the collection's format keeps a body exactly (decision 121): a form it can't keep is
    /// saved as text, and text it can't keep in a file of its own under <c>data/</c>, as a body that
    /// isn't text is. Every body, when not given.
    /// </param>
    /// <param name="graphQL">
    /// The query and variables a GraphQL tab sent the entry with (M30), as its editors hold them. When
    /// they build exactly the body that was sent, the entry is saved as a GraphQL request with them,
    /// as Bruno writes one. Without them, or when they don't, a body that is a GraphQL request body is
    /// saved as a GraphQL request with its own query and variables (M31), and anything else as an
    /// HTTP request with the body sent.
    /// </param>
    public static PromoteResult Promote(HistoryEntry entry, string name, int seq, Func<CollectionBody, bool>? holds = null, GraphQL.GraphQLBodyParts? graphQL = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(name);
        var request = entry.Request;
        var options = entry.Options;
        if (request.Body.Missing)
        {
            return Failed($"entry {entry.Id}'s request body was kept in a file beside the history database, and that file is gone, so the request can't be saved as it was sent.");
        }

        if (request.Body.Truncated)
        {
            return Failed($"entry {entry.Id}'s request body was over 8 MB, and history kept only its first 8 MB, so the request can't be saved as it was sent. Send it again with whole bodies kept (INU's setting 'Keep history bodies over 8 MB whole', or INU_HISTORY_FULL_BODIES=1 for inu send), then save that entry.");
        }

        var bodyBytes = request.Body.Content.ReadAll();
        string? bodyText;
        try
        {
            bodyText = StrictUtf8.GetString(bodyBytes.Span);
        }
        catch (DecoderFallbackException)
        {
            bodyText = null;
        }

        var notes = new List<string>();
        var headers = request.Headers.ToList();
        var contentType = headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;

        // A collection file holds a body as text, so one that isn't goes in a file of its own,
        // sent with the Content-Type that was sent (decision 107). The path is the saver's to choose.
        var dataFile = bodyText is null ? new PromotedDataFile(bodyBytes, contentType ?? "") : null;
        var body = dataFile is not null ? dataFile.Body("") : ChooseBody(bodyText!, contentType);
        var kind = CollectionRequestKind.Http;
        var exactGraphQL = true;
        if (dataFile is null && GraphQLParts(graphQL, bodyBytes, notes) is { } parts)
        {
            exactGraphQL = parts.Exact;
            var graphQLBody = new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = parts.Query, GraphQLVariables = parts.Variables ?? "" };
            if (holds is null || holds(graphQLBody))
            {
                kind = CollectionRequestKind.GraphQL;
                body = graphQLBody;
                if (!parts.Exact)
                {
                    notes.Add(parts.OperationName is { } operation
                        ? $"It's saved as a GraphQL request, which Bruno sends as {{\"query\": …, \"variables\": …}} with no operationName. The body sent named its query's only operation ({operation}), so the server runs the same one, but the bytes differ."
                        : "It's saved as a GraphQL request, which Bruno sends as {\"query\": …, \"variables\": …} written its own way. The body sent had the same query and variables, but its spacing, order, or escapes differ, so the bytes differ.");
                }
            }
            else
            {
                notes.Add("Its GraphQL query or variables can't be kept exactly in a .bru file (Bruno would read them back differently), so it's saved as an HTTP request with the JSON body that was sent.");
            }
        }

        if (holds is not null && dataFile is null && kind == CollectionRequestKind.Http && !holds(body))
        {
            if (body.Kind == CollectionBodyKind.FormUrlEncoded)
            {
                body = new CollectionBody(CollectionBodyKind.Text) { Data = bodyText! };
            }

            if (!holds(body))
            {
                // Bruno's text blocks keep line breaks as LF only.
                var reason = bodyText!.Contains('\r', StringComparison.Ordinal) ? "its CR line breaks would be LF" : "Bruno would read it back differently";
                dataFile = new PromotedDataFile(bodyBytes, contentType ?? "") { IsText = true, Reason = reason };
                body = dataFile.Body("");
            }
        }

        // The defaults INU and Bruno add that the request went without: the saved request goes
        // without them too, as Bruno's omitHeaders says (decision 122). Taken before the defaults
        // that were sent are left out, since those are the ones it went with.
        // A GraphQL request has no omitHeaders (NewHttpRequest.Kind): what it went without is said below, as a difference.
        List<string> omit = kind == CollectionRequestKind.GraphQL
            ? []
            : [.. OmittableDefaults.Where(name => !headers.Any(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))];
        LeaveOutDefaults(headers, request.Url, bodyBytes.Length, BodyContentType(body));

        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        var rows = new List<CollectionHeader>();
        foreach (var header in headers)
        {
            if (!SensitiveHeaders.Default.Contains(header.Name))
            {
                rows.Add(new CollectionHeader(header.Name, header.Value, true));
                continue;
            }

            var variable = VariableFor(header.Name, secrets);
            secrets[variable] = header.Value;
            rows.Add(new CollectionHeader(header.Name, "{{" + variable + "}}", true));
            notes.Add($"{header.Name} is saved as {{{{{variable}}}}}, not its value. Set {variable} in an environment to send it.");
        }

        NoteVariableLookalikes(request.Url, headers, bodyText ?? "", notes);
        NoteOptions(entry, notes);

        return new PromoteResult(
            new PromotedRequest(
                new NewHttpRequest
                {
                    Name = name,
                    Kind = kind,
                    Seq = seq,
                    Method = request.Method,
                    Url = request.Url,
                    Headers = rows,
                    Body = body,
                    // The URL went out as written; Bruno's encoding could change it.
                    EncodeUrl = false,
                    TimeoutMs = options.TimeoutMs ?? 0,
                    FollowRedirects = options.FollowRedirects,
                    MaxRedirects = options.MaxRedirects,
                    OmitHeaders = omit,
                },
                notes,
                secrets,
                dataFile)
            {
                RebuildsGraphQLBody = kind == CollectionRequestKind.GraphQL && !exactGraphQL,
            },
            null);
    }

    private static PromoteResult Failed(string error) => new(null, error);

    /// <summary>The query and variables a GraphQL request is saved with, and whether they build exactly the body sent.</summary>
    private sealed record GraphQLSave(string Query, string? Variables, string? OperationName, bool Exact);

    /// <summary>
    /// The query and variables to save an entry with as a GraphQL request. A GraphQL tab's own, as
    /// its editors hold them, when they build exactly the body sent (M30). Otherwise the body's own,
    /// when it is a GraphQL body (M31), whatever sent it: exactly, when they build it back byte for
    /// byte, or as the same query and variables written Bruno's way, which <see cref="GraphQLSave.Exact"/>
    /// says, for a note. <c>null</c>, and the entry is saved as HTTP with the body sent, when the body
    /// isn't GraphQL, or names one of several operations, which a collection's GraphQL request can't.
    /// </summary>
    private static GraphQLSave? GraphQLParts(GraphQL.GraphQLBodyParts? tab, ReadOnlyMemory<byte> sent, List<string> notes)
    {
        bool Builds(GraphQL.GraphQLBodyParts parts) =>
            parts.OperationName is null && GraphQL.GraphQLRequestBody.Build(parts.Query, parts.Variables ?? "") is { } built && built.AsSpan().SequenceEqual(sent.Span);

        if (tab is not null && Builds(tab))
        {
            return new GraphQLSave(tab.Query, tab.Variables, null, Exact: true);
        }

        if (GraphQL.GraphQLRequestBody.Read(sent) is not { } own)
        {
            return null;
        }

        if (Builds(own))
        {
            return new GraphQLSave(own.Query, own.Variables, null, Exact: true);
        }

        if (!GraphQL.GraphQLRequestBody.RunsTheSameWithoutOperationName(own))
        {
            notes.Add($"Its body is a GraphQL request naming the operation {own.OperationName} among others, which a GraphQL request in a collection can't (Bruno sends no operationName), so it's saved as an HTTP request with the JSON body that was sent.");
            return null;
        }

        return new GraphQLSave(own.Query, own.Variables, own.OperationName, Exact: false);
    }

    /// <summary>
    /// The headers INU adds to every collection request that Bruno's <c>omitHeaders</c> can leave
    /// out (decision 120), in the order INU adds them. <c>Host</c> can't be, and the body's
    /// <c>Content-Type</c> is the request's own to Bruno, so neither is here.
    /// </summary>
    private static readonly string[] OmittableDefaults = ["User-Agent", "Accept"];

    /// <summary>The body type whose bytes, as Bruno and INU send it, are exactly <paramref name="text"/>.</summary>
    private static CollectionBody ChooseBody(string text, string? contentType)
    {
        if (text.Length == 0)
        {
            return CollectionBody.None;
        }

        var mediaType = (contentType ?? "").Split(';')[0].Trim();
        if (mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) && FormFields(text) is { } fields)
        {
            return new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = fields };
        }

        var kind = MediaTypes.IsJson(contentType) ? CollectionBodyKind.Json
            : mediaType.Equals("application/sparql-query", StringComparison.OrdinalIgnoreCase) ? CollectionBodyKind.Sparql
            : mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase) || mediaType.Equals("text/xml", StringComparison.OrdinalIgnoreCase)
                || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) ? CollectionBodyKind.Xml
            : CollectionBodyKind.Text;
        return new CollectionBody(kind) { Data = text };
    }

    /// <summary>
    /// The fields of a form body, when <see cref="FormUrlEncoding"/> writes them back as exactly
    /// <paramref name="text"/>; otherwise <c>null</c>, and the body is saved as text.
    /// </summary>
    private static List<CollectionFormField>? FormFields(string text)
    {
        var fields = new List<CollectionFormField>();
        foreach (var pair in text.Split('&'))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? pair : pair[..equals];
            var value = equals < 0 ? "" : pair[(equals + 1)..];
            if (Decode(name) is not { } decodedName || Decode(value) is not { } decodedValue)
            {
                return null;
            }

            fields.Add(new CollectionFormField(decodedName, decodedValue, true));
        }

        return FormUrlEncoding.Encode(fields.Select(f => (f.Name, f.Value))) == text ? fields : null;
    }

    private static string? Decode(string encoded)
    {
        try
        {
            return Uri.UnescapeDataString(encoded.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>The <c>Content-Type</c> INU and Bruno add for <paramref name="body"/> when no row names one.</summary>
    private static string? BodyContentType(CollectionBody body) => body.Kind switch
    {
        CollectionBodyKind.Json => "application/json",
        CollectionBodyKind.Text => "text/plain",
        CollectionBodyKind.Xml => "application/xml",
        CollectionBodyKind.Sparql => "application/sparql-query",
        CollectionBodyKind.FormUrlEncoded => "application/x-www-form-urlencoded",
        CollectionBodyKind.GraphQL => "application/json",
        CollectionBodyKind.File => body.Files[0].ContentType.Length > 0 ? body.Files[0].ContentType : "application/octet-stream",
        _ => null,
    };

    /// <summary>
    /// File extensions for the media types a body that isn't text is most often sent as, so a
    /// person browsing <c>data/</c> can open the file with the right tool. Anything else is
    /// <c>.bin</c>; the request's <c>contentType</c>, not the extension, is what is sent.
    /// </summary>
    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/gif"] = ".gif",
        ["image/webp"] = ".webp",
        ["image/avif"] = ".avif",
        ["image/bmp"] = ".bmp",
        ["image/tiff"] = ".tiff",
        ["image/x-icon"] = ".ico",
        ["image/vnd.microsoft.icon"] = ".ico",
        ["application/pdf"] = ".pdf",
        ["application/zip"] = ".zip",
        ["application/gzip"] = ".gz",
        ["application/x-gzip"] = ".gz",
        ["application/x-protobuf"] = ".pb",
        ["application/protobuf"] = ".pb",
        ["application/vnd.google.protobuf"] = ".pb",
        ["application/msgpack"] = ".msgpack",
        ["application/x-msgpack"] = ".msgpack",
        ["application/cbor"] = ".cbor",
        ["audio/mpeg"] = ".mp3",
        ["audio/wav"] = ".wav",
        ["video/mp4"] = ".mp4",
        ["text/plain"] = ".txt",
        ["text/csv"] = ".csv",
    };

    internal static string ExtensionFor(string contentType)
    {
        var mediaType = contentType.Split(';')[0].Trim();
        return Extensions.TryGetValue(mediaType, out var extension) ? extension : ".bin";
    }

    /// <summary>
    /// Takes out the headers a collection request gets anyway, where they were sent in the place
    /// <see cref="CollectionRequestPreparer"/> puts them: <c>Host</c>, <c>User-Agent</c>, and
    /// <c>Accept</c> leading, in that order, and the body's own <c>Content-Type</c> straight after
    /// <c>Content-Length</c> at the end; and every <c>Content-Length</c> that fits the body.
    /// </summary>
    private static void LeaveOutDefaults(List<HttpHeader> headers, string url, int bodySizeBytes, string? bodyContentType)
    {
        bool Is(int index, string name, string? value) =>
            index >= 0 && index < headers.Count && headers[index].Name == name && headers[index].Value == value
            && headers[index].Separator == HttpHeader.DefaultSeparator;

        var authority = RequestUrl.TryParse(url, out var parsed, out _) ? parsed.Authority : null;
        // Each in turn, while it is the first header left: the preparer puts any it isn't given first.
        foreach (var (name, value) in new[] { ("Host", authority), ("User-Agent", RequestDefaults.UserAgent), ("Accept", "*/*") })
        {
            if (Is(0, name, value))
            {
                headers.RemoveAt(0);
            }
        }

        // Content-Type is left out only when nothing else names it: the preparer adds it only then.
        var last = headers.Count - 1;
        if (bodySizeBytes > 0 && bodyContentType is not null && Is(last, "Content-Type", bodyContentType) && Is(last - 1, "Content-Length", Length(bodySizeBytes))
            && headers.Count(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) == 1)
        {
            headers.RemoveAt(last);
        }

        // Content-Length is framing: a row would go stale the first time someone edits the body, so
        // one that fits the body is always left to follow it, and a change of order is reported.
        headers.RemoveAll(h => h.Name == "Content-Length" && h.Value == Length(bodySizeBytes) && h.Separator == HttpHeader.DefaultSeparator);
    }

    private static string Length(int bytes) => bytes.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary><c>authorization</c>, <c>proxyAuthorization</c>, <c>cookie</c>; a second of the same, <c>cookie2</c>.</summary>
    private static string VariableFor(string headerName, Dictionary<string, string> taken)
    {
        var parts = headerName.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Concat(parts.Select((p, i) => i == 0 ? p.ToLowerInvariant() : char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
        var variable = name;
        for (var n = 2; taken.ContainsKey(variable); n++)
        {
            variable = name + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return variable;
    }

    /// <summary>Text that Bruno, and INU from M10, would read as a <c>{{variable}}</c>.</summary>
    private static void NoteVariableLookalikes(string url, List<HttpHeader> headers, string body, List<string> notes)
    {
        var where = new List<string>();
        if (url.Contains("{{", StringComparison.Ordinal))
        {
            where.Add("URL");
        }

        where.AddRange(headers.Where(h => !SensitiveHeaders.Default.Contains(h.Name) && h.Value.Contains("{{", StringComparison.Ordinal)).Select(h => $"{h.Name} header").Distinct());
        if (body.Contains("{{", StringComparison.Ordinal))
        {
            where.Add("body");
        }

        if (where.Count > 0)
        {
            notes.Add($"Its {Join(where)} {(where.Count == 1 ? "has" : "have")} {{{{…}}}} in {(where.Count == 1 ? "it" : "them")}, which Bruno fills in from a variable. It was sent as written.");
        }
    }

    /// <summary>How the entry was sent that a collection request can't say.</summary>
    private static void NoteOptions(HistoryEntry entry, List<string> notes)
    {
        var options = entry.Options;
        if (options.AllowInvalidCertificates)
        {
            notes.Add("It was sent accepting an invalid TLS certificate (-k). A collection request can't say that; Bruno sets it for the whole app.");
        }

        if (options.FollowRedirects && options.KeepMethodOnRedirect)
        {
            notes.Add("It followed redirects keeping its -X method on every hop, as curl does. A collection request follows them as a browser does: a 303, or a 301 or 302 after a body, becomes a GET.");
        }

        if (entry.Exchanges.Count > 0 && entry.Exchanges[0].Proxy is { } proxy)
        {
            notes.Add($"It was sent through the proxy at {proxy.Authority} ({proxy.SettingName}). A collection request doesn't name a proxy; Bruno and INU each use their own setting.");
        }
    }

    /// <summary><c>A</c>, <c>A and B</c>, <c>A, B, and C</c>.</summary>
    internal static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + ", and " + items[^1],
    };
}
