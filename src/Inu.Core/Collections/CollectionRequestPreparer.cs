using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inu.Core.Collections.Yaml;
using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>What a header row is to a front end: an ordinary row, or one that follows the request.</summary>
public enum PreparedHeaderRole
{
    /// <summary>A header from the collection, a folder, or the request: sent exactly as written.</summary>
    Written,

    /// <summary>One of curl's visible defaults (User-Agent, Accept), or Bruno's Content-Type for the body.</summary>
    Default,

    /// <summary><c>Host</c>, following the URL.</summary>
    Host,

    /// <summary><c>Content-Length</c>, following the body.</summary>
    ContentLength,
}

public sealed record PreparedHeader(string Name, string Value, bool Enabled, PreparedHeaderRole Role);

/// <summary>
/// A collection request as INU will send it (decision 83): every header a visible row, the body as
/// bytes, the request's own settings as send options, and a note for each thing Bruno would do
/// that INU doesn't, so nothing differs silently.
/// </summary>
public sealed record PreparedRequest
{
    public required string Name { get; init; }

    public required string Method { get; init; }

    public required string Url { get; init; }

    public required IReadOnlyList<PreparedHeader> Headers { get; init; }

    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>Why the body can't be sent as Bruno would send it, when it can't; <see cref="Body"/> is then empty.</summary>
    public string? BodyProblem { get; init; }

    public required SendOptions Options { get; init; }

    /// <summary>What Bruno would do with this request that INU won't, one sentence each.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Where it came from, for people: "Orders API › Users › create-user.yml".</summary>
    public required string Source { get; init; }

    /// <summary>
    /// The request exactly as it goes on the wire: the enabled rows in order, Content-Length only
    /// with a body. A front end that shows the rows unchanged sends these same bytes.
    /// </summary>
    public RequestSpec ToRequestSpec() =>
        new(Method, Url, [.. Headers.Where(h => h.Enabled && !(h.Role == PreparedHeaderRole.ContentLength && Body.IsEmpty)).Select(h => new HttpHeader(h.Name, h.Value))], Body);
}

/// <summary>A prepared request, or why this one can't be sent from INU at all.</summary>
public sealed record PrepareResult(PreparedRequest? Request, string? Error);

public static partial class CollectionRequestPreparer
{
    /// <summary>Bruno's default for <c>maxRedirects</c> (<c>@usebruno/common</c>'s DEFAULT_MAX_REDIRECTS).</summary>
    public const int BrunoMaxRedirects = 5;

    private static readonly Dictionary<string, string> AuthNames = new(StringComparer.Ordinal)
    {
        ["basic"] = "Basic",
        ["bearer"] = "Bearer token",
        ["apikey"] = "API key",
        ["digest"] = "Digest",
        ["oauth1"] = "OAuth 1.0",
        ["oauth2"] = "OAuth 2.0",
        ["awsv4"] = "AWS Signature v4",
        ["ntlm"] = "NTLM",
        ["wsse"] = "WSSE",
        ["akamai-edgegrid"] = "Akamai EdgeGrid",
    };

