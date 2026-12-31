using System.Diagnostics;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script;
using ManagedWebEngine.Security;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Core;

/// <summary>
/// The scripts of one document on the engine thread: its realm, the timers (setTimeout, setInterval) and the microtask
/// queue (queueMicrotask). Every script and every timer callback is followed by a microtask checkpoint; every timer
/// callback runs as its own task of the engine thread, so the rendering update and host messages run in between.
/// The realm gets the document for its DOM bindings; the selector operations it cannot reach itself (matches, closest,
/// querySelector) parse with the CSS parser and match with the page's style engine; innerHTML and its relatives parse with the
/// HTML parser's fragment algorithm and serialize with <see cref="HtmlSerializer"/>; element.style parses its declarations
/// with the CSS parser's style attribute parsing, the one the cascade uses.
/// </summary>
internal sealed partial class ScriptRunner : IScriptHost, IDisposable
{
    private readonly IScriptRealm _realm;
    private readonly IScriptEngine _engine;
    private readonly IWasmEngine? _wasm;
    private readonly BrowsingContext? _context;
    private readonly Func<string, Task<ScriptSource?>> _loadScript;
    private readonly DedicatedWorker? _worker;

    // An AudioWorkletGlobalScope's runner (#1511): the page's runner, whose document's CSP its eval and WebAssembly obey.
    private ScriptRunner? _policyOwner;

    // The navigator values of a worker's global scope (#1295), those of its creator.
    private readonly ScriptNavigator? _workerNavigator;
    private readonly List<DedicatedWorker> _workers = [];
    private readonly Document _document;
    private readonly IHtmlParser _htmlParser;
    private readonly ICssParser _cssParser;
    private readonly IStyleEngine _styleEngine;
    private readonly ScriptLimits _limits;
    private readonly Action<ConsoleLevel, string, string, int> _console;
    private readonly Func<string, string, string?> _resolveModule;
    private readonly Func<string, TimeSpan?, ScriptSource?> _loadModule;
    private readonly Func<ScriptRequest, CancellationToken, Task<ScriptResponse>> _fetch;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<IWebSocketConnection>>? _connectWebSocket;
    private readonly Func<ScriptRequest, Func<int, string?, Stream, CancellationToken, Task>, CancellationToken, Task>? _fetchStream;
    private readonly Queue<ScriptCallback> _microtasks = new();
    private readonly Dictionary<int, ScriptTimer> _timers = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _callStarted;
    private int _lastTimerId;
    private long _sequence;
    private bool _inCheckpoint;
    private bool _disposed;
    private CancellationTokenSource? _wake;
    private double _wakeAt;
    private string? _lastSelectorText;
    private SelectorList? _lastSelectors;

