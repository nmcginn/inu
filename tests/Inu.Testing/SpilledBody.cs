using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.Testing;

/// <summary>A response body in a temporary file, as the engine makes one for a body over the spill threshold (decision 69).</summary>
public static class SpilledBody
{
    public static async Task<MessageBody> OfAsync(ReadOnlyMemory<byte> bytes, string directory, IFileSystem? files = null)
    {
        var file = (files ?? new PhysicalFileSystem()).CreateTemporaryFile(directory);
        for (var offset = 0; offset < bytes.Length; offset += 1024 * 1024)
        {
            await file.AppendAsync(bytes.Slice(offset, Math.Min(1024 * 1024, bytes.Length - offset)), CancellationToken.None);
        }

        return MessageBody.FromFile(file);
    }
}