    /// <summary>
    /// The request <paramref name="request"/> describes, with what its collection and folders give
    /// it. A file body is read here, through <paramref name="fileSystem"/>, so call this off the UI thread.
    /// </summary>
    public static async Task<PrepareResult> PrepareAsync(CollectionTree collection, CollectionRequest request, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (request.Kind is CollectionRequestKind.Grpc or CollectionRequestKind.WebSocket)
        {
            var what = request.Kind == CollectionRequestKind.Grpc ? "a gRPC request" : "a WebSocket request";
            return new PrepareResult(null, $"'{request.Name}' is {what}. INU sends HTTP and GraphQL requests only.");
        }

        var folders = request.Parent?.PathFromRoot().Skip(1).ToList() ?? [];
        var notes = new List<string>();
        var (body, bodyProblem, contentType) = await BodyAsync(collection, request, fileSystem, notes, cancellationToken).ConfigureAwait(false);

        var written = MergeHeaders(collection, folders, request);
        bool Names(string name) => written.Any(h => h.Enabled && h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        var url = FillPathParams(request.Url, request.Params);
        var authority = RequestUrl.TryParse(url, out var parsed, out _) ? parsed.Authority : "";
        var headers = new List<PreparedHeader>();
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddDefault(string name, string value, PreparedHeaderRole role)
        {
            if (!Names(name))
            {
                headers.Add(new PreparedHeader(name, value, true, role));
                defaults.Add(name);
            }
        }

        // curl's visible defaults and order, as a new tab and inu send start from; then the
        // request's headers; then framing and Bruno's Content-Type for the body.
        AddDefault("Host", authority, PreparedHeaderRole.Host);
        AddDefault("User-Agent", RequestDefaults.UserAgent, PreparedHeaderRole.Default);
        AddDefault("Accept", "*/*", PreparedHeaderRole.Default);
        headers.AddRange(written.Select(h => new PreparedHeader(h.Name, h.Value, h.Enabled, PreparedHeaderRole.Written)));
        AddDefault("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture), PreparedHeaderRole.ContentLength);
        if (contentType is not null)
        {
            AddDefault("Content-Type", contentType, PreparedHeaderRole.Default);
        }

        AddNotes(collection, folders, request, written, notes);
        var settings = request.Settings;
        return new PrepareResult(
            new PreparedRequest
            {
                Name = request.Name,
                Method = request.Method,
                Url = url,
                Headers = headers,
                Body = body,
                BodyProblem = bodyProblem,
                Options = SendOptions.Default with
                {
                    FollowRedirects = settings.FollowRedirects,
                    MaxRedirects = settings.MaxRedirects ?? BrunoMaxRedirects,
                    TimeoutMs = settings.TimeoutMs,
                    DefaultHeaderNames = defaults,
                },
                Notes = notes,
                Source = string.Join(" › ", new[] { collection.Name }.Concat(folders.Select(f => f.Name)).Append(Path.GetFileName(request.Path))),
            },
            null);
    }

    /// <summary>
    /// The collection's headers, then each folder's from the top down, then the request's own. A
    /// header set lower down replaces an enabled one of the same name from above, in that one's
    /// place (as Bruno's merge does); the request's own rows are all kept, duplicates included.
    /// </summary>
    internal static List<CollectionHeader> MergeHeaders(CollectionTree collection, IReadOnlyList<CollectionFolder> folders, CollectionRequest request)
    {
        var merged = new List<(CollectionHeader Header, int Level)>();
        var levels = new List<IReadOnlyList<CollectionHeader>> { collection.Defaults.Headers };
        levels.AddRange(folders.Select(f => f.Defaults.Headers));
        levels.Add(request.Headers);
        for (var level = 0; level < levels.Count; level++)
        {
            foreach (var header in levels[level])
            {
                var replaced = false;
                if (header.Enabled)
                {
                    for (var i = 0; i < merged.Count; i++)
                    {
                        var (existing, existingLevel) = merged[i];
                        if (existingLevel < level && existing.Enabled && existing.Name.Equals(header.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!replaced)
                            {
                                merged[i] = (header, level);
                                replaced = true;
                            }
                            else
                            {
                                merged.RemoveAt(i--);
                            }
                        }
                    }
                }

                if (!replaced)
                {
                    merged.Add((header, level));
                }
            }
        }

        return [.. merged.Select(m => m.Header).Where(h => h.Name.Length > 0 || h.Value.Length > 0)];
    }

    private static async Task<(ReadOnlyMemory<byte> Body, string? Problem, string? ContentType)> BodyAsync(
        CollectionTree collection, CollectionRequest request, IFileSystem fileSystem, List<string> notes, CancellationToken cancellationToken)
    {
        var body = request.Body;
        switch (body.Kind)
        {
            case CollectionBodyKind.Json:
                if (HasJsonComments(body.Data))
                {
                    notes.Add("Its JSON body has comments, which Bruno takes out before sending. INU sends the body as shown, comments included.");
                }

                // Bruno leaves Content-Type off an empty JSON body.
                return (Encoding.UTF8.GetBytes(body.Data), null, body.Data.Length > 0 ? "application/json" : null);
            case CollectionBodyKind.Text:
                return (Encoding.UTF8.GetBytes(body.Data), null, "text/plain");
            case CollectionBodyKind.Xml:
                return (Encoding.UTF8.GetBytes(body.Data), null, "application/xml");
            case CollectionBodyKind.Sparql:
                return (Encoding.UTF8.GetBytes(body.Data), null, "application/sparql-query");
            case CollectionBodyKind.FormUrlEncoded:
                return (Encoding.UTF8.GetBytes(FormUrlEncoding.Encode(body.Fields.Where(f => f.Enabled).Select(f => (f.Name, f.Value)))), null, "application/x-www-form-urlencoded");
            case CollectionBodyKind.GraphQL:
                return GraphQLBody(body) is { } graphQL
                    ? (graphQL, null, "application/json")
                    : (ReadOnlyMemory<byte>.Empty, "Its GraphQL variables aren't valid JSON, so there's no body to send. Fix them in Bruno or the file, or replace the body here.", null);
            case CollectionBodyKind.MultipartForm:
                return (ReadOnlyMemory<byte>.Empty, "Its body is a multipart form, which INU can't build yet. Replace the body to send something else.", null);
            case CollectionBodyKind.File:
                var selected = body.Files.FirstOrDefault(f => f.Selected);
                if (selected is null || selected.FilePath.Length == 0)
                {
                    // Bruno sends no body when no file is chosen.
                    return (ReadOnlyMemory<byte>.Empty, null, "application/octet-stream");
                }

                var path = Path.IsPathFullyQualified(selected.FilePath) ? selected.FilePath : Path.GetFullPath(Path.Join(collection.Directory, selected.FilePath));
                var contentType = selected.ContentType.Length > 0 ? selected.ContentType : "application/octet-stream";
                if (!fileSystem.FileExists(path))
                {
                    return (ReadOnlyMemory<byte>.Empty, $"Its body is the file {selected.FilePath}, which isn't there (INU looked for {path}).", contentType);
                }

                try
                {
                    return (await fileSystem.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false), null, contentType);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return (ReadOnlyMemory<byte>.Empty, $"Its body is the file {selected.FilePath}, which couldn't be read: {e.Message}", contentType);
                }

            default:
                return (ReadOnlyMemory<byte>.Empty, null, null);
        }
    }

    /// <summary>
    /// What Bruno sends for a GraphQL request: <c>JSON.stringify({ query, variables: JSON.parse(variables) })</c>,
    /// with comments taken out of the variables first. <c>null</c> when the variables aren't JSON.
    /// </summary>
    private static byte[]? GraphQLBody(CollectionBody body)
    {
        var variables = body.GraphQLVariables.Trim().Length == 0 ? "{}" : body.GraphQLVariables;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(variables, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var json = new StringBuilder("{\"query\":");
            JavaScriptJson.AppendString(json, body.GraphQLQuery);
            json.Append(",\"variables\":");
            JavaScriptJson.AppendValue(json, document.RootElement);
            json.Append('}');
            return Encoding.UTF8.GetBytes(json.ToString());
        }
    }

    private static bool HasJsonComments(string data)
    {
        if (!data.Contains("//", StringComparison.Ordinal) && !data.Contains("/*", StringComparison.Ordinal))
        {
            return false;
        }

        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(data), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment)
                {
                    return true;
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON INU can read (an unquoted {{variable}}, say): nothing to say about comments.
        }

        return false;
    }

