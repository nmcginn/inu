using System.Globalization;
using System.Text;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Writes a new request file exactly as Bruno would (decision 91): the object
/// <c>@usebruno/filestore</c> 0.15.0's <c>stringifyHttpRequest</c> builds, in its key order, laid
/// out as its <c>stringifyYml</c> lays it out (two-space indentation, sequences indented under their
/// key, a blank line before each top-level block), with every string as <see cref="YamlScalarWriter"/>
/// writes it. A file Bruno then opens and saves comes back unchanged. A GraphQL request is
/// <c>stringifyGraphQLRequest</c>'s: <c>type: graphql</c>, a <c>graphql</c> block whose method is
/// POST unless given, and the same settings (M12b).
/// </summary>
public static class OpenCollectionWriter
{
    /// <summary>The whole file, ending in a newline, as UTF-8 without a byte order mark when written.</summary>
    public static string HttpRequest(NewHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var graphql = IsGraphQL(request);
        var yaml = new StringBuilder();

        yaml.Append("info:\n");
        Pair(yaml, 1, "name", request.Name.Trim().Length > 0 ? request.Name : "Untitled Request");
        yaml.Append(graphql ? "  type: graphql\n" : "  type: http\n");
        if (request.Seq != 0)
        {
            Number(yaml, 1, "seq", request.Seq);
        }

        // stringifyGraphQLRequest's block is named for its type, and its method falls back to POST.
        Block(yaml, graphql ? "graphql" : "http");
        Pair(yaml, 1, "method", request.Method.Trim().Length > 0 ? request.Method : graphql ? "POST" : "GET");
        Pair(yaml, 1, "url", request.Url.Trim().Length > 0 ? request.Url : "");
        if (request.Headers.Count > 0)
        {
            yaml.Append("  headers:\n");
            foreach (var header in request.Headers)
            {
                Entry(yaml, 2, header.Name, header.Value, header.Enabled);
            }
        }

        Body(yaml, request.Body);

        if (request.InheritAuth)
        {
            yaml.Append("  auth: inherit\n");
        }

        Block(yaml, "settings");
        yaml.Append("  encodeUrl: ").Append(request.EncodeUrl ? "true" : "false").Append('\n');

        // Bruno writes a timeout that isn't a positive number as 0, and a negative redirect ceiling as its default.
        Number(yaml, 1, "timeout", Math.Max(request.TimeoutMs, 0));
        yaml.Append("  followRedirects: ").Append(request.FollowRedirects ? "true" : "false").Append('\n');
        Number(yaml, 1, "maxRedirects", request.MaxRedirects >= 0 ? request.MaxRedirects : CollectionRequestPreparer.BrunoMaxRedirects);
        yaml.Append("  forwardAuthorizationHeader: true\n");

        // filestore's normalizeOmitHeaders: names trimmed, empty ones dropped, and no key for none.
        var omit = OmitHeaderNames(request.OmitHeaders);
        if (omit.Count > 0)
        {
            yaml.Append("  omitHeaders:\n");
            foreach (var name in omit)
            {
                yaml.Append("    - ").Append(YamlScalarWriter.Write(name, "      ")).Append('\n');
            }
        }

        return yaml.ToString();
    }

    /// <summary>
    /// Whether <paramref name="request"/> is written as GraphQL; refuses what neither writer writes,
    /// and what a GraphQL file can't hold, so nothing is quietly left out of a file.
    /// </summary>
    internal static bool IsGraphQL(NewHttpRequest request)
    {
        switch (request.Kind)
        {
            case CollectionRequestKind.Http:
                if (request.Body.Kind == CollectionBodyKind.GraphQL)
                {
                    throw new ArgumentException("An HTTP request's file can't hold a GraphQL body; make it a GraphQL request.", nameof(request));
                }

                return false;
            case CollectionRequestKind.GraphQL:
                if (request.Body.Kind is not (CollectionBodyKind.None or CollectionBodyKind.GraphQL) || request.OmitHeaders.Count > 0)
                {
                    throw new ArgumentException($"A GraphQL request's file holds a query and its variables, and no omitHeaders; not a {request.Body.Kind} body.", nameof(request));
                }

                return true;
            default:
                throw new ArgumentException($"INU makes HTTP and GraphQL requests, not {request.Kind}.", nameof(request));
        }
    }

