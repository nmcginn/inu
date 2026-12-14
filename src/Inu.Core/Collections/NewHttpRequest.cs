namespace Inu.Core.Collections;

/// <summary>
/// An HTTP request to write as a new collection file: what a request saved from history can hold
/// (decision 91), or a new request made in a collection (decision 95), HTTP or GraphQL (M12b), as
/// Bruno's own <c>newHttpRequest</c> makes both. The request's auth is none, or inherited from its
/// folder and collection.
/// </summary>
public sealed record NewHttpRequest
{
    /// <summary>The name shown in Bruno and INU: the file's <c>info.name</c>.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// <see cref="CollectionRequestKind.Http"/> or <see cref="CollectionRequestKind.GraphQL"/>: the
    /// file's <c>type</c>, and for YAML the name of its request block. A GraphQL request's body is
    /// none or <see cref="CollectionBodyKind.GraphQL"/>, and it has no <c>omitHeaders</c>, which
    /// Bruno writes for HTTP only.
    /// </summary>
    public CollectionRequestKind Kind { get; init; } = CollectionRequestKind.Http;

    /// <summary>Its order in its folder (<c>info.seq</c>).</summary>
    public required int Seq { get; init; }

    public required string Method { get; init; }

    public required string Url { get; init; }

    /// <summary>Header rows in order, duplicates included.</summary>
    public IReadOnlyList<CollectionHeader> Headers { get; init; } = [];

    /// <summary>
    /// <see cref="CollectionBodyKind.None"/>, a JSON, text, XML, or SPARQL body's
    /// <see cref="CollectionBody.Data"/>, a form's <see cref="CollectionBody.Fields"/>, or a file
    /// body's <see cref="CollectionBody.Files"/>.
    /// </summary>
    public CollectionBody Body { get; init; } = CollectionBody.None;

    /// <summary>Bruno encodes the URL before sending unless this is false.</summary>
    public bool EncodeUrl { get; init; }

    /// <summary>0 for none, as Bruno reads it.</summary>
    public int TimeoutMs { get; init; }

    public bool FollowRedirects { get; init; }

    public int MaxRedirects { get; init; }

    /// <summary>
    /// Bruno's <c>settings.omitHeaders</c> (decision 120): the defaults the request goes without,
    /// for a history entry that was sent without them (decision 122). Written only when it names one.
    /// </summary>
    public IReadOnlyList<string> OmitHeaders { get; init; } = [];

    /// <summary>
    /// <c>auth: inherit</c>, as Bruno makes a new request: it uses whatever auth its folder or the
    /// collection sets. Otherwise none, which Bruno leaves out of the file.
    /// </summary>
    public bool InheritAuth { get; init; }
}