    /// <summary>
    /// Bruno's path parameters: a path segment <c>:name</c> becomes the enabled parameter's value, as
    /// do <c>:name</c>s inside an OData segment such as <c>Users(:id)</c>. Blank values leave it as written.
    /// </summary>
    internal static string FillPathParams(string url, IReadOnlyList<CollectionParam> parameters)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter.Kind == CollectionParamKind.Path && parameter.Enabled && parameter.Value.Trim().Length > 0)
            {
                values.TryAdd(parameter.Name, parameter.Value);
            }
        }

        if (values.Count == 0)
        {
            return url;
        }

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        var pathStart = url.IndexOf('/', schemeEnd < 0 ? 0 : schemeEnd + 3);
        if (pathStart < 0)
        {
            return url;
        }

        var pathEnd = url.IndexOfAny(['?', '#'], pathStart);
        if (pathEnd < 0)
        {
            pathEnd = url.Length;
        }

        var segments = url[pathStart..pathEnd].Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.StartsWith(':') && values.TryGetValue(segment[1..], out var value))
            {
                segments[i] = value;
            }
            else if (ODataSegment().IsMatch(segment))
            {
                segments[i] = ODataParameter().Replace(segment, m =>
                {
                    var name = m.Groups[1].Value.TrimEnd('\'', ')', '"', '`').TrimStart('(', '\'', '"', '`');
                    return name.Length > 0 && values.TryGetValue(name, out var odata) ? m.Value.Replace(":" + m.Groups[1].Value, odata, StringComparison.Ordinal) : m.Value;
                });
            }
        }

        return url[..pathStart] + string.Join('/', segments) + url[pathEnd..];
    }

    private static void AddNotes(CollectionTree collection, IReadOnlyList<CollectionFolder> folders, CollectionRequest request, IReadOnlyList<CollectionHeader> headers, List<string> notes)
    {
        // Variables: INU sends {{name}} as written until variables and environments land.
        var text = new List<string> { request.Url };
        text.AddRange(headers.Where(h => h.Enabled).SelectMany(h => new[] { h.Name, h.Value }));
        text.Add(request.Body.Data);
        text.AddRange(request.Body.Fields.Where(f => f.Enabled).SelectMany(f => new[] { f.Name, f.Value }));
        text.Add(request.Body.GraphQLQuery);
        text.Add(request.Body.GraphQLVariables);
        text.AddRange(request.Params.Where(p => p.Enabled && p.Kind == CollectionParamKind.Path).Select(p => p.Value));
        var names = text.SelectMany(t => Variable().Matches(t)).Select(m => m.Value).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count > 0)
        {
            var shown = string.Join(", ", names.Take(4)) + (names.Count > 4 ? $", and {names.Count - 4} more" : "");
            notes.Add($"{shown} {(names.Count == 1 ? "is" : "are")} sent as written: INU doesn't fill in collection variables or environments yet.");
        }

        // Auth: the request's own, or what it inherits from the nearest folder that sets one, then the collection.
        var auth = request.Auth;
        string? from = null;
        if (auth.IsInherit)
        {
            auth = CollectionAuth.None;
            foreach (var folder in folders.AsEnumerable().Reverse())
            {
                if (folder.Defaults.Auth is { IsInherit: false } folderAuth)
                {
                    auth = folderAuth;
                    from = $"the folder '{folder.Name}'";
                    break;
                }
            }

            if (from is null && collection.Defaults.Auth is { IsInherit: false } collectionAuth)
            {
                auth = collectionAuth;
                from = "the collection";
            }
        }

        if (!auth.IsNone)
        {
            var name = AuthNames.GetValueOrDefault(auth.Mode, auth.Mode);
            var instead = auth.Mode switch
            {
                "basic" or "bearer" or "oauth2" => "; add an Authorization header to send it",
                "apikey" => "; add the key as a header or query parameter to send it",
                // Signatures and challenge-response schemes can't be typed in by hand.
                _ => "",
            };
            notes.Add($"Bruno would add its {name} auth{(from is null ? "" : $", set on {from}")}. INU doesn't apply collection auth yet, so it's sent without it{instead}.");
        }

        // Variables set at any level only matter where a {{name}} uses them, which the first note covers.
        var scripts = request.HasScripts || collection.Defaults.HasScripts || folders.Any(f => f.Defaults.HasScripts);
        if (scripts)
        {
            notes.Add(request.HasAssertions
                ? "Its scripts, tests, and assertions don't run: INU doesn't run Bruno's scripts."
                : "Its scripts and tests don't run: INU doesn't run Bruno's scripts.");
        }
        else if (request.HasAssertions)
        {
            notes.Add("Its assertions aren't checked: INU doesn't run Bruno's assertions.");
        }
    }

    [GeneratedRegex(@"\{\{[^{}]+\}\}")]
    private static partial Regex Variable();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+\([^)]*\)$")]
    private static partial Regex ODataSegment();

    [GeneratedRegex(@":([a-zA-Z_]\w*)")]
    private static partial Regex ODataParameter();
}

