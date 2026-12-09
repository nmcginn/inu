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

    /// <summary>A new file to write a part at a time, replacing any file already at <paramref name="path"/>.</summary>
    Stream CreateFile(string path);

    Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a file for reading at any offset, from any thread. Another process may delete or replace
    /// the file meanwhile; what was opened stays readable until it is disposed (decision 70).
    /// </summary>
    IReadableFile OpenRead(string path);

    /// <summary>
    /// A new, empty file in <paramref name="directory"/> (created if missing) that only this process
    /// can reach, which is gone from the disk once it is disposed or the process ends, a crash
    /// included, wherever the operating system allows (decision 70).
    /// </summary>
    ITemporaryFile CreateTemporaryFile(string directory);

    /// <summary>The paths of the files directly in <paramref name="directory"/>; empty when it doesn't exist.</summary>
    IReadOnlyList<string> ListFiles(string directory);

    /// <summary>
    /// The files directly in <paramref name="directory"/> with their size and last-write time, as
    /// one listing reads them; empty when it doesn't exist. Lets a caller tell whether a file has
    /// changed since it was read without reading it again (decision 96).
    /// </summary>
    IReadOnlyList<FileStamp> ListFileStamps(string directory);

    /// <summary>
    /// The paths of the directories directly in <paramref name="directory"/>, leaving out symbolic
    /// links and junctions, so walking a tree can't loop; empty when it doesn't exist.
    /// </summary>
    IReadOnlyList<string> ListDirectories(string directory);

    /// <summary>Renames a file. Fails if <paramref name="destination"/> already exists.</summary>
    void Move(string source, string destination);

    /// <summary>
    /// Renames a file over <paramref name="destination"/>, replacing any file there in one step
    /// where the operating system allows, so a reader sees the old file or the new one, never half.
    /// </summary>
    void Replace(string source, string destination);

    /// <summary>Deletes a file. Does nothing if it doesn't exist.</summary>
    void DeleteFile(string path);

    /// <summary>
    /// Deletes a directory that holds nothing, so INU can take back one it made for a change that
    /// then failed. Fails, deleting nothing, if anything is in it.
    /// </summary>
    void DeleteEmptyDirectory(string path);
}

/// <summary>A file as a directory listing saw it: two stamps that differ mean the file changed.</summary>
/// <param name="Path">The file's full path.</param>
/// <param name="LengthBytes">Its size.</param>
/// <param name="LastWriteUtc">When it was last written, to the file system's precision.</param>
public readonly record struct FileStamp(string Path, long LengthBytes, DateTime LastWriteUtc);

/// <summary>An open file read at any offset. Reads are safe from several threads at once.</summary>
public interface IReadableFile : IDisposable
{
    long Length { get; }

    /// <summary>Reads into <paramref name="destination"/> from <paramref name="offset"/>; fewer bytes only at the end of the file.</summary>
    int Read(long offset, Span<byte> destination);

    ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken);
}

/// <summary>An open temporary file, written by appending and read at any offset.</summary>
public interface ITemporaryFile : IReadableFile
{
    ValueTask AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);
}
