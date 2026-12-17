using System.Text.Json;
using System.Text.RegularExpressions;

namespace Inu.Core.Import;

/// <summary>What reading an export gave: a collection and its notes, or why there's none.</summary>
public sealed record ImportReadResult(ImportTree? Collection, IReadOnlyList<ImportNote> Notes, string? Error)
{
    public static ImportReadResult Failed(string error) => new(null, [], error);
}

/// <summary>
/// A Postman Collection v2.0 or v2.1 export read as Bruno's importer reads one:
/// <c>@usebruno/converters</c> 0.26.0's <c>postman-to-bruno.js</c>, the version Bruno's CLI 4.4.0
/// depends on (decision 153). Names are made unique per folder, values made strings, URLs, headers,
/// parameters, bodies, auth, settings, descriptions, and the collection's variables converted as it
/// converts them. Bruno also rewrites Postman's scripts and tests into its own and keeps saved
/// responses as examples; INU does neither, so each is a note instead, as is everything else
/// Bruno's importer leaves out without a word.
/// </summary>
public static partial class PostmanExport
{
    /// <summary>The schemas Bruno accepts: v2.0 and v2.1, at either of Postman's hosts.</summary>
    private static readonly HashSet<string> Schemas = new(StringComparer.Ordinal)
    {
        "https://schema.getpostman.com/json/collection/v2.0.0/collection.json",
        "https://schema.getpostman.com/json/collection/v2.1.0/collection.json",
        "https://schema.postman.com/json/collection/v2.0.0/collection.json",
        "https://schema.postman.com/json/collection/v2.1.0/collection.json",
    };

    /// <summary>The <c>protocolProfileBehavior</c> settings Bruno's importer reads; any other is a note.</summary>
    private static readonly HashSet<string> ReadBehaviors = new(StringComparer.Ordinal)
    {
        "disableUrlEncoding", "followAuthorizationHeader", "followRedirects", "maxRedirects", "disabledSystemHeaders",
    };

    /// <summary>The auth modes INU writes. Bruno's importer also makes OAuth 1.0, OAuth 2.0, and Akamai EdgeGrid.</summary>
    private static readonly HashSet<string> WrittenAuth = new(StringComparer.Ordinal) { "basic", "bearer", "apikey", "digest", "ntlm", "awsv4" };

    /// <summary>Whether <paramref name="json"/> looks like a Postman export at all: its <c>info.schema</c> names Postman's.</summary>
    public static bool Recognises(JsonElement json)
    {
        var info = JsValues.Get(json, "info") ?? JsValues.Get(JsValues.Get(json, "collection"), "info");
        return JsValues.AsString(JsValues.Get(info, "schema")) is { } schema && schema.Contains("postman.com/json/collection", StringComparison.Ordinal);
    }

