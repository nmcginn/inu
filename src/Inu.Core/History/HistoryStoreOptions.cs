using Inu.Core.Storage;

namespace Inu.Core.History;

/// <summary>Where the store lives, what it may touch, and its limits. The defaults are PLAN §4.4's.</summary>
public sealed record HistoryStoreOptions
{
    /// <summary>10,000 entries.</summary>
    public const int DefaultMaxEntries = 10_000;

    /// <summary>1 GB, counting every stored body and each entry's own record.</summary>
    public const long DefaultMaxTotalBytes = 1_000_000_000;

    /// <summary>Bodies larger than 256 KB are stored as files beside the database.</summary>
    public const int DefaultInlineBodyLimitBytes = 256 * 1024;

    /// <summary>Bodies larger than 8 MB are cut to their first 8 MB unless <see cref="KeepFullBodies"/> is set.</summary>
    public const int DefaultTruncateBodiesOverBytes = 8 * 1024 * 1024;

    /// <summary>How long a write waits for another process's transaction before giving up.</summary>
    public const int DefaultBusyTimeoutMs = 5_000;

    /// <summary>The directory holding <c>history.db</c> and <c>bodies/</c>. Created on the first save.</summary>
    public required string Directory { get; init; }

    public IFileSystem FileSystem { get; init; } = new PhysicalFileSystem();

    public int MaxEntries { get; init; } = DefaultMaxEntries;

    public long MaxTotalBytes { get; init; } = DefaultMaxTotalBytes;

    public int InlineBodyLimitBytes { get; init; } = DefaultInlineBodyLimitBytes;

    public int TruncateBodiesOverBytes { get; init; } = DefaultTruncateBodiesOverBytes;

    /// <summary>
    /// Reading an entry back, a body file up to this size is loaded into memory and a larger one is
    /// read from its file as it is needed, as the engine holds response bodies (decision 69).
    /// </summary>
    public int MemoryBodyLimitBytes { get; init; } = Http.SpillSettings.DefaultThresholdBytes;

    /// <summary>
    /// The user's opt-in to keeping bodies over the truncation limit in full (PLAN §4.4): the CLI's
    /// <c>INU_HISTORY_FULL_BODIES</c> now, and a GUI setting with M4 (decision 55).
    /// </summary>
    public bool KeepFullBodies { get; init; }

    public int BusyTimeoutMs { get; init; } = DefaultBusyTimeoutMs;

    /// <summary>Tests replace this to force an id collision. Returns a candidate id; the store retries on a clash.</summary>
    internal Func<string>? NewId { get; init; }
}
