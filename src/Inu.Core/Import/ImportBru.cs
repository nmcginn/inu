using System.Globalization;
using System.Text;
using Inu.Core.Collections.Bru;

namespace Inu.Core.Import;

/// <summary>
/// An imported collection's files in <c>.bru</c>, as Bruno's app writes an import in that format
/// (decision 153): <c>bruno.json</c> as <c>JSON.stringify(config, null, 2)</c>; <c>collection.bru</c>
/// and <c>folder.bru</c> as filestore 0.15.0's <c>stringifyBruCollection</c> and
/// <c>@usebruno/lang</c> 0.42.0's <c>jsonToCollectionBru</c> write them; and each request as
/// <c>stringifyBruRequest</c> and <c>jsonToBru</c> write it, descriptions as <c>@description</c>
/// annotations above their rows.
/// </summary>
internal static class ImportBru
{
    /// <summary><c>bruno.json</c>: the default config with the collection's name, then <c>version: "1"</c>.</summary>
    public static string BrunoJson(string name)
    {
        var json = new StringBuilder();
        json.Append("{\n");
        json.Append("  \"type\": \"collection\",\n");
        json.Append("  \"ignore\": [\n    \"node_modules\",\n    \".git\"\n  ],\n");
        json.Append("  \"name\": ").Append(Quote(name)).Append(",\n");
        json.Append("  \"version\": \"1\"\n");
        json.Append('}');
        return json.ToString();
    }

    /// <summary>
    /// <c>collection.bru</c>. The converted collection's root has a <c>meta</c> with its name, so
    /// <c>jsonToCollectionBru</c> writes one, though Bruno's own new collections have none.
    /// </summary>
    public static string Collection(ImportTree collection)
    {
        var bru = new StringBuilder();
        bru.Append("meta {\n  name: ").Append(collection.Name).Append("\n}\n\n");
        CollectionAuth(bru, collection.Auth);
        if (collection.Variables.Count > 0)
        {
            // Enabled, then disabled; none is local.
            bru.Append("vars:pre-request {");
            var enabled = collection.Variables.Where(v => v.Enabled).ToList();
            var disabled = collection.Variables.Where(v => !v.Enabled).ToList();
            if (enabled.Count > 0)
            {
                bru.Append('\n').Append(BruWriter.Indent(string.Join('\n', enabled.Select(v => $"{v.Name}: {BruWriter.Value(v.Value)}")), 1));
            }

            if (disabled.Count > 0)
            {
                bru.Append('\n').Append(BruWriter.Indent(string.Join('\n', disabled.Select(v => $"~{v.Name}: {BruWriter.Value(v.Value)}")), 1));
            }

            bru.Append("\n}\n\n");
        }

        Docs(bru, collection.Docs);
        return StripLastLine(bru);
    }

    /// <summary><c>folder.bru</c>: <c>meta</c> with its name and seq, its auth's mode (and fields), its docs.</summary>
    public static string Folder(ImportedFolder folder)
    {
        var bru = new StringBuilder();
        bru.Append("meta {\n  name: ").Append(folder.Name).Append("\n  seq: ").Append(folder.Seq.ToString(CultureInfo.InvariantCulture)).Append("\n}\n\n");
        CollectionAuth(bru, folder.Auth);
        Docs(bru, folder.Docs);
        return StripLastLine(bru);
    }

    /// <summary>A request's file: <c>meta</c>, the method block, parameters, headers, auth, body, settings, docs.</summary>
    public static string Request(ImportedRequest request)
    {
        var bru = new StringBuilder();
        bru.Append("meta {\n");
        bru.Append("  name: ").Append(request.Name).Append('\n');
        bru.Append("  type: ").Append(request.IsGraphQL ? "graphql" : "http").Append('\n');
        bru.Append("  seq: ").Append(request.Seq.ToString(CultureInfo.InvariantCulture)).Append('\n');
        bru.Append("}\n\n");

        // String(method).toLowerCase(), JavaScript's, which is the invariant culture's.
        bru.Append(BruWriter.MethodBlockOpening(request.Method.ToLowerInvariant()));
        bru.Append("\n  url: ").Append(BruWriter.Url(request.Url));
        bru.Append("\n  body: ").Append(BodyMode(request.Body.Mode));
        bru.Append("\n  auth: ").Append(request.Auth.Mode);
        bru.Append("\n}\n\n");

        var query = request.Params.Where(p => p.Kind == ImportedParamKind.Query).ToList();
        var path = request.Params.Where(p => p.Kind == ImportedParamKind.Path).ToList();
        if (query.Count > 0)
        {
            bru.Append("params:query {");
            Rows(bru, query.Select(p => new ImportedRow(p.Name, p.Value, p.Description, p.Enabled)).ToList());
            bru.Append("\n}\n\n");
        }

        if (path.Count > 0)
        {
            // Path parameters are written as they are, in order, never quoted or off.
            bru.Append("params:path {\n");
            bru.Append(BruWriter.Indent(string.Join('\n', path.Select(p => Annotations(p.Description) + BruWriter.PathRow(p.Name, p.Value))), 1));
            bru.Append("\n}\n\n");
        }

        if (request.Headers.Count > 0)
        {
            bru.Append("headers {");
            Rows(bru, request.Headers);
            bru.Append("\n}\n\n");
        }

        RequestAuth(bru, request.Auth);
        Body(bru, request.Body);
        Settings(bru, request.Settings);
        Docs(bru, request.Docs);
        return StripLastLine(bru);
    }

