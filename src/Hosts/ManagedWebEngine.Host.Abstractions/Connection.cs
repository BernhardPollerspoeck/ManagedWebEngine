namespace ManagedWebEngine.Host;

/// <summary>The host's end of the message channel to an engine. Both directions are queues; order is kept per direction.</summary>
public interface IEngineConnection : IAsyncDisposable
{
    /// <summary>Returns once the message is queued, never after the engine processed it.</summary>
    ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default);

    /// <summary>The engine's messages; one reader.</summary>
    IAsyncEnumerable<EngineMessage> ReadMessagesAsync(CancellationToken cancellationToken = default);

    IFrameBuffers Frames { get; }
}

public interface IFrameBuffers
{
    /// <summary>Pixels of a delivered frame. Valid until the host sends FrameAck for it.</summary>
    ReadOnlySpan<byte> GetPixels(FrameBufferHandle handle);
}
