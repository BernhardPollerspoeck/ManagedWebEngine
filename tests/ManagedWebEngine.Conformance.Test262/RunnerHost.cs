using System.Collections.Concurrent;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// The runner's own <see cref="IScriptHost"/> for one test: keeps what the test prints (<c>print</c> and the console) and
/// queues microtasks and timers, which <see cref="Test262Runner"/> runs after the test script until both queues are empty.
/// Timers do not wait for their delay: they run in the order of their delay, then of their creation. Module specifiers
/// resolve as URLs against the importing module (the test's <c>file:</c> URL), and modules load from those files.
/// </summary>
internal sealed class RunnerHost : IScriptHost
{
    // Thread-safe: an agent's Atomics.notify on another thread queues the settlement of this realm's waitAsync (#1469).
    private readonly ConcurrentQueue<ScriptCallback> _microtasks = new();
    private readonly List<(int Id, double Delay, ScriptCallback Callback, bool Repeat)> _timers = [];
    private int _nextTimer;

    public List<string> Printed { get; } = [];

    public void Console(ScriptConsoleLevel level, string text, string url, int line) => Printed.Add(text);

    public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        _nextTimer++;
        _timers.Add((_nextTimer, delayMilliseconds, callback, repeat));
        return _nextTimer;
    }

    public void ClearTimer(int id) => _timers.RemoveAll(timer => timer.Id == id);

    public void QueueMicrotask(ScriptCallback callback) => _microtasks.Enqueue(callback);

    public string? ResolveModule(string specifier, string referrerUrl)
    {
        var relative = specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal)
            || specifier.StartsWith('/');
        if (Uri.TryCreate(specifier, UriKind.Absolute, out var absolute) && !relative)
        {
            return absolute.AbsoluteUri;
        }

        // A bare specifier ("x") has no import map to resolve it.
        return relative && Uri.TryCreate(new Uri(referrerUrl), specifier, out var url) ? url.AbsoluteUri : null;
    }

    public ScriptSource? LoadModule(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile && File.Exists(uri.LocalPath)
            ? new ScriptSource(File.ReadAllText(uri.LocalPath), url)
            : null;

    // test262 has no network: the runner's realms have no document, so nothing calls this.
    public Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort) =>
        Task.FromException<ScriptResponse>(new NotSupportedException("The test262 runner has no network."));

    // Like fetch: WebSocket lives in realms with a document only.
    public IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent) =>
        throw new NotSupportedException("The test262 runner has no network.");

    // test262 realms have no document: the DOM bindings, and so these, are never called.
    public bool MatchesSelector(Element element, string selectors) => throw new NotSupportedException("No DOM in test262 realms.");

    public Element? QuerySelector(Node root, string selectors) => throw new NotSupportedException("No DOM in test262 realms.");

    public IReadOnlyList<Element> QuerySelectorAll(Node root, string selectors) =>
        throw new NotSupportedException("No DOM in test262 realms.");

    public DocumentFragment ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots) =>
        throw new NotSupportedException("No DOM in test262 realms.");

    public Document ParseHtmlUnsafe(string html) => throw new NotSupportedException("No DOM in test262 realms.");

    public string SerializeNode(Node node, bool includeNode) => throw new NotSupportedException("No DOM in test262 realms.");

    public string GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots) =>
        throw new NotSupportedException("No DOM in test262 realms.");

    public IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text) =>
        throw new NotSupportedException("No DOM in test262 realms.");

    public IReadOnlyDictionary<string, string> GetComputedStyle(Element element, string? pseudoElement) =>
        throw new NotSupportedException("No DOM in test262 realms.");

    public ElementLayout? GetElementLayout(Element element) => throw new NotSupportedException("No DOM in test262 realms.");

    public void ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException("No DOM in test262 realms.");

    public void ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior) => throw new NotSupportedException("No DOM in test262 realms.");

    public ScriptViewport GetViewport() => throw new NotSupportedException("No window in test262 realms.");

    public void ScrollViewport(double x, double y, ScriptScrollBehavior behavior, bool relative) => throw new NotSupportedException("No window in test262 realms.");

    public int RequestAnimationFrame(ScriptCallback callback) => throw new NotSupportedException("No window in test262 realms.");

    public void CancelAnimationFrame(int id) => throw new NotSupportedException("No window in test262 realms.");

    public bool MatchMedia(string query) => throw new NotSupportedException("No window in test262 realms.");

    public string DocumentUrl => "about:blank";

    public void Navigate(string url, bool replace) => throw new NotSupportedException("No window in test262 realms.");

    public void Reload() => throw new NotSupportedException("No window in test262 realms.");

    public void PushHistory(string url, string? state, bool replace) => throw new NotSupportedException("No window in test262 realms.");

    public void TraverseHistory(int delta) => throw new NotSupportedException("No window in test262 realms.");

    public int HistoryLength => 1;

    public ScriptNavigator Navigator { get; set; } = new("ManagedWebEngine/0.1 (Linux; x86_64)", "5.0 (Linux)", "Linux x86_64", null, ["en-US", "en"]);

    public string? HistoryState => null;

    /// <summary>The next callback to run: a microtask first, else the timer with the smallest delay; null when both are empty.</summary>
    public ScriptCallback? Next()
    {
        if (_microtasks.TryDequeue(out var microtask))
        {
            return microtask;
        }

        if (_timers.Count == 0)
        {
            return null;
        }

        var next = _timers.OrderBy(timer => timer.Delay).ThenBy(timer => timer.Id).First();
        if (!next.Repeat)
        {
            _timers.Remove(next);
        }

        return next.Callback;
    }
}
