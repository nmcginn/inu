using System.Globalization;
using System.Text;

namespace Inu.Core.Collections.Bru;

/// <summary>
/// Writes a new <c>.bru</c> request file exactly as Bruno would (M23, decision 121): the object
/// <c>@usebruno/filestore</c> 0.15.0's <c>stringifyRequest</c> builds for <c>.bru</c>, laid out by
/// <c>@usebruno/lang</c> 0.42.0's <c>jsonToBru</c>: <c>meta</c>, the method block (<c>get {</c>, or
/// <c>http {</c> with a <c>method:</c> for one Bruno doesn't name), <c>headers</c> (enabled rows, then
/// disabled ones), the body's block, and <c>settings</c>, a blank line after each block, and the
/// file ending in one line break after the last <c>}</c>. A GraphQL request (M12b) is the same
/// file with <c>type: graphql</c> in <c>meta</c>, as filestore writes it. The pieces are also what
/// <see cref="BruEdits"/> writes into an existing file.
/// </summary>
public static class BruWriter
{
    /// <summary>The methods <c>jsonToBru</c> writes as a block of their own name; any other is <c>http { method: … }</c>.</summary>
    internal static readonly HashSet<string> StandardMethods = new(StringComparer.Ordinal) { "get", "post", "put", "patch", "delete", "head", "options", "trace", "connect" };

    /// <summary>The whole file, ending in a line break, as UTF-8 without a byte order mark when written.</summary>
    public static string HttpRequest(NewHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var graphql = OpenCollection.OpenCollectionWriter.IsGraphQL(request);
        var bru = new StringBuilder();

        // filestore's meta: the name as given, type http or graphql, and seq (Number(seq), 1 when it isn't one); no tags.
        bru.Append("meta {\n");
        bru.Append("  name: ").Append(request.Name.Trim().Length > 0 ? request.Name : "Untitled Request").Append('\n');
        bru.Append(graphql ? "  type: graphql\n" : "  type: http\n");
        bru.Append("  seq: ").Append(request.Seq.ToString(CultureInfo.InvariantCulture)).Append('\n');
        bru.Append("}\n\n");

        // A GraphQL request's method block is the same as HTTP's (filestore writes both as `http`);
        // only the fallback differs, POST as Bruno's GraphQL writer has it.
        var method = (request.Method.Trim().Length > 0 ? request.Method : graphql ? "POST" : "GET").ToLowerInvariant();
        bru.Append(MethodBlockOpening(method));
        bru.Append("\n  url: ").Append(Url(request.Url));
        bru.Append("\n  body: ").Append(BodyMode(request.Body.Kind));
        bru.Append("\n  auth: ").Append(request.InheritAuth ? "inherit" : "none");
        bru.Append("\n}\n\n");

        if (request.Headers.Count > 0)
        {
            // jsonToBru writes the enabled rows first, then the disabled ones.
            var rows = request.Headers.Where(h => h.Enabled).Concat(request.Headers.Where(h => !h.Enabled));
            bru.Append("headers {\n");
            bru.Append(string.Join('\n', rows.Select(h => Indent(Row(h.Name, h.Value, h.Enabled), 1))));
            bru.Append("\n}\n\n");
        }

        if (BodyBlocks(request.Body) is { Length: > 0 } body)
        {
            bru.Append(body);
        }

        bru.Append("settings {\n");
        bru.Append("  encodeUrl: ").Append(request.EncodeUrl ? "true" : "false").Append('\n');

        // As the YAML writer does (decision 91): a timeout that isn't positive is 0, a negative redirect ceiling Bruno's 5.
        bru.Append("  timeout: ").Append(Math.Max(request.TimeoutMs, 0).ToString(CultureInfo.InvariantCulture)).Append('\n');
        bru.Append("  followRedirects: ").Append(request.FollowRedirects ? "true" : "false").Append('\n');
        bru.Append("  maxRedirects: ").Append((request.MaxRedirects >= 0 ? request.MaxRedirects : CollectionRequestPreparer.BrunoMaxRedirects).ToString(CultureInfo.InvariantCulture)).Append('\n');

        // jsonToBru writes omitHeaders after every other setting, as a list of trimmed names, one a
        // line, and leaves it out when none is left.
        var omit = OpenCollection.OpenCollectionWriter.OmitHeaderNames(request.OmitHeaders);
        if (omit.Count > 0)
        {
            bru.Append("  omitHeaders: [\n");
            foreach (var name in omit)
            {
                bru.Append("    ").Append(name).Append('\n');
            }

            bru.Append("  ]\n");
        }

        bru.Append("}\n\n");

        // stripLastLine: the second of the last block's two line breaks goes.
        bru.Length--;
        return bru.ToString();
    }

    /// <summary><c>get {</c>, or <c>http {\n  method: purge</c> for a method Bruno has no block for; lower case, as filestore writes it.</summary>
    internal static string MethodBlockOpening(string lowerMethod) =>
        StandardMethods.Contains(lowerMethod) ? $"{lowerMethod} {{" : $"http {{\n  method: {lowerMethod}";

