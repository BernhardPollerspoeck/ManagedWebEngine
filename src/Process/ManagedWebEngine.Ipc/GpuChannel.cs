using System.Buffers.Binary;
using System.Net.Sockets;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's connection to the GPU process (#1222): commands are collected in a batch and sent as one message when a
/// call needs a result (a round trip: mapAsync, readPixels, getError, a frame), when an upload needs the shared memory again,
/// or when the batch grows large; every batch is answered, so the shared memory is free again after it. Once the connection
/// broke (the GPU process ended) every command is dropped and every round trip answers null: the proxies are lost then, and
/// <see cref="Broken"/> tells them on the thread that created the channel (the engine thread). Engine thread only.
/// </summary>
internal sealed class GpuChannel : IDisposable
{
    /// <summary>A batch is sent once it holds this many bytes.</summary>
    private const int MaxBatch = 1024 * 1024;

    private const long InitialSegment = 4 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly string _segmentDirectory;
    private readonly SynchronizationContext? _context;
    private readonly MemoryStream _batch = new();
    private readonly BinaryWriter _writer;
    private readonly BinaryWriter _discard = new(Stream.Null);
    private readonly Task _reading;
    private readonly Lock _lock = new();
    private TaskCompletionSource<byte[]?>? _pending;

    // Where the open command of the batch starts (its op), or -1: its length is filled in when the next one starts or the batch goes.
    private long _commandStart = -1;
    private GpuSharedMemory? _shared;
    private int _segments;
    private int _nextId;
    private int _broken;

    public GpuChannel(Stream stream, string segmentDirectory)
    {
        _stream = stream;
        _segmentDirectory = segmentDirectory;
        _context = SynchronizationContext.Current;
        _writer = new BinaryWriter(_batch, System.Text.Encoding.UTF8, leaveOpen: true);
        try
        {
            NewSegment(InitialSegment);
        }
        catch (Exception exception) when (exception is IOException or SocketException or UnauthorizedAccessException)
        {
            // Without shared memory everything travels inline.
            _shared = null;
        }

        _reading = Task.Run(ReadAsync);
    }

    /// <summary>Raised once, on the creating thread's synchronization context, when the connection broke.</summary>
    public event Action? Broken;

    public bool IsBroken => Volatile.Read(ref _broken) != 0;

    /// <summary>A new handle for an object the renderer names in its commands.</summary>
    public int NewId() => ++_nextId;

    /// <summary>
    /// Starts a command and returns the writer for its arguments. <paramref name="upload"/> is the size of the data it will
    /// write with <see cref="GpuWire.WriteData"/>: room for it in shared memory is made first.
    /// </summary>
    public BinaryWriter Command(GpuOp op, int upload = 0)
    {
        if (IsBroken)
        {
            return _discard;
        }

        if (upload >= GpuWire.SharedThreshold && _shared is not null && _shared.Next + upload > _shared.Segment.Capacity)
        {
            Flush();
            if (upload > _shared.Segment.Capacity && !IsBroken)
            {
                TryGrow(upload);
            }
        }
        else if (_batch.Length > MaxBatch)
        {
            Flush();
        }

        if (IsBroken)
        {
            return _discard;
        }

        EndCommand();
        _commandStart = _batch.Length;
        _writer.Write((ushort)op);
        // The arguments' length, filled in by EndCommand: the GPU process skips a failed command's arguments whole.
        _writer.Write(0);
        return _writer;
    }

    /// <summary>The shared memory for <see cref="GpuWire.WriteData"/> of the current batch.</summary>
    public GpuSharedMemory? Shared => _shared;

    /// <summary>Sends the batch (if any) and waits until the GPU process ran it.</summary>
    public void Flush()
    {
        if (_batch.Length > 0)
        {
            Run(wantResult: false);
        }
    }

    /// <summary>Sends the batch, whose last command has a result, and returns a reader of that result; null when the connection broke.</summary>
    /// <exception cref="InvalidOperationException">The call failed in the GPU process.</exception>
    public BinaryReader? Call() => IsBroken ? null : Run(wantResult: true);

    public void Dispose()
    {
        MarkBroken(raise: false);
        _stream.Dispose();
        try
        {
            _reading.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }

        _shared?.Dispose();
        _writer.Dispose();
        _discard.Dispose();
    }

    private void EndCommand()
    {
        if (_commandStart >= 0)
        {
            var arguments = _commandStart + CommandHeader;
            BinaryPrimitives.WriteInt32LittleEndian(_batch.GetBuffer().AsSpan((int)_commandStart + 2), (int)(_batch.Length - arguments));
            _commandStart = -1;
        }
    }

    // A command's op (2 bytes) and its arguments' length (4 bytes).
    private const int CommandHeader = 6;

