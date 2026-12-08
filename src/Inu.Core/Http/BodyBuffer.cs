using System.Buffers;
using Inu.Core.Bodies;
using Inu.Core.Storage;

namespace Inu.Core.Http;

/// <summary>A body grew past the most INU takes for one body. Internal: the reader and the decoder say so in their own words.</summary>
internal sealed class BodyLimitException : Exception;

/// <summary>A body over the spill threshold couldn't be written to its temporary file. Internal: the engine turns it into a value.</summary>
internal sealed class SpillFailedException(string message) : Exception(message);

/// <summary>
/// Collects a body as it arrives: in memory up to the spill threshold, then in a temporary file
/// (PLAN §4.5, decision 69), so no more than the threshold is ever held in memory. Disposing it
/// before <see cref="Complete"/> throws the bytes away, file included.
/// </summary>
/// <remarks>
/// Memory is held in pooled 64 KB segments rather than one growing array: nothing goes on the large
/// object heap, and nothing is left for the collector when the body moves to its file. A body that
/// stays in memory is copied once into an array of its exact size.
/// </remarks>
internal sealed class BodyBuffer : IDisposable
{
    /// <summary>Under the 85 KB at which .NET puts an array on the large object heap.</summary>
    private const int SegmentBytes = 64 * 1024;

    private readonly SpillSettings? _spill;
    private readonly long _maxBytes;
    private readonly List<byte[]> _segments = [];
    private int _count;
    private ITemporaryFile? _file;
    private bool _completed;

    /// <param name="spill">Where a large body goes; <c>null</c> keeps every body in memory.</param>
    /// <param name="maxBytes">The most this body may grow to; past it, writing throws <see cref="BodyLimitException"/>.</param>
    /// <param name="expectedBytes">The size the response announced, when it did: a body known to be
    /// over the threshold goes straight to a file.</param>
    public BodyBuffer(SpillSettings? spill, long maxBytes, long? expectedBytes = null)
    {
        _spill = spill;
        _maxBytes = maxBytes;
        ToFileFirst = spill is not null && expectedBytes > spill.ThresholdBytes;
    }

    public long Length => _file?.Length ?? _count;

    private bool ToFileFirst { get; }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        if (Length + bytes.Length > _maxBytes)
        {
            throw new BodyLimitException();
        }

        if (_file is null && (ToFileFirst || (_spill is not null && _count + bytes.Length > _spill.ThresholdBytes)))
        {
            await SpillAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_file is not null)
        {
            await AppendAsync(bytes, cancellationToken).ConfigureAwait(false);
            return;
        }

        while (!bytes.IsEmpty)
        {
            var used = _count % SegmentBytes;
            if (used == 0)
            {
                _segments.Add(ArrayPool<byte>.Shared.Rent(SegmentBytes));
            }

            var take = Math.Min(bytes.Length, SegmentBytes - used);
            bytes[..take].CopyTo(_segments[^1].AsMemory(used));
            _count += take;
            bytes = bytes[take..];
        }
    }

    /// <summary>The body, which the caller now owns.</summary>
    public MessageBody Complete()
    {
        _completed = true;
        if (_file is not null)
        {
            return MessageBody.FromFile(_file);
        }

        var bytes = new byte[_count];
        for (var i = 0; i < _segments.Count; i++)
        {
            var offset = i * SegmentBytes;
            _segments[i].AsSpan(0, Math.Min(SegmentBytes, _count - offset)).CopyTo(bytes.AsSpan(offset));
        }

        ReturnSegments();
        return MessageBody.FromBytes(bytes);
    }

    public void Dispose()
    {
        ReturnSegments();
        if (!_completed)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    private void ReturnSegments()
    {
        foreach (var segment in _segments)
        {
            ArrayPool<byte>.Shared.Return(segment);
        }

        _segments.Clear();
        _count = 0;
    }

    private async ValueTask SpillAsync(CancellationToken cancellationToken)
    {
        try
        {
            _file = _spill!.FileSystem.CreateTemporaryFile(_spill.Directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Failed(e);
        }

        for (var i = 0; i < _segments.Count; i++)
        {
            var offset = i * SegmentBytes;
            await AppendAsync(_segments[i].AsMemory(0, Math.Min(SegmentBytes, _count - offset)), cancellationToken).ConfigureAwait(false);
        }

        // The memory goes back to the pool as soon as the file has it, so at most the threshold is ever held.
        ReturnSegments();
    }
    private async ValueTask AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        try
        {
            await _file!.AppendAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Failed(e);
        }
    }

    private SpillFailedException Failed(Exception e) => new(
        $"Couldn't keep the response body: bodies over {ByteSize.Format(_spill!.ThresholdBytes)} go to a temporary file in '{_spill.Directory}', "
        + $"and writing it failed ({e.Message.TrimEnd('.')}). Free some space there, or point TMPDIR (TEMP on Windows) at a folder you can write to.");
}