/// <summary><c>URLSearchParams.toString()</c>: the form encoding Bruno sends a form-urlencoded body in.</summary>
public static class FormUrlEncoding
{
    public static string Encode(IEnumerable<(string Name, string Value)> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var text = new StringBuilder();
        foreach (var (name, value) in fields)
        {
            if (text.Length > 0)
            {
                text.Append('&');
            }

            Append(text, name);
            text.Append('=');
            Append(text, value);
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, string value)
    {
        // The application/x-www-form-urlencoded byte serializer: alphanumerics and *-._ as they are,
        // space as +, everything else percent-encoded UTF-8 with lone surrogates as U+FFFD.
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '*' or '-' or '.' or '_')
            {
                text.Append(c);
                continue;
            }

            if (c == ' ')
            {
                text.Append('+');
                continue;
            }

            Rune rune;
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                rune = new Rune(c, value[++i]);
            }
            else
            {
                rune = Rune.IsValid(c) ? new Rune(c) : Rune.ReplacementChar;
            }

            var length = rune.EncodeToUtf8(utf8);
            for (var b = 0; b < length; b++)
            {
                text.Append('%').Append(utf8[b].ToString("X2", CultureInfo.InvariantCulture));
            }
        }
    }
}

/// <summary>JSON written as JavaScript's <c>JSON.stringify</c> writes it, so a GraphQL body is the bytes Bruno sends.</summary>
internal static class JavaScriptJson
{
    public static void AppendValue(StringBuilder json, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                json.Append('{');
                var first = true;
                foreach (var property in element.EnumerateObject())
                {
                    if (!first)
                    {
                        json.Append(',');
                    }

                    first = false;
                    AppendString(json, property.Name);
                    json.Append(':');
                    AppendValue(json, property.Value);
                }

                json.Append('}');
                break;
            case JsonValueKind.Array:
                json.Append('[');
                var firstItem = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!firstItem)
                    {
                        json.Append(',');
                    }

