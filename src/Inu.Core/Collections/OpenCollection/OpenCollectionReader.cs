using Inu.Core.Collections.Bru;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Reads one OpenCollection YAML file (a request, a <c>folder.yml</c>, or <c>opencollection.yml</c>)
/// into the model, the way Bruno 3 reads it (decision 82): the same defaults, and plain values
/// turned into text as Bruno turns them. What doesn't fit the shape Bruno writes is a located error.
/// Every key INU doesn't use is kept, with its text, as an <see cref="UnknownBlock"/>.
/// </summary>
internal sealed class OpenCollectionReader
{
    private static readonly HashSet<string> RequestKeys = ["info", "http", "graphql", "grpc", "websocket", "runtime", "settings", "examples", "docs", "app"];
    private static readonly HashSet<string> InfoKeys = ["name", "type", "seq", "tags", "description"];
    private static readonly HashSet<string> HttpKeys = ["method", "url", "headers", "params", "body", "auth"];
    private static readonly HashSet<string> SettingsKeys = ["encodeUrl", "timeout", "followRedirects", "maxRedirects", "forwardAuthorizationHeader", "omitHeaders"];
    private static readonly HashSet<string> RuntimeKeys = ["variables", "scripts", "assertions", "actions"];
    private static readonly HashSet<string> FolderKeys = ["info", "request", "docs", "settings"];
    private static readonly HashSet<string> CollectionKeys = ["opencollection", "info", "config", "request", "docs", "bundled", "extensions"];
    private static readonly HashSet<string> DefaultsKeys = ["headers", "auth", "variables", "scripts", "actions"];

    private readonly string _path;
    private readonly YamlDocument _document;
    private readonly List<UnknownBlock> _unknown = [];

    private OpenCollectionReader(string path, YamlDocument document)
    {
        _path = path;
        _document = document;
    }

    /// <summary>A request file, or where and why it couldn't be read.</summary>
    public static (CollectionRequest? Request, CollectionFileError? Error) ReadRequest(string path, string text) =>
        Read(path, text, (reader, root) => reader.Request(root));

    /// <summary>A <c>folder.yml</c>: the folder's name, order, and what it gives the requests in it.</summary>
    public static (FolderSettings? Folder, CollectionFileError? Error) ReadFolder(string path, string text) =>
        Read(path, text, (reader, root) => reader.Folder(root));

    /// <summary><c>opencollection.yml</c>: the collection's name, version, defaults, and ignore list.</summary>
    public static (CollectionSettings? Collection, CollectionFileError? Error) ReadCollection(string path, string text) =>
        Read(path, text, (reader, root) => reader.CollectionFile(root));

    /// <summary>An environment file under <c>environments/</c>, as filestore's <c>parseEnvironment</c> reads it (decision 123).</summary>
    public static (CollectionEnvironment? Environment, CollectionFileError? Error) ReadEnvironment(string path, string text) =>
        Read(path, text, (reader, root) => reader.Environment(root));

    private CollectionEnvironment Environment(YamlMapping root)
    {
        // validatedEnvironmentExtendsFrom: a name, or a list of names, each trimmed and one a file
        // could have; anything else is no parent at all.
        string? extends = null;
        IReadOnlyList<string>? extendsList = null;
        switch (root["extends"])
        {
            case YamlScalar { IsNull: false } single when single.IsString:
                extends = CollectionEnvironments.ValidName(single.Value);
                break;
            case YamlSequence { Items.Count: > 0 } list:
                var names = list.Items.Select(i => i is YamlScalar { IsNull: false } item && item.IsString ? CollectionEnvironments.ValidName(item.Value) : null).ToList();
                extendsList = names.All(n => n is not null) ? [.. names.Select(n => n!)] : null;
                break;
        }

        string? secretsType = null;
        var secretNames = new List<string>();
        if (root["externalSecrets"] is YamlMapping external && external["type"] is YamlScalar { IsNull: false } typeScalar)
        {
            secretsType = typeScalar.AsBrunoString();
            if (external["variables"] is YamlSequence secrets)
            {
                secretNames.AddRange(secrets.Items.OfType<YamlMapping>().Select(m => m["name"] is YamlScalar { IsNull: false } n ? n.AsBrunoString() ?? "" : "").Where(n => n.Length > 0));
            }
        }

        return new CollectionEnvironment(
            System.IO.Path.GetFileNameWithoutExtension(_path),
            _path,
            Variables(root["variables"], "variables"))
        {
            Extends = extends,
            ExtendsList = extendsList,
            ExternalSecretsType = secretsType,
            ExternalSecretNames = secretNames,
        };
    }

