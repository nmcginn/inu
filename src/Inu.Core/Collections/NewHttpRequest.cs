namespace Inu.Core.Collections;

/// <summary>
/// An HTTP request to write as a new collection file: only what a request saved from history can
/// hold (decision 91). Every header is written enabled, and the request's auth is none.
/// </summary>
public sealed record NewHttpRequest
{
    /// <summary>The name shown in Bruno and INU: the file's <c>info.name</c>.</summary>
    public required string Name { get; init; }

    /// <summary>Its order in its folder (<c>info.seq</c>).</summary>
    public required int Seq { get; init; }

    public required string Method { get; init; }

    public required string Url { get; init; }

    /// <summary>Header rows in order, duplicates included.</summary>
    public IReadOnlyList<CollectionHeader> Headers { get; init; } = [];

    /// <summary>
    /// <see cref="CollectionBodyKind.None"/>, a JSON, text, XML, or SPARQL body's
    /// <see cref="CollectionBody.Data"/>, or a form's <see cref="CollectionBody.Fields"/>.
    /// </summary>
    public CollectionBody Body { get; init; } = CollectionBody.None;

    /// <summary>Bruno encodes the URL before sending unless this is false.</summary>
    public bool EncodeUrl { get; init; }

    /// <summary>0 for none, as Bruno reads it.</summary>
    public int TimeoutMs { get; init; }

    public bool FollowRedirects { get; init; }

    public int MaxRedirects { get; init; }
}