    /// <param name="context">The browsing context of the document: its page, viewport and fragments for the window and layout APIs.</param>
    /// <param name="resolveModule">A module specifier and the referrer's URL to the module's URL (null if it names none).</param>
    /// <param name="loadModule">
    /// The module script at a URL, fetched while the engine thread waits at most the given time (the time left of the running
    /// script's time limit; null for no limit); null if it failed to load or did not arrive in time.
    /// </param>
    /// <param name="fetch">A script's request (fetch, XMLHttpRequest) through the page's loader; faults for a network error.</param>
    /// <param name="loadScript">
    /// A worker's script (its main script, the modules it imports, importScripts) through the page's loader, started on the
    /// engine thread; null if it failed to load (the page's console says why).
    /// </param>
    /// <param name="worker">Set: the runner of this dedicated worker's global scope, on the worker's thread (no DOM).</param>
    /// <param name="connectWebSocket">
    /// A script's WebSocket connection (URL, subprotocols) through the page's proxy with its cookies; faults for a failed
    /// connection. Null: every connection fails.
    /// </param>
    /// <param name="fetchStream">
    /// An EventSource's request through the page's loader (#1247): the callback gets the final response's status,
    /// Content-Type and open body while the server sends it; faults for a network error. Null: every such request fails.
    /// </param>
    public ScriptRunner(IScriptEngine engine, Document document, IHtmlParser htmlParser, ICssParser cssParser, IStyleEngine styleEngine,
        ScriptLimits limits,
        Action<ConsoleLevel, string, string, int> console,
        Func<string, string, string?> resolveModule, Func<string, TimeSpan?, ScriptSource?> loadModule,
        Func<ScriptRequest, CancellationToken, Task<ScriptResponse>> fetch,
        Func<string, Task<ScriptSource?>> loadScript,
        BrowsingContext? context = null, DedicatedWorker? worker = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<IWebSocketConnection>>? connectWebSocket = null,
        IScriptDebugHost? debugger = null, bool ownerIsSecure = true,
        Func<ScriptRequest, Func<int, string?, Stream, CancellationToken, Task>, CancellationToken, Task>? fetchStream = null,
        IWasmEngine? wasm = null, bool crossOriginIsolated = false, ScriptNavigator? workerNavigator = null,
        ScriptAudioWorkletScope? audioWorklet = null)
    {
        _workerNavigator = workerNavigator;
        _fetchStream = fetchStream;
        _engine = engine;
        _wasm = wasm;
        _loadScript = loadScript;
        _worker = worker;
        _context = context;
        _fetch = fetch;
        _connectWebSocket = connectWebSocket;
        _limits = limits;
        _console = console;
        _document = document;
        _htmlParser = htmlParser;
        _cssParser = cssParser;
        _styleEngine = styleEngine;
        _resolveModule = resolveModule;
        _loadModule = loadModule;
        IsSecureContext = SecureContextOf(document.Url, context, ownerIsSecure);
        IsCrossOriginIsolated = crossOriginIsolated && IsSecureContext;
        _realm = engine.CreateRealm(new ScriptRealmOptions(document.Url.Href, this)
        {
            Limits = limits,
            Document = worker is null && audioWorklet is null ? document : null,
            AudioWorklet = audioWorklet,
            Worker = worker is null ? null : new ScriptWorkerScope(worker.WorkerPort, worker.Name),
            Cancellation = worker?.Cancellation ?? default,
            Debugger = debugger,
            SecureContext = IsSecureContext,
            CrossOriginIsolated = IsCrossOriginIsolated,
        });
    }

    /// <summary>Whether the realm is cross-origin isolated (COOP and COEP, <c>SharedArrayBuffer</c>); a worker's runner inherits it from here.</summary>
    public bool IsCrossOriginIsolated { get; }

    /// <summary>Whether the realm is a secure context (it has <c>crypto.subtle</c>); a worker's runner inherits it from here.</summary>
    public bool IsSecureContext { get; }

