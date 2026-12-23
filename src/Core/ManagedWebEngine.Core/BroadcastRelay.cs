namespace ManagedWebEngine.Core;

/// <summary>
/// The engine's BroadcastChannels across processes (#1487, <see cref="EngineServices.BroadcastRelay"/>): the renderer's
/// composition root creates it with the way out to the engine's other renderers, and hands their messages in with
/// <see cref="Deliver"/>. A message is the origin that keys storage, the channel's name and the structured clone as bytes.
/// </summary>
public sealed class BroadcastRelay(Action<string, string, byte[]> post)
{
    internal Action<string, string, byte[]> Post { get; } = post ?? throw new ArgumentNullException(nameof(post));

    internal event Action<string, string, byte[]>? Received;

    /// <summary>A message of another renderer, for this engine's channels of <paramref name="origin"/> named <paramref name="name"/>.</summary>
    public void Deliver(string origin, string name, byte[] data) => Received?.Invoke(origin, name, data);
}
