using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inu.Core.Import;

/// <summary>
/// An Insomnia v4 export (JSON, <c>_type: "export"</c>) read as <c>@usebruno/converters</c> 0.26.0's
/// <c>insomnia-to-bruno.js</c> reads one (decision 154): the workspace is the collection, its folders
/// and requests the tree, its base environment and the others the environments, each other one
/// merged over the base's variables. Requests are converted as Bruno's importer converts them, and
/// each thing it leaves out is a line of the report: auth other than Basic and Bearer, bodies it
/// doesn't write, descriptions and settings, gRPC and WebSocket requests, and cookies. Where INU
/// departs from the importer on purpose, decision 154 lists it; the chief one is that a request in a
/// folder is written once, where Bruno's importer writes it twice. Insomnia 5 exports are refused by
/// name until a sample is read (question Q2 in the roadmap).
/// </summary>
public static partial class InsomniaExport
{
    private const string Source = "Insomnia";

    private const string Insomnia5Type = "collection.insomnia.rest/5";

    /// <summary>Whether <paramref name="root"/> is an Insomnia export at all: v4's <c>_type: "export"</c>, or v5's <c>type</c> with a <c>collection</c>.</summary>
    public static bool Recognises(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (JsValues.AsString(JsValues.Get(root, "type")) is { } type && type.StartsWith(Insomnia5Type, StringComparison.Ordinal))
        {
            return JsValues.Get(root, "collection") is { ValueKind: JsonValueKind.Array };
        }

        return JsValues.AsString(JsValues.Get(root, "_type")) == "export"
            && JsValues.Get(root, "resources") is { ValueKind: JsonValueKind.Array }
            && JsValues.Get(root, "__export_format") is { ValueKind: JsonValueKind.Number };
    }

    public static ImportReadResult Read(JsonElement root)
    {
        if (JsValues.AsString(JsValues.Get(root, "type")) is { } type && type.StartsWith(Insomnia5Type, StringComparison.Ordinal))
        {
            return Failed("it's an Insomnia 5 export, which INU doesn't read yet. Export the workspace from Insomnia again in its v4 format (JSON).");
        }

        var resources = Array(JsValues.Get(root, "resources"))
            .Select((json, index) => new Resource(index, JsValues.AsString(JsValues.Get(json, "_type")), JsValues.AsString(JsValues.Get(json, "_id")), JsValues.AsString(JsValues.Get(json, "parentId")), json))
            .ToList();
        var workspaces = resources.Where(r => r.Type == "workspace").ToList();
        if (workspaces.Count == 0)
        {
            return Failed("it holds no workspace, so there's no collection to import. Export the workspace from Insomnia again.");
        }

        var workspace = workspaces[0];
        var notes = new List<ImportNote>();
        const string Where = "Collection";
        if (workspaces.Count > 1)
        {
            notes.Add(new(Where, $"The export holds {workspaces.Count} workspaces; only {NameOf(workspace, "Untitled Collection")} is imported, as Bruno's importer does. Export each workspace on its own to import the rest."));
        }

        var context = new Context(resources, notes);
        var items = Children(context, workspace.Id, "");
        var environments = Environments(context, workspace.Id);
        NoteUnsupported(context, Where);

        return new ImportReadResult(
            new ImportTree
            {
                Name = NameOf(workspace, "Untitled Collection"),
                Items = items,
                Environments = environments,
            },
            notes,
            null)
        {
            Source = Source,
        };
    }

    private static ImportReadResult Failed(string error) => new(null, [], error) { Source = Source };

    /// <summary>One resource of the export: its position, its type, its id and parent's, and the object itself.</summary>
    private sealed record Resource(int Index, string? Type, string? Id, string? ParentId, JsonElement Json);

    /// <summary>The export's resources and the notes so far, and which resources the tree reached.</summary>
    private sealed class Context(IReadOnlyList<Resource> resources, List<ImportNote> notes)
    {
        public IReadOnlyList<Resource> Resources { get; } = resources;

        public List<ImportNote> Notes { get; } = notes;

        /// <summary>The index of each request and folder the tree reached, so a cycle of folders is reached once.</summary>
        public HashSet<int> Reached { get; } = [];

