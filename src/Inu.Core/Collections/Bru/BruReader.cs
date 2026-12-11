using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inu.Core.Collections.Bru;

/// <summary>
/// Reads a parsed <c>.bru</c> file (a request, a <c>folder.bru</c>, or <c>collection.bru</c>) into
/// the model, as <c>@usebruno/filestore</c> 0.15.0's <c>parseBruRequest</c> and <c>parseBruCollection</c>
/// read Bruno's JSON (decision 118): blocks merged in file order as <c>_.mergeWith</c> merges them
/// (lists joined, values replaced), Bruno's defaults, and Bruno's coercions. What Bruno would
/// silently send differently (a body mode it doesn't know) is a located error, as for YAML (decision 82).
/// </summary>
internal static partial class BruReader
{
    private static readonly HashSet<string> MethodBlocks = ["get", "post", "put", "delete", "patch", "options", "head", "connect", "trace", "http"];
    private static readonly HashSet<string> MetaKeys = ["name", "type", "seq", "tags"];
    private static readonly HashSet<string> HttpKeys = ["method", "url", "body", "auth"];
    private static readonly HashSet<string> SettingsKeys = ["encodeUrl", "timeout", "followRedirects", "maxRedirects", "forwardAuthorizationHeader", "keepAliveInterval", "omitHeaders"];
    private static readonly HashSet<string> FolderMetaKeys = ["name", "seq", "tags"];
    private static readonly HashSet<string> AuthKeys = ["mode"];