    private static (T? Value, CollectionFileError? Error) Read<T>(string path, string text, Func<OpenCollectionReader, YamlMapping, T> read)
        where T : class
    {
        var parsed = YamlParser.Parse(text);
        if (parsed.Error is { } yamlError)
        {
            return (null, new CollectionFileError(path, yamlError.Line, yamlError.Column, yamlError.Message));
        }

        var document = parsed.Document!;
        if (document.Root is not YamlMapping root)
        {
            var what = document.Root is YamlScalar { IsNull: true } ? "empty" : "not a set of 'key: value' blocks";
            return (null, new CollectionFileError(path, document.Root.Start.Line, document.Root.Start.Column, $"This file is {what}, so it isn't a Bruno collection file."));
        }

        var reader = new OpenCollectionReader(path, document);
        try
        {
            return (read(reader, root), null);
        }
        catch (SchemaException e)
        {
            return (null, new CollectionFileError(path, e.At.Start.Line, e.At.Start.Column, e.Message));
        }
    }

    private CollectionFile File() => new() { Path = _path, Source = _document.Source, Document = _document, UnknownBlocks = [.. _unknown.OrderBy(u => u.Line)] };

    private CollectionRequest Request(YamlMapping root)
    {
        KeepUnknown(root, RequestKeys, "");
        var info = OptionalMapping(root, "info");
        if (info is not null)
        {
            KeepUnknown(info, InfoKeys, "info.");
        }

        var typeNode = info?["type"];
        if (typeNode is null || typeNode is YamlScalar { IsNull: true })
        {
            throw new SchemaException(root.Find("info")?.Key ?? (YamlNode)root, "This file has no info.type, so it isn't clear what kind of request it is. Bruno writes 'type: http' for an HTTP request.");
        }

        var type = String(typeNode, "info.type");
        var kind = type switch
        {
            "http" => CollectionRequestKind.Http,
            "graphql" => CollectionRequestKind.GraphQL,
            "grpc" => CollectionRequestKind.Grpc,
            "websocket" => CollectionRequestKind.WebSocket,
            _ => throw new SchemaException(typeNode, $"'{type}' isn't a request type INU knows. Bruno writes http, graphql, grpc, or websocket here."),
        };

        var name = OptionalString(info, "name") is { Length: > 0 } named ? named : "Untitled Request";
        var seq = info?["seq"] is YamlScalar seqScalar && Number(seqScalar) is { } number && number != 0 ? number : 1;

        var blockKey = kind switch
        {
            CollectionRequestKind.Http => "http",
            CollectionRequestKind.GraphQL => "graphql",
            CollectionRequestKind.Grpc => "grpc",
            _ => "websocket",
        };
        var block = OptionalMapping(root, blockKey);
        var sendable = kind is CollectionRequestKind.Http or CollectionRequestKind.GraphQL;
        if (block is not null && sendable)
        {
            KeepUnknown(block, HttpKeys, blockKey + ".");
        }

        var settings = OptionalMapping(root, "settings");
        if (settings is not null && sendable)
        {
            KeepUnknown(settings, SettingsKeys, "settings.");
        }

        var runtime = OptionalMapping(root, "runtime");
        if (runtime is not null)
        {
            KeepUnknown(runtime, RuntimeKeys, "runtime.");
        }

        return new CollectionRequest
        {
            Name = name,
            Path = _path,
            Kind = kind,
            Seq = seq,
            Method = OptionalString(block, "method") is { Length: > 0 } method ? method : kind == CollectionRequestKind.GraphQL ? "POST" : "GET",
            Url = OptionalString(block, "url") ?? "",
            Headers = sendable ? Headers(block?["headers"], blockKey + ".headers") : [],
            Params = sendable ? Params(block?["params"], blockKey + ".params") : [],
            Body = sendable ? Body(block?["body"], kind, blockKey + ".body") : CollectionBody.None,
            Auth = sendable ? Auth(block?["auth"]) ?? CollectionAuth.None : CollectionAuth.None,
            Settings = sendable ? Settings(settings) : CollectionRequestSettings.Default,
            OmitHeaders = sendable ? OmitHeaders(settings) : [],
            HasScripts = NonEmpty(runtime?["scripts"]),
            HasVariables = NonEmpty(runtime?["variables"]) || NonEmpty(runtime?["actions"]),
            Variables = Variables(runtime?["variables"], "runtime.variables"),
            HasAssertions = NonEmpty(runtime?["assertions"]),
            Docs = root["docs"] is YamlScalar { IsNull: false } docs ? docs.AsBrunoString() : null,
            File = File(),
        };
    }

