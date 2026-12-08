using System.Buffers;
using System.Runtime.InteropServices;
using Inu.Core.Storage;

namespace Inu.Core.Http;

/// <summary>
/// A response body: bytes in memory, or a file on disk for a body over the spill threshold
/// (PLAN §4.5's buffering, decision 69), read a part at a time so a 200 MB body never sits in memory
/// whole. Whoever made it owns it: disposing closes the file, which takes it off the disk.
/// </summary>
/// <remarks>
/// Reads are safe from several threads at once, so the response pane can present a body while
/// history copies it. Reading after <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/>.
/// </remarks>
public sealed class MessageBody : IDisposable
{
    /// <summary>How much a copy or a scan reads at a time from a file.</summary>
    internal const int ChunkBytes = 256 * 1024;

    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly IReadableFile? _file;
    private int _disposed;

    private MessageBody(ReadOnlyMemory<byte> bytes, IReadableFile? file, long length)
    {
        _bytes = bytes;
        _file = file;
        Length = length;
    }

    public static MessageBody Empty { get; } = new(ReadOnlyMemory<byte>.Empty, null, 0);

    /// <summary>A body held in memory. Disposing it does nothing.</summary>
    public static MessageBody FromBytes(ReadOnlyMemory<byte> bytes) => bytes.IsEmpty ? Empty : new(bytes, null, bytes.Length);

    /// <summary>A body read from <paramref name="file"/>, which it now owns, of the file's whole length.</summary>
    public static MessageBody FromFile(IReadableFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new(ReadOnlyMemory<byte>.Empty, file, file.Length);
    }

    public long Length { get; }

    public bool IsEmpty => Length == 0;

    /// <summary>True when the body is on disk rather than in memory.</summary>
    public bool IsInFile => _file is not null;

    /// <summary>The bytes, when the body is in memory; a body in a file is read a part at a time instead.</summary>
    public bool TryGetMemory(out ReadOnlyMemory<byte> bytes)
    {
        bytes = _bytes;
        return _file is null;
    }

    /// <summary>Reads from <paramref name="offset"/> into <paramref name="destination"/>; returns fewer bytes only at the end.</summary>
    public int Read(long offset, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (offset >= Length)
        {
            return 0;
        }

        var count = (int)Math.Min(destination.Length, Length - offset);
        if (_file is null)
        {
            _bytes.Span.Slice((int)offset, count).CopyTo(destination);
            return count;
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _file.Read(offset, destination[..count]);
    }

    /// <summary>
    /// The first <paramref name="maxBytes"/> bytes (all of them, if fewer). In memory this is a slice,
    /// not a copy; from a file it is read into a new array.
    /// </summary>
    public ReadOnlyMemory<byte> ReadPrefix(int maxBytes) => ReadRange(0, maxBytes);

    /// <summary>Up to <paramref name="maxBytes"/> bytes from <paramref name="offset"/>, as <see cref="ReadPrefix"/> reads them.</summary>
    public ReadOnlyMemory<byte> ReadRange(long offset, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        var start = Math.Min(offset, Length);
        var count = (int)Math.Min(maxBytes, Length - start);
        if (_file is null)
        {
            return _bytes.Slice((int)start, count);
        }

        var bytes = new byte[count];
        var read = Read(start, bytes);
        return bytes.AsMemory(0, read);
    }

    /// <summary>
    /// Every byte. For a body known to be small, or a caller that needs it whole anyway (re-sending a
    /// request body from history); a large body should be read a part at a time.
    /// </summary>
    public ReadOnlyMemory<byte> ReadAll() =>
        _file is null ? _bytes : ReadRange(0, (int)Math.Min(Length, Array.MaxLength));

    /// <summary>A copy of every byte, as <see cref="ReadAll"/>.</summary>
    public byte[] ToArray() => ReadAll().ToArray();

    /// <summary>A read-only, seekable stream over the body. Each stream keeps its own position.</summary>
    public Stream OpenRead()
    {
        if (_file is null)
        {
            return MemoryMarshal.TryGetArray(_bytes, out var segment)
                ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
                : new MemoryStream(_bytes.ToArray(), writable: false);
        }

        return new BodyStream(this);
    }

    /// <summary>Writes the first <paramref name="count"/> bytes (all of them by default) to <paramref name="destination"/>, a part at a time.</summary>
    public async Task CopyToAsync(Stream destination, CancellationToken cancellationToken, long count = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(destination);
        count = Math.Min(count, Length);
        if (_file is null)
        {
            await destination.WriteAsync(_bytes[..(int)count], cancellationToken).ConfigureAwait(false);
            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            for (long offset = 0; offset < count;)
            {
                var read = await ReadAsync(offset, buffer.AsMemory(0, (int)Math.Min(ChunkBytes, count - offset)), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The body's temporary file ended early.");
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>The synchronous form of <see cref="CopyToAsync"/>, for a caller already off the UI thread.</summary>
    public void CopyTo(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_file is null)
        {
            destination.Write(_bytes.Span);
            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            for (long offset = 0; offset < Length;)
            {
                var read = Read(offset, buffer.AsSpan(0, (int)Math.Min(ChunkBytes, Length - offset)));
                if (read == 0)
                {
                    throw new IOException("The body's temporary file ended early.");
                }

                destination.Write(buffer, 0, read);
                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Calls <paramref name="chunk"/> with the body in order, a part at a time (the whole of it at once
    /// when it is in memory). Stops early when <paramref name="chunk"/> returns false.
    /// </summary>
    public void Scan(long offset, ChunkReader chunk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (_file is null)
        {
            if (offset < Length)
            {
                chunk(_bytes.Span[(int)offset..]);
            }

            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            while (offset < Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = Read(offset, buffer.AsSpan(0, ChunkBytes));
                if (read == 0 || !chunk(buffer.AsSpan(0, read)))
                {
                    return;
                }

                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return await _file!.ReadAsync(offset, destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes the file, which removes a temporary one from the disk. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _file?.Dispose();
        }
    }

    /// <summary>A read-only stream over a body in a file, with its own position.</summary>
    private sealed class BodyStream(MessageBody body) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => body.Length;

        public override long Position
        {
            get => _position;
            set => _position = Math.Clamp(value, 0, body.Length);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = body.Read(_position, buffer);
            _position += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= body.Length)
            {
                return 0;
            }

            var read = await body.ReadAsync(_position, buffer[..(int)Math.Min(buffer.Length, body.Length - _position)], cancellationToken).ConfigureAwait(false);
            _position += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => body.Length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Takes one part of a body in order; returns false to stop.</summary>
public delegate bool ChunkReader(ReadOnlySpan<byte> chunk);
