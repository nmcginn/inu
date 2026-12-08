using Inu.Core.Storage;

namespace Inu.Core.Http;

/// <summary>
/// Where a response body over <see cref="ThresholdBytes"/> goes instead of memory (PLAN §4.5's
/// buffering, decisions 69 and 70). The front ends pass one to <see cref="RequestEngine"/>; without
/// it, every body stays in memory.
/// </summary>
/// <param name="Directory">INU's own folder in the system's temporary directory: <c>inu</c> under
/// <c>TMPDIR</c>, or <c>TEMP</c> on Windows.</param>
/// <param name="FileSystem">Where the files are made, so a test can hand the engine a full disk.</param>
public sealed record SpillSettings(string Directory, IFileSystem FileSystem)
{
    /// <summary>PLAN §4.5: a body spills to a temporary file above 8 MB.</summary>
    public const int DefaultThresholdBytes = 8 * 1024 * 1024;

    /// <summary>The most of a body held in memory; a larger one goes to a temporary file.</summary>
    public int ThresholdBytes { get; init; } = DefaultThresholdBytes;

    /// <summary>The folder for this machine: <paramref name="systemTempDirectory"/> (from <c>Path.GetTempPath()</c>) plus <c>inu</c>.</summary>
    public static SpillSettings ForTempDirectory(string systemTempDirectory, IFileSystem fileSystem) =>
        new(Path.Join(systemTempDirectory, "inu"), fileSystem);

    /// <summary>
    /// Deletes temporary body files an earlier run left behind, which only a power cut or an
    /// operating system that couldn't remove them can do (decision 70). A file another running INU
    /// still has open is left alone: Windows refuses to delete it, and on macOS and Linux it was
    /// never there by name. Returns how many were removed; never throws.
    /// </summary>
    public int RemoveLeftovers()
    {
        var removed = 0;
        try
        {
            foreach (var path in FileSystem.ListFiles(Directory))
            {
                if (!path.EndsWith(PhysicalFileSystem.TemporaryFileSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    FileSystem.DeleteFile(path);
                    removed++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // In use by another INU, or not ours to delete.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The folder can't be listed; a send that needs it will say why.
        }

        return removed;
    }
}
