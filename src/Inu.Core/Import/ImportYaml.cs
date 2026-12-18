using System.Globalization;
using System.Text;
using Inu.Core.Collections;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Import;

/// <summary>
/// An imported collection's files in OpenCollection YAML, as Bruno's app writes an import
/// (decision 153): <c>@usebruno/filestore</c> 0.15.0's <c>stringifyCollection</c>,
/// <c>stringifyFolder</c>, <c>stringifyHttpRequest</c>, and <c>stringifyGraphQLRequest</c>, each
/// object in its key order, laid out as <c>stringifyYml</c> lays it out, with every string as
/// <see cref="YamlScalarWriter"/> writes it.
/// </summary>
internal static class ImportYaml
{
    /// <summary><c>stringifyYml</c>'s top-level keys that get a blank line before them.</summary>
    private static readonly HashSet<string> BlockKeys = new(StringComparer.Ordinal)
    {
        "info", "http", "graphql", "grpc", "websocket", "mock", "routes", "runtime", "settings", "examples", "docs", "items", "request",
    };

    /// <summary>
    /// <c>opencollection.yml</c> as Bruno's import writes it: its brunoConfig is the default one
    /// (<c>ignore</c> node_modules and .git), so the collection has no version and no config.
    /// </summary>
    public static string Collection(ImportTree collection, string name)
    {
        var root = new YMap();
        root.Add("opencollection", "1.0.0");
        root.Add("info", new YMap { { "name", name.Length > 0 ? name : "Untitled Collection" } });

        // hasRequestDefaults: headers (an import has none), variables, or auth other than none.
        var request = new YMap();
        if (collection.Auth.Mode != "none")
        {
            request.Add("auth", Auth(collection.Auth));
        }

        if (collection.Variables.Count > 0)
        {
            var variables = new YSeq();
            foreach (var variable in collection.Variables)
            {
                var row = new YMap { { "name", variable.Name }, { "value", variable.Value } };
                if (!variable.Enabled)
                {
                    row.Add("disabled", true);
                }

                variables.Add(row);
            }

            request.Add("variables", variables);
        }

        if (request.Count > 0)
        {
            root.Add("request", request);
        }

        AddFolderDocs(root, collection.Docs);
        root.Add("bundled", false);
        root.Add("extensions", new YMap { { "bruno", new YMap { { "ignore", new YSeq { "node_modules", ".git" } } } } });
        return Stringify(root);
    }

    /// <summary><c>folder.yml</c>: its name, type, and seq; its auth unless none (so <c>auth: inherit</c> for most); its docs.</summary>
    public static string Folder(ImportedFolder folder)
    {
        var root = new YMap();
        root.Add("info", new YMap { { "name", folder.Name.Length > 0 ? folder.Name : "Untitled Folder" }, { "type", "folder" }, { "seq", folder.Seq } });
        if (folder.Auth.Mode != "none")
        {
            root.Add("request", new YMap { { "auth", Auth(folder.Auth) } });
        }

        AddFolderDocs(root, folder.Docs);
        return Stringify(root);
    }

    /// <summary>A request's file: <c>stringifyHttpRequest</c>, or <c>stringifyGraphQLRequest</c> for a GraphQL one.</summary>
    public static string Request(ImportedRequest request)
    {
        var graphql = request.IsGraphQL;
        var root = new YMap();
        var info = new YMap { { "name", IsNonEmpty(request.Name) ? request.Name : "Untitled Request" }, { "type", graphql ? "graphql" : "http" } };
        if (request.Seq != 0)
        {
            info.Add("seq", request.Seq);
        }

        root.Add("info", info);

        var details = new YMap
        {
            { "method", IsNonEmpty(request.Method) ? request.Method : graphql ? "POST" : "GET" },
            { "url", IsNonEmpty(request.Url) ? request.Url : "" },
        };
        if (request.Headers.Count > 0)
        {
            details.Add("headers", Rows(request.Headers));
        }

        if (request.Params.Count > 0)
        {
            var parameters = new YSeq();
            foreach (var parameter in request.Params)
            {
                var row = new YMap { { "name", parameter.Name }, { "value", parameter.Value }, { "type", parameter.Kind == ImportedParamKind.Query ? "query" : "path" } };
                AddDescription(row, parameter.Description);
                if (!parameter.Enabled)
                {
                    row.Add("disabled", true);
                }

                parameters.Add(row);
            }

            details.Add("params", parameters);
        }

        if ((graphql ? GraphQLBody(request.Body) : Body(request.Body)) is { } body)
        {
            details.Add("body", body);
        }

        if (request.Auth.Mode != "none")
        {
            details.Add("auth", Auth(request.Auth));
        }

        root.Add(graphql ? "graphql" : "http", details);

        var settings = new YMap
        {
            { "encodeUrl", request.Settings.EncodeUrl },
            { "timeout", 0 },
            { "followRedirects", request.Settings.FollowRedirects ?? true },
            { "maxRedirects", request.Settings.MaxRedirects ?? CollectionRequestPreparer.BrunoMaxRedirects },
            { "forwardAuthorizationHeader", request.Settings.ForwardAuthorizationHeader },
        };

        // stringifyGraphQLRequest writes no omitHeaders.
        if (!graphql && request.Settings.OmitHeaders.Count > 0)
        {
            var omit = new YSeq();
            foreach (var name in request.Settings.OmitHeaders)
            {
                omit.Add(name);
            }

            settings.Add("omitHeaders", omit);
        }

        root.Add("settings", settings);

        // A request's docs are a string; a folder's and the collection's are { content, type }.
        if (IsNonEmpty(request.Docs))
        {
            root.Add("docs", request.Docs);
        }

        return Stringify(root);
    }