    /// <summary>A request file, or where and why it couldn't be read.</summary>
    public static (CollectionRequest? Request, CollectionFileError? Error) ReadRequest(string path, string text)
    {
        var (document, parseError) = BruParser.Parse(text, BruGrammar.Request);
        if (document is null)
        {
            return (null, new CollectionFileError(path, parseError!.Line, parseError.Column, parseError.Message));
        }

        var unknown = new List<UnknownBlock>();
        var meta = new Dictionary<string, Value>(StringComparer.Ordinal);
        var http = new Dictionary<string, Value>(StringComparer.Ordinal);
        var grpc = new Dictionary<string, Value>(StringComparer.Ordinal);
        var ws = new Dictionary<string, Value>(StringComparer.Ordinal);
        var parameters = new List<CollectionParam>();
        var headers = new List<CollectionHeader>();
        var form = new List<BruPair>();
        var multipart = new List<BruPair>();
        var files = new List<BruPair>();
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var settings = new Dictionary<string, object>(StringComparer.Ordinal);
        var hasVariables = false;
        var variables = new List<CollectionVariable>();
        var hasAssertions = false;
        var hasScripts = false;
        var authBlocks = new Dictionary<string, BruBlock>(StringComparer.Ordinal);
        var oauth2Parameters = new Dictionary<string, List<BruPair>>(StringComparer.Ordinal);
        foreach (var block in document.Blocks)
        {
            switch (block.Name)
            {
                case "meta":
                    // parseBru's meta: a block without seq or type gets 1 and http, over any earlier meta block's.
                    var thisMeta = Merge(block);
                    if (!thisMeta.TryGetValue("seq", out var seq) || seq.Text.Length == 0)
                    {
                        thisMeta["seq"] = new Value("1", null);
                    }

                    if (!thisMeta.TryGetValue("type", out var type) || type.Text.Length == 0)
                    {
                        thisMeta["type"] = new Value("http", null);
                    }

                    CopyInto(meta, thisMeta);
                    KeepUnknown(block, MetaKeys, unknown, document.Source);
                    break;
                case var method when MethodBlocks.Contains(method):
                    var thisHttp = Merge(block);
                    if (method != "http" && !thisHttp.ContainsKey("method"))
                    {
                        thisHttp["method"] = new Value(method, null);
                    }

                    CopyInto(http, thisHttp);
                    KeepUnknown(block, HttpKeys, unknown, document.Source);
                    break;
                case "grpc":
                    CopyInto(grpc, Merge(block));
                    break;
                case "ws":
                    CopyInto(ws, Merge(block));
                    break;
                case "query" or "params:query":
                    parameters.AddRange(block.Pairs.Select(p => Param(p, CollectionParamKind.Query)));
                    break;
                case "params:path":
                    parameters.AddRange(block.Pairs.Select(p => Param(p, CollectionParamKind.Path)));
                    break;
                case "headers":
                    headers.AddRange(block.Pairs.Select(Header));
                    break;
                case "body":
                    // The old untyped body block is JSON, and sets the body mode to json where it stands.
                    http["body"] = new Value("json", null);
                    texts["body:json"] = block.Text;
                    break;
                case "body:json" or "body:text" or "body:xml" or "body:sparql" or "body:graphql" or "body:graphql:vars" or "tests" or "docs":
                    texts[block.Name] = block.Text;
                    break;
                case "body:form-urlencoded":
                    form.AddRange(block.Pairs);
                    break;
                case "body:multipart-form":
                    multipart.AddRange(block.Pairs);
                    break;
                case "body:file":
                    files.AddRange(block.Pairs);
                    break;
                case "vars:pre-request" or "vars:post-response":
                    hasVariables |= block.Pairs.Count > 0;
                    if (block.Name == "vars:pre-request")
                    {
                        variables.AddRange(block.Pairs.Select(Variable));
                    }

                    break;
                case "assert":
                    hasAssertions |= block.Pairs.Count > 0;
                    break;
                case "settings":
                    MergeSettings(block, settings);
                    KeepUnknown(block, SettingsKeys, unknown, document.Source);
                    break;
                case var script when script.StartsWith("script:", StringComparison.Ordinal):
                    hasScripts |= block.Text.Length > 0;
                    break;
                case "auth:basic" or "auth:bearer" or "auth:apikey":
                    authBlocks[block.Name] = block;
                    break;
                case var oauth2 when oauth2.StartsWith("auth:oauth2", StringComparison.Ordinal):
                    OAuth2Block(block, authBlocks, oauth2Parameters);
                    break;
                default:
                    // Other auth modes' details, metadata, app, gRPC and WebSocket messages, and examples: Bruno's,
                    // read by nothing INU does yet. Their text is in the file's source either way.
                    break;
            }
        }

        hasScripts |= texts.GetValueOrDefault("tests", "").Length > 0;
        var typeValue = meta.GetValueOrDefault("type");
        var kind = typeValue?.Text switch
        {
            "graphql" => CollectionRequestKind.GraphQL,
            "grpc" => CollectionRequestKind.Grpc,
            "ws" => CollectionRequestKind.WebSocket,
            "app" => (CollectionRequestKind?)null,
            _ => CollectionRequestKind.Http,
        };
        if (kind is not { } requestKind)
        {
            var at = typeValue!.Pair!;
            return (null, new CollectionFileError(path, at.ValueLine, at.ValueColumn, "This file is a Bruno app (type: app), not a request, so INU has nothing to send from it."));
        }

        var sendable = requestKind is CollectionRequestKind.Http or CollectionRequestKind.GraphQL;
        CollectionBody body;
        try
        {
            body = sendable ? Body(http.GetValueOrDefault("body"), texts, form, multipart, files) : CollectionBody.None;
        }
        catch (BodyModeException e)
        {
            return (null, new CollectionFileError(path, e.At.ValueLine, e.At.ValueColumn, e.Message));
        }

        var url = requestKind switch
        {
            CollectionRequestKind.Grpc => grpc.GetValueOrDefault("url") ?? http.GetValueOrDefault("url"),
            CollectionRequestKind.WebSocket => ws.GetValueOrDefault("url") ?? http.GetValueOrDefault("url"),
            _ => http.GetValueOrDefault("url"),
        };
        var methodText = requestKind == CollectionRequestKind.Grpc
            ? grpc.GetValueOrDefault("method")?.Text ?? ""
            : (http.GetValueOrDefault("method")?.Text ?? "").ToUpperInvariant();
        var seqNumber = JsText.Number(meta.GetValueOrDefault("seq")?.Text ?? "1");
        var authMode = sendable ? http.GetValueOrDefault("auth")?.Text : null;
        return (new CollectionRequest
        {
            Name = meta.GetValueOrDefault("name")?.Text is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(path),
            Path = path,
            Kind = requestKind,
            Seq = double.IsNaN(seqNumber) ? 1 : seqNumber,
            Method = methodText.Length > 0 ? methodText : requestKind == CollectionRequestKind.GraphQL ? "POST" : "GET",
            Url = url?.Text ?? "",
            Headers = sendable ? headers : [],
            Params = sendable ? parameters : [],
            Body = body,
            Auth = Auth(authMode, authBlocks, oauth2Parameters),
            Settings = sendable ? Settings(settings) : CollectionRequestSettings.Default,
            OmitHeaders = sendable && settings.GetValueOrDefault("omitHeaders") is List<string> omit ? omit : [],
            HasScripts = hasScripts,
            HasVariables = hasVariables,
            Variables = variables,
            HasAssertions = hasAssertions,
            Docs = texts.TryGetValue("docs", out var docs) ? docs : null,
            File = new CollectionFile { Path = path, Source = text, UnknownBlocks = [.. unknown.OrderBy(u => u.Line)] },
        }, null);
    }

