using Inu.Core.Storage;

namespace Inu.Testing;

/// <summary>
/// The real disk, except that writing a file fails the way a full disk does (ENOSPC). For the
/// "full history directory" cases, which no test can produce for real without root.
/// </summary>
public sealed class FullDiskFileSystem : IFileSystem
{
    private readonly PhysicalFileSystem _disk = new();

    public void CreateDirectory(string path) => _disk.CreateDirectory(path);

    public bool FileExists(string path) => _disk.FileExists(path);

    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
        Task.FromException(new IOException($"No space left on device : '{path}'", unchecked((int)0x8007001C)));

    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => _disk.ReadAllBytesAsync(path, cancellationToken);

    public void Move(string source, string destination) => _disk.Move(source, destination);

    public void Replace(string source, string destination) => _disk.Replace(source, destination);

    public void DeleteFile(string path) => _disk.DeleteFile(path);
}
