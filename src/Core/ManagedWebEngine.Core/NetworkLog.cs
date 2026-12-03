using System.Collections.Concurrent;
using System.Diagnostics;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's network events (contracts.md 9.47): the resource loaders of all its browsing contexts report their requests here;
/// while the host has them on (<see cref="SetNetworkEnabled"/>) each request becomes started, response and finished (or failed)
/// messages, and the response bodies are kept for <see cref="GetResponseBody"/>. Loads run on several threads (module scripts),
/// so the state is thread-safe.
/// </summary>
internal sealed class NetworkLog(PageId page, Action<EngineMessage> publish)
{
    private readonly PageId _page = page;
    private readonly Action<EngineMessage> _publish = publish;
    private readonly ConcurrentDictionary<long, (string? MimeType, byte[] Body)> _bodies = new();
    private long _nextId;
    private volatile bool _enabled;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
            {
                _bodies.Clear();
            }
        }
    }

    /// <summary>A request starts: its entry, or null while the events are off.</summary>
    public Entry? Start(string method, Url url, NetworkResourceType type, string initiator)
    {
        if (!_enabled)
        {
            return null;
        }

        var entry = new Entry(this, Interlocked.Increment(ref _nextId));
        _publish(new NetworkRequestStarted(_page, entry.Id, method, url.Href, type, initiator, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        return entry;
    }

    public ResponseBody Body(long requestId, long networkRequestId) =>
        _bodies.TryGetValue(networkRequestId, out var body)
            ? new ResponseBody(_page, requestId, networkRequestId, true, body.MimeType, body.Body)
            : new ResponseBody(_page, requestId, networkRequestId, false, null, []);

    /// <summary>One request of the log; its clock runs from the start.</summary>
    internal sealed class Entry(NetworkLog log, long id)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private TimeSpan? _response;

        public long Id => id;

        /// <summary>The response headers of a hop arrived (a redirect's too: the last one counts).</summary>
        public void ResponseArrived() => _response = _clock.Elapsed;

        public void Finish(LoadedResource resource)
        {
            var total = _clock.Elapsed;
            if (log._enabled)
            {
                log._bodies[id] = (resource.MimeType, resource.Body);
            }

            log._publish(new NetworkResponseReceived(log._page, id, resource.Url.Href, resource.Status, resource.StatusText, resource.MimeType,
                [.. resource.Headers.All.Select(header => new NetworkHeader(header.Key, header.Value))]));
            log._publish(new NetworkRequestFinished(log._page, id, resource.Body.LongLength, Milliseconds(_response ?? total),
                Milliseconds(total)));
        }

        public void Fail(Exception exception) =>
            log._publish(new NetworkRequestFailed(log._page, id, exception.Message, exception is OperationCanceledException,
                Milliseconds(_clock.Elapsed)));

        private static float Milliseconds(TimeSpan time) => (float)time.TotalMilliseconds;
    }
}