    /// <summary>Enabled rows, then disabled ones, each after a line break, two spaces in, after its annotations.</summary>
    /// <summary>
    /// An environment file as <c>@usebruno/lang</c> 0.42.0's <c>jsonToEnv</c> writes it: <c>vars</c> with
    /// each variable as <c>name: value</c> (a name as it is, never quoted; <c>~</c> before a disabled one),
    /// and an empty block when there are none.
    /// </summary>
    public static string Environment(ImportedEnvironment environment)
    {
        if (environment.Variables.Count == 0)
        {
            return "vars {\n}\n";
        }

        var rows = environment.Variables.Select(v => $"{(v.Enabled ? "" : "~")}{v.Name}: {BruWriter.Value(v.Value)}");
        return "vars {\n" + BruWriter.Indent(string.Join('\n', rows), 1) + "\n}\n";
    }

    private static void Rows(StringBuilder bru, IReadOnlyList<ImportedRow> rows)
    {
        var enabled = rows.Where(r => r.Enabled).ToList();
        var disabled = rows.Where(r => !r.Enabled).ToList();
        if (enabled.Count > 0)
        {
            bru.Append('\n').Append(BruWriter.Indent(string.Join('\n', enabled.Select(r => Annotations(r.Description) + BruWriter.Row(r.Name, r.Value, true))), 1));
        }

        if (disabled.Count > 0)
        {
            bru.Append('\n').Append(BruWriter.Indent(string.Join('\n', disabled.Select(r => Annotations(r.Description) + BruWriter.Row(r.Name, r.Value, false))), 1));
        }
    }

    /// <summary>
    /// <c>serializeAnnotations</c> for a row's description: nothing for none, <c>@description('…')</c>
    /// on a line of its own, in double quotes when it has a quote, or in a <c>'''</c> block when it
    /// has a line break.
    /// </summary>
    internal static string Annotations(string description)
    {
        if (description.Length == 0)
        {
            return "";
        }

        if (description.Contains('\n', StringComparison.Ordinal))
        {
            var escaped = description.Replace("\\'", "\\\\'", StringComparison.Ordinal).Replace("'''", "\\'\\'\\'", StringComparison.Ordinal);
            return $"@description('''\n{BruWriter.Indent(escaped, 1)}\n''')\n";
        }

        var argument = description.Contains('\'', StringComparison.Ordinal)
            ? "\"" + description.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : $"'{description}'";
        return $"@description({argument})\n";
    }

    /// <summary>jsonToBru's auth blocks: one for the mode, unless it's none or inherit.</summary>
    private static void RequestAuth(StringBuilder bru, ImportedAuth auth)
    {
        if (auth.Mode is "none" or "inherit")
        {
            return;
        }

        bru.Append("auth:").Append(auth.Mode).Append(" {\n");
        bru.Append(string.Join('\n', auth.Fields.Select(f => BruWriter.Indent($"{f.Key}: {f.Value}", 1))));

        // NTLM's block has a blank line before its closing brace, in jsonToBru and jsonToCollectionBru alike.
        bru.Append(auth.Mode == "ntlm" ? "\n\n}\n\n" : "\n}\n\n");
    }

    /// <summary>
    /// jsonToCollectionBru's auth: always <c>auth { mode }</c>, then the mode's block, whose API key
    /// block, unlike the others, has no blank line after it.
    /// </summary>
    private static void CollectionAuth(StringBuilder bru, ImportedAuth auth)
    {
        bru.Append("auth {\n  mode: ").Append(auth.Mode).Append("\n}\n\n");
        if (auth.Mode is "none" or "inherit")
        {
            return;
        }

        bru.Append("auth:").Append(auth.Mode).Append(" {\n");
        bru.Append(string.Join('\n', auth.Fields.Select(f => BruWriter.Indent($"{f.Key}: {f.Value}", 1))));
        bru.Append(auth.Mode switch
        {
            "ntlm" => "\n\n}\n\n",
            "apikey" => "\n}\n",
            _ => "\n}\n\n",
        });
    }

