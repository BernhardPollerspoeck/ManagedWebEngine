using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// A fake engine for host tests: records what the host sends, and delivers the engine messages and synthetic
/// frames the test scripts.
/// </summary>
public sealed class ScriptedEngineConnection : IEngineConnection, IFrameBuffers
{
    private readonly Channel<EngineMessage> _messages = Channel.CreateUnbounded<EngineMessage>();
    private readonly List<byte[]> _buffers = [];
    private readonly Lock _lock = new();
    private long _nextFrameId = 1;

    /// <summary>Every message the host sent, in order.</summary>
    public List<HostMessage> Sent { get; } = [];

    public IFrameBuffers Frames => this;

    public ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            Sent.Add(message);
        }

        return ValueTask.CompletedTask;
    }

    public async IAsyncEnumerable<EngineMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var message in _messages.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return message;
        }
    }

    /// <summary>Delivers an engine message to the host.</summary>
    public void Deliver(EngineMessage message) => _messages.Writer.TryWrite(message);

    /// <summary>Delivers a frame of BGRA8 premultiplied pixels (rows of width * 4 bytes) and returns its FrameReady.</summary>
    public FrameReady DeliverFrame(PageId page, int width, int height, byte[] pixels, float deviceScale = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, width * height * 4);
        FrameReady frame;
        lock (_lock)
        {
            _buffers.Add(pixels);
            var handle = new FrameBufferHandle(_buffers.Count - 1, width * 4, (long)width * height * 4);
            frame = new FrameReady(page, _nextFrameId++, width, height, deviceScale, handle);
        }

        Deliver(frame);
        return frame;
    }

    /// <summary>Ends the message stream.</summary>
    public void Complete() => _messages.Writer.TryComplete();

    public ReadOnlySpan<byte> GetPixels(FrameBufferHandle handle)
    {
        lock (_lock)
        {
            return _buffers[handle.BufferIndex].AsSpan(0, checked((int)handle.ByteLength));
        }
    }

    public ValueTask DisposeAsync()
    {
        Complete();
        return ValueTask.CompletedTask;
    }
}