    private BinaryReader? Run(bool wantResult)
    {
        EndCommand();
        var replyOffset = _shared?.Next ?? 0;
        var body = new byte[4 + 1 + 1 + 8 + _batch.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body, body.Length - 4);
        body[4] = (byte)GpuMessageKind.Run;
        body[5] = wantResult ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(6), replyOffset);
        _batch.GetBuffer().AsSpan(0, (int)_batch.Length).CopyTo(body.AsSpan(14));
        _batch.SetLength(0);

        byte[]? reply;
        var pending = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            lock (_lock)
            {
                if (IsBroken)
                {
                    return null;
                }

                _pending = pending;
            }

            _stream.Write(body);
            _stream.Flush();
            reply = pending.Task.GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            reply = null;
        }

        if (reply is null)
        {
            MarkBroken(raise: true);
            return null;
        }

        var reader = new BinaryReader(new MemoryStream(reply, 1, reply.Length - 1, writable: false), System.Text.Encoding.UTF8);
        for (var count = reader.ReadInt32(); count > 0; count--)
        {
            var kind = (GpuEventKind)reader.ReadByte();
            var handle = reader.ReadInt32();
            var first = reader.ReadString();
            var second = reader.ReadString();
            Event?.Invoke(kind, handle, first, second);
        }

        var failed = reader.ReadBoolean();
        if (failed)
        {
            var message = reader.ReadString();
            _shared?.Start();
            throw new InvalidOperationException(message);
        }

        // The reply's shared data stays readable until the next batch starts filling the segment.
        _shared?.Start();
        return reader;
    }

    /// <summary>The events of a reply (uncaptured errors, lost devices, WebGL warnings), raised on the engine thread.</summary>
    public event Action<GpuEventKind, int, string, string>? Event;

    private void TryGrow(int upload)
    {
        try
        {
            _shared?.Dispose();
            _shared = null;
            NewSegment(SharedFrames.CapacityFor(upload));
        }
        catch (Exception exception) when (exception is IOException or SocketException or UnauthorizedAccessException)
        {
            // This upload travels inline.
        }
    }

    // A new segment: a memfd passed over the socket on Linux (also for a sandboxed renderer, which creates no files), a file in
    // the renderer's session folder on Windows.
    private void NewSegment(long capacity)
    {
        if (_stream is NetworkStream { Socket.AddressFamily: AddressFamily.Unix } network && OperatingSystem.IsLinux())
        {
            var descriptor = DescriptorPassing.CreateSharedMemory(capacity);
            try
            {
                _stream.Write(Header(GpuMessageKind.Segment, []));
                _stream.Flush();
                DescriptorPassing.Send(network.Socket, descriptor);
            }
            catch
            {
                DescriptorPassing.Close(descriptor);
                throw;
            }

            _shared = new GpuSharedMemory(MappedSegment.FromDescriptor(descriptor, writable: true));
            return;
        }

        var path = Path.Combine(_segmentDirectory, $"gpu-{Environment.ProcessId}-{GetHashCode():x}-{++_segments}");
        var segment = MappedSegment.Create(path, capacity);
        try
        {
            _stream.Write(Header(GpuMessageKind.Segment, System.Text.Encoding.UTF8.GetBytes(path)));
            _stream.Flush();
        }
        catch
        {
            segment.Dispose();
            throw;
        }

        _shared = new GpuSharedMemory(segment);
    }

    private static byte[] Header(GpuMessageKind kind, byte[] payload)
    {
        var bytes = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 4);
        bytes[4] = (byte)kind;
        payload.CopyTo(bytes, 5);
        return bytes;
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await MessageFraming.ReadAsync(_stream, CancellationToken.None).ConfigureAwait(false) is { } message)
            {
                if (message.Length > 0 && message[0] == (byte)GpuMessageKind.Reply)
                {
                    TaskCompletionSource<byte[]?>? pending;
                    lock (_lock)
                    {
                        pending = _pending;
                        _pending = null;
                    }

                    pending?.TrySetResult(message);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or InvalidDataException)
        {
            // The GPU process ended.
        }

        MarkBroken(raise: true);
    }

    private void MarkBroken(bool raise)
    {
        if (Interlocked.Exchange(ref _broken, 1) != 0)
        {
            return;
        }

        TaskCompletionSource<byte[]?>? pending;
        lock (_lock)
        {
            pending = _pending;
            _pending = null;
        }

        pending?.TrySetResult(null);
        if (!raise || Broken is not { } broken)
        {
            return;
        }

        // Always later on the engine thread, never inside the call that noticed it.
        if (_context is not null)
        {
            _context.Post(_ => broken(), null);
        }
        else
        {
            broken();
        }
    }
}
