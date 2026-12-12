using System.Globalization;
using System.Text;
using System.Text.Json;
using Inu.Core.Auth;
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

    /// <summary>The header the request's auth adds (decision 130): Basic, Bearer, or an API key's.</summary>
    Auth,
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

    /// <summary>The <c>{{references}}</c> nothing set, which are sent as written (decision 123), as typed between the braces.</summary>
    public IReadOnlyList<string> UndefinedVariables { get; init; } = [];

    /// <summary>The environment's secrets this request uses, whose values Bruno keeps outside the file, so they're sent empty.</summary>
    public IReadOnlyList<string> EmptySecrets { get; init; } = [];

    /// <summary>
    /// Which <c>{{references}}</c> to mark where the request is written, with the variables it was
    /// prepared with (decision 128). The same for any text of the request: a collection tab asks it
    /// about each field as it's edited.
    /// </summary>
    public UndefinedReferences UndefinedReferences { get; init; } = UndefinedReferences.None;

    /// <summary>
    /// The headers the request's auth adds, whose values are secrets: output that travels further
    /// than the user's machine, such as <c>--json-result</c>, leaves their values out (PLAN §4.3).
    /// </summary>
    public IReadOnlyList<string> SecretHeaders { get; init; } = [];

    /// <summary>The query parameter an API key's auth adds to the URL, whose value is a secret, as <see cref="SecretHeaders"/>.</summary>
    public IReadOnlyList<string> SecretQueryParameters { get; init; } = [];

    /// <summary>
    /// The OAuth 2.0 client-credentials grant whose token the request still needs (decision 133),
    /// filled in; <c>null</c> when it needs none. A front end gets the token with
    /// <see cref="OAuth2Tokens.GetAsync"/> and sends <see cref="WithOAuth2Token"/>'s request.
    /// </summary>
    public OAuth2ClientCredentials? OAuth2 { get; init; }

    /// <summary>
    /// The request with <see cref="OAuth2"/>'s token where its auth puts it, as Bruno's CLI puts it:
    /// <c>Authorization</c>, with its prefix, in place of the first enabled header of that name
    /// (others of the name aren't sent) or after the request's own headers; or the query parameter,
    /// set as <c>URLSearchParams.set</c> sets it. <c>null</c> sends it without a token, as Bruno does
    /// when it has none. Either way, the result needs no token.
    /// </summary>
    public PreparedRequest WithOAuth2Token(string? token)
    {
        if (OAuth2 is not { } auth || token is null)
        {
            return this with { OAuth2 = null };
        }

        if (auth.TokenPlacement == OAuth2TokenPlacement.Query)
        {
            return this with
            {
                OAuth2 = null,
                Url = CollectionRequestPreparer.SetQueryParameter(Url, auth.QueryKey, token),
                SecretQueryParameters = [.. SecretQueryParameters, auth.QueryKey],
            };
        }

        var header = new PreparedHeader("Authorization", $"{auth.HeaderPrefix} {token}".Trim(), true, PreparedHeaderRole.Auth);
        var headers = Headers.ToList();
        var first = headers.FindIndex(IsAuthorization);
        if (first < 0)
        {
            var at = headers.FindLastIndex(h => h.Role is PreparedHeaderRole.Written or PreparedHeaderRole.Auth) + 1;
            if (at == 0)
            {
                at = headers.FindIndex(h => h.Role == PreparedHeaderRole.ContentLength || (h.Role == PreparedHeaderRole.Default && h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)));
            }

            headers.Insert(at < 0 ? headers.Count : at, header);
        }
        else
        {
            headers[first] = header;
            for (var i = headers.Count - 1; i > first; i--)
            {
                if (IsAuthorization(headers[i]))
                {
                    headers.RemoveAt(i);
                }
            }
        }

        return this with { OAuth2 = null, Headers = headers, SecretHeaders = [.. SecretHeaders, header.Name] };

        static bool IsAuthorization(PreparedHeader h) =>
            h.Enabled && h.Role is PreparedHeaderRole.Written or PreparedHeaderRole.Auth && h.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a tab opened from <paramref name="other"/> would show and send exactly what one
    /// opened from this does: the method, URL, every row, the body, and the options. The name,
    /// where it came from, and the notes aren't compared; a tab takes those without a reload (decision 96).
    /// </summary>
    public bool SendsSameAs(PreparedRequest other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Method == other.Method
            && Url == other.Url
            && Headers.SequenceEqual(other.Headers)
            && Body.Span.SequenceEqual(other.Body.Span)
            && BodyProblem == other.BodyProblem
            && Equals(OAuth2, other.OAuth2)
            && SameOptions(Options, other.Options);

        static bool SameOptions(SendOptions a, SendOptions b) =>
            a.FollowRedirects == b.FollowRedirects
            && a.KeepMethodOnRedirect == b.KeepMethodOnRedirect
            && a.MaxRedirects == b.MaxRedirects
            && a.TimeoutMs == b.TimeoutMs
            && a.AllowInvalidCertificates == b.AllowInvalidCertificates
            && a.DecodeContent == b.DecodeContent
            && a.DefaultHeaderNames.SetEquals(b.DefaultHeaderNames)
            && Equals(a.Proxy, b.Proxy);
    }

    /// <summary>
    /// The request exactly as it goes on the wire: the enabled rows in order, Content-Length only
    /// with a body. A front end that shows the rows unchanged sends these same bytes.
    /// </summary>
    public RequestSpec ToRequestSpec() =>
        new(Method, Url, [.. Headers.Where(h => h.Enabled && !(h.Role == PreparedHeaderRole.ContentLength && Body.IsEmpty)).Select(h => new HttpHeader(h.Name, h.Value))], Body);
}

