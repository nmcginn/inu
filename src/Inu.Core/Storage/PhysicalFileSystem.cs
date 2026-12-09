using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Inu.Core.Storage;

/// <summary>The real disk. The one type in Core allowed to use <c>System.IO</c>'s file and directory APIs (decision 50).</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    /// <summary>What a temporary file's name ends with, so a sweep deletes only INU's own files.</summary>
    public const string TemporaryFileSuffix = ".inu-body";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public bool FileExists(string path) => File.Exists(path);

    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
        File.WriteAllBytesAsync(path, bytes, cancellationToken);

    public Stream CreateFile(string path) =>
        new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.Asynchronous);

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) =>
        File.ReadAllBytesAsync(path, cancellationToken);

    public IReadableFile OpenRead(string path)
    {
        // FileShare.Delete: on Windows, history pruning in another process can still delete the
        // file while it is open here; this handle keeps reading it until it is closed.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 0);
        return new OpenFile(stream);
    }

    public ITemporaryFile CreateTemporaryFile(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            // A body may hold anything the server sent, tokens included: only this user may list it.
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var path = Path.Join(directory, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) + TemporaryFileSuffix);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 0,
        };
        if (OperatingSystem.IsWindows())
        {
            // Windows deletes it when the last handle closes, which a crash or a kill does too.
            options.Options = FileOptions.DeleteOnClose;
        }
        else
        {
            options.UnixCreateMode = OwnerOnly;
        }

        var stream = new FileStream(path, options);
        if (!OperatingSystem.IsWindows())
        {
            // Unlinked at once: the open handle keeps the data until it closes, and no crash can
            // leave the file behind. Another process can never open it by name.
            try
            {
                File.Delete(path);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        return new OpenFile(stream);
    }

    public IReadOnlyList<string> ListFiles(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory) : [];

    // On Windows the size and time come with the listing itself; elsewhere each is one stat.
    public IReadOnlyList<FileStamp> ListFileStamps(string directory) =>
        Directory.Exists(directory)
            ? [.. new DirectoryInfo(directory).EnumerateFiles().Select(f => new FileStamp(f.FullName, f.Length, f.LastWriteTimeUtc))]
            : [];

    // LinkTarget is set for symbolic links and junctions only. Other reparse points, such as a
    // OneDrive folder whose files are online-only, are ordinary folders to the user, and to Bruno.
    public IReadOnlyList<string> ListDirectories(string directory) =>
        Directory.Exists(directory)
            ? [.. new DirectoryInfo(directory).EnumerateDirectories().Where(d => d.LinkTarget is null).Select(d => d.FullName)]
            : [];

    public void Move(string source, string destination) => File.Move(source, destination, overwrite: false);

    public void Replace(string source, string destination) => File.Move(source, destination, overwrite: true);

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteEmptyDirectory(string path) => Directory.Delete(path, recursive: false);

    /// <summary>Positional reads and writes on the stream's handle, which are safe from several threads at once.</summary>
    private sealed class OpenFile(FileStream stream) : ITemporaryFile
    {
        private readonly SafeFileHandle _handle = stream.SafeFileHandle;
        private long _length = stream.Length;

        public long Length => Volatile.Read(ref _length);

        public int Read(long offset, Span<byte> destination)
        {
            var total = 0;
            while (total < destination.Length)
            {
                var read = RandomAccess.Read(_handle, destination[total..], offset + total);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return total;
        }

        public async ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
        {
            var total = 0;
            while (total < destination.Length)
            {
                var read = await RandomAccess.ReadAsync(_handle, destination[total..], offset + total, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return total;
        }

        public async ValueTask AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            await RandomAccess.WriteAsync(_handle, bytes, _length, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _length, _length + bytes.Length);
        }

        public void Dispose() => stream.Dispose();
    }
}