    /// <summary>
    /// An environment file as filestore 0.15.0's <c>stringifyEnvironment</c> writes it: its name, then
    /// its variables when it has any, each a name and a value, with <c>disabled: true</c> only when off.
    /// </summary>
    public static string Environment(ImportedEnvironment environment)
    {
        var root = new YMap { { "name", environment.Name } };
        if (environment.Variables.Count > 0)
        {
            var variables = new YSeq();
            foreach (var variable in environment.Variables)
            {
                var row = new YMap { { "name", variable.Name }, { "value", variable.Value } };
                if (!variable.Enabled)
                {
                    row.Add("disabled", true);
                }

                variables.Add(row);
            }

            root.Add("variables", variables);
        }

        return Stringify(root);
    }

    private static YSeq Rows(IReadOnlyList<ImportedRow> rows)
    {
        var list = new YSeq();
        foreach (var header in rows)
        {
            var row = new YMap { { "name", header.Name }, { "value", header.Value } };
            AddDescription(row, header.Description);
            if (!header.Enabled)
            {
                row.Add("disabled", true);
            }

            list.Add(row);
        }

        return list;
    }

    /// <summary><c>toOpenCollectionBody</c>, for an HTTP request.</summary>
    private static YMap? Body(ImportedBody body)
    {
        switch (body.Mode)
        {
            case ImportedBodyMode.Json or ImportedBodyMode.Text or ImportedBodyMode.Xml:
                var type = body.Mode switch { ImportedBodyMode.Json => "json", ImportedBodyMode.Xml => "xml", _ => "text" };
                return new YMap { { "type", type }, { "data", body.Text ?? "" } };
            case ImportedBodyMode.FormUrlEncoded:
                var form = new YMap { { "type", "form-urlencoded" } };
                if (body.Fields.Count > 0)
                {
                    form.Add("data", Rows(body.Fields));
                }

                return form;
            case ImportedBodyMode.MultipartForm:
                var multipart = new YMap { { "type", "multipart-form" } };
                if (body.Multipart.Count > 0)
                {
                    var entries = new YSeq();
                    foreach (var field in body.Multipart)
                    {
                        var entry = new YMap { { "name", field.Name }, { "type", field.IsFile ? "file" : "text" } };
                        if (field.IsFile)
                        {
                            var files = new YSeq();
                            foreach (var file in field.Files)
                            {
                                files.Add(file);
                            }

                            entry.Add("value", files);
                        }
                        else
                        {
                            entry.Add("value", field.Value);
                        }

                        if (JsTrimmedLength(field.ContentType) > 0)
                        {
                            entry.Add("contentType", field.ContentType);
                        }

                        AddDescription(entry, field.Description);
                        if (!field.Enabled)
                        {
                            entry.Add("disabled", true);
                        }

                        entries.Add(entry);
                    }

                    multipart.Add("data", entries);
                }

                return multipart;
            case ImportedBodyMode.File:
                return new YMap
                {
                    { "type", "file" },
                    { "data", new YSeq { new YMap { { "filePath", body.FilePath }, { "contentType", body.FileContentType }, { "selected", true } } } },
                };
            default:
                return null;
        }
    }

    /// <summary>A GraphQL request's body: its query and variables, each only when it has text, and no body when neither has.</summary>
    private static YMap? GraphQLBody(ImportedBody body)
    {
        if (body.Mode != ImportedBodyMode.GraphQL)
        {
            return null;
        }

        var graphql = new YMap();
        if (IsNonEmpty(body.GraphQLQuery))
        {
            graphql.Add("query", body.GraphQLQuery);
        }

        if (IsNonEmpty(body.GraphQLVariables))
        {
            graphql.Add("variables", body.GraphQLVariables);
        }

        return graphql.Count > 0 ? graphql : null;
    }

