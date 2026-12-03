using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Media.MediaFoundation;

/// <summary>
/// The engine's byte source as the IMFByteStream the media engine reads from (readable and seekable, never writable): every
/// read goes to <see cref="IMediaByteSource.ReadAsync"/>, so Media Foundation never fetches on its own. BeginRead reads on the
/// thread pool and completes through MFInvokeCallback. Called from Media Foundation's threads.
/// </summary>
[GeneratedComClass]
[SupportedOSPlatform("windows")]
internal sealed partial class MediaByteStream(IMediaByteSource source, CancellationToken cancellationToken) : IMFByteStream
{
    private const uint IsReadable = 0x1;
    private const uint IsSeekable = 0x4; // MFBYTESTREAM_IS_SEEKABLE (0x2 is IS_WRITABLE)
    private const ulong UnknownLength = ulong.MaxValue;

    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<nint, (uint Read, int Status)> _completed = new();
    private long _position;

    public uint GetCapabilities() => IsReadable | IsSeekable;

    public ulong GetLength()
    {
        // The length is known after the first read; Media Foundation's parsers ask for it before they read.
        if (source.Length is null)
        {
            Span<byte> probe = stackalloc byte[1];
            ReadAt(0, probe);
        }

        return source.Length is { } length ? (ulong)length : UnknownLength;
    }

    public void SetLength(ulong length) => throw new NotImplementedException();

    public ulong GetCurrentPosition()
    {
        lock (_lock)
        {
            return (ulong)_position;
        }
    }

    public void SetCurrentPosition(ulong position)
    {
        lock (_lock)
        {
            _position = (long)position;
        }
    }

    public int IsEndOfStream()
    {
        lock (_lock)
        {
            return source.Length is { } length && _position >= length ? 1 : 0;
        }
    }

    public unsafe uint Read(byte* buffer, uint count)
    {
        long position;
        lock (_lock)
        {
            position = _position;
        }

        var read = ReadAt(position, new Span<byte>(buffer, (int)count));
        lock (_lock)
        {
            _position = position + read;
        }

        return (uint)read;
    }

    public unsafe void BeginRead(byte* buffer, uint count, nint callback, nint state)
    {
        long position;
        lock (_lock)
        {
            position = _position;
        }

        MF.Check(MF.MFCreateAsyncResult(0, callback, state, out var result), "MFCreateAsyncResult");
        CompleteRead(result, position, (nint)buffer, (int)count);
    }

    private void CompleteRead(nint result, long position, nint target, int count) =>
        _ = Task.Run(async () =>
        {
            var rented = ArrayPool<byte>.Shared.Rent(count);
            var read = 0;
            var status = 0;
            try
            {
                read = await ReadAtAsync(position, rented.AsMemory(0, count));
                CopyToNative(rented.AsSpan(0, read), target);
                lock (_lock)
                {
                    _position = position + read;
                }
            }
            catch (Exception exception)
            {
                status = exception.HResult < 0 ? exception.HResult : MF.EFail;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }

            _completed[result] = ((uint)read, status);
            MF.SetAsyncStatus(result, status);
            MF.MFInvokeCallback(result);
            Marshal.Release(result);
        });

    private static unsafe void CopyToNative(ReadOnlySpan<byte> bytes, nint target) => bytes.CopyTo(new Span<byte>((void*)target, bytes.Length));

    public uint EndRead(nint result)
    {
        if (!_completed.TryRemove(result, out var completed))
        {
            throw new InvalidOperationException("EndRead without a completed BeginRead.");
        }

        if (completed.Status < 0)
        {
            throw Marshal.GetExceptionForHR(completed.Status)!;
        }

        return completed.Read;
    }

    public unsafe uint Write(byte* buffer, uint count) => throw new NotImplementedException();

    public unsafe void BeginWrite(byte* buffer, uint count, nint callback, nint state) => throw new NotImplementedException();

    public uint EndWrite(nint result) => throw new NotImplementedException();

    public ulong Seek(int origin, long offset, uint flags)
    {
        lock (_lock)
        {
            // msoBegin = 0, msoCurrent = 1.
            _position = origin == 0 ? offset : _position + offset;
            return (ulong)_position;
        }
    }

    public void Flush()
    {
    }

    public void Close()
    {
    }

    private int ReadAt(long position, Span<byte> buffer)
    {
        var rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            var read = ReadAtAsync(position, rented.AsMemory(0, buffer.Length)).GetAwaiter().GetResult();
            rented.AsSpan(0, read).CopyTo(buffer);
            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Fills <paramref name="buffer"/> from <paramref name="position"/> as far as the resource goes.</summary>
    private async Task<int> ReadAtAsync(long position, Memory<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await source.ReadAsync(position + total, buffer[total..], cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