    /// <summary>A <c>folder.bru</c>: the folder's name, order, and what it gives the requests in it.</summary>
    public static (FolderSettings? Folder, CollectionFileError? Error) ReadFolder(string path, string text)
    {
        var (read, error) = ReadDefaults(path, text);
        if (read is null)
        {
            return (null, error);
        }

        var (defaults, meta, file) = read.Value;
        double? seq = null;
        if (meta.TryGetValue("seq", out var seqValue))
        {
            // parseBruCollection: !isNaN(seq) ? Number(seq) : 1
            var number = JsText.Number(seqValue.Text);
            seq = double.IsNaN(number) ? 1 : number;
        }

        return (new FolderSettings(meta.GetValueOrDefault("name")?.Text, seq, defaults, file), null);
    }

    /// <summary><c>collection.bru</c>: what the collection gives every request in it.</summary>
    public static (CollectionDefaults? Defaults, CollectionFile? File, CollectionFileError? Error) ReadCollection(string path, string text)
    {
        var (read, error) = ReadDefaults(path, text);
        return read is { } value ? (value.Defaults, value.File, null) : (null, null, error);
    }

    private static ((CollectionDefaults Defaults, Dictionary<string, Value> Meta, CollectionFile File)? Read, CollectionFileError? Error) ReadDefaults(string path, string text)
    {
        var (document, parseError) = BruParser.Parse(text, BruGrammar.Folder);
        if (document is null)
        {
            return (null, new CollectionFileError(path, parseError!.Line, parseError.Column, parseError.Message));
        }

        var unknown = new List<UnknownBlock>();
        var meta = new Dictionary<string, Value>(StringComparer.Ordinal);
        var headers = new List<CollectionHeader>();
        string? authMode = null;
        var hasAuth = false;
        var authBlocks = new Dictionary<string, BruBlock>(StringComparer.Ordinal);
        var oauth2Parameters = new Dictionary<string, List<BruPair>>(StringComparer.Ordinal);
        var hasScripts = false;
        var hasVariables = false;
        var variables = new List<CollectionVariable>();
        foreach (var block in document.Blocks)
        {
            switch (block.Name)
            {
                case "meta":
                    CopyInto(meta, Merge(block));
                    KeepUnknown(block, FolderMetaKeys, unknown, document.Source);
                    break;
                case "headers":
                    headers.AddRange(block.Pairs.Select(Header));
                    break;
                case "auth":
                    // collectionBruToJson: auth.mode, or none.
                    authMode = Merge(block).GetValueOrDefault("mode")?.Text;
                    hasAuth = true;
                    KeepUnknown(block, AuthKeys, unknown, document.Source);
                    break;
                case "auth:basic" or "auth:bearer" or "auth:apikey":
                    authBlocks[block.Name] = block;
                    break;
                case var oauth2 when oauth2.StartsWith("auth:oauth2", StringComparison.Ordinal):
                    OAuth2Block(block, authBlocks, oauth2Parameters);
                    break;
                case "vars:pre-request" or "vars:post-response":
                    hasVariables |= block.Pairs.Count > 0;
                    if (block.Name == "vars:pre-request")
                    {
                        variables.AddRange(block.Pairs.Select(Variable));
                    }

                    break;
                case "script:pre-request" or "script:post-response" or "tests":
                    hasScripts |= block.Text.Length > 0;
                    break;
                default:
                    // query (which Bruno reads and drops), docs, and other auth modes' details.
                    break;
            }
        }

        var file = new CollectionFile { Path = path, Source = text, UnknownBlocks = [.. unknown.OrderBy(u => u.Line)] };
        var auth = hasAuth ? Auth(authMode, authBlocks, oauth2Parameters) : null;
        return ((new CollectionDefaults(headers, auth, hasScripts, hasVariables) { Variables = variables }, meta, file), null);
    }

