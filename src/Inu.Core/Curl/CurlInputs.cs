using Inu.Core.Storage;

namespace Inu.Core.Curl;

/// <summary>
/// What building a curl command's request reads beyond its arguments (decision 41): <c>@file</c>
/// through <see cref="Files"/>, <c>@-</c> from <see cref="Stdin"/>, and the proxy variables from
/// <see cref="Environment"/>, so Core never reaches the disk, the console, or the process directly.
/// </summary>
public sealed record CurlInputs
{
    /// <summary>Where every <c>@file</c> is read.</summary>
    public required IFileSystem Files { get; init; }

    /// <summary>
    /// Where a relative <c>@file</c> resolves: the CLI's current directory. <c>null</c> for a pasted
    /// command, which was written for a directory INU can't know, so only a full path is read.
    /// </summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>stdin, already read, when the arguments use <c>@-</c>; <c>null</c> where there is none to read (a pasted command).</summary>
    public ReadOnlyMemory<byte>? Stdin { get; init; }

    /// <summary>The environment, for <c>http_proxy</c> and the rest (decision 56).</summary>
    public Func<string, string?> Environment { get; init; } = _ => null;
}