    /// <summary><c>toOpenCollectionAuth</c>: <c>inherit</c>, or the mode's type and every field, an API key's placement as <c>header</c> or <c>query</c>.</summary>
    private static object Auth(ImportedAuth auth)
    {
        if (auth.Mode == "inherit")
        {
            return "inherit";
        }

        var map = new YMap { { "type", auth.Mode } };
        foreach (var (key, value) in auth.Fields)
        {
            if (auth.Mode == "apikey" && key == "placement")
            {
                if (Collections.OpenCollection.OpenCollectionWriter.YamlPlacement(value) is { } placement)
                {
                    map.Add("placement", placement);
                }

                continue;
            }

            map.Add(key, value);
        }

        return map;
    }

    private static void AddDescription(YMap row, string description)
    {
        if (JsTrimmedLength(description) > 0)
        {
            row.Add("description", description);
        }
    }

    /// <summary>A folder's or the collection's docs, <c>{ content, type: text/markdown }</c>, when they have text.</summary>
    private static void AddFolderDocs(YMap root, string docs)
    {
        if (JsTrimmedLength(docs) > 0)
        {
            root.Add("docs", new YMap { { "content", docs }, { "type", "text/markdown" } });
        }
    }

    /// <summary><c>isNonEmptyString</c>: something left after JavaScript's <c>trim()</c>.</summary>
    private static bool IsNonEmpty(string text) => JsTrimmedLength(text) > 0;

    private static int JsTrimmedLength(string text) => text.Count(c => !IsJsWhitespace(c));

    private static bool IsJsWhitespace(char c) =>
        c is '\t' or '\v' or '\f' or ' ' or '\u00a0' or '\ufeff' or '\n' or '\r' or '\u2028' or '\u2029'
        || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary>
    /// <c>stringifyYml</c>: <c>yaml</c>'s block layout, two spaces, sequences indented under their
    /// key, then a blank line before each top-level block key unless the line before is blank.
    /// </summary>
    private static string Stringify(YMap root)
    {
        var yaml = new StringBuilder();
        WriteMap(yaml, root, "");
        var lines = yaml.ToString().Split('\n');
        var result = new List<string>(lines.Length + 8);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (i > 0 && !line.StartsWith(' ') && !line.StartsWith('\t') && BlockKeys.Contains(line.Split(':')[0])
                && result.Count > 0 && JsTrimmedLength(result[^1]) > 0)
            {
                result.Add("");
            }

            result.Add(line);
        }

        return string.Join('\n', result);
    }

    private static void WriteMap(StringBuilder yaml, YMap map, string indent)
    {
        foreach (var (key, value) in map)
        {
            yaml.Append(indent).Append(key).Append(':');
            switch (value)
            {
                case YMap { Count: 0 }:
                    yaml.Append(" {}\n");
                    break;
                case YMap inner:
                    yaml.Append('\n');
                    WriteMap(yaml, inner, indent + "  ");
                    break;
                case YSeq { Count: 0 }:
                    yaml.Append(" []\n");
                    break;
                case YSeq sequence:
                    yaml.Append('\n');
                    WriteSeq(yaml, sequence, indent + "  ");
                    break;
                default:
                    yaml.Append(' ').Append(Scalar(value, indent + "  ")).Append('\n');
                    break;
            }
        }
    }

    private static void WriteSeq(StringBuilder yaml, YSeq sequence, string dashIndent)
    {
        foreach (var item in sequence)
        {
            if (item is YMap { Count: > 0 } map)
            {
                // The map as if two further in, its first line's indentation then turned into the dash.
                var inner = new StringBuilder();
                WriteMap(inner, map, dashIndent + "  ");
                yaml.Append(dashIndent).Append("- ").Append(inner, dashIndent.Length + 2, inner.Length - dashIndent.Length - 2);
            }
            else
            {
                yaml.Append(dashIndent).Append("- ").Append(item is YMap ? "{}" : item is YSeq ? "[]" : Scalar(item, dashIndent + "  ")).Append('\n');
            }
        }
    }

    private static string Scalar(object value, string indent) => value switch
    {
        string text => YamlScalarWriter.Write(text, indent),
        bool flag => flag ? "true" : "false",
        int number => number.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"not a YAML scalar: {value.GetType().Name}", nameof(value)),
    };

    /// <summary>A mapping in insertion order.</summary>
    private sealed class YMap : List<(string Key, object Value)>
    {
        public void Add(string key, object value) => Add((key, value));
    }

    private sealed class YSeq : List<object>;
}