/// <summary>
/// A header a collection tab shows read-only above the request's own (decision 105): one INU adds
/// (decision 83), or one the collection or a folder gives the request.
/// </summary>
/// <param name="From">Where it comes from, for people: "INU", the collection's name, or a folder's.</param>
/// <param name="Replaced">A header of the same name lower down is sent in its place, so this one isn't.</param>
/// <param name="Enabled">Off when turned off where it's set, or, for one INU adds, when the request's omitHeaders setting leaves it out.</param>
public sealed record InheritedHeader(string Name, string Value, bool Enabled, string From, bool Replaced)
{
    /// <summary>The header the request's auth adds, its own or inherited (decision 130); sent in place of any header of its name.</summary>
    public bool IsAuth { get; init; }

    /// <summary>Turned off, left out, or replaced: shown, and not sent.</summary>
    public bool NotSent => !Enabled || Replaced;
}

/// <summary>A prepared request, or why this one can't be sent from INU at all.</summary>
public sealed record PrepareResult(PreparedRequest? Request, string? Error);

public static class CollectionRequestPreparer
{
    /// <summary>
    /// The file a file body sends, when one is chosen: its path as written, relative to the
    /// collection's directory. A change to it changes what the request sends (decision 96).
    /// </summary>
    public static string? BodyFilePath(string collectionDirectory, CollectionBody body)
    {
        ArgumentNullException.ThrowIfNull(collectionDirectory);
        ArgumentNullException.ThrowIfNull(body);
        if (body.Kind != CollectionBodyKind.File || body.Files.FirstOrDefault(f => f.Selected) is not { FilePath.Length: > 0 } selected)
        {
            return null;
        }

        return BodyFilePath(collectionDirectory, selected);
    }

    private static string BodyFilePath(string collectionDirectory, CollectionBodyFile file) =>
        Path.IsPathFullyQualified(file.FilePath) ? file.FilePath : Path.GetFullPath(Path.Join(collectionDirectory, file.FilePath));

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
    public static Task<PrepareResult> PrepareAsync(CollectionTree collection, CollectionRequest request, IFileSystem fileSystem, CancellationToken cancellationToken) =>
        PrepareAsync(collection, request, fileSystem, VariableSources.None, cancellationToken);

    /// <summary>
    /// The request <paramref name="request"/> describes, with what its collection and folders give
    /// it, its <c>{{variables}}</c> filled in from them, the collection's <c>.env</c>, and
    /// <paramref name="variables"/> (decision 123). A file body and <c>.env</c> are read here, through
    /// <paramref name="fileSystem"/>, so call this off the UI thread.
    /// </summary>
    public static async Task<PrepareResult> PrepareAsync(
        CollectionTree collection, CollectionRequest request, IFileSystem fileSystem, VariableSources variables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(variables);
        if (request.Kind is CollectionRequestKind.Grpc or CollectionRequestKind.WebSocket)
        {
            var what = request.Kind == CollectionRequestKind.Grpc ? "a gRPC request" : "a WebSocket request";
            return new PrepareResult(null, $"'{request.Name}' is {what}. INU sends HTTP and GraphQL requests only.");
        }

        var folders = request.Parent?.PathFromRoot().Skip(1).ToList() ?? [];
        var notes = new List<string>();
        var (dotEnv, dotEnvProblem) = await ReadDotEnvAsync(collection, fileSystem, cancellationToken).ConfigureAwait(false);
        var resolver = VariableResolver.For(collection, folders, request, variables, dotEnv);

        // Bruno fills in the URL, then the path parameters' values, then puts those into the path.
        var url = FillPathParams(
            resolver.Resolve(request.Url),
            [.. request.Params.Select(p => p.Enabled && p.Kind == CollectionParamKind.Path ? p with { Value = resolver.Resolve(p.Value) } : p)]);
        var (body, bodyProblem, contentType) = await BodyAsync(collection, request, resolver, fileSystem, notes, cancellationToken).ConfigureAwait(false);

        // Headers are merged as written, then each one sent is filled in, its name too.
        var merged = MergeHeaders(collection, folders, request);
        var own = merged.Select(h => request.Headers.Any(r => ReferenceEquals(r, h))).ToList();
        var written = merged
            .Select(h => h.Enabled ? h with { Name = resolver.Resolve(h.Name), Value = resolver.Resolve(h.Value) } : h)
            .ToList();
        var authNotes = new List<string>();
        var auth = ApplyAuth(EffectiveAuth(collection, folders, request), resolver, url, written, own, authNotes);
        url = auth.Url;
        bool Names(string name) => written.Any(h => h.Enabled && h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        var authority = RequestUrl.TryParse(url, out var parsed, out _) ? parsed.Authority : "";
        var headers = new List<PreparedHeader>();
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var omitted = new List<string>();
        void AddDefault(string name, string value, PreparedHeaderRole role, bool omittable = false)
        {
            if (!Names(name))
            {
                var omit = omittable && Omits(request, name);
                headers.Add(new PreparedHeader(name, value, !omit, role));
                defaults.Add(name);
                if (omit)
                {
                    omitted.Add(name);
                }
            }
        }

        // curl's visible defaults and order, as a new tab and inu send start from; then the
        // request's headers; then framing and Bruno's Content-Type for the body.
        AddDefault("Host", authority, PreparedHeaderRole.Host);
        AddDefault("User-Agent", RequestDefaults.UserAgent, PreparedHeaderRole.Default, omittable: true);
        AddDefault("Accept", "*/*", PreparedHeaderRole.Default, omittable: true);
        headers.AddRange(written.Select(h => new PreparedHeader(h.Name, h.Value, h.Enabled, ReferenceEquals(h, auth.Header) ? PreparedHeaderRole.Auth : PreparedHeaderRole.Written)));
        AddDefault("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture), PreparedHeaderRole.ContentLength);
        if (contentType is not null)
        {
            AddDefault("Content-Type", contentType, PreparedHeaderRole.Default);
        }

        AddVariableNotes(resolver, variables, dotEnvProblem, notes);
        AddOmitNotes(request, omitted, keepsContentLength: !body.IsEmpty && !Names("Content-Length") && Omits(request, "Content-Length"), notes);
        notes.AddRange(authNotes);
        AddNotes(collection, folders, request, notes);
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
                UndefinedVariables = resolver.Undefined,
                EmptySecrets = resolver.EmptySecrets,
                UndefinedReferences = new UndefinedReferences(resolver),
                SecretHeaders = auth.Header is { } secret ? [secret.Name] : [],
                SecretQueryParameters = auth.QueryParameter is { } parameter ? [parameter] : [],
                OAuth2 = auth.OAuth2,
            },
            null);
    }