    /// <summary>
    /// Secure Contexts, "is a secure context", for a document or worker at <paramref name="url"/>: its URL is potentially
    /// trustworthy, so is the document of every ancestor frame of <paramref name="context"/> (an https or srcdoc iframe in an
    /// http page is not secure), and a worker's owner (<paramref name="ownerIsSecure"/>) is secure.
    /// </summary>
    internal static bool SecureContextOf(Primitives.Url url, BrowsingContext? context, bool ownerIsSecure)
    {
        if (!ownerIsSecure || !MixedContent.IsPotentiallyTrustworthy(url))
        {
            return false;
        }

        for (var ancestor = context?.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Document is { } document && !MixedContent.IsPotentiallyTrustworthy(document.Url))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The realm's debugger; null unless the runner was created with a debug host (the top-level document).</summary>
    public IScriptDebugger? Debugger => _realm.Debugger;

    /// <summary>The document's realm: a same-origin page or frame reaches it (#1325).</summary>
    internal IScriptRealm Realm => _realm;

    /// <summary>Runs a classic script, reports an error to the console, then performs a microtask checkpoint.</summary>
    public void Run(ScriptSource source)
    {
        if (_disposed)
        {
            return;
        }

        Report(Timed(() => _realm.Evaluate(source)));
        PerformMicrotaskCheckpoint();
    }

    /// <summary>
    /// Runs a module script with its import graph (an <paramref name="inline"/> one under the document's URL), reports an
    /// error to the console, then performs a microtask checkpoint.
    /// </summary>
    public void RunModule(ScriptSource source, bool inline)
    {
        if (_disposed)
        {
            return;
        }

        Report(Timed(() => _realm.EvaluateModule(source, inline)));
        PerformMicrotaskCheckpoint();
    }

    /// <summary>
    /// The microtask checkpoint after the engine dispatched events (input, loading): the listeners ran in the DOM's dispatch,
    /// their queued microtasks run now.
    /// </summary>
    public void RunMicrotasks()
    {
        if (!_disposed)
        {
            PerformMicrotaskCheckpoint();
        }
    }

    /// <summary>Evaluates an expression for a tool and returns its value, then performs a microtask checkpoint.</summary>
    public Task<ScriptEvaluation> EvaluateValue(string expression, ScriptValueOptions options)
    {
        if (_disposed)
        {
            return Task.FromResult(Destroyed());
        }

        var result = _realm.EvaluateValue(expression, options);
        PerformMicrotaskCheckpoint();
        return result;
    }

    /// <summary>Calls a function for a tool and returns its value, then performs a microtask checkpoint.</summary>
    public Task<ScriptEvaluation> CallFunction(string functionDeclaration, ScriptArgument thisValue, IReadOnlyList<ScriptArgument> arguments,
        ScriptValueOptions options)
    {
        if (_disposed)
        {
            return Task.FromResult(Destroyed());
        }

        var result = _realm.CallFunction(functionDeclaration, thisValue, arguments, options);
        PerformMicrotaskCheckpoint();
        return result;
    }

    public IReadOnlyList<ScriptProperty>? GetProperties(string objectId, bool ownProperties) =>
        _disposed ? null : _realm.GetProperties(objectId, ownProperties, null);

    public void ReleaseObject(string objectId)
    {
        if (!_disposed)
        {
            _realm.ReleaseObject(objectId);
        }
    }

    public void ReleaseObjectGroup(string objectGroup)
    {
        if (!_disposed)
        {
            _realm.ReleaseObjectGroup(objectGroup);
        }
    }

    private ScriptEvaluation Destroyed() =>
        new(null, new ScriptError(ScriptErrorKind.Runtime, "Execution context was destroyed.", null, _document.Url.Href, 0, 0));

    /// <summary>
    /// CSP 'unsafe-eval' of the document: eval and new Function are refused (an EvalError with Chrome's message) while an
    /// enforced policy forbids it; every violation goes to the console. A worker's realm is not checked.
    /// </summary>
    public string? CheckStringCompilation()
    {
        if (_policyOwner is { } owner)
        {
            return owner.CheckStringCompilation();
        }

        if (_context is null || _worker is not null)
        {
            return null;
        }

        var result = BrowsingContext.CspOf(_document).CheckEval();
        return _context.Refused(result, _document) ? result.Messages.First(message => !message.StartsWith('[')) : null;
    }

    /// <summary>CSP script-src-attr of the document for an inline event handler attribute; every violation goes to the console.</summary>
    public bool AllowsEventHandlerAttribute(Element element, string source) =>
        _context is null || _worker is not null
        || !_context.Refused(BrowsingContext.CspOf(_document).CheckInline(CspInline.ScriptAttribute, source), _document);

    /// <summary>A console line from the engine itself (a script that failed to load or was skipped).</summary>
    public void Log(ConsoleLevel level, string text, string source, int line = 0) => _console(level, text, source, line);

    void IScriptHost.Console(ScriptConsoleLevel level, string text, string url, int line) =>
        _console(level switch
        {
            ScriptConsoleLevel.Info => ConsoleLevel.Info,
            ScriptConsoleLevel.Warn => ConsoleLevel.Warn,
            ScriptConsoleLevel.Error => ConsoleLevel.Error,
            ScriptConsoleLevel.Debug => ConsoleLevel.Debug,
            _ => ConsoleLevel.Log,
        }, text, url, line);

    int IScriptHost.SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat)
    {
        var id = ++_lastTimerId;
        var delay = double.IsFinite(delayMilliseconds) ? Math.Max(0, delayMilliseconds) : 0;
        _timers[id] = new ScriptTimer(id, callback, delay, repeat) { Due = Now + delay, Sequence = ++_sequence };
        Schedule();
        return id;
    }

