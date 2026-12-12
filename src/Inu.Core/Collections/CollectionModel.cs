using Inu.Core.Collections.Yaml;
using Inu.Core.Storage;

namespace Inu.Core.Collections;

/// <summary>
/// An open collection: its settings, and a tree of folders and requests as they sit on disk (PLAN
/// §4.7: each folder a directory). Files that couldn't be read are in the tree too, as
/// <see cref="CollectionBrokenFile"/> items, so one bad file never hides the rest.
/// </summary>
public sealed class CollectionTree
{
    public required string Name { get; init; }

    /// <summary>The collection's root directory, as opened.</summary>
    public required string Directory { get; init; }

    /// <summary>The format the files are in, as people know it: "OpenCollection YAML", or "Bruno .bru".</summary>
    public required string FormatName { get; init; }

    /// <summary>The extension of the collection's request files: <c>.yml</c>, or <c>.bru</c>.</summary>
    public string RequestExtension { get; init; } = ".yml";

    public string? Version { get; init; }

    /// <summary>Headers, auth, and scripts the collection gives every request in it.</summary>
    public required CollectionDefaults Defaults { get; init; }

    /// <summary>The root folder: the collection directory's own folders and requests.</summary>
    public required CollectionFolder Root { get; init; }

    /// <summary>
    /// The collection's own file, with what INU didn't understand in it: <c>opencollection.yml</c>,
    /// or a <c>.bru</c> collection's <c>collection.bru</c> (its <c>bruno.json</c> when it has none).
    /// </summary>
    public required CollectionFile File { get; init; }

    /// <summary>Every file that couldn't be read, wherever it is in the tree.</summary>
    public IReadOnlyList<CollectionBrokenFile> BrokenFiles { get; init; } = [];

    public int RequestCount { get; init; }

    /// <summary>
    /// The collection's files as they were listed when it was read, to tell whether any has changed
    /// on disk since (decision 96); <c>null</c> when not known, which counts as changed.
    /// </summary>
    public CollectionSnapshot? Snapshot { get; init; }

    /// <summary>How many requests a read again took from the previous read, their files unchanged.</summary>
    public int ReusedRequests { get; init; }

