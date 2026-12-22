using System.Text;
using System.Text.Json;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// One version of a service worker: its script (kept, so an update compares bytes and a restart needs no network), its
/// state, and while it runs a worker thread with a realm of its own (a <see cref="DedicatedWorker"/> without a page) whose
/// global scope gets the service worker globals (<see cref="ServiceWorkerScripts.Worker"/>). It starts on demand, when an
/// event is to be dispatched, and stops after <see cref="ServiceWorkers.IdleTimeout"/> without events.
/// </summary>
internal sealed class ServiceWorkerVersion
{
    private readonly ServiceWorkers _owner;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, TaskCompletionSource<EventOutcome>> _events = [];
    private DedicatedWorker? _worker;
    private bool _ready;
    private ITimer? _idle;
    private int _lastEvent;
    private int _starts;

    public ServiceWorkerVersion(ServiceWorkers owner, ServiceWorkerRegistration registration, Url scriptUrl, string scriptText)
    {
        _owner = owner;
        Registration = registration;
        ScriptUrl = scriptUrl;
        ScriptText = scriptText;
    }

    public ServiceWorkerRegistration Registration { get; }

    public Url ScriptUrl { get; }

    public string ScriptText { get; }

    public ServiceWorkerState State { get; set; } = ServiceWorkerState.Parsed;

    public bool SkipWaiting { get; set; }