    /// <summary>The auth a request is sent with, and where it's set when it's inherited: "the folder 'Users'" or "the collection".</summary>
    /// <param name="FromName">The folder's or collection's own name, for a row's "from" column.</param>
    private readonly record struct EffectiveAuthResult(CollectionAuth Auth, string? From, string? FromName);

    /// <summary>
    /// The auth Bruno sends a request with, as <c>@usebruno/cli</c> 4.4.0's <c>mergeAuth</c> works it
    /// out: the request's own, unless it's <c>inherit</c>; then the deepest folder whose auth is
    /// neither <c>none</c> nor <c>inherit</c>, else the collection's. A folder set to <c>none</c>
    /// passes its parent's auth down; only the collection's <c>none</c> means none.
    /// </summary>
    private static EffectiveAuthResult EffectiveAuth(CollectionTree collection, IReadOnlyList<CollectionFolder> folders, CollectionRequest request)
    {
        return request.Auth.IsInherit ? InheritedAuth(collection, folders) : new(request.Auth, null, null);
    }

    /// <summary>The auth a request set to <c>inherit</c> gets, as <see cref="EffectiveAuth"/> finds it.</summary>
    private static EffectiveAuthResult InheritedAuth(CollectionTree collection, IReadOnlyList<CollectionFolder> folders)
    {
        foreach (var folder in folders.AsEnumerable().Reverse())
        {
            if (folder.Defaults.Auth is { IsNone: false, IsInherit: false } folderAuth)
            {
                return new(folderAuth, $"the folder '{folder.Name}'", folder.Name);
            }
        }

        return collection.Defaults.Auth is { IsNone: false, IsInherit: false } collectionAuth
            ? new(collectionAuth, "the collection", collection.Name)
            : new(CollectionAuth.None, null, null);
    }

    private readonly record struct AppliedAuth(string Url, CollectionHeader? Header, string? QueryParameter, OAuth2ClientCredentials? OAuth2 = null);

