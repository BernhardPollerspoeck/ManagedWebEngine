using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>A host without a document: keeps the console lines, the queued microtasks and the timers (in order, without delays).</summary>
internal sealed class TestHost : IScriptHost
{
    public List<string> Lines { get; } = [];

    public Queue<ScriptCallback> Microtasks { get; } = new();

    /// <summary>When set, eval and the Function constructor are refused with this message (as by a CSP without 'unsafe-eval').</summary>
    public string? StringCompilationRefusal { get; set; }

    public string? CheckStringCompilation() => StringCompilationRefusal;

    public void Console(ScriptConsoleLevel level, string text, string url, int line) => Lines.Add(text);

    public Queue<ScriptCallback> Timers { get; } = new();

    public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        Timers.Enqueue(callback);
        return Timers.Count;
    }

    /// <summary>The event loop: every microtask, then one timer and its microtasks, until both are empty.</summary>
    public void RunEventLoop(IScriptRealm realm)
    {
        while (true)
        {
            while (Microtasks.TryDequeue(out var microtask))
            {
                var result = realm.Invoke(microtask);
                if (!result.Succeeded)
                {
                    Lines.Add("error: " + result.Error!.Message);
                }
            }

            if (!Timers.TryDequeue(out var timer))
            {
                return;
            }

            var timerResult = realm.Invoke(timer);
            if (!timerResult.Succeeded)
            {
                Lines.Add("error: " + timerResult.Error!.Message);
            }
        }
    }

    public void ClearTimer(int id)
    {
    }

    public void QueueMicrotask(ScriptCallback callback) => Microtasks.Enqueue(callback);

    public bool MatchesSelector(Element element, string selectors) => throw new NotSupportedException();

    public Element? QuerySelector(Node root, string selectors) => throw new NotSupportedException();

    public IReadOnlyList<Element> QuerySelectorAll(Node root, string selectors) => throw new NotSupportedException();

    public DocumentFragment ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots) => throw new NotSupportedException();

    public Document ParseHtmlUnsafe(string html) => throw new NotSupportedException();

    public string SerializeNode(Node node, bool includeNode) => throw new NotSupportedException();

    public string GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots) => throw new NotSupportedException();

    public IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text) => throw new NotSupportedException();

    /// <summary>The module scripts the host serves, by URL (#1416).</summary>
    public Dictionary<string, string> Modules { get; } = new(StringComparer.Ordinal);

    /// <summary>The URLs <see cref="LoadModule"/> was asked for, in order.</summary>
    public List<string> LoadedModules { get; } = [];

    public string? ResolveModule(string specifier, string referrerUrl) =>
        Uri.TryCreate(new Uri(referrerUrl), specifier, out var url) ? url.AbsoluteUri : null;

    public ScriptSource? LoadModule(string url)
    {
        LoadedModules.Add(url);
        return Modules.TryGetValue(url, out var text) ? new ScriptSource(text, url) : null;
    }

    public IReadOnlyDictionary<string, string> GetComputedStyle(Element element, string? pseudoElement) => throw new NotSupportedException();

    public ElementLayout? GetElementLayout(Element element) => throw new NotSupportedException();

    public void ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException();

    public void ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior) => throw new NotSupportedException();

    public ScriptViewport GetViewport() => throw new NotSupportedException();

    public void ScrollViewport(double x, double y, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException();

    public int RequestAnimationFrame(ScriptCallback callback) => throw new NotSupportedException();

    public void CancelAnimationFrame(int id) => throw new NotSupportedException();

    public bool MatchMedia(string query) => false;

    public string DocumentUrl => "about:blank";

    public void Navigate(string url, bool replace) => throw new NotSupportedException();

    public void Reload() => throw new NotSupportedException();

    public void PushHistory(string url, string? state, bool replace) => throw new NotSupportedException();

    public void TraverseHistory(int delta) => throw new NotSupportedException();

    public int HistoryLength => 1;

    public string? HistoryState => null;

    public ScriptNavigator Navigator { get; } = new("test", "5.0", "Linux", null, ["en"]);

    /// <summary>The answer of fetch's requests, kept with them; without it a request is not supported.</summary>
    public Func<ScriptRequest, ScriptResponse>? FetchResponse { get; set; }

    public List<ScriptRequest> Requests { get; } = [];

    /// <summary>Answers at once; the completion runs as the next task, as the engine's network task would.</summary>
    public Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort)
    {
        var respond = FetchResponse ?? throw new NotSupportedException();
        Requests.Add(request);
        Timers.Enqueue(completion);
        return Task.FromResult(respond(request));
    }

    /// <summary>The streamed requests of the realm (EventSource): the request and the callback the test reports to.</summary>
    public List<(ScriptRequest Request, ScriptCallback OnEvent)> Streams { get; } = [];

    public int ClosedStreams { get; private set; }

    public IScriptStream FetchStream(ScriptRequest request, ScriptCallback onEvent)
    {
        Streams.Add((request, onEvent));
        return new TestStream(this);
    }

    private sealed class TestStream(TestHost host) : IScriptStream
    {
        public void Close() => host.ClosedStreams++;
    }

    /// <summary>The WebSockets the realm opened: the URL, the event callback and what the script sent.</summary>
    public List<(string Url, ScriptCallback OnEvent, List<string> Sent)> Sockets { get; } = [];

    public IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent)
    {
        var socket = new TestWebSocket();
        Sockets.Add((url, onEvent, socket.Sent));
        return socket;
    }

    private sealed class TestWebSocket : IScriptWebSocket
    {
        public List<string> Sent { get; } = [];

        public void Send(bool text, byte[] data) => Sent.Add((text ? "text " : "binary ") + System.Text.Encoding.UTF8.GetString(data));

        public void Close(int? code, string reason) => Sent.Add($"close {code} {reason}");
    }
}