    private static string BodyMode(ImportedBodyMode mode) => mode switch
    {
        ImportedBodyMode.None => "none",
        ImportedBodyMode.Json => "json",
        ImportedBodyMode.Text => "text",
        ImportedBodyMode.Xml => "xml",
        ImportedBodyMode.FormUrlEncoded => "formUrlEncoded",
        ImportedBodyMode.MultipartForm => "multipartForm",
        ImportedBodyMode.File => "file",
        ImportedBodyMode.GraphQL => "graphql",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    /// <summary>
    /// The body's blocks. stringifyBruRequest passes the whole body object, so a body block is
    /// written for whichever of its texts and lists has something, as jsonToBru checks each.
    /// </summary>
    private static void Body(StringBuilder bru, ImportedBody body)
    {
        switch (body.Mode)
        {
            case ImportedBodyMode.Json or ImportedBodyMode.Text or ImportedBodyMode.Xml when body.Text is { Length: > 0 } text:
                var block = body.Mode switch { ImportedBodyMode.Json => "body:json", ImportedBodyMode.Xml => "body:xml", _ => "body:text" };
                bru.Append(block).Append(" {\n").Append(BruWriter.Indent(text, 1)).Append("\n}\n\n");
                break;
            case ImportedBodyMode.FormUrlEncoded when body.Fields.Count > 0:
                // This block puts a line break after each group rather than before it.
                bru.Append("body:form-urlencoded {\n");
                var enabled = body.Fields.Where(f => f.Enabled).ToList();
                var disabled = body.Fields.Where(f => !f.Enabled).ToList();
                if (enabled.Count > 0)
                {
                    bru.Append(BruWriter.Indent(string.Join('\n', enabled.Select(f => Annotations(f.Description) + BruWriter.Row(f.Name, f.Value, true))), 1)).Append('\n');
                }

                if (disabled.Count > 0)
                {
                    bru.Append(BruWriter.Indent(string.Join('\n', disabled.Select(f => Annotations(f.Description) + BruWriter.Row(f.Name, f.Value, false))), 1)).Append('\n');
                }

                bru.Append("}\n\n");
                break;
            case ImportedBodyMode.MultipartForm when body.Multipart.Count > 0:
                bru.Append("body:multipart-form {");
                var fields = body.Multipart.Where(f => f.Enabled).Concat(body.Multipart.Where(f => !f.Enabled));
                bru.Append('\n').Append(BruWriter.Indent(string.Join('\n', fields.Select(MultipartRow)), 1));
                bru.Append("\n}\n\n");
                break;
            case ImportedBodyMode.File:
                bru.Append("body:file {\n");
                bru.Append(BruWriter.Indent(BruWriter.FileRow(new Collections.CollectionBodyFile(body.FilePath, body.FileContentType, true)), 1));
                bru.Append("\n}\n\n");
                break;
            case ImportedBodyMode.GraphQL:
                if (body.GraphQLQuery.Length > 0)
                {
                    bru.Append("body:graphql {\n").Append(BruWriter.Indent(body.GraphQLQuery, 1)).Append("\n}\n\n");
                }

                if (body.GraphQLVariables.Length > 0)
                {
                    bru.Append("body:graphql:vars {\n").Append(BruWriter.Indent(body.GraphQLVariables, 1)).Append("\n}\n\n");
                }

                break;
        }
    }

    private static string MultipartRow(ImportedMultipartField field)
    {
        var prefix = Annotations(field.Description) + (field.Enabled ? "" : "~") + BruWriter.Key(field.Name) + ": ";
        var contentType = field.ContentType.Length > 0 ? $" @contentType({field.ContentType})" : "";
        return field.IsFile
            ? $"{prefix}@file({string.Join('|', field.Files.Where(f => f.Length > 0))}){contentType}"
            : $"{prefix}{BruWriter.Value(field.Value)}{contentType}";
    }

    /// <summary>
    /// jsonToBru's settings: every key the importer set, in the order it set them, then
    /// <c>omitHeaders</c>. An import sets no timeout.
    /// </summary>
    private static void Settings(StringBuilder bru, ImportedSettings settings)
    {
        bru.Append("settings {\n");
        bru.Append("  encodeUrl: ").Append(settings.EncodeUrl ? "true" : "false").Append('\n');
        bru.Append("  forwardAuthorizationHeader: ").Append(settings.ForwardAuthorizationHeader ? "true" : "false").Append('\n');
        if (settings.FollowRedirects is { } follow)
        {
            bru.Append("  followRedirects: ").Append(follow ? "true" : "false").Append('\n');
        }

        if (settings.MaxRedirects is { } max)
        {
            bru.Append("  maxRedirects: ").Append(max.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (settings.OmitHeaders.Count > 0)
        {
            bru.Append("  omitHeaders: [\n");
            foreach (var name in settings.OmitHeaders)
            {
                bru.Append("    ").Append(name).Append('\n');
            }

            bru.Append("  ]\n");
        }

        bru.Append("}\n\n");
    }

    private static void Docs(StringBuilder bru, string docs)
    {
        if (docs.Length > 0)
        {
            bru.Append("docs {\n").Append(BruWriter.Indent(docs, 1)).Append("\n}\n\n");
        }
    }

    /// <summary><c>stripLastLine</c>: the text without its last line break.</summary>
    private static string StripLastLine(StringBuilder bru)
    {
        if (bru.Length > 0 && bru[^1] == '\n')
        {
            bru.Length -= bru.Length > 1 && bru[^2] == '\r' ? 2 : 1;
        }

        return bru.ToString();
    }

    /// <summary>A JSON string as <c>JSON.stringify</c> writes it.</summary>
    private static string Quote(string text) => JsValues.StringifyText(text);
}
