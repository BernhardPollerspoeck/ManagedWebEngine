using System.Buffers.Binary;
using System.Net.Sockets;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The GPU process's side (#1222): serves the renderers' connections on an endpoint, each with its own objects (by the
/// handles the renderer gave them) and its shared memory, and runs their batches on <paramref name="gpu"/> and
/// <paramref name="webGl"/> (either may be null: no WebGPU adapter, no GL). The backends are called from one thread at a
/// time, as their contracts ask (one lock for all connections).
/// </summary>
public static partial class GpuServer
{
    private static readonly Lock Backends = new();

    /// <summary>Listens on <paramref name="endpoint"/> and serves every connection until <paramref name="cancellationToken"/> is cancelled.</summary>
    public static Task ServeAsync(IGpu? gpu, IWebGlBackend? webGl, string endpoint, Action listening, CancellationToken cancellationToken,
        string? allowedIdentity = null)
    {
        var connections = new List<Task>();
        return IpcTransport.AcceptManyAsync(endpoint, listening, stream =>
        {
            lock (connections)
            {
                connections.RemoveAll(t => t.IsCompleted);
                connections.Add(Task.Run(() => ServeConnectionAsync(gpu, webGl, stream, cancellationToken)));
            }
        }, cancellationToken, allowedIdentity).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>Serves one renderer's connection until it closes; its objects are released then.</summary>
    public static async Task ServeConnectionAsync(IGpu? gpu, IWebGlBackend? webGl, Stream stream, CancellationToken cancellationToken)
    {
        var connection = new Connection(gpu, webGl);
        try
        {
            await using (stream)
            {
                while (await MessageFraming.ReadAsync(stream, cancellationToken).ConfigureAwait(false) is { } message)
                {
                    if (message.Length == 0)
                    {
                        throw new InvalidDataException("A GPU message without kind.");
                    }

                    switch ((GpuMessageKind)message[0])
                    {
                        case GpuMessageKind.Segment:
                            connection.NewSegment(stream, message);
                            break;
                        case GpuMessageKind.Run:
                            byte[] reply;
                            lock (Backends)
                            {
                                reply = connection.Run(message);
                            }

                            await stream.WriteAsync(reply, cancellationToken).ConfigureAwait(false);
                            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                            break;
                        default:
                            throw new InvalidDataException($"Unknown GPU message {message[0]}.");
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException
            or InvalidDataException or EndOfStreamException)
        {
            // The renderer is gone, or it sent nonsense: its connection ends.
        }
        finally
        {
            lock (Backends)
            {
                connection.Dispose();
            }
        }
    }

    private sealed partial class Connection(IGpu? gpu, IWebGlBackend? webGl) : IDisposable
    {
        private readonly Dictionary<int, object> _objects = [];

        // Handles of objects another object owns (a canvas context's current texture): released without disposing them.
        private readonly HashSet<int> _borrowed = [];
        private readonly Lock _eventsLock = new();
        private readonly List<(GpuEventKind Kind, int Handle, string First, string Second)> _events = [];
        private GpuSharedMemory? _shared;

        public void NewSegment(Stream stream, byte[] message)
        {
            _shared?.Dispose();
            _shared = null;
            if (message.Length > 1)
            {
                _shared = new GpuSharedMemory(MappedSegment.Open(System.Text.Encoding.UTF8.GetString(message, 1, message.Length - 1), writable: true));
                return;
            }

            var socket = (stream as NetworkStream)?.Socket ?? throw new InvalidDataException("A shared memory descriptor needs a Unix domain socket.");
            var (descriptor, _) = DescriptorPassing.Receive(socket);
            if (descriptor < 0)
            {
                throw new InvalidDataException("No shared memory descriptor.");
            }

            _shared = new GpuSharedMemory(MappedSegment.FromDescriptor(descriptor, writable: true));
        }

        public byte[] Run(byte[] message)
        {
            var wantResult = message[1] == 1;
            var replyOffset = BinaryPrimitives.ReadInt64LittleEndian(message.AsSpan(2));
            using var reader = new BinaryReader(new MemoryStream(message, 10, message.Length - 10, writable: false), System.Text.Encoding.UTF8);
            using var result = new MemoryStream();
            using var resultWriter = new BinaryWriter(result, System.Text.Encoding.UTF8);
            string? error = null;
            while (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                var op = (GpuOp)reader.ReadUInt16();
                var length = reader.ReadInt32();
                var end = reader.BaseStream.Position + length;
                if (length < 0 || end > reader.BaseStream.Length)
                {
                    throw new InvalidDataException($"A GPU command of {length} bytes in a batch of {reader.BaseStream.Length}.");
                }

                var last = end == reader.BaseStream.Length;
                try
                {
                    // The last command's result goes to the reply; the reply's data goes behind the batch's uploads.
                    _shared?.Start(replyOffset);
                    Execute(op, reader, resultWriter);
                    if (reader.BaseStream.Position != end)
                    {
                        throw new InvalidDataException($"The GPU command {op} read {reader.BaseStream.Position - end + length} of its {length} bytes.");
                    }
                }
                catch (Exception exception) when (exception is not (InvalidDataException or EndOfStreamException))
                {
                    // The batch goes on behind the failed command's arguments (it may have failed before it read them all);
                    // a failed call with a result fails.
                    if (last && wantResult)
                    {
                        error = exception.Message;
                    }
                }

                reader.BaseStream.Position = end;
                if (!last)
                {
                    result.SetLength(0);
                }
            }

            using var reply = new MemoryStream();
            using (var writer = new BinaryWriter(reply, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(0);
                writer.Write((byte)GpuMessageKind.Reply);
                lock (_eventsLock)
                {
                    writer.Write(_events.Count);
                    foreach (var (kind, handle, first, second) in _events)
                    {
                        writer.Write((byte)kind);
                        writer.Write(handle);
                        writer.Write(first);
                        writer.Write(second);
                    }

                    _events.Clear();
                }

                writer.Write(error is not null);
                if (error is not null)
                {
                    writer.Write(error);
                }
                else if (wantResult)
                {
                    resultWriter.Flush();
                    writer.Write(result.GetBuffer(), 0, (int)result.Length);
                }
            }

            var bytes = reply.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 4);
            return bytes;
        }

        private void AddEvent(GpuEventKind kind, int handle, string first, string second)
        {
            lock (_eventsLock)
            {
                _events.Add((kind, handle, first, second));
            }
        }

        private T Get<T>(int id) where T : class =>
            _objects.TryGetValue(id, out var value) && value is T typed ? typed : throw new InvalidOperationException($"Unknown GPU object {id}.");

        private T? GetOrNull<T>(int id) where T : class => id == 0 ? null : Get<T>(id);

        private void Put(int id, object value) => _objects[id] = value;

        private void Execute(GpuOp op, BinaryReader r, BinaryWriter w)
        {
            if (op == GpuOp.Release)
            {
                var id = r.ReadInt32();
                if (_objects.Remove(id, out var value))
                {
                    Forget(value);
                    if (!_borrowed.Remove(id))
                    {
                        (value as IDisposable)?.Dispose();
                    }
                }

                return;
            }

            if (op >= GpuOp.WebGlCreateContext)
            {
                ExecuteWebGl(op, r, w);
            }
            else
            {
                ExecuteWebGpu(op, r, w);
            }
        }

        public void Dispose()
        {
            // Passes and command buffers first, devices and adapters last.
            foreach (var (id, value) in _objects.Reverse())
            {
                if (_borrowed.Contains(id))
                {
                    continue;
                }

                try
                {
                    (value as IDisposable)?.Dispose();
                }
                catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
                {
                }
            }

            _objects.Clear();
            _shared?.Dispose();
        }
    }
}
