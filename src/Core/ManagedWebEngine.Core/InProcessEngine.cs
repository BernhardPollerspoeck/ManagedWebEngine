using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>Starts an engine in this process.</summary>
public static class InProcessEngine
{
    /// <summary>Starts an engine in this process and returns the host's end of the message channel.</summary>
    public static IEngineConnection Start(EngineServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var connection = new InProcessConnection();
        var engine = new Engine(services, connection);
        connection.Attach(engine);
        return connection;
    }
}

/// <summary>Two channels; messages are passed as objects without serializing (they are plain data).</summary>
internal sealed class InProcessConnection : IEngineConnection
{
    private readonly Channel<EngineMessage> _toHost =
        Channel.CreateUnbounded<EngineMessage>(new UnboundedChannelOptions { SingleReader = true });
    private Engine? _engine;

    public FrameBufferPool FrameBuffers { get; } = new();

    public IFrameBuffers Frames => FrameBuffers;

    public void Attach(Engine engine) => _engine = engine;

    /// <summary>The engine behind the connection; for tests.</summary>
    internal Engine? Engine => _engine;

    public ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        var engine = _engine ?? throw new ObjectDisposedException(nameof(InProcessConnection));
        engine.Enqueue(message);
        return ValueTask.CompletedTask;
    }

    public async IAsyncEnumerable<EngineMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var message in _toHost.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return message;
        }
    }

    public void Publish(EngineMessage message) => _toHost.Writer.TryWrite(message);

    public async ValueTask DisposeAsync()
    {
        var engine = Interlocked.Exchange(ref _engine, null);
        if (engine is not null)
        {
            await engine.DisposeAsync().ConfigureAwait(false);
        }

        _toHost.Writer.TryComplete();
    }
}

/// <summary>The pixel buffers of the frames, addressed by <see cref="FrameBufferHandle.BufferIndex"/>.</summary>
internal sealed class FrameBufferPool : IFrameBuffers
{
    private readonly Lock _lock = new();
    private readonly List<byte[]?> _buffers = [];

    public FrameBufferHandle Allocate(int stride, int height)
    {
        lock (_lock)
        {
            var buffer = new byte[stride * height];
            var index = _buffers.IndexOf(null);
            if (index < 0)
            {
                index = _buffers.Count;
                _buffers.Add(buffer);
            }
            else
            {
                _buffers[index] = buffer;
            }

            return new FrameBufferHandle(index, stride, buffer.LongLength);
        }
    }

    public byte[] GetBuffer(FrameBufferHandle handle)
    {
        lock (_lock)
        {
            return _buffers[handle.BufferIndex] ?? throw new InvalidOperationException("The frame buffer was released.");
        }
    }

    public void Release(FrameBufferHandle handle)
    {
        lock (_lock)
        {
            _buffers[handle.BufferIndex] = null;
        }
    }

    public ReadOnlySpan<byte> GetPixels(FrameBufferHandle handle) => GetBuffer(handle).AsSpan(0, checked((int)handle.ByteLength));
}