    private FolderSettings Folder(YamlMapping root)
    {
        KeepUnknown(root, FolderKeys, "");
        var info = OptionalMapping(root, "info");
        double? seq = info?["seq"] is YamlScalar { Style: YamlScalarStyle.Plain } seqScalar && seqScalar.AsNumber() is { } number && double.IsFinite(number) ? number : null;
        return new FolderSettings(OptionalString(info, "name"), seq, Defaults(OptionalMapping(root, "request"), "request."), File());
    }

    private CollectionSettings CollectionFile(YamlMapping root)
    {
        KeepUnknown(root, CollectionKeys, "");
        var info = OptionalMapping(root, "info");
        var name = OptionalString(info, "name") is { Length: > 0 } named ? named : "Untitled Collection";
        var version = info?["version"] is YamlScalar { IsNull: false } versionScalar ? versionScalar.AsBrunoString() : null;
        var ignore = new List<string>();
        if (OptionalMapping(root, "extensions") is { } extensions && OptionalMapping(extensions, "bruno") is { } bruno && bruno["ignore"] is YamlSequence list)
        {
            foreach (var item in list.Items)
            {
                if (item is YamlScalar { IsNull: false } scalar && scalar.AsBrunoString() is { Length: > 0 } entry)
                {
                    ignore.Add(entry);
                }
            }
        }

        return new CollectionSettings(name, version, Defaults(OptionalMapping(root, "request"), "request."), ignore, File());
    }

    private CollectionDefaults Defaults(YamlMapping? request, string at)
    {
        if (request is null)
        {
            return CollectionDefaults.None;
        }

        KeepUnknown(request, DefaultsKeys, at);
        var auth = Auth(request["auth"]);
        return new CollectionDefaults(
            Headers(request["headers"], at + "headers"),
            auth,
            NonEmpty(request["scripts"]),
            NonEmpty(request["variables"]) || NonEmpty(request["actions"]))
        {
            Variables = Variables(request["variables"], at + "variables"),
        };
    }