                    firstItem = false;
                    AppendValue(json, item);
                }

                json.Append(']');
                break;
            case JsonValueKind.String:
                AppendString(json, element.GetString()!);
                break;
            case JsonValueKind.Number:
                var number = double.Parse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
                json.Append(double.IsFinite(number) ? YamlCoreSchema.FormatNumber(number) : "null");
                break;
            case JsonValueKind.True:
                json.Append("true");
                break;
            case JsonValueKind.False:
                json.Append("false");
                break;
            default:
                json.Append("null");
                break;
        }
    }

    public static void AppendString(StringBuilder json, string value)
    {
        json.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': json.Append("\\\""); break;
                case '\\': json.Append("\\\\"); break;
                case '\b': json.Append("\\b"); break;
                case '\f': json.Append("\\f"); break;
                case '\n': json.Append("\\n"); break;
                case '\r': json.Append("\\r"); break;
                case '\t': json.Append("\\t"); break;
                default:
                    var lone = (char.IsHighSurrogate(c) && !(i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])))
                        || (char.IsLowSurrogate(c) && !(i > 0 && char.IsHighSurrogate(value[i - 1])));
                    if (c < 0x20 || lone)
                    {
                        json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        json.Append(c);
                    }

                    break;
            }
        }

        json.Append('"');
    }
}