        /// <summary>Requests in a folder, which Bruno's importer writes twice.</summary>
        public int RequestsInFolders { get; set; }
    }

    /// <summary>
    /// The folders and requests whose parent is <paramref name="parentId"/>, folders first, as the
    /// importer's <c>createFolderStructure</c> lists them. Names are made unique among their siblings
    /// (<c>Name_1</c>), and a request's seq is its place among its siblings' requests.
    /// </summary>
    private static List<ImportedItem> Children(Context context, string? parentId, string where)
    {
        var groups = context.Resources.Where(r => r.Type == "request_group" && r.ParentId == parentId).ToList();
        var groupNames = groups.Select(g => NameOf(g, "Untitled Folder")).ToList();
        var items = new List<ImportedItem>();
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (!context.Reached.Add(group.Index))
            {
                // Its own parent chain leads back to it, which Bruno's importer would recurse into forever.
                continue;
            }

            context.RequestsInFolders += context.Resources.Count(r => r.Type == "request" && r.ParentId == group.Id);
            var name = Unique(groupNames[i], i, groupNames);
            items.Add(new ImportedFolder
            {
                Name = name,
                Seq = 0,
                WritesFolderFile = false,
                Items = Children(context, group.Id, Join(where, name)),
            });
        }

        var requests = context.Resources.Where(r => r.Type == "request" && r.ParentId == parentId).ToList();
        var requestNames = requests.Select(r => NameOf(r, "Untitled Request")).ToList();
        for (var i = 0; i < requests.Count; i++)
        {
            context.Reached.Add(requests[i].Index);
            var name = Unique(requestNames[i], i, requestNames);
            if (Request(context, requests[i].Json, name, i + 1, Join(where, name)) is { } request)
            {
                items.Add(request);
            }
        }

