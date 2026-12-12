namespace Inu.Core.Collections.Bru;

/// <summary>
/// What a <c>.bru</c> file can't hold exactly (decision 121), found by writing each piece as
/// <see cref="BruWriter"/> writes it and reading it back as Bruno would, so INU says so before
/// saving rather than writing a request that sends something else. Bruno trims a value's ends,
/// keeps a text block's line breaks as LF, reads a name that starts with <c>~</c> as switched off,
/// and writes methods in lower case.
/// </summary>
internal static class BruLimits
{
    /// <summary>Why <paramref name="name"/> can't be a <c>.bru</c> request's name as typed, or <c>null</c>.</summary>
    public static string? NameProblem(string name) =>
        ReadsBack("meta", $"name: {name}") is { Key: "name" } pair && pair.Text == name
            ? null
            : JsText.Trim(name) != name
                ? "a .bru file can't keep spaces at the start or end of a request's name: Bruno trims them. Take them out."
                : $"a .bru file can't hold the name '{name}' as typed: Bruno would read it back differently.";

    /// <summary>Why the request a collection tab holds can't be saved into a <c>.bru</c> file as it is, or <c>null</c>.</summary>
    public static string? ContentProblem(CollectionRequestContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!string.Equals(content.Method, content.Method.ToUpperInvariant(), StringComparison.Ordinal))
        {
            return $"a .bru file keeps the method in one case: Bruno writes it in lower case and sends it in upper case, so '{content.Method}' can't be saved as typed. Use {content.Method.ToUpperInvariant()}.";
        }

        if (!(ReadsBack("get", $"url: {BruWriter.Url(content.Url)}") is { Key: "url" } url && url.Text == content.Url))
        {
            return "a .bru file can't keep spaces at the start or end of the URL: Bruno trims them. Take them out.";
        }

        foreach (var header in content.Headers)
        {
            if (RowProblem("headers", "header", header.Name, header.Value, header.Enabled, path: false) is { } problem)
            {
                return problem;
            }
        }

        foreach (var parameter in content.Params)
        {
            var path = parameter.Kind == CollectionParamKind.Path;
            if (RowProblem(path ? "params:path" : "params:query", "parameter", parameter.Name, parameter.Value, parameter.Enabled, path) is { } problem)
            {
                return problem;
            }
        }

        return BodyProblem(content.Body);
    }

    /// <summary>
    /// Why an auth field can't be written as <paramref name="value"/>, or <c>null</c>. <c>jsonToBru</c>
    /// writes an auth's fields as they are, after <c>name: </c>, so a value Bruno would read back
    /// otherwise (a line break, or spaces at either end, which it trims) can't be kept.
    /// </summary>
    public static string? AuthFieldProblem(string mode, string key, string value)
    {
        if (ReadsBack("auth:" + mode, $"{key}: {value}") is { } pair && pair.Key == key && pair.Text == value)
        {
            return null;
        }

        var label = CollectionAuthModes.Label(mode);
        return value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal)
            ? $"a .bru file can't hold a line break in the {label}'s {key}: Bruno writes it on one line. Take the line break out."
            : JsText.Trim(value) != value
                ? $"a .bru file can't keep spaces at the start or end of the {label}'s {key}: Bruno trims them. Take them out."
                : $"a .bru file can't hold the {label}'s {key} exactly as it is: Bruno would read it back differently.";
    }

    /// <summary>Whether <paramref name="body"/> reads back from a <c>.bru</c> file exactly, for saving a history entry.</summary>
    public static bool Holds(CollectionBody body) => BodyProblem(body) is null;

    /// <summary>
    /// <paramref name="content"/> in the order a <c>.bru</c> file holds it: its query parameters,
    /// then its path parameters, each in the tab's order, since each kind has a block of its own.
    /// </summary>
    public static CollectionRequestContent InFileOrder(CollectionRequestContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var ordered = content.Params.Where(p => p.Kind != CollectionParamKind.Path).Concat(content.Params.Where(p => p.Kind == CollectionParamKind.Path)).ToList();
        var auth = CollectionAuthModes.AsBruReads(content.Auth);
        return ordered.SequenceEqual(content.Params) && auth == content.Auth ? content : content with { Params = ordered, Auth = auth };
    }

    private static string? BodyProblem(CollectionBody body)
    {
        switch (body.Kind)
        {
            case CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql:
                return TextProblem("body", body.Data);
            case CollectionBodyKind.GraphQL:
                return TextProblem("query", body.GraphQLQuery) ?? TextProblem("variables", body.GraphQLVariables);
            case CollectionBodyKind.FormUrlEncoded:
                foreach (var field in body.Fields)
                {
                    if (RowProblem("body:form-urlencoded", "form field", field.Name, field.Value, field.Enabled, path: false) is { } problem)
                    {
                        return problem;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    private static string? TextProblem(string what, string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        var (document, _) = BruParser.Parse(BruWriter.TextBlock("body:text", text) + "\n", BruGrammar.Request);
        if (document is { Blocks: [{ } block] } && block.Text == text)
        {
            return null;
        }

        if (text.Contains('\r', StringComparison.Ordinal))
        {
            return $"a .bru file keeps the {what}'s line breaks as LF only, so Bruno would send its CR LF ones as LF. Change them to LF, or keep this request in a YAML collection.";
        }

        return $"a .bru file can't hold the {what} exactly as it is: Bruno would read it back differently.";
    }

    private static string? RowProblem(string block, string what, string name, string value, bool enabled, bool path)
    {
        var row = path ? (enabled ? "" : "~") + BruWriter.PathRow(name, value) : BruWriter.Row(name, value, enabled);
        var pair = ReadsBack(block, row);
        var readName = pair?.Key is { } key && key.StartsWith('~') ? key[1..] : pair?.Key;
        var readEnabled = pair?.Key.StartsWith('~') == false;
        if (pair is not null && readName == name && pair.Text == value && readEnabled == enabled)
        {
            return null;
        }

        var label = name.Length > 0 ? $"the {what} '{name}'" : $"a {what}";
        return JsText.Trim(value) != value
            ? $"a .bru file can't keep spaces at the start or end of the value of {label}: Bruno trims them. Take them out."
            : name.StartsWith('~')
                ? $"a .bru file can't hold {label}: Bruno reads a name that starts with ~ as switched off."
                : $"a .bru file can't hold {label} exactly as it is: Bruno would read it back differently.";
    }

    /// <summary>The one pair <paramref name="row"/> reads as inside a <paramref name="block"/> block, or <c>null</c>.</summary>
    private static BruPair? ReadsBack(string block, string row)
    {
        var (document, _) = BruParser.Parse($"{block} {{\n{BruWriter.Indent(row, 1)}\n}}\n", BruGrammar.Request);
        return document is { Blocks: [{ Pairs: [{ } pair] }] } ? pair : null;
    }
}
