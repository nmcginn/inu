using Inu.Core.Storage;

namespace Inu.Testing;

/// <summary>
/// The real disk, counting the temporary files made through it and how many are still open, so a
/// test can check that every body's temporary file was closed, which takes it off the disk (decision 70).
/// On macOS and Linux an open temporary file is already gone by name, so the count is the only way to see it.
/// </summary>
public sealed class CountingFileSystem : IFileSystem
{
    private readonly PhysicalFileSystem _disk = new();
    private int _created;
    private int _open;

    public int TemporaryFilesCreated => Volatile.Read(ref _created);

    public int TemporaryFilesOpen => Volatile.Read(ref _open);

    public void CreateDirectory(string path) => _disk.CreateDirectory(path);

    public bool FileExists(string path) => _disk.FileExists(path);

    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
        _disk.WriteAllBytesAsync(path, bytes, cancellationToken);

    public Stream CreateFile(string path) => _disk.CreateFile(path);

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => _disk.ReadAllBytesAsync(path, cancellationToken);

    public IReadableFile OpenRead(string path) => _disk.OpenRead(path);

    public ITemporaryFile CreateTemporaryFile(string directory)
    {
        var file = _disk.CreateTemporaryFile(directory);
        Interlocked.Increment(ref _created);
        Interlocked.Increment(ref _open);
        return new Counted(file, () => Interlocked.Decrement(ref _open));
    }

    public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

    public IReadOnlyList<FileStamp> ListFileStamps(string directory) => _disk.ListFileStamps(directory);

    public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

    public void Move(string source, string destination) => _disk.Move(source, destination);

    public void Replace(string source, string destination) => _disk.Replace(source, destination);

    public void DeleteFile(string path) => _disk.DeleteFile(path);

    public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);

    private sealed class Counted(ITemporaryFile inner, Action closed) : ITemporaryFile
    {
        private int _disposed;

        public long Length => inner.Length;

        public int Read(long offset, Span<byte> destination) => inner.Read(offset, destination);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken) =>
            inner.ReadAsync(offset, destination, cancellationToken);

        public ValueTask AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => inner.AppendAsync(bytes, cancellationToken);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                inner.Dispose();
                closed();
            }
        }
    }
}