    /// <summary>
    /// Pre-request variables as filestore's <c>toBrunoVariables</c> reads them: a name, and a value
    /// that is text or a typed <c>{type, data}</c> (decision 123). Also an environment's variables,
    /// whose <c>secret: true</c> items have no value Bruno reads.
    /// </summary>
    internal static List<CollectionVariable> Variables(YamlNode? node, string at)
    {
        var variables = new List<CollectionVariable>();
        foreach (var entry in Entries(node, at, "a variable, with name: and value:"))
        {
            var name = OptionalString(entry, "name") ?? "";
            var enabled = !IsTrue(entry["disabled"]);
            if (IsTrue(entry["secret"]))
            {
                // toBrunoEnvironmentVariables: a secret's value is never read from the file.
                variables.Add(new CollectionVariable(name, "", enabled, TypeOf(OptionalString(entry, "type")), Secret: true));
                continue;
            }

            switch (entry["value"])
            {
                case YamlMapping typed when typed["type"] is not null && typed["data"] is not null:
                    var data = typed["data"] is YamlScalar scalar ? scalar.AsBrunoString() ?? "" : throw new SchemaException(typed["data"]!, $"{at}: a typed value's data should be a single value.");
                    variables.Add(new CollectionVariable(name, data, enabled, TypeOf(OptionalString(typed, "type"))));
                    break;
                case null or YamlScalar:
                    variables.Add(new CollectionVariable(name, OptionalString(entry, "value") ?? "", enabled));
                    break;
                case var other:
                    throw new SchemaException(other, $"{at}: a variable's value should be a single value, or a typed value with type: and data:.");
            }
        }

        return variables;
    }

    /// <summary>A type Bruno knows; anything else is text, as <c>isBrunoVariableDataType</c> leaves it.</summary>
    internal static VariableType TypeOf(string? type) => type switch
    {
        "number" => VariableType.Number,
        "boolean" => VariableType.Boolean,
        "object" => VariableType.Json,
        _ => VariableType.Text,
    };

    private static List<CollectionHeader> Headers(YamlNode? node, string at)
    {
        var headers = new List<CollectionHeader>();
        foreach (var entry in Entries(node, at, "a header, with name: and value:"))
        {
            headers.Add(new CollectionHeader(OptionalString(entry, "name") ?? "", OptionalString(entry, "value") ?? "", !IsTrue(entry["disabled"])));
        }

        return headers;
    }

    private static List<CollectionParam> Params(YamlNode? node, string at)
    {
        var parameters = new List<CollectionParam>();
        foreach (var entry in Entries(node, at, "a parameter, with name:, value:, and type:"))
        {
            var kind = OptionalString(entry, "type") == "path" ? CollectionParamKind.Path : CollectionParamKind.Query;
            parameters.Add(new CollectionParam(OptionalString(entry, "name") ?? "", OptionalString(entry, "value") ?? "", kind, !IsTrue(entry["disabled"])));
        }

        return parameters;
    }

    private static CollectionBody Body(YamlNode? node, CollectionRequestKind kind, string at)
    {
        if (node is null || node is YamlScalar { IsNull: true })
        {
            return CollectionBody.None;
        }

        if (node is not YamlMapping body)
        {
            throw new SchemaException(node, $"{at} should be a block with type: and data:.");
        }

        if (kind == CollectionRequestKind.GraphQL)
        {
            return new CollectionBody(CollectionBodyKind.GraphQL)
            {
                GraphQLQuery = OptionalString(body, "query") ?? "",
                GraphQLVariables = OptionalString(body, "variables") ?? "",
            };
        }

        var typeNode = body["type"];
        var type = typeNode is null ? null : String(typeNode, at + ".type");
        return type switch
        {
            "json" => Raw(CollectionBodyKind.Json),
            "text" => Raw(CollectionBodyKind.Text),
            "xml" => Raw(CollectionBodyKind.Xml),
            "sparql" => Raw(CollectionBodyKind.Sparql),
            "form-urlencoded" => new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = Fields(body["data"], at + ".data") },
            "multipart-form" => new CollectionBody(CollectionBodyKind.MultipartForm) { Fields = Fields(body["data"], at + ".data") },
            "file" => new CollectionBody(CollectionBodyKind.File) { Files = BodyFiles(body["data"], at + ".data") },
            _ => throw new SchemaException(typeNode ?? body, type is null
                ? $"{at} has no type:. Bruno writes json, text, xml, sparql, form-urlencoded, multipart-form, or file."
                : $"'{type}' isn't a body type INU knows. Bruno writes json, text, xml, sparql, form-urlencoded, multipart-form, or file."),
        };

