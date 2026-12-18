namespace Inu.Core.Import;

/// <summary>
/// A collection read from another tool's export, in the shape Bruno's own importer gives it
/// (<c>@usebruno/converters</c> 0.26.0) before its app writes it to disk: names already made unique
/// in each folder, values already strings, and each item's <c>seq</c> its place among its siblings.
/// <see cref="ImportedCollectionFiles"/> writes it as Bruno's app writes an imported collection.
/// </summary>
public sealed record ImportTree
{
    public required string Name { get; init; }

    /// <summary>The collection's description, as Markdown; empty for none.</summary>
    public string Docs { get; init; } = "";

    /// <summary>The collection's auth: <c>none</c> unless the export set one.</summary>
    public ImportedAuth Auth { get; init; } = ImportedAuth.None;

    /// <summary>The collection's variables, in order, values as text.</summary>
    public IReadOnlyList<ImportedVariable> Variables { get; init; } = [];

    /// <summary>Folders and requests in the export's order.</summary>
    public IReadOnlyList<ImportedItem> Items { get; init; } = [];

    /// <summary>The environments, in the order Bruno's importer makes them: none for an export with none (Postman's).</summary>
    public IReadOnlyList<ImportedEnvironment> Environments { get; init; } = [];

    /// <summary>Every request, in every folder.</summary>
    public int RequestCount => Count(Items);

    private static int Count(IReadOnlyList<ImportedItem> items) =>
        items.Sum(i => i is ImportedFolder folder ? Count(folder.Items) : 1);
}

/// <summary>An environment, as Bruno's importer names it and gives it its variables.</summary>
public sealed record ImportedEnvironment(string Name, IReadOnlyList<ImportedVariable> Variables);

/// <summary>A folder or a request.</summary>
public abstract record ImportedItem
{
    /// <summary>Unique among its kind in its folder, as Bruno's importer makes it (<c>Name_1</c> for a second one).</summary>
    public required string Name { get; init; }

    /// <summary>Its place among its folder's items, counting from 1, folders and requests alike.</summary>
    public required int Seq { get; init; }
}

public sealed record ImportedFolder : ImportedItem
{
    public string Docs { get; init; } = "";

    /// <summary><c>inherit</c> unless the export set one.</summary>
    public ImportedAuth Auth { get; init; } = ImportedAuth.Inherit;

    /// <summary>
    /// Whether the folder gets its own file (<c>folder.yml</c>, <c>folder.bru</c>). Bruno's app writes
    /// one only for a folder whose converted root has a name, which Postman's converter gives every
    /// folder and Insomnia's gives none; a folder with no file is still made, as a directory.
    /// </summary>
    public bool WritesFolderFile { get; init; } = true;

    public IReadOnlyList<ImportedItem> Items { get; init; } = [];
}

public sealed record ImportedRequest : ImportedItem
{
    /// <summary>Whether Bruno writes it as a GraphQL request: its body is a GraphQL query.</summary>
    public bool IsGraphQL { get; init; }

    /// <summary>Upper case, as Bruno's importer makes it.</summary>
    public required string Method { get; init; }

    public required string Url { get; init; }

    public IReadOnlyList<ImportedRow> Headers { get; init; } = [];

    /// <summary>Query parameters, then path parameters.</summary>
    public IReadOnlyList<ImportedParam> Params { get; init; } = [];

    public ImportedBody Body { get; init; } = ImportedBody.None;

    /// <summary><c>inherit</c> unless the export set one.</summary>
    public ImportedAuth Auth { get; init; } = ImportedAuth.Inherit;

    public required ImportedSettings Settings { get; init; }

    public string Docs { get; init; } = "";
}

/// <summary>A header or a form field: a description only when the export had one.</summary>
public sealed record ImportedRow(string Name, string Value, string Description, bool Enabled);

public enum ImportedParamKind
{
    Query,
    Path,
}

public sealed record ImportedParam(string Name, string Value, string Description, ImportedParamKind Kind, bool Enabled);

public sealed record ImportedVariable(string Name, string Value, bool Enabled);

/// <summary>
/// A request's settings as Bruno's importer sets them, in the order it sets them: the URL
/// encoded unless the export said not to, the <c>Authorization</c> header forwarded on a redirect
/// only when it said so, and redirects and <c>omitHeaders</c> only when it said anything.
/// </summary>
public sealed record ImportedSettings(bool EncodeUrl, bool ForwardAuthorizationHeader)
{
    public bool? FollowRedirects { get; init; }

    public int? MaxRedirects { get; init; }

    /// <summary>Trimmed, none empty; empty when the export disabled none.</summary>
    public IReadOnlyList<string> OmitHeaders { get; init; } = [];
}

public enum ImportedBodyMode
{
    None,
    Json,
    Text,
    Xml,
    FormUrlEncoded,
    MultipartForm,
    File,
    GraphQL,
}

/// <summary>
/// A request's body as Bruno's importer holds it. Text is <c>null</c> where the export had none
/// (a raw body with no <c>raw</c>), which Bruno writes differently from empty text.
/// </summary>
public sealed record ImportedBody(ImportedBodyMode Mode)
{
    public static ImportedBody None { get; } = new(ImportedBodyMode.None);

    /// <summary>A JSON, text, or XML body's text.</summary>
    public string? Text { get; init; }

    /// <summary>A URL-encoded form's fields.</summary>
    public IReadOnlyList<ImportedRow> Fields { get; init; } = [];

    public IReadOnlyList<ImportedMultipartField> Multipart { get; init; } = [];

    /// <summary>A file body's path, as the export gave it.</summary>
    public string FilePath { get; init; } = "";

    /// <summary>A file body's content type, from its extension.</summary>
    public string FileContentType { get; init; } = "";

    /// <summary>A GraphQL body's query and variables, each empty for none.</summary>
    public string GraphQLQuery { get; init; } = "";

    public string GraphQLVariables { get; init; } = "";
}

/// <summary>A multipart field: text, or one or more files by path.</summary>
public sealed record ImportedMultipartField(string Name, bool IsFile, string Value, IReadOnlyList<string> Files, string Description, bool Enabled)
{
    /// <summary>Empty for none.</summary>
    public string ContentType { get; init; } = "";
}

/// <summary>
/// An auth mode and its fields, in the order Bruno writes them, by the names Bruno's importer
/// gives them (<c>username</c>, <c>accessKeyId</c>, …). INU writes none, inherit, Basic, Bearer,
/// API key, Digest, NTLM, and AWS Signature v4.
/// </summary>
public sealed record ImportedAuth(string Mode)
{
    public static ImportedAuth None { get; } = new("none");

    public static ImportedAuth Inherit { get; } = new("inherit");

    public IReadOnlyList<(string Key, string Value)> Fields { get; init; } = [];

    public string Field(string key) => Fields.FirstOrDefault(f => f.Key == key).Value ?? "";

    public bool Equals(ImportedAuth? other) => other is not null && Mode == other.Mode && Fields.SequenceEqual(other.Fields);

    public override int GetHashCode() => HashCode.Combine(Mode, Fields.Count);
}

/// <summary>
/// Something in the export that isn't in the collection as it is in the export: what, where
/// (<c>Users / Get user</c>, or <c>Collection</c>), and what INU did instead.
/// </summary>
public sealed record ImportNote(string Where, string Message);
