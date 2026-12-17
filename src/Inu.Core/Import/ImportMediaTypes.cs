namespace Inu.Core.Import;

/// <summary>
/// A file body's content type from its extension, as Bruno's importer finds it with
/// <c>mime-types</c>' <c>lookup</c>, falling back to <c>application/octet-stream</c>. INU knows the
/// common extensions only, not all of <c>mime-db</c>; <see cref="IsKnown"/> says when it didn't
/// know one, so the import can say so.
/// </summary>
internal static class ImportMediaTypes
{
    public const string Fallback = "application/octet-stream";

    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.Ordinal)
    {
        ["bin"] = "application/octet-stream",
        ["csv"] = "text/csv",
        ["css"] = "text/css",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["gif"] = "image/gif",
        ["gz"] = "application/gzip",
        ["htm"] = "text/html",
        ["html"] = "text/html",
        ["jpeg"] = "image/jpeg",
        ["jpg"] = "image/jpeg",
        ["json"] = "application/json",
        ["md"] = "text/markdown",
        ["mp3"] = "audio/mpeg",
        ["mp4"] = "video/mp4",
        ["pdf"] = "application/pdf",
        ["png"] = "image/png",
        ["svg"] = "image/svg+xml",
        ["tar"] = "application/x-tar",
        ["txt"] = "text/plain",
        ["webp"] = "image/webp",
        ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["xml"] = "application/xml",
        ["zip"] = "application/zip",
    };

    /// <summary><c>mime.lookup(path) || 'application/octet-stream'</c>.</summary>
    public static string ForFile(string path) => ByExtension.GetValueOrDefault(Extension(path)) ?? Fallback;

    /// <summary>Whether the path has no extension, or one INU knows: otherwise Bruno may name a type INU didn't.</summary>
    public static bool IsKnown(string path) => Extension(path) is var extension && (extension.Length == 0 || ByExtension.ContainsKey(extension));

    /// <summary>
    /// <c>mime-types</c>' extension: <c>extname('x.' + path)</c>, lower case, without its dot. A
    /// name with no folder in it is the extension itself (<c>png</c>), as <c>lookup</c> reads it.
    /// </summary>
    private static string Extension(string path)
    {
        var name = "x." + path;
        var slash = name.LastIndexOfAny(['/', '\\']);
        var baseName = name[(slash + 1)..];
        var dot = baseName.LastIndexOf('.');
        return dot <= 0 ? "" : baseName[(dot + 1)..].ToLowerInvariant();
    }
}