    /// <summary>The folder, request, or unreadable file at <paramref name="path"/>, as the walk named it; <c>null</c> when there is none.</summary>
    public CollectionItem? FindItem(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return string.Equals(Root.Path, path, StringComparison.Ordinal) ? Root : Find(Root, path);

        static CollectionItem? Find(CollectionFolder folder, string path)
        {
            foreach (var item in folder.Items)
            {
                if (string.Equals(item.Path, path, StringComparison.Ordinal))
                {
                    return item;
                }

                if (item is CollectionFolder child && path.StartsWith(child.Path, StringComparison.Ordinal) && Find(child, path) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }
}

/// <summary>
/// Every file a collection was read from, and every file a request's file body sends, with its
/// size and last-write time, and every folder walked: what a collection's files look like without reading them. Two snapshots that differ
/// mean something was added, removed, or written (decision 96).
/// </summary>
public sealed class CollectionSnapshot
{
    internal CollectionSnapshot(IReadOnlyDictionary<string, FileStamp> files, IReadOnlySet<string> directories, IReadOnlyList<string> ignore, IReadOnlySet<string> bodyFiles)
    {
        Files = files;
        Directories = directories;
        Ignore = ignore;
        BodyFiles = bodyFiles;
    }

    internal IReadOnlyDictionary<string, FileStamp> Files { get; }

    internal IReadOnlySet<string> Directories { get; }

    /// <summary>The collection's ignore list when it was read, so a scan walks the same folders.</summary>
    internal IReadOnlyList<string> Ignore { get; }

    /// <summary>The files the requests' file bodies send; their stamps are in <see cref="Files"/> while they're there.</summary>
    internal IReadOnlySet<string> BodyFiles { get; }

    public int FileCount => Files.Count;

    /// <summary>Whether the two saw the same files, each the same size and written at the same time, and the same folders.</summary>
    public bool SameAs(CollectionSnapshot? other)
    {
        if (other is null || other.Files.Count != Files.Count || !other.Directories.SetEquals(Directories))
        {
            return false;
        }

        foreach (var (path, stamp) in Files)
        {
            if (!other.Files.TryGetValue(path, out var theirs) || theirs != stamp)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>What a collection or folder gives the requests under it: headers, auth, and scripts.</summary>
/// <param name="Headers">Sent with every request below, unless a folder or request sets the same name.</param>
/// <param name="Auth">The auth a request set to <c>inherit</c> gets, or <c>null</c> when none is set here.</param>
/// <param name="HasScripts">Pre-request or post-response scripts or tests, which Bruno runs and INU doesn't.</param>
/// <param name="HasVariables">Request variables or post-response actions set at this level.</param>
public sealed record CollectionDefaults(IReadOnlyList<CollectionHeader> Headers, CollectionAuth? Auth, bool HasScripts, bool HasVariables)
{
    public static CollectionDefaults None { get; } = new([], null, false, false);

    /// <summary>The pre-request variables set at this level, in file order, disabled ones included (decision 123).</summary>
    public IReadOnlyList<CollectionVariable> Variables { get; init; } = [];
}

/// <summary>A folder or request in a collection's tree.</summary>
public abstract class CollectionItem
{
    /// <summary>The name shown: the file's <c>info.name</c>, or the file or directory name without one.</summary>
    public required string Name { get; init; }

    /// <summary>The file or directory on disk.</summary>
    public required string Path { get; init; }

    /// <summary>The folder it's in; <c>null</c> for the collection's root folder.</summary>
    public CollectionFolder? Parent { get; internal set; }
}

/// <summary>A directory in the collection, with its <c>folder.yml</c> if it has one.</summary>
public sealed class CollectionFolder : CollectionItem
{
    private readonly List<CollectionItem> _items = [];

    /// <summary>Its <c>info.seq</c> from <c>folder.yml</c>, when it has one.</summary>
    public double? Seq { get; init; }

    public CollectionDefaults Defaults { get; init; } = CollectionDefaults.None;

    /// <summary>Its <c>folder.yml</c>, when there is one.</summary>
    public CollectionFile? File { get; init; }

    /// <summary>Folders first, then requests, then files that couldn't be read, in Bruno's order.</summary>
    public IReadOnlyList<CollectionItem> Items => _items;

    internal void SetItems(IEnumerable<CollectionItem> items)
    {
        _items.Clear();
        foreach (var item in items)
        {
            item.Parent = this;
            _items.Add(item);
        }
    }

    /// <summary>The folders from the collection's root down to this one, root first.</summary>
    public IReadOnlyList<CollectionFolder> PathFromRoot()
    {
        var path = new List<CollectionFolder>();
        for (var folder = this; folder is not null; folder = folder.Parent)
        {
            path.Add(folder);
        }

        path.Reverse();
        return path;
    }
}

/// <summary>What kind of request a file holds. Only HTTP and GraphQL requests can be sent from INU.</summary>
public enum CollectionRequestKind
{
    Http,
    GraphQL,
    Grpc,
    WebSocket,
}

/// <summary>One request file, read.</summary>
public sealed class CollectionRequest : CollectionItem
{
    public required CollectionRequestKind Kind { get; init; }

    /// <summary>Its order in its folder: <c>info.seq</c>, 1 when absent, as Bruno reads it.</summary>
    public required double Seq { get; init; }

    public required string Method { get; init; }

    /// <summary>The URL exactly as written, <c>{{variables}}</c> and all.</summary>
    public required string Url { get; init; }

    /// <summary>Header rows in file order, duplicates and disabled ones included.</summary>
    public IReadOnlyList<CollectionHeader> Headers { get; init; } = [];

    public IReadOnlyList<CollectionParam> Params { get; init; } = [];

    public CollectionBody Body { get; init; } = CollectionBody.None;

    /// <summary>The request's own auth: <c>none</c> (also when the file has none), <c>inherit</c>, or a mode such as <c>bearer</c>.</summary>
    public CollectionAuth Auth { get; init; } = CollectionAuth.None;

    public CollectionRequestSettings Settings { get; init; } = CollectionRequestSettings.Default;

    /// <summary>
    /// Bruno's <c>settings.omitHeaders</c> (decision 120): the names of headers Bruno would otherwise
    /// add that this request asks to be left out, trimmed, as Bruno reads them; compared ignoring case.
    /// A tab doesn't edit it, so Save leaves it as the file has it.
    /// </summary>
    public IReadOnlyList<string> OmitHeaders { get; init; } = [];

    /// <summary>Scripts or tests, which Bruno runs around the request and INU doesn't.</summary>
    public bool HasScripts { get; init; }

    /// <summary>Request variables or post-response actions.</summary>
    public bool HasVariables { get; init; }

    /// <summary>The request's own pre-request variables, in file order, disabled ones included (decision 123).</summary>
    public IReadOnlyList<CollectionVariable> Variables { get; init; } = [];

    public bool HasAssertions { get; init; }

    public string? Docs { get; init; }

    public required CollectionFile File { get; init; }

    /// <summary>
    /// This request with <paramref name="content"/> in place of what its file holds, in the same
    /// folder, so it prepares as the edited request would send (decision 105). Its file is the
    /// one read, which saving changes.
    /// </summary>
    public CollectionRequest WithContent(CollectionRequestContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new CollectionRequest
        {
            Name = Name,
            Path = Path,
            Kind = Kind,
            Seq = Seq,
            Method = content.Method,
            Url = content.Url,
            Headers = content.Headers,
            Params = content.Params,
            Body = content.Body,
            Auth = content.Auth,
            Settings = content.Settings,
            OmitHeaders = OmitHeaders,
            HasScripts = HasScripts,
            HasVariables = HasVariables,
            Variables = Variables,
            HasAssertions = HasAssertions,
            Docs = Docs,
            File = File,
            Parent = Parent,
        };
    }

    /// <summary>
    /// The same request, for a tree read again while its file is unchanged: everything shared,
    /// nothing parsed again, and the old tree left as it was, since only the copy gets the new parent.
    /// </summary>
    internal CollectionRequest CopyForNewTree() => new()
    {
        Name = Name,
        Path = Path,
        Kind = Kind,
        Seq = Seq,
        Method = Method,
        Url = Url,
        Headers = Headers,
        Params = Params,
        Body = Body,
        Auth = Auth,
        Settings = Settings,
        OmitHeaders = OmitHeaders,
        HasScripts = HasScripts,
        HasVariables = HasVariables,
        Variables = Variables,
        HasAssertions = HasAssertions,
        Docs = Docs,
        File = File,
    };
}

/// <summary>A file in the collection that couldn't be read, and where it went wrong.</summary>
public sealed class CollectionBrokenFile : CollectionItem
{
    public required CollectionFileError Error { get; init; }
}

/// <summary>
/// Why a collection file couldn't be read: the file, and the 1-based line and column where the
/// problem is (0 when the file couldn't be read at all).
/// </summary>
public sealed record CollectionFileError(string Path, int Line, int Column, string Message)
{
    public override string ToString() =>
        Line > 0 ? $"{System.IO.Path.GetFileName(Path)}, line {Line}, column {Column}: {Message}" : $"{System.IO.Path.GetFileName(Path)}: {Message}";
}

/// <summary>
/// A file as read: its text, kept exactly, its parsed document when INU can change it, and the
/// blocks in it INU doesn't understand, kept as written (decisions 82, 118). Saving (M9) writes from these.
/// </summary>
public sealed class CollectionFile
{
    public required string Path { get; init; }

    /// <summary>The file's text exactly as read, after a byte order mark.</summary>
    public required string Source { get; init; }

    /// <summary>
    /// The parsed YAML of an OpenCollection file, which INU changes in place; <c>null</c> for a
    /// <c>.bru</c> file, which keeps only its text (decision 118) and is parsed again to change it (decision 121).
    /// </summary>
    public YamlDocument? Document { get; init; }

    public IReadOnlyList<UnknownBlock> UnknownBlocks { get; init; } = [];
}

/// <summary>
/// A key INU doesn't understand, with its whole entry exactly as written in the file.
/// </summary>
/// <param name="KeyPath">Where it is, as dotted keys: <c>x-team</c>, or <c>http.retry</c>.</param>
/// <param name="Line">The 1-based line its key is on.</param>
/// <param name="Text">The entry's source text, from its key to the end of its value.</param>
public sealed record UnknownBlock(string KeyPath, int Line, string Text);

public sealed record CollectionHeader(string Name, string Value, bool Enabled);

/// <summary>
/// What a variable's value is to Bruno: text, or one of the types a file can give it (YAML's
/// <c>value: {type, data}</c>, a <c>.bru</c> file's <c>@number</c> annotation), which Bruno turns into
/// a JavaScript number, boolean, or object before it fills a <c>{{name}}</c> in (decision 123).
/// </summary>
public enum VariableType
{
    /// <summary>Bruno's <c>string</c>: the value as written.</summary>
    Text,
    Number,
    Boolean,

    /// <summary>Bruno's <c>object</c>: JSON, an object or array once parsed.</summary>
    Json,
}

/// <summary>
/// A variable as a collection, folder, request, or environment file sets it: its name, its value as
/// written (the data of a typed value), and whether it's on.
/// </summary>
/// <param name="Secret">An environment's secret, whose value Bruno keeps outside the file.</param>
public sealed record CollectionVariable(string Name, string Value, bool Enabled, VariableType Type = VariableType.Text, bool Secret = false);

public enum CollectionParamKind
{
    Query,
    Path,
}

public sealed record CollectionParam(string Name, string Value, CollectionParamKind Kind, bool Enabled);

/// <summary>
/// An auth mode as written: <c>none</c>, <c>inherit</c>, <c>basic</c>, <c>bearer</c>, and so on, with
/// the fields of the three INU applies (decision 130) as Bruno reads them: <c>null</c> where Bruno's
/// reading leaves <c>null</c> (a YAML file's empty or missing value), <c>""</c> where it leaves an
/// empty string (a <c>.bru</c> file's missing one). Other modes' fields stay in the file's text.
/// </summary>
public sealed record CollectionAuth(string Mode)
{
    public static CollectionAuth None { get; } = new("none");

    public static CollectionAuth Inherit { get; } = new("inherit");

    public bool IsNone => Mode == "none";

    public bool IsInherit => Mode == "inherit";

    /// <summary>Basic auth's username, as written, <c>{{variables}}</c> and all.</summary>
    public string? Username { get; init; }

    /// <summary>Basic auth's password, as written.</summary>
    public string? Password { get; init; }

    /// <summary>Bearer auth's token, as written.</summary>
    public string? Token { get; init; }

    /// <summary>An API key's name: the header's, or the query parameter's.</summary>
    public string? Key { get; init; }

    /// <summary>An API key's value.</summary>
    public string? Value { get; init; }

    /// <summary>
    /// Where an API key goes, as Bruno holds it: <c>header</c> or <c>queryparams</c> (a YAML file's
    /// <c>query</c>); anything else a <c>.bru</c> file says, as written, which Bruno applies nowhere.
    /// </summary>
    public string? Placement { get; init; }

    /// <summary>OAuth 2.0's fields, as Bruno reads them (M11b), when the mode is <c>oauth2</c>; otherwise <c>null</c>.</summary>
    public CollectionOAuth2? OAuth2 { get; init; }
}

/// <summary>
/// An OAuth 2.0 auth's fields as <c>@usebruno/cli</c> 4.4.0 gets them from each format (decision 133):
/// filestore 0.15.0's <c>toBrunoOAuth2</c> for YAML, <c>@usebruno/lang</c> 0.42.0's <c>bruToJson</c>
/// for <c>.bru</c>, each with its own defaults. Text fields are as written, <c>{{variables}}</c> and
/// all, and <c>null</c> where Bruno holds <c>null</c>; it fills them in as empty text.
/// </summary>
/// <param name="GrantType">
/// Bruno's name for the grant: <c>client_credentials</c>, <c>password</c>,
/// <c>authorization_code</c>, or <c>implicit</c> (YAML's <c>flow</c>, its
/// <c>resource_owner_password_credentials</c> being <c>password</c>); <c>null</c> for one Bruno
/// doesn't know, which it sends nothing for.
/// </param>
public sealed record CollectionOAuth2(string? GrantType)
{
    public string? AccessTokenUrl { get; init; }

    public string? RefreshTokenUrl { get; init; }

    public string? ClientId { get; init; }

    public string? ClientSecret { get; init; }

    public string? Scope { get; init; }

    /// <summary><c>basic_auth_header</c> sends the client's id and secret as Basic auth; anything else in the body.</summary>
    public string? CredentialsPlacement { get; init; }

    /// <summary><c>header</c> (Authorization, after <see cref="TokenHeaderPrefix"/>) or <c>url</c> (the query); anything else puts the token nowhere.</summary>
    public string? TokenPlacement { get; init; }

    public string? TokenHeaderPrefix { get; init; }

    public string? TokenQueryKey { get; init; }

    /// <summary>Whether to ask for a token when there's none, or the one kept has expired.</summary>
    public bool AutoFetchToken { get; init; } = true;

    /// <summary>Whether to use a kept refresh token when the token has expired.</summary>
    public bool AutoRefreshToken { get; init; }

    /// <summary>What the token request adds, in Bruno's order.</summary>
    public IReadOnlyList<OAuth2Parameter> TokenParameters { get; init; } = [];

    /// <summary>What a refresh request adds.</summary>
    public IReadOnlyList<OAuth2Parameter> RefreshParameters { get; init; } = [];

    public bool Equals(CollectionOAuth2? other) =>
        other is not null
        && GrantType == other.GrantType
        && AccessTokenUrl == other.AccessTokenUrl
        && RefreshTokenUrl == other.RefreshTokenUrl
        && ClientId == other.ClientId
        && ClientSecret == other.ClientSecret
        && Scope == other.Scope
        && CredentialsPlacement == other.CredentialsPlacement
        && TokenPlacement == other.TokenPlacement
        && TokenHeaderPrefix == other.TokenHeaderPrefix
        && TokenQueryKey == other.TokenQueryKey
        && AutoFetchToken == other.AutoFetchToken
        && AutoRefreshToken == other.AutoRefreshToken
        && TokenParameters.SequenceEqual(other.TokenParameters)
        && RefreshParameters.SequenceEqual(other.RefreshParameters);

    public override int GetHashCode() => HashCode.Combine(GrantType, AccessTokenUrl, ClientId, Scope, TokenParameters.Count, RefreshParameters.Count);
}

/// <summary>Where an OAuth 2.0 request's extra parameter goes.</summary>
public enum OAuth2ParameterPlacement
{
    Header,
    Query,
    Body,
}

/// <summary>An extra parameter for the token or refresh request, as written; a disabled one (<c>.bru</c>'s <c>~</c>) isn't sent.</summary>
public sealed record OAuth2Parameter(string Name, string Value, bool Enabled, OAuth2ParameterPlacement Placement);

public enum CollectionBodyKind
{
    None,
    Json,
    Text,
    Xml,
    Sparql,
    FormUrlEncoded,
    MultipartForm,
    File,
    GraphQL,
}

public sealed record CollectionFormField(string Name, string Value, bool Enabled);

/// <summary>One of a file body's candidate files; the <see cref="Selected"/> one is sent.</summary>
public sealed record CollectionBodyFile(string FilePath, string ContentType, bool Selected);

/// <summary>A request body as written. Which members are set depends on <see cref="Kind"/>.</summary>
public sealed record CollectionBody(CollectionBodyKind Kind)
{
    public static CollectionBody None { get; } = new(CollectionBodyKind.None);

    /// <summary>The text of a JSON, text, XML, or SPARQL body.</summary>
    public string Data { get; init; } = "";

    /// <summary>A form's fields, or a multipart form's text fields, in order.</summary>
    public IReadOnlyList<CollectionFormField> Fields { get; init; } = [];

    public IReadOnlyList<CollectionBodyFile> Files { get; init; } = [];

    public string GraphQLQuery { get; init; } = "";

    /// <summary>The variables as written: JSON, possibly with comments, or empty.</summary>
    public string GraphQLVariables { get; init; } = "";

    /// <summary>The same kind, text, fields, and files, in order.</summary>
    public bool Equals(CollectionBody? other) =>
        other is not null
        && Kind == other.Kind
        && Data == other.Data
        && GraphQLQuery == other.GraphQLQuery
        && GraphQLVariables == other.GraphQLVariables
        && Fields.SequenceEqual(other.Fields)
        && Files.SequenceEqual(other.Files);

    public override int GetHashCode() => HashCode.Combine(Kind, Data, GraphQLQuery, GraphQLVariables, Fields.Count, Files.Count);
}

/// <summary>A request's settings as Bruno reads them, with Bruno's defaults where the file says nothing.</summary>
/// <param name="FollowRedirects">Bruno follows redirects unless a request says not to.</param>
/// <param name="MaxRedirects">The most hops to follow; <c>null</c> for Bruno's default.</param>
/// <param name="TimeoutMs">The request's timeout; <c>null</c> or 0 for none, as Bruno reads 0.</param>
public sealed record CollectionRequestSettings(bool FollowRedirects, int? MaxRedirects, int? TimeoutMs)
{
    public static CollectionRequestSettings Default { get; } = new(true, null, null);
}

/// <summary>A collection, or why it couldn't be opened. Never both.</summary>
public sealed record CollectionOpenResult(CollectionTree? Collection, string? Error)
{
    public bool Succeeded => Collection is not null;
}
