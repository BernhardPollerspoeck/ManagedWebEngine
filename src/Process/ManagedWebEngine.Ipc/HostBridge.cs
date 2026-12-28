using System.Collections.Concurrent;
using ManagedWebEngine.UrlCheck;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's end of what the engine in the host's process gets from the host directly (#1487): the host's URL check,
/// asked over the connection (<see cref="IUrlCheck"/>), the BroadcastChannel messages and the localStorage changes (#1565) of
/// the engine's other renderers, and the pages' phase timings for the host.
/// The renderer's composition root passes it to its engine and to <see cref="IpcEngineServer.ServeAsync"/>, which connects
/// it to the host.
/// </summary>
public sealed class HostBridge : IUrlCheck
{
    private readonly ConcurrentDictionary<long, TaskCompletionSource<UrlVerdict>> _checks = [];
    private long _nextCheck;
    private Func<Host.EngineMessage, CancellationToken, Task>? _write;
    private readonly ConcurrentDictionary<Host.PageId, Host.NavigationTimingsReported> _timings = [];

    /// <summary>
    /// A BroadcastChannel message of another renderer: the origin that keys storage, the channel's name and the encoded
    /// structured clone. Raised on the connection's reading thread.
    /// </summary>
    public event Action<string, string, byte[]>? BroadcastReceived;

    /// <summary>
    /// A change of localStorage in another renderer (#1565): the origin, the key, the old and the new value (all three null for
    /// a clear) and the URL of the document that made it. Raised on the connection's reading thread.
    /// </summary>
    public event Action<string, string?, string?, string?, string>? StorageChanged;

    /// <summary>Asks the host's URL check; Unknown when the connection is not (or no longer) there.</summary>
    public async ValueTask<UrlVerdict> CheckAsync(string url, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        if (Volatile.Read(ref _write) is not { } write)
        {
            return UrlVerdict.Unknown;
        }

        var id = Interlocked.Increment(ref _nextCheck);
        var answer = new TaskCompletionSource<UrlVerdict>(TaskCreationOptions.RunContinuationsAsynchronously);
        _checks[id] = answer;
        try
        {
            await write(new UrlCheckRequest(id, url), cancellationToken).ConfigureAwait(false);
            return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _checks.TryRemove(id, out _);
        }
    }

    /// <summary>Passes a BroadcastChannel message to the channels of the same origin and name in the engine's other renderers.</summary>
    public void PostBroadcast(string origin, string name, byte[] data)
    {
        if (Volatile.Read(ref _write) is { } write)
        {
            _ = write(new BroadcastPosted(origin, name, data), CancellationToken.None);
        }
    }

    /// <summary>
    /// Passes a change of localStorage to the documents of the same origin in the engine's other renderers, for their storage
    /// events. The writes keep the order of the calls (they queue on the connection's write lock in call order).
    /// </summary>
    public void PostStorageChange(string origin, string? key, string? oldValue, string? newValue, string url)
    {
        if (Volatile.Read(ref _write) is { } write)
        {
            _ = write(new StorageChangePosted(origin, key, oldValue, newValue, url), CancellationToken.None);
        }
    }

    /// <summary>
    /// The page's latest phase timings (the engine's timings callback, on the engine thread before the frame goes out): they go
    /// to the host right before the page's next frame.
    /// </summary>
    public void ReportTimings(Host.NavigationTimingsReported timings)
    {
        ArgumentNullException.ThrowIfNull(timings);
        _timings[timings.Page] = timings;
    }

    internal Host.NavigationTimingsReported? TakeTimings(Host.PageId page) => _timings.TryRemove(page, out var timings) ? timings : null;

    internal void Connect(Func<Host.EngineMessage, CancellationToken, Task>? write) => Volatile.Write(ref _write, write);

    internal void Answer(UrlCheckReply reply)
    {
        if (_checks.TryGetValue(reply.Id, out var answer))
        {
            answer.TrySetResult(reply.Verdict);
        }
    }

    internal void Deliver(BroadcastDelivered broadcast) => BroadcastReceived?.Invoke(broadcast.Origin, broadcast.Name, broadcast.Data);

    internal void Deliver(StorageChangeDelivered change) =>
        StorageChanged?.Invoke(change.Origin, change.Key, change.OldValue, change.NewValue, change.Url);
}