    /// <summary>The names of a request's <c>omitHeaders</c> as Bruno writes them: trimmed, and the empty ones left out.</summary>
    internal static List<string> OmitHeaderNames(IEnumerable<string> names) =>
        [.. names.Select(n => n.Trim()).Where(n => n.Length > 0)];

    /// <summary>
    /// A top-level key, after a blank line unless the line before is already blank, as
    /// <c>stringifyYml</c> adds them. That "unless" matters: a <c>|+</c> block ends in a blank line
    /// that is part of its text, and another would be read as part of it too.
    /// </summary>
    private static void Block(StringBuilder yaml, string key)
    {
        var lastLineStart = yaml.Length >= 2 ? yaml.ToString(0, yaml.Length - 1).LastIndexOf('\n') + 1 : 0;
        if (!IsJavaScriptBlank(yaml.ToString(lastLineStart, yaml.Length - 1 - lastLineStart)))
        {
            yaml.Append('\n');
        }

        yaml.Append(key).Append(":\n");
    }

    /// <summary>Whether JavaScript's <c>trim()</c> leaves nothing of <paramref name="line"/>: its whitespace isn't .NET's.</summary>
    private static bool IsJavaScriptBlank(string line) =>
        line.All(c => c is '\t' or '\v' or '\f' or ' ' or '\u00a0' or '\ufeff' or '\n' or '\r' or '\u2028' or '\u2029'
            || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpaceSeparator);

    private static void Body(StringBuilder yaml, CollectionBody body) => AppendBody(yaml, "  ", body);

    /// <summary>
    /// A <c>body:</c> entry with its key at <paramref name="indent"/>, as filestore writes it; nothing
    /// for no body. A GraphQL body is its query and variables, each only when it has text, as
    /// <c>stringifyGraphQLRequest</c> writes them; nothing when neither has.
    /// </summary>
    internal static void AppendBody(StringBuilder yaml, string indent, CollectionBody body)
    {
        var type = body.Kind switch
        {
            CollectionBodyKind.None => null,
            CollectionBodyKind.Json => "json",
            CollectionBodyKind.Text => "text",
            CollectionBodyKind.Xml => "xml",
            CollectionBodyKind.Sparql => "sparql",
            CollectionBodyKind.FormUrlEncoded => "form-urlencoded",
            CollectionBodyKind.File => "file",
            CollectionBodyKind.GraphQL => "",
            _ => throw new ArgumentException($"INU can't write a {body.Kind} body.", nameof(body)),
        };
        if (type is null)
        {
            return;
        }

        var inner = indent + "  ";
        if (body.Kind == CollectionBodyKind.GraphQL)
        {
            // stringifyGraphQLRequest: each only when it has text, and no body when neither has.
            if (body.GraphQLQuery.Length > 0 || body.GraphQLVariables.Length > 0)
            {
                yaml.Append(indent).Append("body:\n");
                if (body.GraphQLQuery.Length > 0)
                {
                    Pair(yaml, inner, "query", body.GraphQLQuery);
                }

                if (body.GraphQLVariables.Length > 0)
                {
                    Pair(yaml, inner, "variables", body.GraphQLVariables);
                }
            }

            return;
        }

        yaml.Append(indent).Append("body:\n");

        yaml.Append(inner).Append("type: ").Append(type).Append('\n');
        if (body.Kind == CollectionBodyKind.File)
        {
            // filestore's FileBodyVariant: filePath, contentType, and selected, each always written
            // (an empty type as ""), and no data at all when there are no files.
            if (body.Files.Count > 0)
            {
                yaml.Append(inner).Append("data:\n");
                var keys = inner + "    ";
                foreach (var file in body.Files)
                {
                    yaml.Append(inner).Append("  - filePath: ").Append(YamlScalarWriter.Write(file.FilePath, keys + "  ")).Append('\n');
                    yaml.Append(keys).Append("contentType: ").Append(YamlScalarWriter.Write(file.ContentType, keys + "  ")).Append('\n');
                    yaml.Append(keys).Append("selected: ").Append(file.Selected ? "true" : "false").Append('\n');
                }
            }
        }
        else if (body.Kind != CollectionBodyKind.FormUrlEncoded)
        {
            Pair(yaml, inner, "data", body.Data);
        }
        else if (body.Fields.Count > 0)
        {
            // Bruno leaves out the data of a form with no fields.
            yaml.Append(inner).Append("data:\n");
            foreach (var field in body.Fields)
            {
                AppendRow(yaml, inner + "  ", field.Name, field.Value, type: null, field.Enabled);
            }
        }
    }

