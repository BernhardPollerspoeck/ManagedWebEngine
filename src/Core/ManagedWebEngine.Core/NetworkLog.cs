using System.Collections.Concurrent;
using System.Diagnostics;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's network events (contracts.md 9.47): the resource loaders of all its browsing contexts report their requests here;
/// while the host has them on (<see cref="SetNetworkEnabled"/>) each request becomes started, response and finished (or failed)
/// messages, and the response bodies are kept for <see cref="GetResponseBody"/>. Loads run on several threads (module scripts),
/// so the state is thread-safe. The log also holds the page's request settings of the host (CDP Network and Fetch domains): the
/// interception of its requests (<see cref="SetRequestInterception"/>, answered from the host's thread so a load the engine
/// thread waits on can go on), extra request headers and the bypass of the HTTP cache.
/// </summary>
internal sealed class NetworkLog(PageId page, Action<EngineMessage> publish)
{
    private readonly PageId _page = page;
    private readonly Action<EngineMessage> _publish = publish;
    private readonly ConcurrentDictionary<long, (string? MimeType, byte[] Body)> _bodies = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<ResolvePausedRequest>> _paused = new();
    private long _nextId;
    private long _nextIntercept;
    private volatile bool _enabled;
    private volatile bool _intercepting;

    /// <summary>The headers the host adds to every http and https request of the page (<see cref="SetExtraRequestHeaders"/>).</summary>
    public volatile NetworkHeader[] ExtraHeaders = [];

    /// <summary>The page's requests bypass the HTTP cache (<see cref="SetCacheDisabled"/>).</summary>
    public volatile bool CacheDisabled;

    /// <summary>The host intercepts the page's http and https requests; turning it off lets the waiting ones continue.</summary>
    public bool Intercepting
    {
        get => _intercepting;
        set
        {
            _intercepting = value;
            if (!value)
            {
                foreach (var id in _paused.Keys)
                {
                    if (_paused.TryRemove(id, out var waiting))
                    {
                        waiting.TrySetResult(new ResolvePausedRequest(_page, id, PausedRequestAction.Continue));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Sends <see cref="RequestPaused"/> and waits for the host's answer; cancelling the load stops waiting. Only called while
    /// <see cref="Intercepting"/>.
    /// </summary>
    public async Task<ResolvePausedRequest> PauseAsync(long networkRequestId, string method, Url url, NetworkResourceType type,
        NetworkHeader[] headers, byte[] postData, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextIntercept);
        var answer = new TaskCompletionSource<ResolvePausedRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _paused[id] = answer;
        // A body with a password the person entered is not shown to the interceptor either (#1392); continuing without
        // a new body keeps the real one.
        _publish(new RequestPaused(_page, id, networkRequestId, method, url.Href, type, headers, HoldsSecret(postData) ? [] : postData));
        if (!_intercepting && _paused.TryRemove(id, out _))
        {
            // Turned off between the check and the registration: go on unchanged.
            return new ResolvePausedRequest(_page, id, PausedRequestAction.Continue);
        }

        try
        {
            return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _paused.TryRemove(id, out _);
        }
    }

    /// <summary>The host's answer to a paused request; called on the host's thread (<see cref="Engine.Enqueue"/>).</summary>
    public void Resolve(ResolvePausedRequest answer)
    {
        if (_paused.TryRemove(answer.InterceptId, out var waiting))
        {
            waiting.TrySetResult(answer);
        }
    }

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

    // The passwords the person entered or the host filled in the page (#1392): a request body with one of them is not logged.
    private volatile string[] _secrets = [];

    /// <summary>The passwords whose request bodies stay out of the log (#1392); replaces the earlier ones.</summary>
    internal void HideBodiesWith(string[] secrets) => _secrets = secrets;

    // True if the body holds one of the passwords, as it is or form-encoded.
    private bool HoldsSecret(byte[] body)
    {
        var secrets = _secrets;
        if (secrets.Length == 0 || body.Length == 0)
        {
            return false;
        }

        var text = System.Text.Encoding.UTF8.GetString(body);
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(text.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            decoded = text;
        }

        return secrets.Any(s => text.Contains(s, StringComparison.Ordinal) || decoded.Contains(s, StringComparison.Ordinal));
    }

    /// <summary>A request starts: its entry, or null while the events are off.</summary>
    public Entry? Start(string method, Url url, NetworkResourceType type, string initiator, NetworkHeader[] headers, byte[] postData)
    {
        if (!_enabled)
        {
            return null;
        }

        var entry = new Entry(this, Interlocked.Increment(ref _nextId));
        _publish(new NetworkRequestStarted(_page, entry.Id, method, url.Href, type, initiator, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            headers, HoldsSecret(postData) ? [] : postData));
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
