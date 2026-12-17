using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>A host without a document: keeps the console lines and the queued microtasks.</summary>
internal sealed class TestHost : IScriptHost
{
    public List<string> Lines { get; } = [];

    public Queue<ScriptCallback> Microtasks { get; } = new();

    /// <summary>When set, eval and the Function constructor are refused with this message (as by a CSP without 'unsafe-eval').</summary>
    public string? StringCompilationRefusal { get; set; }

    public string? CheckStringCompilation() => StringCompilationRefusal;

    public void Console(ScriptConsoleLevel level, string text, string url, int line) => Lines.Add(text);

    public int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        Microtasks.Enqueue(callback);
        return Microtasks.Count;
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

    public string? ResolveModule(string specifier, string referrerUrl) => null;

    public ScriptSource? LoadModule(string url) => null;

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

    public Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort) => throw new NotSupportedException();

    public IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent) => throw new NotSupportedException();
}