    /// <summary>True while the worker's thread runs.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _worker is not null;
            }
        }
    }

    /// <summary>How often the worker's thread was started (a restart after an idle stop counts).</summary>
    public int Starts => Volatile.Read(ref _starts);

    /// <summary>The state as <c>ServiceWorker.state</c> names it.</summary>
    public string StateName => State switch
    {
        ServiceWorkerState.Parsed => "parsed",
        ServiceWorkerState.Installing => "installing",
        ServiceWorkerState.Installed => "installed",
        ServiceWorkerState.Activating => "activating",
        ServiceWorkerState.Activated => "activated",
        _ => "redundant",
    };

    /// <summary>
    /// The worker is replaced or its registration is gone: it gets no new events, and stops once the events it is handling
    /// (a fetch of a page it still controlled) are done.
    /// </summary>
    public void SetRedundant()
    {
        State = ServiceWorkerState.Redundant;
        bool idle;
        lock (_lock)
        {
            idle = _events.Count == 0;
        }

        if (idle)
        {
            Stop();
        }
    }

    /// <summary>
    /// Dispatches install or activate (an ExtendableEvent) and waits for the promises given to <c>waitUntil</c>: true if all
    /// were fulfilled, false if one was rejected or the worker failed.
    /// </summary>
    public async Task<bool> DispatchExtendableAsync(string type)
    {
        var outcome = await DispatchAsync(type, "null", CancellationToken.None).ConfigureAwait(false);
        return outcome.Kind == "ok";
    }

    /// <summary>
    /// The fetch event of a request of a controlled page (or a navigation in the scope): the response given to
    /// <c>respondWith</c>, or null if the worker did not respond (the request then goes to the network). A promise given to
    /// <c>respondWith</c> that rejects, or a value that is no Response, is a network error.
    /// </summary>
    /// <param name="body">The request body (a POST of fetch or XHR), null for none.</param>
    /// <param name="credentials">The credentials mode of the request: "omit", "same-origin" or "include".</param>
    /// <param name="checkResponseUrl">
    /// Optional: asked with the URL the worker gives for its response when it differs from the request's (the worker's own
    /// fetch followed redirects); an exception it throws ends the request (the URL check of a navigation, #1194).
    /// </param>
    public async Task<LoadedResource?> FetchAsync(Url url, string method, IReadOnlyList<KeyValuePair<string, string>> headers, string mode,
        string destination, byte[]? body, string credentials, CancellationToken cancellationToken,
        Func<Url, CancellationToken, Task>? checkResponseUrl = null)
    {
        if (State == ServiceWorkerState.Redundant)
        {
            // Replaced since the request chose it: the request goes to the network.
            return null;
        }

        var request = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["url"] = url.Href, ["method"] = method, ["mode"] = mode, ["destination"] = destination, ["credentials"] = credentials,
            ["headers"] = headers.Select(h => new[] { h.Key, h.Value }).ToArray(),
            // The body as a binary string (one character per byte), as the worker's scripts build the Request from it.
            ["body"] = body is { Length: > 0 } ? Encoding.Latin1.GetString(body) : null!,
        });
        var outcome = await DispatchAsync("fetch", request, cancellationToken).ConfigureAwait(false);
        switch (outcome.Kind)
        {
            case "fallback":
                return null;
            case "response":
                var meta = JsonDocument.Parse(outcome.Meta!).RootElement;
                var responseHeaders = new HeaderList();
                foreach (var pair in meta.GetProperty("headers").EnumerateArray())
                {
                    responseHeaders.Add(pair[0].GetString()!, pair[1].GetString()!);
                }

                var (mimeType, charset) = ResourceLoader.ParseContentType(responseHeaders.Get("Content-Type"));
                // The response's URL is a value the worker's script can set (a Response with its own url property). It becomes
                // the resource's URL (a document's address and origin) only within the request's origin; any other URL is
                // checked, then replaced by the request's, so a worker can never make a document of another origin.
                var responseUrl = url;
                if (meta.GetProperty("url").GetString() is { Length: > 0 } href && Url.TryParse(href, null, out var parsed)
                    && !parsed!.Equals(url))
                {
                    if (checkResponseUrl is not null)
                    {
                        await checkResponseUrl(parsed, cancellationToken).ConfigureAwait(false);
                    }

                    if (parsed.Origin.IsSameOrigin(url.Origin))
                    {
                        responseUrl = parsed;
                    }
                }

                var responseBody = Encoding.Latin1.GetBytes(outcome.Body ?? string.Empty);
                return new LoadedResource(responseUrl, meta.GetProperty("status").GetInt32(), mimeType, charset, responseBody)
                {
                    Headers = responseHeaders, StatusText = meta.GetProperty("statusText").GetString() ?? string.Empty,
                };
            default:
                throw new NetException(NetErrorKind.Other, $"The service worker {ScriptUrl.Href} failed to respond: {outcome.Meta}");
        }
    }

    /// <summary>
    /// Stops the worker's thread (idle, redundant, engine gone); events still waiting fail. The worker ends after the task its
    /// thread runs now, so a script that is running finishes; <paramref name="now"/> stops a running script at once.
    /// </summary>
    public void Stop(bool now = false)
    {
        DedicatedWorker? worker;
        List<TaskCompletionSource<EventOutcome>> pending;
        lock (_lock)
        {
            worker = _worker;
            _worker = null;
            _ready = false;
            _idle?.Dispose();
            _idle = null;
            pending = [.. _events.Values];
            _events.Clear();
        }

        if (now)
        {
            worker?.Terminate();
        }
        else
        {
            worker?.Post(_ => worker.Terminate());
        }

        foreach (var waiting in pending)
        {
            waiting.TrySetResult(new EventOutcome("failed", "the worker stopped", null));
        }
    }

    /// <summary>What the worker's global scope calls: an event finished (ok, failed, fallback, response with meta and body).</summary>
    internal void Complete(int id, string kind, string? meta, string? body)
    {
        TaskCompletionSource<EventOutcome>? waiting;
        lock (_lock)
        {
            if (_events.Remove(id, out waiting) && _events.Count == 0)
            {
                ArmIdleTimer();
            }
        }

        waiting?.TrySetResult(new EventOutcome(kind, meta, body));
        if (State == ServiceWorkerState.Redundant && waiting is not null)
        {
            // The last event of a replaced worker: it stops now.
            bool idle;
            lock (_lock)
            {
                idle = _events.Count == 0;
            }

            if (idle)
            {
                Stop();
            }
        }
    }

    /// <summary>The worker's global scope has set up its event dispatcher.</summary>
    internal void SetReady()
    {
        lock (_lock)
        {
            _ready = true;
        }
    }

    private Task<EventOutcome> DispatchAsync(string type, string json, CancellationToken cancellationToken)
    {
        if (State == ServiceWorkerState.Redundant)
        {
            return Task.FromResult(new EventOutcome("failed", "the worker is redundant", null));
        }

        var outcome = new TaskCompletionSource<EventOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        DedicatedWorker worker;
        int id;
        lock (_lock)
        {
            worker = _worker ??= Start();
            id = ++_lastEvent;
            _events[id] = outcome;
            _idle?.Dispose();
            _idle = null;
        }

        worker.Post(runner =>
        {
            bool ready;
            lock (_lock)
            {
                ready = _ready;
            }

            if (!ready)
            {
                Complete(id, "failed", "the worker script did not set up its global scope", null);
                return;
            }

            runner.DispatchServiceWorkerEvent(type, id, json);
        });
        if (cancellationToken.CanBeCanceled)
        {
            var registration = cancellationToken.Register(() => Complete(id, "failed", "canceled", null));
            _ = outcome.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        }

        return outcome.Task;
    }

    /// <summary>Starts the worker's thread: its realm gets the service worker globals, then the kept script runs.</summary>
    private DedicatedWorker Start()
    {
        Interlocked.Increment(ref _starts);
        var services = _owner.Services;
        var (pagePort, workerPort) = ScriptMessagePort.CreatePair();
        var url = ScriptUrl.Href;
        return new DedicatedWorker(url, new ScriptWorkerOptions(false, string.Empty), pagePort, workerPort,
            created =>
            {
                var runner = new ScriptRunner(services.Script!, new Document(ScriptUrl), services.Html, services.CssParser,
                    services.StyleEngine(services.CssParser), services.ScriptLimits, Console,
                    ScriptRunner.ResolveWorkerModule,
                    (href, timeLeft) => LoadImportedScript(href, timeLeft, created.Cancellation),
                    (request, abort) => _owner.FetchForWorkerAsync(Registration, request, abort),
                    _ => Task.FromResult<ScriptSource?>(new ScriptSource(ScriptText, url)),
                    worker: created, wasm: services.Wasm,
                    workerNavigator: _owner.NavigatorFor(ScriptUrl));
                runner.InstallServiceWorkerScope(this, _owner);
                return runner;
            },
            _ => Task.FromResult<ScriptSource?>(new ScriptSource(ScriptText, url)),
            error => Console(ConsoleLevel.Error, $"Uncaught {error.Message}", error.Url, error.Line),
            fault => Console(ConsoleLevel.Error, $"The service worker {url} failed: {fault.Message}", url, 0));
    }

    private ScriptSource? LoadImportedScript(string href, TimeSpan? timeLeft, CancellationToken stopped)
    {
        if (!Url.TryParse(href, ScriptUrl, out var url))
        {
            return null;
        }

        try
        {
            // Started on the thread pool: the worker's thread waits for it below, so the loader's awaits must not come back to it.
            var load = Task.Run(() => _owner.LoadScriptAsync(url!, ScriptUrl.Origin, viaHttpCache: true, stopped), stopped);
            return load.Wait(timeLeft ?? Timeout.InfiniteTimeSpan, stopped) && load.Result is { } text ? new ScriptSource(text, url!.Href) : null;
        }
        catch (Exception exception) when (exception is AggregateException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The worker's console lines go to the pages in its scope.</summary>
    private void Console(ConsoleLevel level, string text, string source, int line)
    {
        foreach (var client in _owner.ClientsOf(Registration))
        {
            client.Post(() => client.Console(level, text, source, line));
        }
    }

    private void ArmIdleTimer()
    {
        _idle?.Dispose();
        _idle = _worker is null ? null : _owner.Time.CreateTimer(_ =>
        {
            DedicatedWorker? idle = null;
            lock (_lock)
            {
                if (_events.Count == 0 && _worker is not null)
                {
                    idle = _worker;
                    _worker = null;
                    _ready = false;
                }
            }

            // Between two tasks of its thread, so no running script is cut off.
            idle?.Post(_ => idle.Terminate());
        }, null, _owner.IdleTimeout, Timeout.InfiniteTimeSpan);
    }

    private sealed record EventOutcome(string Kind, string? Meta, string? Body);
}