        return items;
    }

    /// <summary><c>addSuffixToDuplicateName</c>: the name, or <c>Name_n</c> with n the earlier siblings of that name.</summary>
    private static string Unique(string name, int index, List<string> names)
    {
        var earlier = 0;
        for (var i = 0; i < index; i++)
        {
            if (names[i] == name)
            {
                earlier++;
            }
        }

        return earlier == 0 ? name : $"{name}_{earlier}";
    }

    private static ImportedRequest? Request(Context context, JsonElement json, string name, int seq, string path)
    {
        var method = JsValues.Get(json, "method");
        if (!JsValues.IsTruthy(method))
        {
            context.Notes.Add(new(path, "Skipped: it has no method, which INU can't write."));
            return null;
        }

        var headers = Array(JsValues.Get(json, "headers"))
            .Select(h => new ImportedRow(JsString(JsValues.Get(h, "name")), NormalizeVariables(JsString(JsValues.Get(h, "value"))), JsString(JsValues.Get(h, "description")), !JsValues.IsTruthy(JsValues.Get(h, "disabled"))))
            .ToList();

        var parameters = Array(JsValues.Get(json, "parameters"))
            .Select(p => new ImportedParam(JsString(JsValues.Get(p, "name")), NormalizeVariables(JsString(JsValues.Get(p, "value"))), JsString(JsValues.Get(p, "description")), ImportedParamKind.Query, !JsValues.IsTruthy(JsValues.Get(p, "disabled"))))
            .Concat(Array(JsValues.Get(json, "pathParameters")).Select(p => new ImportedParam(JsString(JsValues.Get(p, "name")), NormalizeVariables(JsString(JsValues.Get(p, "value"))), "", ImportedParamKind.Path, true)))
            .ToList();

        var (body, isGraphQL) = Body(context, json, path);
        if (JsValues.IsTruthy(JsValues.Get(json, "description")))
        {
            context.Notes.Add(new(path, "Its description isn't imported: Bruno's importer drops request descriptions, and INU does too."));
        }

        NoteSettings(context, json, path);
        return new ImportedRequest
        {
            Name = name,
            Seq = seq,
            IsGraphQL = isGraphQL,
            Method = JsValues.ToJsString(method!.Value),
            Url = NormalizeVariables(JsString(JsValues.Get(json, "url"))),
            Headers = headers,
            Params = parameters,
            Body = body,
            Auth = Auth(context, json, path),
            Settings = Settings(json),
        };
    }

    /// <summary>The body as the importer's switch on the MIME type makes it, and a note for each body it drops.</summary>
    private static (ImportedBody Body, bool IsGraphQL) Body(Context context, JsonElement json, string path)
    {
        var body = JsValues.Get(json, "body");
        var rawMimeType = JsValues.Get(body, "mimeType");
        var mimeType = (JsValues.IsTruthy(rawMimeType) ? JsString(rawMimeType) : "").Split(';')[0];
        var text = JsValues.Get(body, "text");
        var hasText = JsValues.IsTruthy(text);
        var typeIsEmptyText = rawMimeType is { ValueKind: JsonValueKind.String } empty && empty.GetString()!.Length == 0;

        switch (mimeType)
        {
            case "application/json":
                return (new ImportedBody(ImportedBodyMode.Json) { Text = NormalizeVariables(JsString(text)) }, false);
            case "application/x-www-form-urlencoded":
                return (new ImportedBody(ImportedBodyMode.FormUrlEncoded)
                {
                    Fields = Array(JsValues.Get(body, "params"))
                        .Select(p => new ImportedRow(JsString(JsValues.Get(p, "name")), NormalizeVariables(JsString(JsValues.Get(p, "value"))), JsString(JsValues.Get(p, "description")), !JsValues.IsTruthy(JsValues.Get(p, "disabled"))))
                        .ToList(),
                }, false);
            case "multipart/form-data":
                var fields = new List<ImportedMultipartField>();
                foreach (var field in Array(JsValues.Get(body, "params")))
                {
                    var name = JsString(JsValues.Get(field, "name"));
                    if (JsValues.AsString(JsValues.Get(field, "type")) == "file")
                    {
                        context.Notes.Add(new(path, $"Its field {name} is a file, which isn't imported: Bruno's importer writes it as an empty text field, and INU does too."));
                    }

                    // Bruno's importer makes every field text, a file's value being empty.
                    fields.Add(new ImportedMultipartField(name, false, NormalizeVariables(JsString(JsValues.Get(field, "value"))), [], JsString(JsValues.Get(field, "description")), !JsValues.IsTruthy(JsValues.Get(field, "disabled"))));
                }

                return (new ImportedBody(ImportedBodyMode.MultipartForm) { Multipart = fields }, false);
            case "text/plain":
                return (new ImportedBody(ImportedBodyMode.Text) { Text = NormalizeVariables(JsString(text)) }, false);
            case "text/xml" or "application/xml":
                return (new ImportedBody(ImportedBodyMode.Xml) { Text = NormalizeVariables(JsString(text)) }, false);
            case "application/graphql":
                var (query, variables) = GraphQL(context, text, path);
                return (new ImportedBody(ImportedBodyMode.GraphQL) { GraphQLQuery = query, GraphQLVariables = variables }, true);
        }

        if (typeIsEmptyText && hasText)
        {
            // An empty type with text is text, as Bruno's importer reads it.
            return (new ImportedBody(ImportedBodyMode.Text) { Text = NormalizeVariables(JsString(text)) }, false);
        }

        if (JsValues.AsString(JsValues.Get(body, "fileName")) is { Length: > 0 } fileName)
        {
            context.Notes.Add(new(path, $"Its body is the file {fileName}, which isn't imported: Bruno's importer writes no file bodies from Insomnia, so the request has no body."));
        }
        else if (mimeType.Length > 0)
        {
            context.Notes.Add(new(path, $"Its body, of type {mimeType}, isn't imported: Bruno's importer writes JSON, text, XML, form, multipart, and GraphQL bodies, so the request has no body."));
        }
        else if (hasText)
        {
            context.Notes.Add(new(path, "Its body has text but no type, which Bruno's importer drops, as INU does."));
        }

        return (ImportedBody.None, false);
    }

    /// <summary><c>parseGraphQL</c>: the query and the variables as JSON with two spaces, each empty when the text isn't JSON.</summary>
    private static (string Query, string Variables) GraphQL(Context context, JsonElement? text, string path)
    {
        if (text is not { ValueKind: JsonValueKind.String } source)
        {
            context.Notes.Add(new(path, "Its GraphQL body isn't JSON, so its query is left empty, as Bruno's importer leaves it."));
            return ("", "");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(source.GetString()!);
        }
        catch (JsonException)
        {
            context.Notes.Add(new(path, "Its GraphQL body isn't JSON, so its query is left empty, as Bruno's importer leaves it."));
            return ("", "");
        }

        using (document)
        {
            var parsed = document.RootElement;
            var query = NormalizeVariables(JsString(JsValues.Get(parsed, "query")));
            var variables = JsValues.Get(parsed, "variables") is { } value ? JsValues.StringifyIndented(value) : "";
            return (query, variables);
        }
    }

    /// <summary>
    /// The importer's auth for a request: Basic and Bearer with their fields, none for no auth or none
    /// set, and No Auth with a note for any other type, which Bruno's importer leaves out.
    /// </summary>
    private static ImportedAuth Auth(Context context, JsonElement json, string path)
    {
        var auth = JsValues.Get(json, "authentication");
        var type = JsString(JsValues.Get(auth, "type"));
        switch (type)
        {
            case "basic":
                return new ImportedAuth("basic")
                {
                    Fields = [("username", NormalizeVariables(JsString(JsValues.Get(auth, "username")))), ("password", NormalizeVariables(JsString(JsValues.Get(auth, "password"))))],
                };
            case "bearer":
                return new ImportedAuth("bearer") { Fields = [("token", NormalizeVariables(JsString(JsValues.Get(auth, "token"))))] };
            case "" or "none":
                return ImportedAuth.None;
            default:
                context.Notes.Add(new(path, $"Its {type} auth isn't imported: Bruno's importer leaves it out, and so does INU, so the request has No Auth."));
                return ImportedAuth.None;
        }
    }

    /// <summary>Bruno's settings: URL encoding unless Insomnia turned it off, and the Authorization header never forwarded on a redirect.</summary>
    private static ImportedSettings Settings(JsonElement json)
    {
        var encodeUrl = JsValues.Get(JsValues.Get(json, "settings"), "encodeUrl") is not { ValueKind: JsonValueKind.False }
            && JsValues.Get(json, "settingEncodeUrl") is not { ValueKind: JsonValueKind.False };
        return new ImportedSettings(encodeUrl, ForwardAuthorizationHeader: false);
    }

    /// <summary>A note for each of Insomnia's per-request settings that differs from its default, which Bruno's importer doesn't read.</summary>
    private static void NoteSettings(Context context, JsonElement json, string path)
    {
        var changed = new List<string>();
        if (JsValues.AsString(JsValues.Get(json, "settingFollowRedirects")) is { } redirects && redirects != "global")
        {
            changed.Add("settingFollowRedirects");
        }

        if (JsValues.Get(json, "settingSendCookies") is { ValueKind: JsonValueKind.False })
        {
            changed.Add("settingSendCookies");
        }

        if (JsValues.Get(json, "settingStoreCookies") is { ValueKind: JsonValueKind.False })
        {
            changed.Add("settingStoreCookies");
        }

        if (JsValues.Get(json, "settingRebuildPath") is { ValueKind: JsonValueKind.False })
        {
            changed.Add("settingRebuildPath");
        }

        if (JsValues.Get(json, "settingDisableRenderRequestBody") is { ValueKind: JsonValueKind.True })
        {
            changed.Add("settingDisableRenderRequestBody");
        }

        if (changed.Count > 0)
        {
            context.Notes.Add(new(path, $"Its {string.Join(", ", changed)} {(changed.Count == 1 ? "setting isn't" : "settings aren't")} imported: Bruno's importer keeps only URL encoding, and INU does too."));
        }
    }

    /// <summary>
    /// The environments as <c>buildV4Environments</c> makes them: the first environment whose parent is
    /// the workspace is the base, and each other environment is named over the base's variables, its
    /// own winning. A second base environment is left out, as Bruno's importer leaves it out.
    /// </summary>
    private static List<ImportedEnvironment> Environments(Context context, string? workspaceId)
    {
        var environments = context.Resources.Where(r => r.Type == "environment").ToList();
        var bases = environments.Where(e => e.ParentId == workspaceId).ToList();
        var baseEnvironment = bases.FirstOrDefault();
        var baseVariables = baseEnvironment is null ? new List<(string Name, string Value)>() : Flatten(JsValues.Get(baseEnvironment.Json, "data"));

        var result = new List<ImportedEnvironment>();
        if (baseEnvironment is not null)
        {
            result.Add(new(NameOf(baseEnvironment, "Environment 1"), Variables(baseVariables)));
        }

        var subs = environments.Where(e => e.ParentId != workspaceId).ToList();
        for (var i = 0; i < subs.Count; i++)
        {
            // Bruno passes the index on as idx + 1 and adds one more for the name, so the fallback is "Environment i + 2".
            var merged = Merge(baseVariables, Flatten(JsValues.Get(subs[i].Json, "data")));
            result.Add(new(NameOf(subs[i], $"Environment {i + 2}"), Variables(merged)));
        }

        if (bases.Count > 1)
        {
            context.Notes.Add(new("Collection", $"The workspace has {bases.Count} base environments; only the first is imported, as Bruno's importer does."));
        }

        return result;
    }

    private static List<ImportedVariable> Variables(IEnumerable<(string Name, string Value)> flat) =>
        [.. flat.Select(v => new ImportedVariable(v.Name, v.Value, true))];

    /// <summary><c>flattenObject</c>: nested objects and arrays as dotted and bracketed names, every other value as text.</summary>
    private static List<(string Name, string Value)> Flatten(JsonElement? data)
    {
        var values = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        if (JsValues.IsTruthy(data))
        {
            Step(data!.Value, "", values);
        }

        return [.. JsValues.OrderKeys(values.Keys).Select(key => (key, values[key]))];
    }

    private static void Step(JsonElement value, string path, OrderedDictionary<string, string> values)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var (key, child) in JsValues.Entries(value))
                {
                    Step(child, path.Length > 0 ? $"{path}.{key}" : key, values);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    Step(item, path.Length > 0 ? $"{path}[{index}]" : $"[{index}]", values);
                    index++;
                }

                break;
            default:
                values[path] = JsValues.ToJsString(value);
                break;
        }
    }

    /// <summary><c>{ ...base, ...sub }</c>: the base's names in their order, the sub's replacing or adding to them.</summary>
    private static List<(string Name, string Value)> Merge(IEnumerable<(string Name, string Value)> baseVariables, IEnumerable<(string Name, string Value)> subVariables)
    {
        var merged = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in baseVariables.Concat(subVariables))
        {
            merged[name] = value;
        }

        return [.. JsValues.OrderKeys(merged.Keys).Select(key => (key, merged[key]))];
    }

    /// <summary>The notes for what Bruno's importer leaves out of the export as a whole: gRPC and WebSocket requests, cookies, and what the tree can't reach.</summary>
    private static void NoteUnsupported(Context context, string where)
    {
        foreach (var (type, singular, plural) in new[] { ("grpc_request", "gRPC request", "gRPC requests"), ("websocket_request", "WebSocket request", "WebSocket requests") })
        {
            var count = context.Resources.Count(r => r.Type == type);
            if (count > 0)
            {
                context.Notes.Add(new(where, $"{count} {(count == 1 ? singular : plural)} {(count == 1 ? "isn't" : "aren't")} imported: Bruno's importer leaves {(count == 1 ? "it" : "them")} out, and so does INU."));
            }
        }

        var cookies = context.Resources.Where(r => r.Type == "cookie_jar")
            .Sum(r => Array(JsValues.Get(r.Json, "cookies")).Count);
        if (cookies > 0)
        {
            context.Notes.Add(new(where, $"The export's cookie jar holds {cookies} cookie{(cookies == 1 ? "" : "s")}, which {(cookies == 1 ? "isn't" : "aren't")} imported: Bruno's importer leaves {(cookies == 1 ? "it" : "them")} out, and INU doesn't keep cookies yet."));
        }

        var unreachable = context.Resources.Count(r => r.Type is "request" or "request_group" && !context.Reached.Contains(r.Index));
        if (unreachable > 0)
        {
            context.Notes.Add(new(where, $"{unreachable} request{(unreachable == 1 ? "" : "s")} or folder{(unreachable == 1 ? "" : "s")} whose folder isn't in the export {(unreachable == 1 ? "isn't" : "aren't")} imported, as Bruno's importer leaves them out."));
        }

        if (context.RequestsInFolders > 0)
        {
            context.Notes.Add(new(where, $"Bruno's importer writes each of the {context.RequestsInFolders} request{(context.RequestsInFolders == 1 ? "" : "s")} in a folder twice, the second copy as Name (1). INU writes {(context.RequestsInFolders == 1 ? "it" : "each")} once."));
        }
    }

    /// <summary>The name a resource is given, or its fallback when it has none (an empty name counts as none, as Postman's does).</summary>
    private static string NameOf(Resource resource, string fallback) => NameOf(resource.Json, fallback);

    private static string NameOf(JsonElement json, string fallback)
    {
        var name = JsValues.Get(json, "name");
        var text = JsValues.IsTruthy(name) ? JsValues.Trim(JsString(name)) : "";
        return text.Length > 0 ? text : fallback;
    }

    /// <summary><c>normalizeVariables</c>: each <c>{{…}}</c> loses its first <c>_.</c> and its spaces, so Insomnia's <c>{{ _.name }}</c> is Bruno's <c>{{name}}</c>.</summary>
    public static string NormalizeVariables(string value)
    {
        foreach (var variable in Variables().Matches(value).Select(m => m.Value).ToList())
        {
            var at = value.IndexOf(variable, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            var underscore = variable.IndexOf("_.", StringComparison.Ordinal);
            var replacement = (underscore < 0 ? variable : variable.Remove(underscore, 2)).Replace(" ", "", StringComparison.Ordinal);
            var end = at + variable.Length;
            value = value[..at] + ExpandReplacement(replacement, variable, value[..at], value[end..]) + value[end..];
        }

        return value;
    }

    /// <summary>A replacement string's <c>$$</c>, <c>$&amp;</c>, <c>$`</c>, and <c>$'</c>, which JavaScript's <c>replace</c> reads in a replacement.</summary>
    private static string ExpandReplacement(string replacement, string matched, string before, string after)
    {
        if (replacement.IndexOf('$', StringComparison.Ordinal) < 0)
        {
            return replacement;
        }

        var text = new StringBuilder();
        for (var i = 0; i < replacement.Length; i++)
        {
            if (replacement[i] == '$' && i + 1 < replacement.Length)
            {
                var expansion = replacement[i + 1] switch
                {
                    '$' => "$",
                    '&' => matched,
                    '`' => before,
                    '\'' => after,
                    _ => null,
                };
                if (expansion is not null)
                {
                    text.Append(expansion);
                    i++;
                    continue;
                }
            }

            text.Append(replacement[i]);
        }

        return text.ToString();
    }

    /// <summary><c>String(value ?? '')</c>: nothing for a missing value, text as it is, and JavaScript's text for the rest.</summary>
    private static string JsString(JsonElement? value) => value switch
    {
        null => "",
        { ValueKind: JsonValueKind.Null } => "",
        { ValueKind: JsonValueKind.String } text => text.GetString()!,
        { ValueKind: JsonValueKind.Object } => "[object Object]",
        { ValueKind: JsonValueKind.Array } items => string.Join(',', items.EnumerateArray().Select(item => JsString(item))),
        var scalar => JsValues.ToJsString(scalar.Value),
    };

    private static List<JsonElement> Array(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Array } array ? [.. array.EnumerateArray()] : [];

    private static string Join(string where, string name) => where.Length == 0 ? name : $"{where} / {name}";

    /// <summary><c>/\{\{.*?\}\}/g</c>, Bruno's <c>regexVariable</c>: a variable ends at the first <c>}}</c> on its line.</summary>
    [GeneratedRegex("\\{\\{[^\\r\\n\\u2028\\u2029]*?\\}\\}")]
    private static partial Regex Variables();
}
