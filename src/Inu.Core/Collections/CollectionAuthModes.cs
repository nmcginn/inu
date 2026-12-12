namespace Inu.Core.Collections;

/// <summary>
/// The auth modes a collection tab edits (decision 135): none, inherit, Basic, Bearer, and API key,
/// the three INU sends (decision 130). Any other mode is shown, kept as the file has it, and never
/// written. Also how each format reads back what a tab holds, so a tab compares its auth with its
/// file's in the file's own terms.
/// </summary>
public static class CollectionAuthModes
{
    /// <summary>The modes a tab can choose, in the order Bruno's auth menu lists them.</summary>
    public static IReadOnlyList<string> Editable { get; } = ["basic", "bearer", "apikey", "inherit", "none"];

    /// <summary>An API key's placements, as Bruno holds them: a header, or the URL's query.</summary>
    public static IReadOnlyList<string> ApiKeyPlacements { get; } = ["header", "queryparams"];

    /// <summary>Whether a tab edits <paramref name="mode"/>'s fields; otherwise it keeps the file's.</summary>
    public static bool IsEditable(string mode) => Editable.Contains(mode, StringComparer.Ordinal);

    /// <summary>A mode as Bruno's auth menu names it ("Basic Auth", "Bearer Token", "OAuth 2.0").</summary>
    public static string Label(string mode) => mode switch
    {
        "none" => "No Auth",
        "inherit" => "Inherit",
        "basic" => "Basic Auth",
        "bearer" => "Bearer Token",
        "apikey" => "API Key",
        "digest" => "Digest Auth",
        "ntlm" => "NTLM Auth",
        "oauth1" => "OAuth 1.0",
        "oauth2" => "OAuth 2.0",
        "awsv4" => "AWS Sig v4",
        "wsse" => "WSSE Auth",
        "akamai-edgegrid" => "Akamai EdgeGrid",
        _ => mode,
    };

    /// <summary>
    /// <paramref name="auth"/> as a YAML file holding it reads back (decision 130): filestore 0.15.0
    /// reads each field as <c>value || null</c>, so an empty one is <c>null</c>, and an API key's
    /// placement is <c>header</c>, <c>queryparams</c>, or <c>null</c>.
    /// </summary>
    internal static CollectionAuth AsYamlReads(CollectionAuth auth) => auth.Mode switch
    {
        "none" => CollectionAuth.None,
        "inherit" => CollectionAuth.Inherit,
        "basic" => new CollectionAuth("basic") { Username = Truthy(auth.Username), Password = Truthy(auth.Password) },
        "bearer" => new CollectionAuth("bearer") { Token = Truthy(auth.Token) },
        "apikey" => new CollectionAuth("apikey")
        {
            Key = Truthy(auth.Key),
            Value = Truthy(auth.Value),
            Placement = auth.Placement is "header" or "queryparams" ? auth.Placement : null,
        },
        _ => auth,
    };

    /// <summary>
    /// <paramref name="auth"/> as a <c>.bru</c> file holding it reads back (decision 130):
    /// <c>@usebruno/lang</c> reads a missing field as <c>""</c>, and a placement as written.
    /// </summary>
    internal static CollectionAuth AsBruReads(CollectionAuth auth) => auth.Mode switch
    {
        "" or "none" => CollectionAuth.None,
        "inherit" => CollectionAuth.Inherit,
        "basic" => new CollectionAuth("basic") { Username = auth.Username ?? "", Password = auth.Password ?? "" },
        "bearer" => new CollectionAuth("bearer") { Token = auth.Token ?? "" },
        "apikey" => new CollectionAuth("apikey") { Key = auth.Key ?? "", Value = auth.Value ?? "", Placement = auth.Placement ?? "" },
        _ => auth,
    };

    /// <summary>
    /// An editable mode's fields in the order Bruno writes them, each as the tab holds it
    /// (<c>null</c> read as empty). An API key's placement is as Bruno holds it.
    /// </summary>
    internal static IReadOnlyList<(string Key, string Value)> Fields(CollectionAuth auth) => auth.Mode switch
    {
        "basic" => [("username", auth.Username ?? ""), ("password", auth.Password ?? "")],
        "bearer" => [("token", auth.Token ?? "")],
        "apikey" => [("key", auth.Key ?? ""), ("value", auth.Value ?? ""), ("placement", auth.Placement ?? "")],
        _ => [],
    };

    private static string? Truthy(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