    /// <summary>
    /// An <c>auth:</c> entry with its key at <paramref name="indent"/>, as filestore 0.15.0's
    /// <c>toOpenCollectionAuth</c> writes it (decision 135): nothing for none, <c>inherit</c>, or the
    /// mode's <c>type</c> and fields in its order, an empty field as <c>""</c> (Bruno's app holds a
    /// field it has shown as a string), and an API key's placement as <c>header</c> or <c>query</c>
    /// when it's either. Only the modes a tab edits are written.
    /// </summary>
    internal static void AppendAuth(StringBuilder yaml, string indent, CollectionAuth auth)
    {
        if (auth.IsNone)
        {
            return;
        }

        if (auth.IsInherit)
        {
            yaml.Append(indent).Append("auth: inherit\n");
            return;
        }

        if (!CollectionAuthModes.IsEditable(auth.Mode))
        {
            throw new ArgumentException($"INU doesn't write {auth.Mode} auth; it keeps it as the file has it.", nameof(auth));
        }

        var inner = indent + "  ";
        yaml.Append(indent).Append("auth:\n");
        yaml.Append(inner).Append("type: ").Append(auth.Mode).Append('\n');
        foreach (var (key, value) in CollectionAuthModes.Fields(auth))
        {
            if (key != "placement")
            {
                Pair(yaml, inner, key, value);
            }
            else if (YamlPlacement(value) is { } placement)
            {
                yaml.Append(inner).Append("placement: ").Append(placement).Append('\n');
            }
        }
    }

    /// <summary>An API key's placement as a YAML file says it (<c>query</c> for Bruno's <c>queryparams</c>), or <c>null</c> for neither, which filestore leaves out.</summary>
    internal static string? YamlPlacement(string placement) => placement switch
    {
        "header" => "header",
        "queryparams" => "query",
        _ => null,
    };

    /// <summary>A <c>- name: … value: …</c> entry of a sequence under a key at <paramref name="depth"/> - 1.</summary>
    private static void Entry(StringBuilder yaml, int depth, string name, string value, bool enabled) =>
        AppendRow(yaml, new string(' ', depth * 2), name, value, type: null, enabled);

    /// <summary>
    /// A header, parameter, or form field as one item of a block sequence, its dash at
    /// <paramref name="dashIndent"/>: name, value, a parameter's type, and <c>disabled: true</c> only when it is.
    /// </summary>
    internal static void AppendRow(StringBuilder yaml, string dashIndent, string name, string value, string? type, bool enabled)
    {
        var keyIndent = dashIndent + "  ";
        yaml.Append(dashIndent).Append("- name: ").Append(YamlScalarWriter.Write(name, keyIndent + "  ")).Append('\n');
        yaml.Append(keyIndent).Append("value: ").Append(YamlScalarWriter.Write(value, keyIndent + "  ")).Append('\n');
        if (type is not null)
        {
            yaml.Append(keyIndent).Append("type: ").Append(type).Append('\n');
        }

        if (!enabled)
        {
            yaml.Append(keyIndent).Append("disabled: true\n");
        }
    }

    private static void Pair(StringBuilder yaml, string indent, string key, string value) =>
        yaml.Append(indent).Append(key).Append(": ").Append(YamlScalarWriter.Write(value, indent + "  ")).Append('\n');

    private static void Pair(StringBuilder yaml, int depth, string key, string value) => Pair(yaml, new string(' ', depth * 2), key, value);

    private static void Number(StringBuilder yaml, int depth, string key, int value) =>
        yaml.Append(' ', depth * 2).Append(key).Append(": ").Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
}