    /// <summary>Reads an export's bytes. A file that isn't a v2.0 or v2.1 collection is an error saying what it is instead.</summary>
    public static ImportReadResult Read(ReadOnlyMemory<byte> utf8)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8, new JsonDocumentOptions { AllowTrailingCommas = false, MaxDepth = 256 });
        }
        catch (JsonException e)
        {
            return ImportReadResult.Failed($"it isn't JSON ({e.Message}). Export the collection from Postman again (… → Export → Collection v2.1).");
        }

        using (document)
        {
            return Read(document.RootElement);
        }
    }

    public static ImportReadResult Read(JsonElement root)
    {
        // Newer exports wrap the collection in { "collection": { … } }.
        var collection = JsValues.Get(JsValues.Get(root, "collection"), "info") is not null ? JsValues.Get(root, "collection")!.Value : root;
        if (collection.ValueKind != JsonValueKind.Object || JsValues.Get(collection, "info") is not { ValueKind: JsonValueKind.Object } info)
        {
            return ImportReadResult.Failed("it isn't a Postman collection: it has no info block. Export the collection from Postman (… → Export → Collection v2.1).");
        }

        var schema = JsValues.AsString(JsValues.Get(info, "schema"));
        if (schema is null || !Schemas.Contains(schema))
        {
            return ImportReadResult.Failed(
                $"it's {(schema is null ? "a collection with no schema" : $"a collection in {schema}")}, and only Postman Collection v2.0 and v2.1 can be imported, as in Bruno. Export it from Postman as Collection v2.1.");
        }

        var notes = new List<ImportNote>();
        const string Where = "Collection";
        NoteScripts(JsValues.Get(collection, "event"), Where, notes);

        var variables = new List<ImportedVariable>();
        if (JsValues.Get(collection, "variable") is { ValueKind: JsonValueKind.Array } list)
        {
            foreach (var variable in list.EnumerateArray())
            {
                var key = JsValues.Get(variable, "key");
                var value = JsValues.Get(variable, "value");
                if (JsValues.IsNullish(key) && JsValues.IsNullish(value))
                {
                    continue;
                }

                // (v.key ?? '').replace(invalidVariableCharacterRegex, '_'): a key that isn't a string is String()'d.
                var name = JsValues.IsNullish(key) ? "" : JsValues.ToJsString(key!.Value);
                var safe = InvalidVariableCharacter().Replace(name, "_");
                if (safe != name)
                {
                    notes.Add(new(Where, $"The variable {name} is called {safe} in Bruno, which allows only letters, digits, _, -, and . in a variable's name. Change every {{{{{name}}}}} to {{{{{safe}}}}}."));
                }

                var text = JsValues.IsNullish(value) ? "" : value!.Value.ValueKind == JsonValueKind.String ? value.Value.GetString()! : JsValues.Stringify(value.Value);
                variables.Add(new ImportedVariable(safe, text, !JsValues.IsTruthy(JsValues.Get(variable, "disabled"))));
            }
        }

        var auth = Auth(JsValues.Get(collection, "auth"), Where, notes);
        var name0 = JsValues.IsTruthy(JsValues.Get(info, "name")) ? JsValues.ToJsString(JsValues.Get(info, "name")!.Value) : "Untitled Collection";
        var items = JsValues.Get(collection, "item") is { ValueKind: JsonValueKind.Array } array ? Items(array, "", notes) : [];

        return new ImportReadResult(
            new ImportTree
            {
                Name = name0,
                Docs = Description(JsValues.Get(info, "description")),
                Auth = auth ?? ImportedAuth.None,
                Variables = variables,
                Items = items,
            },
            notes,
            null);
    }

    /// <summary><c>/[^\w-.]/g</c>, Bruno's <c>invalidVariableCharacterRegex</c>; JavaScript's <c>\w</c> is ASCII.</summary>
    [GeneratedRegex("[^A-Za-z0-9_\\-.]")]
    private static partial Regex InvalidVariableCharacter();

    private static List<ImportedItem> Items(JsonElement items, string parentPath, List<ImportNote> notes)
    {
        var result = new List<ImportedItem>();
        var folders = new HashSet<string>(StringComparer.Ordinal);
        var requests = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                notes.Add(new(Join(parentPath, $"Item {index}"), "Skipped: it isn't a folder or a request (not a JSON object), as Bruno skips it."));
                continue;
            }

            var itemName = JsValues.IsTruthy(JsValues.Get(item, "name")) ? JsValues.ToJsString(JsValues.Get(item, "name")!.Value) : null;
            var path = Join(parentPath, itemName ?? $"Item {index}");
            var request = JsValues.Get(item, "request");
            if (!JsValues.IsTruthy(request))
            {
                var name = Unique(itemName ?? "Untitled Folder", folders);
                NoteScripts(JsValues.Get(item, "event"), path, notes);
                NoteItemVariables(item, path, notes);
                var children = JsValues.Get(item, "item") is { ValueKind: JsonValueKind.Array } inner ? Items(inner, path, notes) : [];
                result.Add(new ImportedFolder
                {
                    Name = name,
                    Seq = index,
                    Docs = Description(JsValues.Get(item, "description")),
                    Auth = Auth(JsValues.Get(item, "auth"), path, notes) ?? ImportedAuth.Inherit,
                    Items = children,
                });
                continue;
            }

            if (Request(item, request!.Value, index, itemName, parentPath, requests, notes) is { } converted)
            {
                result.Add(converted);
            }
        }

        return result;
    }

    private static ImportedRequest? Request(JsonElement item, JsonElement request, int index, string? itemName, string parentPath, HashSet<string> taken, List<ImportNote> notes)
    {
        var rawMethod = JsValues.AsString(JsValues.Get(request, "method"));
        if (rawMethod is null || JsTrim(rawMethod).Length == 0)
        {
            notes.Add(new(Join(parentPath, itemName ?? $"Item {index}"), "Skipped: it has no method, as Bruno skips it."));
            return null;
        }

        // Notes name the request as it's called in Bruno, so a second "Get user" is "Get user_1".
        var name = Unique(itemName ?? "Untitled Request", taken);
        var path = Join(parentPath, name);
        var behavior = JsValues.Get(item, "protocolProfileBehavior");
        var settings = new ImportedSettings(
            EncodeUrl: JsValues.Get(behavior, "disableUrlEncoding") is not { ValueKind: JsonValueKind.True },
            ForwardAuthorizationHeader: JsValues.Get(behavior, "followAuthorizationHeader") is { ValueKind: JsonValueKind.True });
        if (JsValues.Get(behavior, "followRedirects") is { } follow)
        {
            if (follow.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                settings = settings with { FollowRedirects = follow.ValueKind == JsonValueKind.True };
            }
            else
            {
                notes.Add(new(path, "Its followRedirects setting isn't true or false, so it was left out, and the request follows redirects."));
            }
        }

        if (JsValues.Get(behavior, "maxRedirects") is { } max)
        {
            // parseMaxRedirects: a number of 0 or more, its fraction dropped; anything else a warning.
            if (max.ValueKind == JsonValueKind.Number && max.GetDouble() is var count && double.IsFinite(count) && count >= 0)
            {
                settings = settings with { MaxRedirects = (int)Math.Min(Math.Truncate(count), int.MaxValue) };
            }
            else
            {
                notes.Add(new(path, "Its maxRedirects isn't a number of 0 or more, so it was left out, as Bruno leaves it out."));
            }
        }

        if (JsValues.Get(behavior, "disabledSystemHeaders") is { ValueKind: JsonValueKind.Object } disabledHeaders)
        {
            settings = settings with
            {
                OmitHeaders = [.. disabledHeaders.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.True).Select(p => p.Name.Trim()).Where(n => n.Length > 0)],
            };
        }

        if (behavior is { ValueKind: JsonValueKind.Object } behaviors)
        {
            foreach (var other in behaviors.EnumerateObject().Where(p => !ReadBehaviors.Contains(p.Name)))
            {
                notes.Add(new(path, $"Postman's {other.Name} setting has no Bruno equivalent, so it was left out."));
            }
        }

        NoteScripts(JsValues.Get(item, "event"), path, notes);
        NoteItemVariables(item, path, notes);
        if (JsValues.Get(item, "response") is { ValueKind: JsonValueKind.Array } responses && responses.GetArrayLength() > 0)
        {
            var count = responses.GetArrayLength();
            notes.Add(new(path, $"{(count == 1 ? "Its saved response (an example) wasn't" : $"Its {count} saved responses (examples) weren't")} imported: INU doesn't write Bruno's examples yet."));
        }

        foreach (var unused in new[] { "proxy", "certificate" })
        {
            if (JsValues.Get(request, unused) is not null)
            {
                notes.Add(new(path, $"Its {unused} setting has no place in a Bruno request, so it was left out; set it for the collection in Bruno instead."));
            }
        }

        var url = Url(JsValues.Get(request, "url"), out var fragment);
        if (fragment is not null)
        {
            notes.Add(new(path, $"The URL's fragment ({fragment}) was left out, as Bruno leaves it out; servers never receive it."));
        }

        var headers = new List<ImportedRow>();
        foreach (var header in Headers(JsValues.Get(request, "header")).Where(h => !h.Empty))
        {
            headers.Add(new ImportedRow(header.Name, header.Value, header.Description, !header.Disabled));
        }

        var body = Body(JsValues.Get(request, "body"), JsValues.Get(request, "header"), out var isGraphQL);
        if (body.Mode == ImportedBodyMode.File && !ImportMediaTypes.IsKnown(body.FilePath))
        {
            notes.Add(new(path, $"Its file body's content type is {ImportMediaTypes.Fallback}: INU knows only common extensions, and Bruno's import may name a type for this one. Set it in Bruno if the server needs one."));
        }

        if (body.Mode == ImportedBodyMode.MultipartForm || body.Mode == ImportedBodyMode.File)
        {
            notes.Add(new(path, body.Mode == ImportedBodyMode.File
                ? "Its body is a file on the computer that exported it; check the path in Bruno."
                : "Its multipart form was imported for Bruno, but INU doesn't send multipart forms yet."));
        }
        var parameters = new List<ImportedParam>();
        var urlObject = JsValues.Get(request, "url");
        if (JsValues.Get(urlObject, "query") is { ValueKind: JsonValueKind.Array } query)
        {
            foreach (var parameter in query.EnumerateArray())
            {
                var key = JsValues.Get(parameter, "key");
                var value = JsValues.Get(parameter, "value");
                if (JsValues.IsNullish(key) && JsValues.IsNullish(value))
                {
                    continue;
                }

                parameters.Add(new ImportedParam(JsValues.EnsureString(key)!, JsValues.EnsureString(value)!, Description(JsValues.Get(parameter, "description")), ImportedParamKind.Query, !JsValues.IsTruthy(JsValues.Get(parameter, "disabled"))));
            }
        }

        if (JsValues.Get(urlObject, "variable") is { ValueKind: JsonValueKind.Array } variables)
        {
            foreach (var parameter in variables.EnumerateArray())
            {
                var key = JsValues.Get(parameter, "key");
                if (!JsValues.IsTruthy(key))
                {
                    continue;
                }

                // Bruno turns every path variable on, a disabled one too.
                parameters.Add(new ImportedParam(JsValues.EnsureString(key)!, JsValues.EnsureString(JsValues.Get(parameter, "value"))!, Description(JsValues.Get(parameter, "description")), ImportedParamKind.Path, true));
            }
        }

        return new ImportedRequest
        {
            Name = name,
            Seq = index,
            IsGraphQL = isGraphQL,
            Method = rawMethod.ToUpperInvariant(),
            Url = url,
            Headers = headers,
            Params = parameters,
            Body = body,
            Auth = Auth(JsValues.Get(request, "auth"), path, notes) ?? ImportedAuth.Inherit,
            Settings = settings,
            Docs = Description(JsValues.Get(request, "description")),
        };
    }

    /// <summary>
    /// The importer's <c>constructUrl</c>: a string as it is; an object's <c>raw</c> up to its first
    /// <c>#</c>; or, with no <c>raw</c>, the URL put together from its parts.
    /// </summary>
    private static string Url(JsonElement? url, out string? fragment)
    {
        fragment = null;
        if (!JsValues.IsTruthy(url))
        {
            return "";
        }

        if (url!.Value.ValueKind == JsonValueKind.String)
        {
            return url.Value.GetString()!;
        }

        if (url.Value.ValueKind != JsonValueKind.Object)
        {
            return "";
        }

        if (JsValues.Get(url, "raw") is { ValueKind: JsonValueKind.String } rawElement && rawElement.GetString() is { Length: > 0 } raw)
        {
            var hash = raw.IndexOf('#', StringComparison.Ordinal);
            if (hash < 0)
            {
                return raw;
            }

            fragment = raw[hash..];
            return raw[..hash];
        }

        // constructUrlFromParts.
        var protocol = JsValues.Get(url, "protocol") is { ValueKind: JsonValueKind.String } p ? p.GetString()! : "http";
        var hostElement = JsValues.Get(url, "host");
        var host = hostElement is { ValueKind: JsonValueKind.Array } hosts
            ? string.Join('.', hosts.EnumerateArray().Where(h => JsValues.IsTruthy(h)).Select(JsValues.ToJsString))
            : JsValues.IsTruthy(hostElement) ? JsValues.ToJsString(hostElement!.Value) : "";
        var pathElement = JsValues.Get(url, "path");
        var path = pathElement is { ValueKind: JsonValueKind.Array } segments
            ? string.Join('/', segments.EnumerateArray().Select(s => s.ValueKind is JsonValueKind.Null ? "" : JsValues.ToJsString(s)))
            : JsValues.IsTruthy(pathElement) ? JsValues.ToJsString(pathElement!.Value) : "";
        var portElement = JsValues.Get(url, "port");
        var port = JsValues.IsTruthy(portElement) ? ":" + JsValues.ToJsString(portElement!.Value) : "";
        var query = "";
        if (JsValues.Get(url, "query") is { ValueKind: JsonValueKind.Array } pairs && pairs.GetArrayLength() > 0)
        {
            query = "?" + string.Join('&', pairs.EnumerateArray()
                .Where(q => JsValues.IsTruthy(q) && JsValues.IsTruthy(JsValues.Get(q, "key")))
                .Select(q => $"{JsValues.ToJsString(JsValues.Get(q, "key")!.Value)}={(JsValues.IsTruthy(JsValues.Get(q, "value")) ? JsValues.ToJsString(JsValues.Get(q, "value")!.Value) : "")}"));
        }

        return $"{protocol}://{host}{port}{(path.Length > 0 ? "/" + path : "")}{query}";
    }

    /// <summary>A header as <c>normalizeHeaders</c> gives it: its name and value as <c>ensureString</c> makes them, and each as given when it was text.</summary>
    private sealed record HeaderEntry(bool Empty, string Name, string Value, string? KeyText, string? ValueText, string Description, bool Disabled);

    /// <summary>
    /// The importer's <c>normalizeHeaders</c>: an array of objects or <c>Key: Value</c> strings, or
    /// one string of such lines. A header with neither a key nor a value is <see cref="HeaderEntry.Empty"/>.
    /// </summary>
    private static List<HeaderEntry> Headers(JsonElement? headers)
    {
        var result = new List<HeaderEntry>();
        if (headers is { ValueKind: JsonValueKind.String } text)
        {
            foreach (var line in Regex.Split(text.GetString()!, "\r?\n").Where(l => l.Length > 0))
            {
                result.Add(StringHeader(line));
            }
        }
        else if (headers is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var header in array.EnumerateArray())
            {
                if (header.ValueKind == JsonValueKind.String)
                {
                    result.Add(StringHeader(header.GetString()!));
                    continue;
                }

                var key = JsValues.Get(header, "key");
                var value = JsValues.Get(header, "value");
                result.Add(new HeaderEntry(
                    JsValues.IsNullish(key) && JsValues.IsNullish(value),
                    JsValues.EnsureString(key)!,
                    JsValues.EnsureString(value)!,
                    JsValues.AsString(key),
                    JsValues.AsString(value),
                    Description(JsValues.Get(header, "description")),
                    JsValues.IsTruthy(JsValues.Get(header, "disabled"))));
            }
        }

        return result;
    }

    /// <summary><c>parseStringHeader</c>: split at the first colon, both sides trimmed; a header without one has no value.</summary>
    private static HeaderEntry StringHeader(string line)
    {
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        var key = colon < 0 ? JsTrim(line) : JsTrim(line[..colon]);
        var value = colon < 0 ? "" : JsTrim(line[(colon + 1)..]);
        return new HeaderEntry(false, key, value, key, value, "", false);
    }

    private static ImportedBody Body(JsonElement? body, JsonElement? headers, out bool isGraphQL)
    {
        isGraphQL = false;
        var mode = JsValues.Get(body, "mode");
        if (!JsValues.IsTruthy(mode))
        {
            return ImportedBody.None;
        }

        switch (JsValues.AsString(mode))
        {
            case "formdata":
                var fields = new List<ImportedMultipartField>();
                if (JsValues.Get(body, "formdata") is { ValueKind: JsonValueKind.Array } formdata)
                {
                    foreach (var field in formdata.EnumerateArray())
                    {
                        var key = JsValues.Get(field, "key");
                        var value = JsValues.Get(field, "value");
                        if (JsValues.IsNullish(key) && JsValues.IsNullish(value))
                        {
                            continue;
                        }

                        var type = JsValues.AsString(JsValues.Get(field, "type"));
                        var src = JsValues.Get(field, "src");
                        var isFile = type == "file" || type == "default" && JsValues.IsTruthy(src);
                        IReadOnlyList<string> files = !isFile ? []
                            : src is { ValueKind: JsonValueKind.Array } sources ? [.. sources.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.Null ? "" : JsValues.ToJsString(s))]
                            : JsValues.IsTruthy(src) ? [JsValues.ToJsString(src!.Value)] : [];
                        var text = isFile ? ""
                            : value is { ValueKind: JsonValueKind.Array } parts ? string.Concat(parts.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.Null ? "" : JsValues.ToJsString(s)))
                            : JsValues.EnsureString(value)!;
                        var contentType = JsValues.Get(field, "contentType");
                        fields.Add(new ImportedMultipartField(JsValues.EnsureString(key)!, isFile, text, files, Description(JsValues.Get(field, "description")), !JsValues.IsTruthy(JsValues.Get(field, "disabled")))
                        {
                            ContentType = JsValues.IsTruthy(contentType) ? JsValues.ToJsString(contentType!.Value) : "",
                        });
                    }
                }

                return new ImportedBody(ImportedBodyMode.MultipartForm) { Multipart = fields };
            case "urlencoded":
                var rows = new List<ImportedRow>();
                if (JsValues.Get(body, "urlencoded") is { ValueKind: JsonValueKind.Array } urlencoded)
                {
                    foreach (var field in urlencoded.EnumerateArray())
                    {
                        var key = JsValues.Get(field, "key");
                        var value = JsValues.Get(field, "value");
                        if (JsValues.IsNullish(key) && JsValues.IsNullish(value))
                        {
                            continue;
                        }

                        rows.Add(new ImportedRow(JsValues.EnsureString(key)!, JsValues.EnsureString(value)!, Description(JsValues.Get(field, "description")), !JsValues.IsTruthy(JsValues.Get(field, "disabled"))));
                    }
                }

                return new ImportedBody(ImportedBodyMode.FormUrlEncoded) { Fields = rows };
            case "raw":
                var language = JsValues.Get(JsValues.Get(JsValues.Get(body, "options"), "raw"), "language");
                var kind = JsValues.IsTruthy(language) ? JsValues.AsString(language) : LanguageByHeader(headers);
                var raw = JsValues.Get(body, "raw");

                // The body is the export's raw value as it is; Bruno keeps a value that isn't text as it is too, and its writers write nothing for it.
                var data = raw is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
                return new ImportedBody(kind switch { "json" => ImportedBodyMode.Json, "xml" => ImportedBodyMode.Xml, _ => ImportedBodyMode.Text }) { Text = data };
            case "file":
                var path = JsValues.EnsureString(JsValues.Get(JsValues.Get(body, "file"), "src"))!;
                return new ImportedBody(ImportedBodyMode.File) { FilePath = path, FileContentType = ImportMediaTypes.ForFile(path) };
            case "graphql":
                isGraphQL = true;
                var (queryText, variables) = GraphQL(JsValues.Get(body, "graphql"));
                return new ImportedBody(ImportedBodyMode.GraphQL) { GraphQLQuery = queryText, GraphQLVariables = variables };
            default:
                return ImportedBody.None;
        }
    }

    /// <summary><c>parseGraphQLRequest</c>: an object, or a string of JSON; its query and variables when each is text.</summary>
    private static (string Query, string Variables) GraphQL(JsonElement? source)
    {
        if (source is { ValueKind: JsonValueKind.String } text)
        {
            try
            {
                using var parsed = JsonDocument.Parse(text.GetString()!);
                return GraphQL(parsed.RootElement.Clone());
            }
            catch (JsonException)
            {
                return ("", "");
            }
        }

        return (JsValues.AsString(JsValues.Get(source, "query")) ?? "", JsValues.AsString(JsValues.Get(source, "variables")) ?? "");
    }

    /// <summary><c>searchLanguageByHeader</c>: the first enabled Content-Type says JSON or XML, or nothing.</summary>
    private static string? LanguageByHeader(JsonElement? headers)
    {
        foreach (var header in Headers(headers))
        {
            if (header.KeyText is { } name && name.Equals("content-type", StringComparison.OrdinalIgnoreCase) && !header.Disabled)
            {
                var type = header.ValueText;
                return type is null ? null : JsonType().IsMatch(type) ? "json" : XmlType().IsMatch(type) ? "xml" : null;
            }
        }

        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9_\\-]+/([A-Za-z0-9_\\-]+\\+)?json")]
    private static partial Regex JsonType();

    [GeneratedRegex("^[A-Za-z0-9_\\-]+/([A-Za-z0-9_\\-]+\\+)?xml")]
    private static partial Regex XmlType();

    /// <summary>
    /// The importer's <c>processAuth</c>: <c>null</c> for no auth object (inherit, or none for the
    /// collection), none for <c>noauth</c>, or the mode's fields. A mode INU doesn't write is none,
    /// with a note.
    /// </summary>
    private static ImportedAuth? Auth(JsonElement? auth, string path, List<ImportNote> notes)
    {
        if (!JsValues.IsTruthy(auth))
        {
            return null;
        }

        var type = JsValues.Get(auth, "type") is { } t && !JsValues.IsNullish(t) ? JsValues.ToJsString(t) : "undefined";
        if (type == "noauth")
        {
            return ImportedAuth.None;
        }

        // auth[auth.type] ?? []: an array of {key, value} (v2.1), the later of two keys winning, or an object (v2.0).
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (JsValues.Get(auth, type) is { } settings)
        {
            if (settings.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in settings.EnumerateArray())
                {
                    if (JsValues.Get(entry, "key") is { } key && !JsValues.IsNullish(key))
                    {
                        values[JsValues.ToJsString(key)] = JsValues.Get(entry, "value") ?? default;
                    }
                }
            }
            else if (settings.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in settings.EnumerateObject())
                {
                    values[property.Name] = property.Value;
                }
            }
        }

        string Value(string key) => JsValues.EnsureString(values.TryGetValue(key, out var v) && v.ValueKind != JsonValueKind.Undefined ? v : null)!;

        if (!WrittenAuth.Contains(type))
        {
            var label = type switch
            {
                "oauth1" => "OAuth 1.0",
                "oauth2" => "OAuth 2.0",
                "edgegrid" => "Akamai EdgeGrid",
                _ => null,
            };
            notes.Add(new(path, label is not null
                ? $"Its {label} auth wasn't imported: INU doesn't write {label} yet. It has No Auth instead; set it up again in Bruno."
                : $"Postman's {type} auth has no Bruno equivalent, so it has No Auth, as Bruno's import gives it."));
            return ImportedAuth.None;
        }

        IReadOnlyList<(string, string)> fields = type switch
        {
            "basic" or "digest" => [("username", Value("username")), ("password", Value("password"))],
            "bearer" => [("token", Value("token"))],
            "apikey" => [("key", Value("key")), ("value", Value("value")), ("placement", JsValues.AsString(values.GetValueOrDefault("in")) == "query" ? "queryparams" : "header")],
            "ntlm" => [("username", Value("username")), ("password", Value("password")), ("domain", Value("domain"))],
            "awsv4" => [("accessKeyId", Value("accessKey")), ("secretAccessKey", Value("secretKey")), ("sessionToken", Value("sessionToken")), ("service", Value("service")), ("region", Value("region")), ("profileName", "")],
            _ => [],
        };

        if (type == "ntlm" && Value("workstation").Length > 0)
        {
            notes.Add(new(path, "NTLM's workstation has no Bruno equivalent, so it was left out, as Bruno leaves it out."));
        }

        return new ImportedAuth(type) { Fields = fields };
    }

    /// <summary>A note for each pre-request script and test, which Bruno's import rewrites into its own scripts and INU leaves out.</summary>
    private static void NoteScripts(JsonElement? events, string path, List<ImportNote> notes)
    {
        if (events is not { ValueKind: JsonValueKind.Array } list)
        {
            return;
        }

        foreach (var e in list.EnumerateArray())
        {
            var exec = JsValues.Get(JsValues.Get(e, "script"), "exec");
            var hasCode = exec switch
            {
                { ValueKind: JsonValueKind.Array } lines => lines.EnumerateArray().Any(l => JsValues.ToJsString(l).Trim().Length > 0),
                { ValueKind: JsonValueKind.String } text => text.GetString()!.Trim().Length > 0,
                _ => false,
            };
            if (!hasCode)
            {
                continue;
            }

            var what = JsValues.AsString(JsValues.Get(e, "listen")) switch
            {
                "prerequest" => "pre-request script",
                "test" => "tests",
                var other => $"{other ?? "unnamed"} script",
            };
            notes.Add(new(path, $"Its {what} {(what == "tests" ? "weren't" : "wasn't")} imported: Bruno's import rewrites Postman's pm.* calls into its own, which INU can't do, and INU doesn't run scripts. Copy {(what == "tests" ? "them" : "it")} into Bruno by hand."));
        }
    }

    /// <summary>A note for variables kept on a folder or request, which Bruno's import doesn't read.</summary>
    private static void NoteItemVariables(JsonElement item, string path, List<ImportNote> notes)
    {
        if (JsValues.Get(item, "variable") is { ValueKind: JsonValueKind.Array } variables && variables.GetArrayLength() > 0)
        {
            var count = variables.GetArrayLength();
            notes.Add(new(path, $"Its {(count == 1 ? "variable wasn't" : $"{count} variables weren't")} imported: Bruno's import keeps only the collection's. Add {(count == 1 ? "it" : "them")} to the collection or an environment."));
        }
    }

    /// <summary>
    /// The importer's <c>transformDescription</c>: a string as it is, an object's <c>content</c>,
    /// otherwise nothing.
    /// </summary>
    private static string Description(JsonElement? description)
    {
        if (!JsValues.IsTruthy(description))
        {
            return "";
        }

        return description!.Value.ValueKind switch
        {
            JsonValueKind.String => description.Value.GetString()!,
            JsonValueKind.Object => JsValues.Get(description, "content") is { ValueKind: JsonValueKind.String } content ? content.GetString()! : "",
            _ => "",
        };
    }

    /// <summary>The importer's names: the name, then <c>name_1</c>, <c>name_2</c>, … when it's taken in this folder.</summary>
    private static string Unique(string name, HashSet<string> taken)
    {
        var unique = name;
        for (var count = 1; taken.Contains(unique); count++)
        {
            unique = $"{name}_{count}";
        }

        taken.Add(unique);
        return unique;
    }

    private static string Join(string parent, string name) => parent.Length == 0 ? name : $"{parent} / {name}";

    /// <summary>JavaScript's <c>trim()</c>, whose whitespace isn't .NET's.</summary>
    private static string JsTrim(string text) => text.Trim('\t', '\v', '\f', ' ', '\u00a0', '\ufeff', '\n', '\r', '\u2028', '\u2029', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a', '\u202f', '\u205f', '\u3000');
}