    /// <summary>
    /// Adds what the request's auth sends, its fields' <c>{{variables}}</c> filled in as Bruno fills
    /// them in (decision 130): Basic and Bearer as <c>Authorization</c>, an API key as a header or a
    /// query parameter. The header goes in <paramref name="written"/>, in place of the first enabled
    /// header of its name (any others of that name aren't sent), or after them all, as Bruno's
    /// assignment to its headers puts it. Every other mode gets a note saying it isn't applied.
    /// </summary>
    private static AppliedAuth ApplyAuth(
        EffectiveAuthResult effective, VariableResolver resolver, string url, List<CollectionHeader> written, List<bool> own, List<string> notes)
    {
        var (auth, from, _) = effective;
        if (auth.IsNone || auth.IsInherit)
        {
            return new(url, null, null);
        }

        var name = AuthNames.GetValueOrDefault(auth.Mode, auth.Mode);
        var its = $"Its {name} auth{(from is null ? "" : $" (set on {from})")}";
        switch (auth.Mode)
        {
            case "basic":
                // Bruno 4.4 fills in each field (missing is empty) and encodes "username:password" as UTF-8.
                var credentials = resolver.Resolve(auth.Username ?? "") + ":" + resolver.Resolve(auth.Password ?? "");
                return new(url, Place(new CollectionHeader("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)), true)), null);
            case "bearer":
                return new(url, Place(new CollectionHeader("Authorization", "Bearer " + resolver.Resolve(auth.Token ?? ""), true)), null);
            case "apikey":
                var key = resolver.Resolve(auth.Key ?? "");
                if (auth.Placement is not ("header" or "queryparams"))
                {
                    notes.Add($"{its} doesn't say where its key goes{(auth.Placement is { Length: > 0 } placement ? $" ('{placement}' is neither header nor queryparams)" : "")}, so Bruno adds nothing for it, and neither does INU. Choose header or query parameter in Bruno, or set placement in the file.");
                    return new(url, null, null);
                }

                if (key.Length == 0)
                {
                    notes.Add($"{its} names no key, so INU adds nothing for it. Give it a key in Bruno or the file.");
                    return new(url, null, null);
                }

                if (auth.Placement == "header")
                {
                    if (auth.Value is null)
                    {
                        // filestore reads a YAML file's empty value as null, and axios leaves a null header out.
                        notes.Add($"{its} has no value, so {key} isn't sent, as Bruno leaves it out. Give it a value in Bruno or the file.");
                        return new(url, null, null);
                    }

                    return new(url, Place(new CollectionHeader(key, resolver.Resolve(auth.Value), true)), null);
                }

                // URLSearchParams.set turns a YAML file's empty value, null, into the text "null".
                var value = auth.Value is null ? "null" : resolver.Resolve(auth.Value);
                notes.Add(auth.Value is null
                    ? $"{its} has no value, so {key}=null is added to the URL's query, as Bruno adds it. Give it a value in Bruno or the file."
                    : $"{its} adds {key} to the URL's query when it's sent, as Bruno does.");
                return new(SetQueryParameter(url, key, value), null, key);
            case "oauth2":
                return new(url, null, null, OAuth2(auth.OAuth2, from, resolver, written, own, notes, its));
            default:
                notes.Add($"Bruno would add its {name} auth{(from is null ? "" : $", set on {from}")}. INU doesn't apply {name} auth yet, so it's sent without it.");
                return new(url, null, null);
        }

        CollectionHeader Place(CollectionHeader header)
        {
            var first = -1;
            var replacesOwn = false;
            for (var i = 0; i < written.Count; i++)
            {
                if (!written[i].Enabled || !written[i].Name.Equals(header.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                replacesOwn |= own[i];
                if (first < 0)
                {
                    first = i;
                    written[i] = header;
                    own[i] = false;
                }
                else
                {
                    written.RemoveAt(i);
                    own.RemoveAt(i);
                    i--;
                }
            }

            if (first < 0)
            {
                written.Add(header);
                own.Add(false);
            }

            if (replacesOwn)
            {
                notes.Add($"{its} sends {header.Name} in place of the request's own {header.Name} header, as Bruno does.");
            }

            return header;
        }
    }

    /// <summary>
    /// OAuth 2.0's client-credentials grant with its fields filled in, as Bruno's CLI fills them in
    /// (decision 133), for the front end to get a token with before sending. What Bruno's CLI can't
    /// get a token for (no token URL, no client id, a token placed nowhere) is sent without one, as
    /// Bruno sends it, and said; another grant is a note.
    /// </summary>
    private static OAuth2ClientCredentials? OAuth2(
        CollectionOAuth2? oauth, string? from, VariableResolver resolver, List<CollectionHeader> written, List<bool> own, List<string> notes, string its)
    {
        switch (oauth?.GrantType)
        {
            case "client_credentials":
                break;
            case "password":
                notes.Add($"{its} gets a token with the password grant, which INU doesn't apply yet, so it's sent without one. Add an Authorization header to send a token.");
                return null;
            case "authorization_code" or "implicit":
                notes.Add($"{its} gets a token with the {(oauth.GrantType == "implicit" ? "implicit" : "authorization code")} grant, which needs a browser: Bruno's CLI sends it without a token, and so does INU. Add an Authorization header to send one.");
                return null;
            default:
                notes.Add($"{its} names no grant type Bruno knows, so Bruno sends it without a token, and so does INU. Choose client credentials in Bruno, or set its grant in the file.");
                return null;
        }

        string Fill(string? text) => resolver.Resolve(text ?? "");
        var tokenUrl = Fill(oauth.AccessTokenUrl);
        var clientId = Fill(oauth.ClientId);
        if (tokenUrl.Length == 0)
        {
            notes.Add($"{its} has no access token URL, so Bruno can't get a token and sends it without one, and so does INU. Give it one in Bruno or the file.");
            return null;
        }

        if (clientId.Length == 0)
        {
            notes.Add($"{its} has no client id, so Bruno can't get a token and sends it without one, and so does INU. Give it one in Bruno or the file.");
            return null;
        }

        var placement = Fill(oauth.TokenPlacement);
        if (placement is not ("header" or "url"))
        {
            notes.Add($"{its} doesn't say where its token goes{(placement.Length > 0 ? $" ('{placement}' is neither header nor url)" : "")}, so Bruno sends it without the token, and so does INU, without asking for one. Choose header or URL in Bruno, or set its token placement in the file.");
            return null;
        }

        if (placement == "header" && written.Where((h, i) => h.Enabled && own[i] && h.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)).Any())
        {
            notes.Add($"{its} sends Authorization in place of the request's own Authorization header, as Bruno does.");
        }

        List<OAuth2Parameter> Parameters(IReadOnlyList<OAuth2Parameter> parameters) =>
            [.. parameters.Select(p => p.Enabled ? p with { Name = resolver.Resolve(p.Name), Value = resolver.Resolve(p.Value) } : p)];

        return new OAuth2ClientCredentials
        {
            TokenUrl = tokenUrl,
            RefreshTokenUrl = Fill(oauth.RefreshTokenUrl),
            ClientId = clientId,
            ClientSecret = Fill(oauth.ClientSecret),
            Scope = Fill(oauth.Scope),
            CredentialsInHeader = Fill(oauth.CredentialsPlacement) == "basic_auth_header",
            TokenPlacement = placement == "url" ? OAuth2TokenPlacement.Query : OAuth2TokenPlacement.Header,
            HeaderPrefix = Fill(oauth.TokenHeaderPrefix),
            QueryKey = Fill(oauth.TokenQueryKey),
            AutoFetchToken = oauth.AutoFetchToken,
            AutoRefreshToken = oauth.AutoRefreshToken,
            TokenParameters = Parameters(oauth.TokenParameters),
            RefreshParameters = Parameters(oauth.RefreshParameters),
            From = from,
        };
    }

    /// <summary>
    /// <paramref name="url"/> with the query parameter <paramref name="name"/> set as
    /// <c>URLSearchParams.set</c> sets it: the first pair of that name (compared decoded) takes the
    /// new value and the others go, or the pair is added at the end. The pair is form-encoded, as
    /// Bruno's is; every other part of the URL stays as written (decision 83).
    /// </summary>
    internal static string SetQueryParameter(string url, string name, string value)
    {
        var pair = FormUrlEncoding.Encode([(name, value)]);
        var fragment = url.IndexOf('#', StringComparison.Ordinal);
        var end = fragment < 0 ? url.Length : fragment;
        var question = url.IndexOf('?', StringComparison.Ordinal);
        if (question < 0 || question > end)
        {
            return url[..end] + "?" + pair + url[end..];
        }

        var query = url[(question + 1)..end];
        if (query.Length == 0)
        {
            return url[..end] + pair + url[end..];
        }

        var kept = new List<string>();
        var set = false;
        foreach (var segment in query.Split('&'))
        {
            var equals = segment.IndexOf('=', StringComparison.Ordinal);
            if (segment.Length > 0 && FormUrlEncoding.Decode(equals < 0 ? segment : segment[..equals]) == name)
            {
                if (!set)
                {
                    kept.Add(pair);
                    set = true;
                }

                continue;
            }

            kept.Add(segment);
        }

        if (!set)
        {
            if (kept.Count > 0 && kept[^1].Length == 0)
            {
                kept[^1] = pair;
            }
            else
            {
                kept.Add(pair);
            }
        }

        return url[..(question + 1)] + string.Join('&', kept) + url[end..];
    }

    /// <summary>
    /// The headers a collection tab shows above the request's own rows (decision 105): the ones INU
    /// adds, with where their values come from, and the collection's and each folder's, marked when
    /// a header lower down replaces them. Reads no file, so it is cheap enough to follow every edit.
    /// </summary>
    public static IReadOnlyList<InheritedHeader> InheritedHeaders(CollectionTree collection, CollectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        var folders = request.Parent?.PathFromRoot().Skip(1).ToList() ?? [];
        var merged = MergeHeaders(collection, folders, request);
        var authRow = AuthRow(collection, folders, request);
        bool Names(string name) => merged.Any(h => h.Enabled && h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            || authRow?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true;

        var rows = new List<InheritedHeader>();
        void AddDefault(string name, string value, bool omittable = false)
        {
            if (!Names(name))
            {
                rows.Add(new InheritedHeader(name, value, !(omittable && Omits(request, name)), ProductInfo.Name, false));
            }
        }

        var url = FillPathParams(request.Url, request.Params);
        AddDefault("Host", RequestUrl.TryParse(url, out var parsed, out _) ? parsed.Authority : "from the URL");
        AddDefault("User-Agent", RequestDefaults.UserAgent, omittable: true);
        AddDefault("Accept", "*/*", omittable: true);
        var levels = new List<(IReadOnlyList<CollectionHeader> Headers, string From)> { (collection.Defaults.Headers, collection.Name) };
        levels.AddRange(folders.Select(f => (f.Defaults.Headers, f.Name)));
        foreach (var (headers, from) in levels)
        {
            foreach (var header in headers.Where(h => h.Name.Length > 0 || h.Value.Length > 0))
            {
                var replaced = !merged.Any(m => ReferenceEquals(m, header))
                    || authRow?.Name.Equals(header.Name, StringComparison.OrdinalIgnoreCase) == true;
                rows.Add(new InheritedHeader(header.Name, header.Value, header.Enabled, from, header.Enabled && replaced));
            }
        }

        if (authRow is not null)
        {
            rows.Add(authRow);
        }

        AddDefault("Content-Length", "from the body; not sent without one");
        if (BodyContentType(request.Body) is { } contentType)
        {
            AddDefault("Content-Type", contentType);
        }

        return rows;
    }

    /// <summary>
    /// What a request in <paramref name="request"/>'s folder gets when its auth is <c>inherit</c>,
    /// for a collection tab's Auth to say (decision 135): the mode and where it's set, or that
    /// nothing above it sets one.
    /// </summary>
    public static string InheritedAuthSummary(CollectionTree collection, CollectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        var folders = request.Parent?.PathFromRoot().Skip(1).ToList() ?? [];
        var (auth, from, _) = InheritedAuth(collection, folders);
        if (auth.IsNone)
        {
            return "Nothing to inherit: neither the collection nor a folder above this request sets auth, so none is sent.";
        }

        var name = AuthNames.GetValueOrDefault(auth.Mode, auth.Mode);
        return CollectionAuthModes.IsEditable(auth.Mode) || auth.Mode == "oauth2"
            ? $"Uses the {name} auth set on {from}."
            : $"Uses the {name} auth set on {from}, which INU doesn't apply yet: it's sent without it.";
    }

    /// <summary>
    /// The header the request's auth adds, as written, for a collection tab to show: a Bearer
    /// token or an API key as its file has it; Basic as sent when its fields are plain text, or as
    /// <c>Basic base64(username:password)</c> while they hold <c>{{variables}}</c>, so they can be
    /// seen and marked. <c>null</c> when the auth adds no header.
    /// </summary>
    private static InheritedHeader? AuthRow(CollectionTree collection, IReadOnlyList<CollectionFolder> folders, CollectionRequest request)
    {
        var (auth, _, fromName) = EffectiveAuth(collection, folders, request);
        var name = AuthNames.GetValueOrDefault(auth.Mode, auth.Mode);
        var source = fromName is null ? name + " auth" : $"{name} auth, {fromName}";
        (string Name, string Value)? header = auth.Mode switch
        {
            "basic" when $"{auth.Username}{auth.Password}".Contains("{{", StringComparison.Ordinal) => ("Authorization", $"Basic base64({auth.Username}:{auth.Password})"),
            "basic" => ("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}"))),
            "bearer" => ("Authorization", "Bearer " + auth.Token),
            "apikey" when auth.Placement == "header" && auth.Key is { Length: > 0 } key && auth.Value is { } value => (key, value),
            // The token isn't known until it's sent: the row says where it comes from (decision 133).
            "oauth2" when auth.OAuth2 is { GrantType: "client_credentials", TokenPlacement: "header", AccessTokenUrl.Length: > 0, ClientId.Length: > 0 } oauth =>
                ("Authorization", $"{oauth.TokenHeaderPrefix} <token from {oauth.AccessTokenUrl}>".TrimStart()),
            _ => null,
        };
        return header is var (headerName, headerValue) ? new InheritedHeader(headerName, headerValue, true, source, false) { IsAuth = true } : null;
    }

    /// <summary>
    /// Whether the request's <c>settings.omitHeaders</c> names <paramref name="name"/> (decision 120).
    /// Bruno leaves such a header out only when it would add it itself: User-Agent and Accept here;
    /// a header the request, a folder, or the collection sets, and Bruno's Content-Type for the body,
    /// are the request's own to Bruno and stay; Host always stays.
    /// </summary>
    private static bool Omits(CollectionRequest request, string name) =>
        request.OmitHeaders.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void AddOmitNotes(CollectionRequest request, List<string> omitted, bool keepsContentLength, List<string> notes)
    {
        if (omitted.Count > 0)
        {
            var names = string.Join(" and ", omitted);
            notes.Add(omitted.Count == 1
                ? $"{names} isn't sent: the request's omitHeaders setting leaves it out, as Bruno does. Add a header of the request's own named {names} to send one."
                : $"{names} aren't sent: the request's omitHeaders setting leaves them out, as Bruno does. Add a header of the request's own with either name to send it.");
        }

        // Bruno would leave Content-Length off and let Node frame the body as it chooses. INU sends a
        // body only with a length the headers state (decision 27), so the row stays, and this says so.
        if (keepsContentLength)
        {
            var listed = request.OmitHeaders.First(n => n.Equals("Content-Length", StringComparison.OrdinalIgnoreCase));
            notes.Add($"The request's omitHeaders setting lists {listed}, which INU sends anyway: it tells the server where the body ends. Bruno would leave it out.");
        }
    }

    /// <summary>The <c>Content-Type</c> Bruno adds for a body of this type when no header names one.</summary>
    private static string? BodyContentType(CollectionBody body) => body.Kind switch
    {
        // Bruno leaves Content-Type off an empty JSON body.
        CollectionBodyKind.Json => body.Data.Length > 0 ? "application/json" : null,
        CollectionBodyKind.Text => "text/plain",
        CollectionBodyKind.Xml => "application/xml",
        CollectionBodyKind.Sparql => "application/sparql-query",
        CollectionBodyKind.FormUrlEncoded => "application/x-www-form-urlencoded",
        CollectionBodyKind.GraphQL => "application/json",
        CollectionBodyKind.File => body.Files.FirstOrDefault(f => f.Selected) is { ContentType.Length: > 0 } file ? file.ContentType : "application/octet-stream",
        _ => null,
    };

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
        CollectionTree collection, CollectionRequest request, VariableResolver resolver, IFileSystem fileSystem, List<string> notes, CancellationToken cancellationToken)
    {
        var body = request.Body;
        switch (body.Kind)
        {
            case CollectionBodyKind.Json:
                if (HasJsonComments(body.Data))
                {
                    notes.Add("Its JSON body has comments, which Bruno takes out before sending. INU sends the body as shown, comments included.");
                }

                return (Encoding.UTF8.GetBytes(resolver.Resolve(body.Data)), null, BodyContentType(body));
            case CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql:
                return (Encoding.UTF8.GetBytes(resolver.Resolve(body.Data)), null, BodyContentType(body));
            case CollectionBodyKind.FormUrlEncoded:
                // Bruno fills in each field's value, not its name.
                return (Encoding.UTF8.GetBytes(FormUrlEncoding.Encode(body.Fields.Where(f => f.Enabled).Select(f => (f.Name, resolver.Resolve(f.Value))))), null, BodyContentType(body));
            case CollectionBodyKind.GraphQL:
                // The query and the variables' text are filled in first, and the variables parsed after (Bruno's #884).
                return GraphQLBody(body with { GraphQLQuery = resolver.Resolve(body.GraphQLQuery), GraphQLVariables = resolver.Resolve(body.GraphQLVariables) }) is { } graphQL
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

                var path = BodyFilePath(collection.Directory, selected);
                var contentType = selected.ContentType.Length > 0 ? selected.ContentType : "application/octet-stream";
                if (!fileSystem.FileExists(path))
                {
                    return (ReadOnlyMemory<byte>.Empty, $"Its body is the file {selected.FilePath}, which isn't there (INU looked for {path}).", contentType);
                }

                try
                {
                    return (await fileSystem.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false), null, contentType);
                }
                catch (Exception e) when (FileFailure.IsExpected(e))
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
            else if (IsODataSegment(segment))
            {
                segments[i] = ReplaceODataParameters(segment, parameter =>
                {
                    var name = parameter.TrimEnd('\'', ')', '"', '`').TrimStart('(', '\'', '"', '`');
                    return name.Length > 0 && values.TryGetValue(name, out var odata) ? odata : null;
                });
            }
        }

        return url[..pathStart] + string.Join('/', segments) + url[pathEnd..];
    }

    private static void AddNotes(CollectionTree collection, IReadOnlyList<CollectionFolder> folders, CollectionRequest request, List<string> notes)
    {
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

    /// <summary>The collection's <c>.env</c>, read as Bruno reads it, or nothing; and why it couldn't be read, when it couldn't.</summary>
    private static async Task<(IReadOnlyDictionary<string, string> Values, string? Problem)> ReadDotEnvAsync(
        CollectionTree collection, IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var path = Path.Join(collection.Directory, DotEnv.FileName);
        if (!fileSystem.FileExists(path))
        {
            return (new Dictionary<string, string>(), null);
        }

        var (text, error) = await DirectoryLayout.ReadTextAsync(fileSystem, path, cancellationToken).ConfigureAwait(false);
        return text is null
            ? (new Dictionary<string, string>(), $"The collection's .env file couldn't be read ({error}), so no {{{{process.env.…}}}} is filled in from it.")
            : (DotEnv.Parse(text), null);
    }

    /// <summary>What filling in the variables left undone, one sentence each (decision 123).</summary>
    private static void AddVariableNotes(VariableResolver resolver, VariableSources sources, string? dotEnvProblem, List<string> notes)
    {
        if (dotEnvProblem is not null)
        {
            notes.Add(dotEnvProblem);
        }

        var process = resolver.Undefined.Where(n => n.StartsWith("process.env.", StringComparison.Ordinal)).ToList();
        var undefined = resolver.Undefined.Except(process).ToList();
        if (undefined.Count > 0)
        {
            var where = sources.Environment is { } environment
                ? $"the request, its folders, the environment '{environment.Name}', the collection, or INU's global variables"
                : "the request, its folders, the collection, or INU's global variables, and no environment is chosen";
            notes.Add($"{References(undefined)} {(undefined.Count == 1 ? "isn't" : "aren't")} set in {where}, so {(undefined.Count == 1 ? "it's" : "they're")} sent as written.");
        }

        if (process.Count > 0)
        {
            var names = process.Select(p => p["process.env.".Length..]).ToList();
            notes.Add($"{References(process)} {(process.Count == 1 ? "is" : "are")} sent as written: {Join(names)} {(names.Count == 1 ? "isn't" : "aren't")} in the collection's .env file or the environment INU runs in.");
        }

        foreach (var cycle in resolver.Cycles)
        {
            notes.Add($"Variables refer to each other in a loop ({cycle}), so the reference that closes it is sent as written.");
        }

        if (resolver.Generated.Count > 0)
        {
            notes.Add($"{References(resolver.Generated)} {(resolver.Generated.Count == 1 ? "is one of Bruno's generated values" : "are Bruno's generated values")}, which INU doesn't make, so {(resolver.Generated.Count == 1 ? "it's" : "they're")} sent as written.");
        }

        if (resolver.EmptySecrets.Count > 0)
        {
            var one = resolver.EmptySecrets.Count == 1;
            notes.Add($"{References(resolver.EmptySecrets)} {(one ? "is a secret" : "are secrets")} of the environment '{sources.Environment?.Name}' with no value in INU (Bruno keeps secrets' values outside the file), so {(one ? "it's" : "they're")} sent empty. Give {(one ? "it a value" : "them values")} under Variables in INU's window.");
        }

        if (sources.Environment is { } chosen)
        {
            notes.AddRange(chosen.Notes);
        }

        static string References(IEnumerable<string> names) => Join(names.Select(n => "{{" + n + "}}"));
    }

    private static string Join(IEnumerable<string> names)
    {
        var items = names.ToList();
        return items.Count switch
        {
            1 => items[0],
            2 => $"{items[0]} and {items[1]}",
            _ => string.Join(", ", items.Take(items.Count - 1)) + ", and " + items[^1],
        };
    }

    // These two were regular expressions. They are written out by hand because inu send's twin,
    // inu save, reaches this code, and inu doesn't otherwise carry .NET's regex engine (decision 92);
    // the tests hold each to the expression it replaced.

    /// <summary>
    /// <c>^[A-Za-z0-9_.-]+\([^)]*\)$</c> as .NET reads it, where <c>$</c> also matches before a final
    /// line break: an OData segment such as <c>Users(:id)</c>.
    /// </summary>
    internal static bool IsODataSegment(string segment)
    {
        static bool Matches(ReadOnlySpan<char> text)
        {
            var name = 0;
            while (name < text.Length && (char.IsAsciiLetterOrDigit(text[name]) || text[name] is '_' or '.' or '-'))
            {
                name++;
            }

            return name > 0 && name < text.Length && text[name] == '(' && text[^1] == ')' && text.Length - name >= 2
                && !text[(name + 1)..^1].Contains(')');
        }

        return Matches(segment) || (segment.EndsWith('\n') && Matches(segment.AsSpan(0, segment.Length - 1)));
    }

    /// <summary>
    /// Each match of <c>:([a-zA-Z_]\w*)</c> in <paramref name="segment"/>, left to right, replaced by
    /// <paramref name="replace"/>'s value for its name (the part after the colon), or left as it is
    /// when that is <c>null</c>.
    /// </summary>
    internal static string ReplaceODataParameters(string segment, Func<string, string?> replace)
    {
        var result = new StringBuilder(segment.Length);
        var i = 0;
        while (i < segment.Length)
        {
            if (segment[i] == ':' && i + 1 < segment.Length && (char.IsAsciiLetter(segment[i + 1]) || segment[i + 1] == '_'))
            {
                var end = i + 2;
                while (end < segment.Length && IsWordCharacter(segment[end]))
                {
                    end++;
                }

                var name = segment[(i + 1)..end];
                result.Append(replace(name) is { } value ? value : ":" + name);
                i = end;
                continue;
            }

            result.Append(segment[i]);
            i++;
        }

        return result.ToString();
    }

    /// <summary>.NET's <c>\w</c>: letters, non-spacing marks, decimal digits, and connector punctuation.</summary>
    internal static bool IsWordCharacter(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation;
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

    /// <summary>
    /// A name or value as the <c>application/x-www-form-urlencoded</c> parser reads it: <c>+</c> as
    /// a space, then percent-decoded, the bytes read as UTF-8 with what isn't as U+FFFD.
    /// </summary>
    public static string Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.IndexOfAny(['+', '%']) < 0)
        {
            return text;
        }

        var bytes = new List<byte>(text.Length);
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '+')
            {
                bytes.Add((byte)' ');
            }
            else if (c == '%' && i + 2 < text.Length && char.IsAsciiHexDigit(text[i + 1]) && char.IsAsciiHexDigit(text[i + 2]))
            {
                bytes.Add(byte.Parse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 2;
            }
            else
            {
                var rune = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                    ? new Rune(c, text[++i])
                    : Rune.IsValid(c) ? new Rune(c) : Rune.ReplacementChar;
                var length = rune.EncodeToUtf8(utf8);
                for (var b = 0; b < length; b++)
                {
                    bytes.Add(utf8[b]);
                }
            }
        }

        return Encoding.UTF8.GetString([.. bytes]);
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