    void IScriptHost.ClearTimer(int id) => _timers.Remove(id);

    void IScriptHost.QueueMicrotask(ScriptCallback callback) => _microtasks.Enqueue(callback);

    bool IScriptHost.MatchesSelector(Element element, string selectors) => _styleEngine.Matches(ParseSelectors(selectors), element);

    Element? IScriptHost.QuerySelector(Node root, string selectors)
    {
        var list = ParseSelectors(selectors);
        foreach (var element in Descendants(root))
        {
            if (_styleEngine.Matches(list, element))
            {
                return element;
            }
        }

        return null;
    }

    IReadOnlyList<Element> IScriptHost.QuerySelectorAll(Node root, string selectors)
    {
        var list = ParseSelectors(selectors);
        var matches = new List<Element>();
        foreach (var element in Descendants(root))
        {
            if (_styleEngine.Matches(list, element))
            {
                matches.Add(element);
            }
        }

        return matches;
    }

    DocumentFragment IScriptHost.ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots)
    {
        // The fragment parser takes the scripting state of the context element's document (HTML 13.4): noscript content is
        // raw text in a document with scripting, markup in one without (a DOMParser document).
        var nodes = _htmlParser.ParseFragment(markup, context, new HtmlParseOptions(context.NodeDocument.Url)
        {
            AllowDeclarativeShadowRoots = allowDeclarativeShadowRoots,
            ScriptingEnabled = context.NodeDocument.ScriptingEnabled,
        });
        var fragment = context.NodeDocument.CreateDocumentFragment();
        foreach (var node in nodes)
        {
            // Scripts of markup a script parsed (innerHTML, insertAdjacentHTML, ...) never run (HTML "already started").
            MarkScriptsStarted(node);
            fragment.AppendChild(node);
        }

        return fragment;
    }

    private static void MarkScriptsStarted(Node node)
    {
        if (node is Element { LocalName: "script" } script)
        {
            script.ScriptStarted = true;
        }

        for (var child = node.FirstChild; child is not null; child = child.NextSibling)
        {
            MarkScriptsStarted(child);
        }
    }

    string IScriptHost.SerializeNode(Node node, bool includeNode) =>
        includeNode ? HtmlSerializer.Serialize(node) : HtmlSerializer.SerializeChildren(node);

    Document IScriptHost.ParseHtmlUnsafe(string html)
    {
        ManagedWebEngine.Primitives.Url.TryParse("about:blank", null, out var blank);
        // DOMParser and Document.parseHTMLUnsafe parse with scripting disabled (HTML 8.5.1): noscript content stays markup,
        // and its scripts never run, also once moved into a shown document.
        var document = _htmlParser.ParseDocument(System.Text.Encoding.UTF8.GetBytes(html),
            new HtmlParseOptions(blank!) { TransportEncoding = "utf-8", ScriptingEnabled = false }).Document;
        MarkScriptsStarted(document);
        return document;
    }

    string IScriptHost.GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots) =>
        HtmlSerializer.SerializeChildren(node, serializableShadowRoots, shadowRoots);

    bool IScriptHost.IsValidSelector(string selectors) => _cssParser.ParseSelector(selectors) is not null;

    void IScriptHost.SetDocumentDomain(Document document, string value)
    {
        const string prefix = "Failed to set the 'domain' property on 'Document': ";
        var origin = document.Origin;
        if (document.DefaultView is null || origin.IsOpaque)
        {
            throw new DomException("SecurityError", prefix + "Assignment is forbidden for sandboxed iframes.");
        }

        var host = origin.Host;
        var domain = value.ToLowerInvariant();
        if (domain.Length == 0)
        {
            throw new DomException("SecurityError", prefix + $"'{value}' is an empty domain.");
        }

        if (domain == host)
        {
            return;
        }

        if (PublicSuffixes.IsIpAddress(host) || !host.EndsWith("." + domain, StringComparison.Ordinal))
        {
            throw new DomException("SecurityError", prefix + $"'{value}' is not a suffix of '{host}'.");
        }

        if (PublicSuffixes.IsPublicSuffix(domain))
        {
            throw new DomException("SecurityError", prefix + $"'{value}' is a top-level domain.");
        }

        // Chrome keys agent clusters by origin: a valid assignment changes nothing (HTML: "is origin-keyed", return).
    }

    IReadOnlyList<StyleDeclaration> IScriptHost.ParseStyleDeclarations(string text)
    {
        var options = new CssParseOptions(_document.Url, CssOrigin.Author) { Mode = _document.Mode };
        var result = new List<StyleDeclaration>();
        foreach (var part in SplitDeclarations(text))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var name = part[..colon].Trim();
            var value = part[(colon + 1)..].Trim();
            var important = false;
            var bang = value.LastIndexOf('!');
            if (bang >= 0 && value[(bang + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase))
            {
                important = true;
                value = value[..bang].TrimEnd();
            }

            if (name.Length == 0 || value.Length == 0)
            {
                continue;
            }

            name = name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant();

            // Valid when the cascade's own parse keeps it: at least one longhand or a custom property.
            var block = _cssParser.ParseDeclarations(name + ": " + value, options);
            if (block.Declarations.Count == 0 && block.CustomProperties.Count == 0)
            {
                continue;
            }

            result.RemoveAll(declaration => declaration.Property == name);
            result.Add(new StyleDeclaration(name, value, important));
        }

        return result;
    }

    /// <summary>
    /// The declarations of a block, split at the semicolons outside strings, brackets and comments; comments are dropped.
    /// </summary>
    private static List<string> SplitDeclarations(string text)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var depth = 0;
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                current.Append(c);
                if (c == '\\' && i + 1 < text.Length)
                {
                    current.Append(text[++i]);
                }
                else if (c == quote)
                {
                    quote = null;
                }

                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 1;
                continue;
            }

            switch (c)
            {
                case '"' or '\'':
                    quote = c;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth = Math.Max(0, depth - 1);
                    break;
                case '\\' when i + 1 < text.Length:
                    current.Append(c);
                    c = text[++i];
                    break;
                case ';' when depth == 0:
                    parts.Add(current.ToString());
                    current.Clear();
                    continue;
            }

            current.Append(c);
        }

        parts.Add(current.ToString());
        return parts;
    }

    string? IScriptHost.ResolveModule(string specifier, string referrerUrl) => _resolveModule(specifier, referrerUrl);

    ScriptSource? IScriptHost.LoadModule(string url) => _disposed ? null : _loadModule(url, TimeLeft);

    Task<ScriptResponse> IScriptHost.Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort)
    {
        // A request the page started: the window in which a removed password field counts as a login (#1392).
        _context?.Page.NoteScriptRequest();
        var task = _disposed ? Task.FromCanceled<ScriptResponse>(new CancellationToken(true)) : _fetch(request, abort);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    /// <summary>
    /// Runs a request's completion as a task of its own on the engine thread once the request is done (the awaits return to
    /// the engine thread), then a microtask checkpoint. Nobody waits for it: a page is complete without its pending requests.
    /// </summary>
    private async Task CompleteFetchAsync(Task task, ScriptCallback completion)
    {
        // Never inline, also for a request that failed at once: the completion runs after the script that started it.
        await Task.Yield();
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        if (_disposed)
        {
            return;
        }

        Report(Timed(() => _realm.Invoke(completion)));
        PerformMicrotaskCheckpoint();
    }

    /// <summary>The time left of the running script's or callback's time limit; null without a time limit.</summary>
    private TimeSpan? TimeLeft => _limits.Timeout is { } timeout
        ? TimeSpan.FromMilliseconds(Math.Max(0, timeout.TotalMilliseconds - (Now - _callStarted)))
        : null;

    /// <summary>The page's scripts count for its performance counters; a worker's run on its own thread and do not.</summary>
    void IScriptHost.ScriptRan(long startTimestamp, long endTimestamp, string? scriptUrl) =>
        _context?.Page.Performance.AddScript(endTimestamp - startTimestamp, scriptUrl);

    /// <summary>A script or callback in the realm, with its start noted for <see cref="TimeLeft"/>.</summary>
    private ScriptResult Timed(Func<ScriptResult> call)
    {
        _callStarted = Now;
        return call();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        EndWebAuthn();
        // The document's camera and microphone tracks end with it (#1506).
        EndCaptureTracks();
        // The document's or worker's blob URLs end with it (#1272).
        _blobUrls?.RevokeAll(this);
        foreach (var started in _workers)
        {
            started.Terminate();
        }

        _workers.Clear();
        _wake?.Cancel();
        _wake?.Dispose();
        _wake = null;
        _timers.Clear();
        _microtasks.Clear();
        CloseWebSockets();
        CloseBroadcastChannels();
        CloseAudioContexts();
        _realm.Dispose();
    }

    private double Now => _clock.Elapsed.TotalMilliseconds;

    /// <summary>The parsed selector list; the last one is kept, as closest() and loops parse the same text again and again.</summary>
    private SelectorList ParseSelectors(string text)
    {
        if (text == _lastSelectorText && _lastSelectors is not null)
        {
            return _lastSelectors;
        }

        var list = _cssParser.ParseSelector(text)
                   ?? throw new DomException("SyntaxError", $"'{text}' is not a valid selector.");
        _lastSelectorText = text;
        _lastSelectors = list;
        return list;
    }

    /// <summary>The element descendants of <paramref name="root"/> in tree order (pre-order, without the root).</summary>
    private static IEnumerable<Element> Descendants(Node root)
    {
        var node = root.FirstChild;
        while (node is not null)
        {
            if (node is Element element)
            {
                yield return element;
            }

            if (node.FirstChild is { } child)
            {
                node = child;
                continue;
            }

            while (node is not null && node != root && node.NextSibling is null)
            {
                node = node.ParentNode;
            }

            node = node is null || node == root ? null : node.NextSibling;
        }
    }

    /// <summary>
    /// Runs queued microtasks until the queue is empty; a queue that keeps refilling is cut off after the time limit. The time
    /// WebAssembly code ran inside them does not count (#1571), as for the realm's own limit (#1258): it has a limit of its own
    /// per call, and a .NET runtime starting in WebAssembly (Blazor) on a busy machine must not lose its microtasks. The time
    /// is the engine thread's own (<see cref="ThreadCpuTime"/>, #1589): Blazor's start runs a long promise chain in one
    /// checkpoint, and the time the thread waited for a core on a busy machine is no time the page's microtasks ran.
    /// </summary>
    private void PerformMicrotaskCheckpoint()
    {
        if (_inCheckpoint)
        {
            return;
        }

        _inCheckpoint = true;
        var started = ThreadCpuTime.Milliseconds();
        var wasmAtStart = _realm.WasmTime;
        try
        {
            while (!_disposed && _microtasks.TryDequeue(out var microtask))
            {
                Report(Timed(() => _realm.Invoke(microtask)));
                if (_limits.Timeout is { } timeout
                    && ThreadCpuTime.Milliseconds() - started - (_realm.WasmTime - wasmAtStart).TotalMilliseconds > timeout.TotalMilliseconds
                    && _microtasks.Count > 0)
                {
                    _console(ConsoleLevel.Error,
                        $"The microtasks ran longer than the time limit; {_microtasks.Count} queued microtasks were dropped.", string.Empty, 0);
                    _microtasks.Clear();
                }
            }
        }
        finally
        {
            _inCheckpoint = false;
        }
    }

    private void Report(ScriptResult result)
    {
        if (result.Error is { } error)
        {
            var text = error.Kind == ScriptErrorKind.Limit ? error.Message : $"Uncaught {error.Message}";
            // The console line shows the error's stack below the message, as Chrome's does (#1449); a WebAssembly trap's
            // stack is the call that trapped (#1253) and also goes into the worker's error event, other errors' do not.
            // Frames of the engine's own binding scripts and frames without a position are left out, as Chrome shows none;
            // code without a URL (the console's input, eval) is <anonymous>, as in Chrome.
            var frames = error.Kind == ScriptErrorKind.Limit || error.Stack is not { Length: > 0 } stack
                ? []
                : stack.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Where(frame => !frame.Contains("managedwebengine:", StringComparison.Ordinal) && !frame.EndsWith(" :0:1", StringComparison.Ordinal)
                        && !frame.EndsWith("(:0:1)", StringComparison.Ordinal))
                    .Select(frame => frame.StartsWith("at :", StringComparison.Ordinal)
                        ? "at <anonymous>:" + frame[4..]
                        : frame.Replace(" (:", " (<anonymous>:", StringComparison.Ordinal))
                    .ToList();
            var line = frames.Count == 0 ? text : text + "\n    " + string.Join("\n    ", frames);
            _console(ConsoleLevel.Error, line, error.Url, error.Line);
            _worker?.ReportError(error with { Message = error.Name == "RuntimeError" ? line : text });
        }
    }

    /// <summary>Makes sure the engine thread wakes up when the earliest timer is due.</summary>
    private void Schedule()
    {
        if (_disposed || NextTimer() is not { } next)
        {
            return;
        }

        if (_wake is not null && _wakeAt <= next.Due)
        {
            return;
        }

        _wake?.Cancel();
        _wake?.Dispose();
        var wake = new CancellationTokenSource();
        _wake = wake;
        _wakeAt = next.Due;
        _ = WakeAsync(next.Due - Now, wake);
    }

    private async Task WakeAsync(double delayMilliseconds, CancellationTokenSource wake)
    {
        try
        {
            // Never inline: the timer callback runs as a task of its own on the engine thread (the awaits return to it).
            if (delayMilliseconds >= 1)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delayMilliseconds), wake.Token);
            }
            else
            {
                await Task.Yield();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_wake != wake || _disposed)
        {
            return;
        }

        _wake = null;
        wake.Dispose();
        RunDueTimer();
        Schedule();
    }

    /// <summary>Runs the earliest due timer (ties in the order they were set), then a microtask checkpoint.</summary>
    private void RunDueTimer()
    {
        if (NextTimer() is not { } timer || timer.Due > Now)
        {
            return;
        }

        if (timer.Repeat)
        {
            timer.Due = Now + timer.Delay;
            timer.Sequence = ++_sequence;
        }
        else
        {
            _timers.Remove(timer.Id);
        }

        Report(Timed(() => _realm.Invoke(timer.Callback)));
        PerformMicrotaskCheckpoint();
    }

    private ScriptTimer? NextTimer()
    {
        ScriptTimer? next = null;
        foreach (var timer in _timers.Values)
        {
            if (next is null || timer.Due < next.Due || (timer.Due == next.Due && timer.Sequence < next.Sequence))
            {
                next = timer;
            }
        }

        return next;
    }

    private sealed class ScriptTimer(int id, ScriptCallback callback, double delay, bool repeat)
    {
        public int Id { get; } = id;

        public ScriptCallback Callback { get; } = callback;

        public double Delay { get; } = delay;

        public bool Repeat { get; } = repeat;

        public double Due { get; set; }

        public long Sequence { get; set; }
    }
}
