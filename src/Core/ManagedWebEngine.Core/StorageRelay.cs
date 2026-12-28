namespace ManagedWebEngine.Core;

/// <summary>
/// The storage events of localStorage across processes (#1565, <see cref="EngineServices.StorageRelay"/>): the renderer's
/// composition root creates it with the way out to the engine's other renderers, which share its <see cref="EngineServices.Storage"/>,
/// and hands their changes in with <see cref="Deliver"/>. A change is the origin, the key, the old and the new value (all three
/// null for a clear) and the URL of the document that made it.
/// </summary>
public sealed class StorageRelay(Action<string, string?, string?, string?, string> post)
{
    internal Action<string, string?, string?, string?, string> Post { get; } = post ?? throw new ArgumentNullException(nameof(post));

    internal event Action<string, string?, string?, string?, string>? Received;

    /// <summary>A change of another renderer, for the storage events of this engine's documents of <paramref name="origin"/>.</summary>
    public void Deliver(string origin, string? key, string? oldValue, string? newValue, string url) =>
        Received?.Invoke(origin, key, oldValue, newValue, url);
}
