using System.Globalization;
using System.Text;
using Inu.Core.Collections.Yaml;

namespace Inu.Core.Collections.OpenCollection;

/// <summary>
/// Writes a new request file exactly as Bruno would (decision 91): the object
/// <c>@usebruno/filestore</c> 0.15.0's <c>stringifyHttpRequest</c> builds, in its key order, laid
/// out as its <c>stringifyYml</c> lays it out (two-space indentation, sequences indented under their
/// key, a blank line before each top-level block), with every string as <see cref="YamlScalarWriter"/>
/// writes it. A file Bruno then opens and saves comes back unchanged.
/// </summary>
public static class OpenCollectionWriter
{
    /// <summary>The whole file, ending in a newline, as UTF-8 without a byte order mark when written.</summary>
    public static string HttpRequest(NewHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var yaml = new StringBuilder();

        yaml.Append("info:\n");
        Pair(yaml, 1, "name", request.Name.Trim().Length > 0 ? request.Name : "Untitled Request");
        yaml.Append("  type: http\n");
        if (request.Seq != 0)
        {
            Number(yaml, 1, "seq", request.Seq);
        }

        Block(yaml, "http");
        Pair(yaml, 1, "method", request.Method.Trim().Length > 0 ? request.Method : "GET");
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
        return yaml.ToString();
    }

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

    private static void Body(StringBuilder yaml, CollectionBody body)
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
            _ => throw new ArgumentException($"A new request can't have a {body.Kind} body.", nameof(body)),
        };
        if (type is null)
        {
            return;
        }

        yaml.Append("  body:\n");
        yaml.Append("    type: ").Append(type).Append('\n');
        if (body.Kind == CollectionBodyKind.File)
        {
            // filestore's FileBodyVariant: filePath, contentType, and selected, each always written
            // (an empty type as ""), and no data at all when there are no files.
            if (body.Files.Count > 0)
            {
                yaml.Append("    data:\n");
                foreach (var file in body.Files)
                {
                    yaml.Append("      - filePath: ").Append(YamlScalarWriter.Write(file.FilePath, "          ")).Append('\n');
                    yaml.Append("        contentType: ").Append(YamlScalarWriter.Write(file.ContentType, "          ")).Append('\n');
                    yaml.Append("        selected: ").Append(file.Selected ? "true" : "false").Append('\n');
                }
            }
        }
        else if (body.Kind != CollectionBodyKind.FormUrlEncoded)
        {
            Pair(yaml, 2, "data", body.Data);
        }
        else if (body.Fields.Count > 0)
        {
            // Bruno leaves out the data of a form with no fields.
            yaml.Append("    data:\n");
            foreach (var field in body.Fields)
            {
                Entry(yaml, 3, field.Name, field.Value, field.Enabled);
            }
        }
    }

    /// <summary>A <c>- name: … value: …</c> entry of a sequence under a key at <paramref name="depth"/> - 1.</summary>
    private static void Entry(StringBuilder yaml, int depth, string name, string value, bool enabled)
    {
        var dash = new string(' ', depth * 2);
        var keyIndent = dash + "  ";
        yaml.Append(dash).Append("- name: ").Append(YamlScalarWriter.Write(name, keyIndent + "  ")).Append('\n');
        yaml.Append(keyIndent).Append("value: ").Append(YamlScalarWriter.Write(value, keyIndent + "  ")).Append('\n');
        if (!enabled)
        {
            yaml.Append(keyIndent).Append("disabled: true\n");
        }
    }

    private static void Pair(StringBuilder yaml, int depth, string key, string value)
    {
        var indent = new string(' ', depth * 2);
        yaml.Append(indent).Append(key).Append(": ").Append(YamlScalarWriter.Write(value, indent + "  ")).Append('\n');
    }

    private static void Number(StringBuilder yaml, int depth, string key, int value) =>
        yaml.Append(' ', depth * 2).Append(key).Append(": ").Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
}
