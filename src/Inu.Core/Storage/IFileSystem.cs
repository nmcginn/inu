namespace Inu.Core.Storage;

/// <summary>
/// Every file Core reads or writes, apart from the SQLite database itself, goes through this
/// (decision 50). Core never calls <c>File</c>, <c>Directory</c>, <c>FileInfo</c>,
/// <c>DirectoryInfo</c>, or <c>FileStream</c> outside <see cref="PhysicalFileSystem"/>, and
/// <c>Inu.Architecture.Tests</c> enforces it, so a test can hand Core a disk that is full,
/// read-only, or slow without touching the real one.
/// </summary>
/// <remarks>
/// Failures are the BCL's: <see cref="IOException"/> (including a full disk) and
/// <see cref="UnauthorizedAccessException"/>. Callers turn them into values at Core's public surface.
/// </remarks>
public interface IFileSystem
{
    /// <summary>Creates the directory and any missing parents. Does nothing if it exists.</summary>
    void CreateDirectory(string path);

    bool FileExists(string path);

    /// <summary>Writes a new file, replacing any file already at <paramref name="path"/>.</summary>
    Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);

    Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken);

    /// <summary>Renames a file. Fails if <paramref name="destination"/> already exists.</summary>
    void Move(string source, string destination);

    /// <summary>
    /// Renames a file over <paramref name="destination"/>, replacing any file there in one step
    /// where the operating system allows, so a reader sees the old file or the new one, never half.
    /// </summary>
    void Replace(string source, string destination);

    /// <summary>Deletes a file. Does nothing if it doesn't exist.</summary>
    void DeleteFile(string path);
}