    /// <summary>
    /// The body Bruno sends for the mode the method block names (<c>body: json</c>), from the
    /// blocks that hold it. No mode is none, as in Bruno.
    /// </summary>
    private static CollectionBody Body(Value? mode, Dictionary<string, string> texts, List<BruPair> form, List<BruPair> multipart, List<BruPair> files)
    {
        string Text(string block) => texts.GetValueOrDefault(block, "");
        return mode?.Text switch
        {
            null or "none" => CollectionBody.None,
            "json" => new CollectionBody(CollectionBodyKind.Json) { Data = Text("body:json") },
            "text" => new CollectionBody(CollectionBodyKind.Text) { Data = Text("body:text") },
            "xml" => new CollectionBody(CollectionBodyKind.Xml) { Data = Text("body:xml") },
            "sparql" => new CollectionBody(CollectionBodyKind.Sparql) { Data = Text("body:sparql") },
            "graphql" => new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = Text("body:graphql"), GraphQLVariables = Text("body:graphql:vars") },
            "formUrlEncoded" => new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = [.. form.Select(Field)] },
            "multipartForm" => new CollectionBody(CollectionBodyKind.MultipartForm) { Fields = [.. multipart.Select(MultipartField)] },
            "file" => new CollectionBody(CollectionBodyKind.File) { Files = [.. files.Select(BodyFile)] },
            var other => throw new BodyModeException(mode.Pair!, other.Length == 0
                ? "The body: line names no body type. Bruno writes none, json, text, xml, sparql, graphql, formUrlEncoded, multipartForm, or file."
                : $"'{other}' isn't a body type INU knows, and Bruno would send no body for it. Bruno writes none, json, text, xml, sparql, graphql, formUrlEncoded, multipartForm, or file."),
        };
    }

    private static CollectionFormField Field(BruPair pair)
    {
        var (name, enabled) = Enabled(pair.Key);
        return new CollectionFormField(name, pair.Text, enabled);
    }

    /// <summary>A multipart field: <c>value @contentType(type)</c> loses its annotation; <c>@file(a|b)</c> is a file field, whose value isn't text.</summary>
    private static CollectionFormField MultipartField(BruPair pair)
    {
        var (name, enabled) = Enabled(pair.Key);
        var value = pair.Text;
        if (ContentTypeSuffix().Match(value) is { Success: true } match)
        {
            value = match.Groups[1].Value;
        }

        if (value.StartsWith("@file(", StringComparison.Ordinal) && value.EndsWith(')'))
        {
            value = "";
        }

        return new CollectionFormField(name, value, enabled);
    }

    /// <summary>A file body's candidate: <c>file: @file(path) @contentType(type)</c>, selected unless disabled.</summary>
    private static CollectionBodyFile BodyFile(BruPair pair)
    {
        var (_, enabled) = Enabled(pair.Key);
        var value = pair.Text;
        var contentType = "";
        if (ContentTypeSuffix().Match(value) is { Success: true } match)
        {
            value = JsText.Trim(match.Groups[1].Value);
            contentType = JsText.Trim(match.Groups[2].Value);
        }

        return value.StartsWith("@file(", StringComparison.Ordinal) && value.EndsWith(')')
            ? new CollectionBodyFile(value[6..^1], contentType, enabled)
            : new CollectionBodyFile("", contentType, Selected: false);
    }

    private static CollectionHeader Header(BruPair pair)
    {
        var (name, enabled) = Enabled(pair.Key);
        return new CollectionHeader(name, pair.Text, enabled);
    }

    private static CollectionParam Param(BruPair pair, CollectionParamKind kind)
    {
        var (name, enabled) = Enabled(pair.Key);
        return new CollectionParam(name, pair.Text, kind, enabled);
    }

    /// <summary>A name with a leading <c>~</c> is a disabled row, as Bruno's <c>mapPairListToKeyValPairs</c> reads it.</summary>
    /// <summary>
    /// A <c>vars:pre-request</c> pair as bruToJson's <c>varsreq</c> reads it: <c>~</c> turns it off,
    /// then an <c>@</c> marks it local (a name Bruno doesn't persist, filled in all the same), and the
    /// last <c>@string</c>, <c>@number</c>, <c>@boolean</c>, or <c>@object</c> above it is its type (decision 123).
    /// </summary>
    internal static CollectionVariable Variable(BruPair pair)
    {
        var (name, enabled) = Enabled(pair.Key);
        if (name.StartsWith('@'))
        {
            name = name[1..];
        }

        return new CollectionVariable(name, pair.Text, enabled, TypeOf(pair.Annotations));
    }

    /// <summary><c>extractTypedAnnotations</c>: the last annotation naming a type Bruno knows.</summary>
    internal static VariableType TypeOf(IReadOnlyList<string> annotations)
    {
        for (var i = annotations.Count - 1; i >= 0; i--)
        {
            switch (annotations[i])
            {
                case "string": return VariableType.Text;
                case "number": return VariableType.Number;
                case "boolean": return VariableType.Boolean;
                case "object": return VariableType.Json;
            }
        }

        return VariableType.Text;
    }

    private static (string Name, bool Enabled) Enabled(string key) =>
        key.StartsWith('~') ? (key[1..], false) : (key, true);

    /// <summary>
    /// One settings block, as bruToJson's <c>settings</c> reads it, merged over the blocks before:
    /// every block sets a timeout (0 when it has none); redirects only when it names them; and
    /// <c>omitHeaders</c> adds to the names before.
    /// </summary>
    private static void MergeSettings(BruBlock block, Dictionary<string, object> settings)
    {
        var values = Merge(block);
        object timeout = 0d;
        if (values.TryGetValue("timeout", out var timeoutValue))
        {
            if (timeoutValue.Text == "inherit")
            {
                timeout = "inherit";
            }
            else if (JsText.ParseInt(timeoutValue.Text) is var parsed && !double.IsNaN(parsed))
            {
                timeout = parsed;
            }
        }

        settings["timeout"] = timeout;
        if (values.TryGetValue("followRedirects", out var follow))
        {
            settings["followRedirects"] = follow.Text == "true";
        }

        if (values.TryGetValue("maxRedirects", out var max) && max.Text.Length > 0 && JsText.Number(max.Text) is var number && double.IsFinite(number) && number >= 0)
        {
            settings["maxRedirects"] = Math.Truncate(number);
        }

        // omitHeaders counts only as a list. Within a block, mapPairListToKeyValPair's _.merge writes
        // a later list over an earlier one item by item, and a later single value replaces it; the
        // block's names are trimmed and the empty ones dropped; and BruFile's merge joins the lists
        // of several settings blocks, in order.
        List<string>? omit = null;
        foreach (var pair in block.Pairs.Where(p => p.Key == "omitHeaders"))
        {
            if (pair.List is null || omit is null)
            {
                omit = pair.List is null ? null : [.. pair.List];
                continue;
            }

            for (var i = 0; i < pair.List.Count; i++)
            {
                if (i < omit.Count)
                {
                    omit[i] = pair.List[i];
                }
                else
                {
                    omit.Add(pair.List[i]);
                }
            }
        }

        if (omit is { Count: > 0 })
        {
            var names = settings.GetValueOrDefault("omitHeaders") as List<string> ?? [];
            names.AddRange(omit.Select(JsText.Trim).Where(n => n.Length > 0));
            settings["omitHeaders"] = names;
        }
    }

    private static CollectionRequestSettings Settings(Dictionary<string, object> settings)
    {
        var follow = settings.GetValueOrDefault("followRedirects") is not bool followRedirects || followRedirects;
        int? maxRedirects = settings.GetValueOrDefault("maxRedirects") is double max ? (int)Math.Min(max, int.MaxValue) : null;
        int? timeout = settings.GetValueOrDefault("timeout") is double ms && ms > 0 ? (int)Math.Min(ms, int.MaxValue) : null;
        return new CollectionRequestSettings(follow, maxRedirects, timeout);
    }

    /// <summary><c>mapPairListToKeyValPair</c>: one block's pairs as an object, a later name replacing an earlier one.</summary>
    /// <summary>
    /// The auth the mode names, with its details as <c>@usebruno/lang</c> 0.42.0 reads them: from the
    /// last <c>auth:&lt;mode&gt;</c> block (each replaces the one before), each field the first pair
    /// with exactly its name (a <c>~</c> before it is part of the name there), or <c>""</c>.
    /// </summary>
    private static CollectionAuth Auth(string? mode, Dictionary<string, BruBlock> blocks, Dictionary<string, List<BruPair>> oauth2Parameters)
    {
        if (mode is null or "" or "none")
        {
            return CollectionAuth.None;
        }

        if (mode == "inherit")
        {
            return CollectionAuth.Inherit;
        }

        var details = blocks.GetValueOrDefault("auth:" + mode);
        string? Field(string name) => details is null ? null : details.Pairs.FirstOrDefault(p => p.Key == name)?.Text ?? "";
        return mode switch
        {
            "basic" => new CollectionAuth(mode) { Username = Field("username") ?? "", Password = Field("password") ?? "" },
            "bearer" => new CollectionAuth(mode) { Token = Field("token") ?? "" },
            "apikey" => new CollectionAuth(mode) { Key = Field("key") ?? "", Value = Field("value") ?? "", Placement = Field("placement") ?? "" },
            "oauth2" => new CollectionAuth(mode) { OAuth2 = OAuth2(details, oauth2Parameters) },
            _ => new CollectionAuth(mode),
        };
    }

    private static readonly string[] OAuth2Grants = ["password", "authorization_code", "client_credentials", "implicit"];

    /// <summary>
    /// Keeps an <c>auth:oauth2</c> block, or an extra parameters block's pairs. <c>bruToJson</c> merges
    /// a file's blocks with lodash's <c>mergeWith</c>, lists concatenated: a later <c>auth:oauth2</c>
    /// block names every field of its grant, so it replaces an earlier one, unless it names no grant
    /// Bruno knows, which reads as <c>{}</c> and leaves the earlier one as it was; the parameters of
    /// two blocks of the same name are both kept, in order.
    /// </summary>
    private static void OAuth2Block(BruBlock block, Dictionary<string, BruBlock> authBlocks, Dictionary<string, List<BruPair>> parameters)
    {
        if (block.Name == "auth:oauth2")
        {
            var grant = block.Pairs.FirstOrDefault(p => p.Key == "grant_type")?.Text;
            if (OAuth2Grants.Contains(grant) || !authBlocks.ContainsKey(block.Name))
            {
                authBlocks[block.Name] = block;
            }

            return;
        }

        if (!parameters.TryGetValue(block.Name, out var pairs))
        {
            parameters[block.Name] = pairs = [];
        }

        pairs.AddRange(block.Pairs);
    }

    /// <summary>
    /// OAuth 2.0's fields as <c>@usebruno/lang</c> 0.42.0's <c>bruToJson</c> reads them (decision 133):
    /// each the first pair of its name, <c>""</c> when missing; credentials in the body, the token in
    /// the Authorization header with no prefix, or the query as <c>access_token</c>, when not said;
    /// the two switches parsed as JSON, a value that isn't JSON being the default. Extra parameters,
    /// for a grant that takes them, as filestore's <c>getOauth2AdditionalParameters</c> gathers them:
    /// the headers' block, then the query's, then the body's, a <c>~</c> turning one off.
    /// </summary>
    private static CollectionOAuth2 OAuth2(BruBlock? block, Dictionary<string, List<BruPair>> parameters)
    {
        string? Field(string name) => block?.Pairs.FirstOrDefault(p => p.Key == name)?.Text;
        var grant = Field("grant_type");
        if (!OAuth2Grants.Contains(grant))
        {
            return new CollectionOAuth2((string?)null);
        }

        List<OAuth2Parameter> Parameters(string request) =>
            grant == "implicit"
                ? []
                : [.. Of(request, "headers", OAuth2ParameterPlacement.Header), .. Of(request, "queryparams", OAuth2ParameterPlacement.Query), .. Of(request, "body", OAuth2ParameterPlacement.Body)];

        IEnumerable<OAuth2Parameter> Of(string request, string kind, OAuth2ParameterPlacement placement) =>
            parameters.GetValueOrDefault($"auth:oauth2:additional_params:{request}:{kind}", []).Select(p => p.Key.StartsWith('~')
                ? new OAuth2Parameter(p.Key[1..], p.Text, false, placement)
                : new OAuth2Parameter(p.Key, p.Text, true, placement));

        return new CollectionOAuth2(grant)
        {
            AccessTokenUrl = Field("access_token_url") ?? "",
            RefreshTokenUrl = Field("refresh_token_url") ?? "",
            ClientId = Field("client_id") ?? "",
            ClientSecret = Field("client_secret") ?? "",
            Scope = Field("scope") ?? "",
            CredentialsPlacement = Field("credentials_placement") is { Length: > 0 } credentials ? credentials : "body",
            TokenPlacement = Field("token_placement") is { Length: > 0 } placement ? placement : "header",
            TokenHeaderPrefix = Field("token_header_prefix") ?? "",
            TokenQueryKey = Field("token_query_key") is { Length: > 0 } key ? key : "access_token",
            AutoFetchToken = Field("auto_fetch_token") is not { } fetch || JsonTruthiness(fetch) is not false,
            AutoRefreshToken = Field("auto_refresh_token") is { } refresh && JsonTruthiness(refresh) is true,
            TokenParameters = Parameters("access_token_req"),
            RefreshParameters = Parameters("refresh_token_req"),
        };
    }

    /// <summary>
    /// <c>safeParseJson(text) ?? default</c>, then JavaScript's truthiness: <c>null</c> when the text
    /// isn't JSON or is <c>null</c> (so the default holds), otherwise whether the value is truthy.
    /// </summary>
    private static bool? JsonTruthiness(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            var value = json.RootElement;
            return value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.False => false,
                JsonValueKind.True => true,
                JsonValueKind.Number => !value.TryGetDouble(out var number) || number != 0,
                JsonValueKind.String => value.GetString()!.Length > 0,
                _ => true,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, Value> Merge(BruBlock block)
    {
        var values = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var pair in block.Pairs)
        {
            values[pair.Key] = new Value(pair.Text, pair);
        }

        return values;
    }

    private static void CopyInto(Dictionary<string, Value> into, Dictionary<string, Value> from)
    {
        foreach (var (key, value) in from)
        {
            into[key] = value;
        }
    }

    /// <summary>Names Bruno reads into a block of its own and then never uses, kept with their lines, as YAML's unknown keys are.</summary>
    private static void KeepUnknown(BruBlock block, HashSet<string> known, List<UnknownBlock> unknown, string source)
    {
        foreach (var pair in block.Pairs)
        {
            if (!known.Contains(pair.Key))
            {
                unknown.Add(new UnknownBlock($"{block.Name}.{pair.Key}", pair.Line, source[pair.Offset..pair.End]));
            }
        }
    }

    [GeneratedRegex(@"^(.*?)\s*@contentType\((.*?)\)\s*$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ContentTypeSuffix();

    /// <summary>A value as text, and the pair it came from (none for one of Bruno's defaults).</summary>
    private sealed record Value(string Text, BruPair? Pair);

    private sealed class BodyModeException(BruPair at, string message) : Exception(message)
    {
        public BruPair At { get; } = at;
    }
}