        CollectionBody Raw(CollectionBodyKind rawKind) => new(rawKind) { Data = OptionalString(body, "data") ?? "" };
    }

    private static List<CollectionFormField> Fields(YamlNode? node, string at)
    {
        var fields = new List<CollectionFormField>();
        foreach (var entry in Entries(node, at, "a field, with name: and value:"))
        {
            // A multipart file field's value is a list of paths; the field is kept, and its value isn't text.
            var value = entry["value"] is YamlSequence ? "" : OptionalString(entry, "value") ?? "";
            fields.Add(new CollectionFormField(OptionalString(entry, "name") ?? "", value, !IsTrue(entry["disabled"])));
        }

        return fields;
    }

    private static List<CollectionBodyFile> BodyFiles(YamlNode? node, string at)
    {
        var files = new List<CollectionBodyFile>();
        foreach (var entry in Entries(node, at, "a file, with filePath:, contentType:, and selected:"))
        {
            files.Add(new CollectionBodyFile(OptionalString(entry, "filePath") ?? "", OptionalString(entry, "contentType") ?? "", IsTrue(entry["selected"])));
        }

        return files;
    }

    private static CollectionAuth? Auth(YamlNode? node) => node switch
    {
        null => null,
        YamlScalar { IsNull: true } => null,
        YamlScalar scalar => scalar.AsBrunoString() == "inherit" ? CollectionAuth.Inherit : CollectionAuth.None,
        YamlMapping mapping => mapping["type"] is YamlScalar { IsNull: false } type && type.AsBrunoString() is { Length: > 0 } mode
            ? new CollectionAuth(mode)
            {
                // filestore 0.15.0 reads each field as `value || null`, and only the fields of the mode it names.
                Username = mode == "basic" ? Truthy(mapping["username"]) : null,
                Password = mode == "basic" ? Truthy(mapping["password"]) : null,
                Token = mode == "bearer" ? Truthy(mapping["token"]) : null,
                Key = mode == "apikey" ? Truthy(mapping["key"]) : null,
                Value = mode == "apikey" ? Truthy(mapping["value"]) : null,
                Placement = mode == "apikey" ? Truthy(mapping["placement"]) switch
                {
                    "query" => "queryparams",
                    "header" => "header",
                    _ => null,
                } : null,
                OAuth2 = mode == "oauth2" ? OAuth2(mapping) : null,
            }
            : CollectionAuth.None,
        _ => CollectionAuth.None,
    };

    /// <summary>
    /// OAuth 2.0's fields as filestore 0.15.0's <c>toBrunoOAuth2</c> reads them (decision 133): each
    /// text field <c>value || null</c>; the token's placement from <c>tokenConfig.placement</c>, a
    /// mapping with a <c>header</c> (its prefix) or <c>query</c> (its key) entry, else <c>null</c>;
    /// <c>settings</c>' two switches as written when present (so <c>autoFetchToken:</c> with no
    /// value is off, as JavaScript's <c>null</c> is), else on and off.
    /// </summary>
    private static CollectionOAuth2 OAuth2(YamlMapping auth)
    {
        var grant = auth["flow"] is YamlScalar { IsNull: false } flow
            ? flow.AsBrunoString() switch
            {
                "client_credentials" => "client_credentials",
                "resource_owner_password_credentials" => "password",
                "authorization_code" => "authorization_code",
                "implicit" => "implicit",
                _ => null,
            }
            : null;
        var credentials = auth["credentials"] as YamlMapping;
        var tokenConfig = auth["tokenConfig"] as YamlMapping;
        var settings = auth["settings"] as YamlMapping;
        string? placement = null, prefix = null, queryKey = null;
        if (tokenConfig?["placement"] is YamlMapping where)
        {
            if (where.Find("header") is { } header)
            {
                placement = "header";
                prefix = Truthy(header.Value) ?? "";
            }
            else if (where.Find("query") is { } query)
            {
                placement = "url";
                queryKey = Truthy(query.Value) ?? "";
            }
        }

        var parameters = auth["additionalParameters"] as YamlMapping;
        return new CollectionOAuth2(grant)
        {
            AccessTokenUrl = Truthy(auth["accessTokenUrl"]),
            RefreshTokenUrl = Truthy(auth["refreshTokenUrl"]),
            ClientId = Truthy(credentials?["clientId"]),
            ClientSecret = Truthy(credentials?["clientSecret"]),
            CredentialsPlacement = Truthy(credentials?["placement"]),
            Scope = Truthy(auth["scope"]),
            TokenPlacement = placement,
            TokenHeaderPrefix = prefix,
            TokenQueryKey = queryKey,
            AutoFetchToken = settings?.Find("autoFetchToken") is not { } fetch || IsTruthy(fetch.Value),
            AutoRefreshToken = settings?.Find("autoRefreshToken") is { } refresh && IsTruthy(refresh.Value),
            TokenParameters = OAuth2Parameters(parameters?["accessTokenRequest"]),
            RefreshParameters = OAuth2Parameters(parameters?["refreshTokenRequest"]),
        };
    }

    /// <summary>
    /// <c>reverseAdditionalParameters</c>: each item's name and value as <c>String()</c> makes them
    /// (missing is empty), placed in a header unless it says <c>query</c> or <c>body</c>, and on.
    /// </summary>
    private static List<OAuth2Parameter> OAuth2Parameters(YamlNode? node) =>
        node is YamlSequence items
            ? [.. items.Items.Select(item => new OAuth2Parameter(
                Text(item, "name"),
                Text(item, "value"),
                true,
                (item as YamlMapping)?["placement"] is YamlScalar { IsNull: false } where
                    ? where.AsBrunoString() switch
                    {
                        "query" => OAuth2ParameterPlacement.Query,
                        "body" => OAuth2ParameterPlacement.Body,
                        _ => OAuth2ParameterPlacement.Header,
                    }
                    : OAuth2ParameterPlacement.Header))]
            : [];

    private static string Text(YamlNode item, string key) =>
        (item as YamlMapping)?[key] is YamlScalar { IsNull: false } scalar ? scalar.AsBrunoString() ?? "" : "";

    /// <summary>JavaScript's truthiness of a value YAML gives: a list or mapping is an object, so true.</summary>
    private static bool IsTruthy(YamlNode node) => node is not YamlScalar || Truthy(node) is not null;

    /// <summary>
    /// A scalar as JavaScript's <c>value || null</c> leaves it: <c>null</c> for what's falsy (null,
    /// <c>""</c>, <c>false</c>, <c>0</c>, NaN), otherwise its text as Bruno turns it into a string.
    /// A list or mapping where a value belongs is taken as no value.
    /// </summary>
    private static string? Truthy(YamlNode? node)
    {
        if (node is not YamlScalar { IsNull: false } scalar || scalar.AsBoolean() == false || scalar.AsNumber() is 0 or double.NaN)
        {
            return null;
        }

        return scalar.AsBrunoString() is { Length: > 0 } text ? text : null;
    }

    /// <summary>
    /// <c>settings.omitHeaders</c> as filestore reads it: a list's string items, trimmed, the empty
    /// ones left out. Anything else (a single name, a number, a nested list) is nothing to Bruno.
    /// </summary>
    private static List<string> OmitHeaders(YamlMapping? settings) =>
        settings?["omitHeaders"] is YamlSequence names
            ? [.. names.Items.OfType<YamlScalar>().Where(n => n.IsString).Select(n => JsText.Trim(n.Value)).Where(n => n.Length > 0)]
            : [];

    private static CollectionRequestSettings Settings(YamlMapping? settings)
    {
        if (settings is null)
        {
            return CollectionRequestSettings.Default;
        }

        // As @usebruno/common's toBool, toMaxRedirects, and resolveTimeoutSetting read them.
        var follow = settings["followRedirects"] is YamlScalar followScalar ? ToBool(followScalar, true) : true;
        int? maxRedirects = settings["maxRedirects"] is YamlScalar maxScalar && maxScalar.AsNumber() is { } max && double.IsFinite(max) && max >= 0 ? (int)Math.Min(Math.Truncate(max), int.MaxValue) : null;
        int? timeout = settings["timeout"] is YamlScalar timeoutScalar && timeoutScalar.AsNumber() is { } ms && double.IsFinite(ms) && ms > 0 ? (int)Math.Min(Math.Ceiling(ms), int.MaxValue) : null;
        return new CollectionRequestSettings(follow, maxRedirects, timeout);
    }

    private static bool ToBool(YamlScalar scalar, bool fallback) =>
        scalar.AsBoolean() ?? (scalar.Value == "true" || (scalar.Value != "false" && fallback));

    private static bool IsTrue(YamlNode? node) => node is YamlScalar scalar && scalar.AsBoolean() == true;

    private static bool NonEmpty(YamlNode? node) => node switch
    {
        YamlSequence sequence => sequence.Items.Count > 0,
        YamlMapping mapping => mapping.Entries.Count > 0,
        YamlScalar scalar => !scalar.IsNull && scalar.Value.Length > 0,
        _ => false,
    };

    private static double? Number(YamlScalar scalar) =>
        scalar.AsNumber() ?? (double.TryParse(scalar.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null);

    /// <summary>The mappings of a list such as <c>headers:</c>; nothing when absent or empty.</summary>
    private static IEnumerable<YamlMapping> Entries(YamlNode? node, string at, string what)
    {
        if (node is null || node is YamlScalar { IsNull: true })
        {
            yield break;
        }

        if (node is not YamlSequence sequence)
        {
            throw new SchemaException(node, $"{at} should be a list, each item {what}.");
        }

        foreach (var item in sequence.Items)
        {
            if (item is not YamlMapping mapping)
            {
                throw new SchemaException(item, $"Each item of {at} should be {what}.");
            }

            yield return mapping;
        }
    }

    private static YamlMapping? OptionalMapping(YamlMapping? parent, string key) => parent?[key] switch
    {
        null => null,
        YamlScalar { IsNull: true } => null,
        YamlMapping mapping => mapping,
        var other => throw new SchemaException(other, $"{key} should be a block of 'key: value' lines."),
    };

    private static string? OptionalString(YamlMapping? parent, string key) => parent?[key] switch
    {
        null => null,
        var node => String(node, key),
    };

    private static string? String(YamlNode node, string key) => node is YamlScalar scalar
        ? scalar.AsBrunoString()
        : throw new SchemaException(node, $"{key} should be a single value, not a {(node is YamlSequence ? "list" : "block")}.");

    private void KeepUnknown(YamlMapping mapping, HashSet<string> known, string prefix)
    {
        foreach (var entry in mapping.Entries)
        {
            if (!known.Contains(entry.Key.Value))
            {
                var start = entry.Key.Start.Offset;
                var end = Math.Max(entry.Value.EndOffset, entry.Key.EndOffset);
                _unknown.Add(new UnknownBlock(prefix + entry.Key.Value, entry.Key.Start.Line, _document.Source[start..end]));
            }
        }
    }

    private sealed class SchemaException(YamlNode at, string message) : Exception(message)
    {
        public YamlNode At { get; } = at;
    }
}
