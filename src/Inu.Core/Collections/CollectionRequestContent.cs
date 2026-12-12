using System.Text;

namespace Inu.Core.Collections;

/// <summary>
/// The part of a request file a collection tab edits (decision 105): the method, the URL as written
/// (<c>:params</c> and <c>{{variables}}</c> kept), the request's own headers and parameters, its
/// body by type, its auth (decision 135), and its settings. Everything else in the file (its name,
/// order, scripts, docs, and blocks INU doesn't understand) isn't here, so saving can't change it.
/// </summary>
/// <remarks>Two contents are equal when every row and field is, in order.</remarks>
public sealed record CollectionRequestContent
{
    public required string Method { get; init; }

    public required string Url { get; init; }

    public IReadOnlyList<CollectionHeader> Headers { get; init; } = [];

    public IReadOnlyList<CollectionParam> Params { get; init; } = [];

    public CollectionBody Body { get; init; } = CollectionBody.None;

    /// <summary>
    /// The request's own auth, as its file's format reads it (decision 135). A tab edits none,
    /// inherit, Basic, Bearer, and API key; any other mode is the file's, kept as read.
    /// </summary>
    public CollectionAuth Auth { get; init; } = CollectionAuth.None;

    public CollectionRequestSettings Settings { get; init; } = CollectionRequestSettings.Default;

    /// <summary>What <paramref name="request"/>'s file holds, as read.</summary>
    public static CollectionRequestContent Of(CollectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new CollectionRequestContent
        {
            Method = request.Method,
            Url = request.Url,
            Headers = request.Headers,
            Params = request.Params,
            Body = request.Body,
            Auth = request.Auth,
            Settings = request.Settings,
        };
    }

    public bool Equals(CollectionRequestContent? other) =>
        other is not null
        && Method == other.Method
        && Url == other.Url
        && Headers.SequenceEqual(other.Headers)
        && Params.SequenceEqual(other.Params)
        && Body == other.Body
        && Auth == other.Auth
        && Settings == other.Settings;

    public override int GetHashCode() => HashCode.Combine(Method, Url, Headers.Count, Params.Count, Body, Auth, Settings);
}

/// <summary>
/// How Bruno's request pane keeps a request's parameters and its URL in step (decision 105, as read
/// from Bruno's app source, not seen running): the enabled query parameters are the URL's query,
/// disabled ones are kept in the table only, and the path parameters are the URL's <c>:name</c>
/// segments, each keeping its value while its name stays in the URL.
/// </summary>
public static class CollectionParams
{
    /// <summary>
    /// The parameters after the URL was typed as <paramref name="url"/>. Unchanged when the URL's
    /// query and <c>:names</c> still match them, so editing the host or path never reorders the table.
    /// </summary>
    public static IReadOnlyList<CollectionParam> FollowUrl(IReadOnlyList<CollectionParam> parameters, string url)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(url);
        var query = QueryOf(url);
        var pathNames = PathNamesOf(url);
        var enabledQuery = parameters.Where(p => p.Kind == CollectionParamKind.Query && p.Enabled).Select(p => (p.Name, p.Value));
        var path = parameters.Where(p => p.Kind == CollectionParamKind.Path).ToList();
        if (enabledQuery.SequenceEqual(query) && path.Select(p => p.Name).SequenceEqual(pathNames, StringComparer.Ordinal))
        {
            return parameters;
        }

        // As Bruno's requestUrlChanged builds them: the URL's query, then its path parameters,
        // each keeping its value, then the disabled query parameters.
        var result = new List<CollectionParam>();
        result.AddRange(query.Select(q => new CollectionParam(q.Name, q.Value, CollectionParamKind.Query, true)));
        foreach (var name in pathNames)
        {
            var kept = path.FirstOrDefault(p => p.Name == name);
            result.Add(kept ?? new CollectionParam(name, "", CollectionParamKind.Path, true));
        }

        result.AddRange(parameters.Where(p => p.Kind == CollectionParamKind.Query && !p.Enabled));
        return result;
    }

    /// <summary>
    /// The URL after a query parameter was edited in the table: everything before its first
    /// <c>?</c> as it was, then the enabled query parameters, as Bruno's updateQueryParam writes them.
    /// </summary>
    public static string UrlWithQuery(string url, IReadOnlyList<CollectionParam> parameters)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(parameters);
        var question = url.IndexOf('?', StringComparison.Ordinal);
        var head = question < 0 ? url : url[..question];
        var query = new StringBuilder();
        foreach (var parameter in parameters.Where(p => p.Kind == CollectionParamKind.Query && p.Enabled))
        {
            if (query.Length > 0)
            {
                query.Append('&');
            }

            query.Append(parameter.Name);
            if (parameter.Value.Length > 0)
            {
                query.Append('=').Append(parameter.Value);
            }
        }

        return query.Length == 0 ? head : head + "?" + query;
    }

    /// <summary>The URL's query as name and value pairs, split on <c>&amp;</c> and each pair's first <c>=</c>, as written.</summary>
    public static IReadOnlyList<(string Name, string Value)> QueryOf(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var question = url.IndexOf('?', StringComparison.Ordinal);
        if (question < 0 || question == url.Length - 1)
        {
            return [];
        }

        var pairs = new List<(string, string)>();
        foreach (var pair in url[(question + 1)..].Split('&'))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            pairs.Add(equals < 0 ? (pair, "") : (pair[..equals], pair[(equals + 1)..]));
        }

        return pairs;
    }

    /// <summary>
    /// The names of the URL's path parameters, in order, as INU fills them when sending (decision 83):
    /// <c>:name</c> segments, and <c>:name</c>s inside an OData segment such as <c>Users(:id)</c>.
    /// </summary>
    public static IReadOnlyList<string> PathNamesOf(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        var pathStart = url.IndexOf('/', schemeEnd < 0 ? 0 : schemeEnd + 3);
        if (pathStart < 0)
        {
            return [];
        }

        var pathEnd = url.IndexOfAny(['?', '#'], pathStart);
        var names = new List<string>();
        foreach (var segment in url[pathStart..(pathEnd < 0 ? url.Length : pathEnd)].Split('/'))
        {
            if (segment.StartsWith(':') && segment.Length > 1)
            {
                Add(segment[1..]);
            }
            else if (CollectionRequestPreparer.IsODataSegment(segment))
            {
                CollectionRequestPreparer.ReplaceODataParameters(segment, parameter =>
                {
                    Add(parameter.TrimEnd('\'', ')', '"', '`').TrimStart('(', '\'', '"', '`'));
                    return null;
                });
            }
        }

        return names;

        void Add(string name)
        {
            if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal))
            {
                names.Add(name);
            }
        }
    }
}