    /// <summary>The method block's <c>body:</c>, as Bruno names each body type.</summary>
    internal static string BodyMode(CollectionBodyKind kind) => kind switch
    {
        CollectionBodyKind.None => "none",
        CollectionBodyKind.Json => "json",
        CollectionBodyKind.Text => "text",
        CollectionBodyKind.Xml => "xml",
        CollectionBodyKind.Sparql => "sparql",
        CollectionBodyKind.GraphQL => "graphql",
        CollectionBodyKind.FormUrlEncoded => "formUrlEncoded",
        CollectionBodyKind.MultipartForm => "multipartForm",
        CollectionBodyKind.File => "file",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "a body type Bruno doesn't name"),
    };

    /// <summary>
    /// The blocks that hold <paramref name="body"/>, each followed by a blank line, as jsonToBru
    /// writes them; nothing for no body, or for text Bruno would leave out because it's empty.
    /// </summary>
    internal static string BodyBlocks(CollectionBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var bru = new StringBuilder();
        switch (body.Kind)
        {
            case CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql:
                if (body.Data.Length > 0)
                {
                    bru.Append(TextBlock(TextBlockName(body.Kind), body.Data)).Append("\n\n");
                }

                break;
            case CollectionBodyKind.GraphQL:
                if (body.GraphQLQuery.Length > 0)
                {
                    bru.Append(TextBlock("body:graphql", body.GraphQLQuery)).Append("\n\n");
                }

                if (body.GraphQLVariables.Length > 0)
                {
                    bru.Append(TextBlock("body:graphql:vars", body.GraphQLVariables)).Append("\n\n");
                }

                break;
            case CollectionBodyKind.FormUrlEncoded:
                if (body.Fields.Count > 0)
                {
                    var fields = body.Fields.Where(f => f.Enabled).Concat(body.Fields.Where(f => !f.Enabled));
                    bru.Append("body:form-urlencoded {\n")
                        .Append(string.Join('\n', fields.Select(f => Indent(Row(f.Name, f.Value, f.Enabled), 1))))
                        .Append("\n}\n\n");
                }

                break;
            case CollectionBodyKind.File:
                if (body.Files.Count > 0)
                {
                    var files = body.Files.Where(f => f.Selected).Concat(body.Files.Where(f => !f.Selected));
                    bru.Append("body:file {\n")
                        .Append(string.Join('\n', files.Select(f => Indent(FileRow(f), 1))))
                        .Append("\n}\n\n");
                }

                break;
            case CollectionBodyKind.None:
                break;
            default:
                throw new ArgumentException($"INU can't write a {body.Kind} body.", nameof(body));
        }

        return bru.ToString();
    }

    /// <summary>The text block a body type's text is in.</summary>
    internal static string TextBlockName(CollectionBodyKind kind) => kind switch
    {
        CollectionBodyKind.Json => "body:json",
        CollectionBodyKind.Text => "body:text",
        CollectionBodyKind.Xml => "body:xml",
        CollectionBodyKind.Sparql => "body:sparql",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a text body"),
    };

    /// <summary><c>name {</c>, the text two spaces in on every line, and <c>}</c>, with no line break after it.</summary>
    internal static string TextBlock(string name, string text) => $"{name} {{\n{Indent(text, 1)}\n}}";

    /// <summary>
    /// One row of a dictionary block, before it is indented into the block: a name as
    /// <c>getKeyString</c> writes it (double quotes when it has <c>: " { }</c> or a space), <c>~</c>
    /// before it when it's off, and the value as <c>getValueString</c> writes it.
    /// </summary>
    internal static string Row(string name, string value, bool enabled) =>
        $"{(enabled ? "" : "~")}{Key(name)}: {Value(value)}";

    /// <summary>A path parameter: jsonToBru writes its name as it is, never quoted, and never off.</summary>
    internal static string PathRow(string name, string value) => $"{name}: {Value(value)}";

    /// <summary>A file body's row: <c>file: @file(path)</c>, its <c>@contentType(…)</c> when it has one, <c>~</c> when it isn't the one sent.</summary>
    internal static string FileRow(CollectionBodyFile file) =>
        $"{(file.Selected ? "" : "~")}file: @file({file.FilePath}){(file.ContentType.Length > 0 ? $" @contentType({file.ContentType})" : "")}";

    /// <summary><c>getKeyString</c>.</summary>
    internal static string Key(string name) =>
        name.AsSpan().IndexOfAny(":\"{} ") >= 0 ? "\"" + name.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : name;

    /// <summary><c>getValueString</c>: as it is on one line, or between <c>'''</c> lines, two spaces in, when it has line breaks.</summary>
    internal static string Value(string value) =>
        value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal) ? $"'''\n{Indent(value, 1)}\n'''" : value;

    /// <summary><c>getValueUrl</c>: a URL on one line as it is (a URL with line breaks is refused before this).</summary>
    internal static string Url(string url) =>
        url.Contains('\n', StringComparison.Ordinal) || url.Contains('\r', StringComparison.Ordinal) ? $"'''\n{Indent(url, 2)}\n'''" : url;

    /// <summary>
    /// <c>indentString</c>: two spaces per level before every line, split at CR, LF, or CRLF and
    /// joined with LF; empty text stays empty.
    /// </summary>
    internal static string Indent(string text, int levels)
    {
        if (text.Length == 0)
        {
            return text;
        }

        var indent = new string(' ', levels * 2);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        return string.Join('\n', lines.Select(l => indent + l));
    }
}
