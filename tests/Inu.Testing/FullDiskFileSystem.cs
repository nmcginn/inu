using Inu.Core.Storage;

namespace Inu.Testing;

/// <summary>
/// The real disk, except that writing a file fails the way a full disk does (ENOSPC). For the
/// "full history directory" and "full temporary directory" cases, which no test can produce for
/// real without root.
/// </summary>
public sealed class FullDiskFileSystem : IFileSystem
{
    private readonly PhysicalFileSystem _disk = new();

    /// <summary>How many temporary files were made, and how many of them are still open.</summary>
    public int TemporaryFilesCreated { get; private set; }

    public int TemporaryFilesOpen => _open;

    private int _open;

    public void CreateDirectory(string path) => _disk.CreateDirectory(path);

    public bool FileExists(string path) => _disk.FileExists(path);

    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
        Task.FromException(Full(path));

    public Stream CreateFile(string path) => new FullStream(_disk.CreateFile(path), path);

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => _disk.ReadAllBytesAsync(path, cancellationToken);

    public IReadableFile OpenRead(string path) => _disk.OpenRead(path);

    public ITemporaryFile CreateTemporaryFile(string directory)
    {
        var file = _disk.CreateTemporaryFile(directory);
        TemporaryFilesCreated++;
        Interlocked.Increment(ref _open);
        return new FullTemporaryFile(file, directory, () => Interlocked.Decrement(ref _open));
    }

    public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

    public IReadOnlyList<FileStamp> ListFileStamps(string directory) => _disk.ListFileStamps(directory);

    public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

    public void Move(string source, string destination) => _disk.Move(source, destination);

    public void Replace(string source, string destination) => _disk.Replace(source, destination);

    public void DeleteFile(string path) => _disk.DeleteFile(path);

    public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);

    private static IOException Full(string path) => new($"No space left on device : '{path}'", unchecked((int)0x8007001C));

    /// <summary>A new file that takes no bytes: the first write fails as ENOSPC does.</summary>
    private sealed class FullStream(Stream inner, string path) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => 0;

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw Full(path);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(Full(path));

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>A temporary file that takes no bytes, and says when it is closed.</summary>
    private sealed class FullTemporaryFile(ITemporaryFile inner, string directory, Action closed) : ITemporaryFile
    {
        private int _disposed;

        public long Length => inner.Length;

        public int Read(long offset, Span<byte> destination) => inner.Read(offset, destination);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken) =>
            inner.ReadAsync(offset, destination, cancellationToken);

        public ValueTask AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
            ValueTask.FromException(Full(directory));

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
