using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script;

/// <summary>A script engine: creates one realm (global object and its own heap) per document.</summary>
public interface IScriptEngine
{
    /// <summary>
    /// A new realm with the standard globals of this ticket's scope: <c>globalThis</c>, <c>window</c> and <c>self</c>
    /// (the global object), <c>console</c>, <c>setTimeout</c>, <c>setInterval</c>, <c>clearTimeout</c>,
    /// <c>clearInterval</c>, <c>queueMicrotask</c> and a read-only <c>location.href</c>. Console calls, timers and
    /// microtasks go to <see cref="ScriptRealmOptions.Host"/>; the realm never runs anything on its own. With
    /// <see cref="ScriptRealmOptions.Document"/> set, the realm also defines <c>document</c> and the DOM interfaces
    /// (Node, Document, Element, HTMLElement and its subtypes, CharacterData, Text, Comment, DocumentFragment, NodeList,
    /// HTMLCollection, NamedNodeMap, Attr, DOMTokenList, DOMException, CSSStyleDeclaration, DOMStringMap, EventTarget and the
    /// event interfaces, MutationObserver, MutationRecord, with the window as an event target and the <c>on*</c> event
    /// handlers) over that document, and the network interfaces (fetch, Headers, Request, Response, FormData,
    /// URLSearchParams, URL, Blob, File, TextEncoder, TextDecoder, ProgressEvent, XMLHttpRequest), which send through
    /// <see cref="IScriptHost.Fetch"/>.
    /// </summary>
    IScriptRealm CreateRealm(ScriptRealmOptions options);
}

/// <summary>The realm of one document. Not thread-safe: every member runs on the page's engine thread.</summary>
public interface IScriptRealm : IDisposable
{
    /// <summary>
    /// Runs a classic script. A syntax error, a thrown exception or a hit limit comes back as
    /// <see cref="ScriptResult.Error"/>; the realm stays usable for the next script.
    /// </summary>
    ScriptResult Evaluate(ScriptSource source);

    /// <summary>
    /// Runs a module script (an ES module) whose text the host already has. An external module script is evaluated under
    /// its <see cref="ScriptSource.Url"/>, its key in the realm's module map: a URL that is already in the map is not
    /// evaluated again. An <paramref name="inline"/> module script is never put into the map; its imports resolve against
    /// <see cref="ScriptSource.Url"/>, the document's URL. Static imports and dynamic <c>import()</c> (also from classic
    /// scripts) are resolved with <see cref="IScriptHost.ResolveModule"/> and fetched with <see cref="IScriptHost.LoadModule"/>,
    /// each URL once per realm. A resolution, network or syntax error anywhere in the graph, a thrown exception or a hit
    /// limit comes back as <see cref="ScriptResult.Error"/>; the realm stays usable.
    /// </summary>
    ScriptResult EvaluateModule(ScriptSource source, bool inline = false);

    /// <summary>
    /// Calls a callback the script handed to the host (a timer, microtask or animation frame callback) under the same limits.
    /// <paramref name="arguments"/>, if given, are passed instead of the callback's own (an animation frame's time stamp); they
    /// follow the types of <see cref="DefineGlobal"/>; a message callback the realm handed over (<see cref="IScriptHost.StartPort"/>)
    /// gets one <see cref="StructuredData"/>, a worker's error callback (<see cref="IScriptHost.StartWorker"/>) the message, the
    /// script URL, the line and the column.
    /// </summary>
    ScriptResult Invoke(ScriptCallback callback, IReadOnlyList<object?>? arguments = null);

    /// <summary>
    /// The time WebAssembly code has run in this realm so far (#1571): it counts to its own limit (ScriptLimits.WasmCallTimeout),
    /// not to the script's (#1258), so the host leaves it out of its own time limits too (the microtask checkpoint). Zero
    /// for a realm without WebAssembly.
    /// </summary>
    TimeSpan WasmTime => TimeSpan.Zero;

    /// <summary>
    /// The registration point for host-defined globals (the later DOM bindings): defines <paramref name="name"/> on the
    /// global object. <paramref name="value"/> is null, a <see cref="bool"/>, an <see cref="int"/>, a <see cref="double"/>,
    /// a <see cref="string"/> or a <see cref="ScriptFunction"/>.
    /// </summary>
    void DefineGlobal(string name, object? value);

    /// <summary>
    /// Evaluates an expression for a tool (CDP <c>Runtime.evaluate</c>) and returns its value: by value as JSON
    /// (<see cref="ScriptValueOptions.ReturnByValue"/>) or as a handle to a remote object the realm keeps until it is released.
    /// With <see cref="ScriptValueOptions.AwaitPromise"/> a promise is awaited: the task completes when it settles, after
    /// later tasks of the engine thread (timers, animation frames); otherwise it completes at once. A thrown exception or
    /// a rejected promise comes back as <see cref="ScriptEvaluation.Exception"/>.
    /// </summary>
    Task<ScriptEvaluation> EvaluateValue(string expression, ScriptValueOptions options);

    /// <summary>
    /// Calls a function, given as its source text (CDP <c>Runtime.callFunctionOn</c>), with <paramref name="thisValue"/> as
    /// <c>this</c> and the arguments; the result as <see cref="EvaluateValue"/>.
    /// </summary>
    Task<ScriptEvaluation> CallFunction(string functionDeclaration, ScriptArgument thisValue, IReadOnlyList<ScriptArgument> arguments,
        ScriptValueOptions options);

    /// <summary>The properties of a remote object (own, or with those of its prototype chain); null for an unknown handle.</summary>
    IReadOnlyList<ScriptProperty>? GetProperties(string objectId, bool ownProperties, string? objectGroup);

    /// <summary>Releases a handle; an unknown one is ignored.</summary>
    void ReleaseObject(string objectId);

    /// <summary>Releases every handle of an object group.</summary>
    void ReleaseObjectGroup(string objectGroup);

    /// <summary>
    /// The structured clone of a value (HTML StructuredSerializeWithTransfer): primitives, strings, arrays, plain objects,
    /// Date, RegExp, Map, Set, ArrayBuffer and typed arrays, also with cycles, and message ports that are in
    /// <paramref name="transfer"/>. The ArrayBuffers in <paramref name="transfer"/> are detached in this realm. A value that
    /// cannot be cloned (a function, a symbol, a DOM node or any other host object, a port or buffer twice in the transfer
    /// list, a detached buffer) throws a <see cref="Dom.DomException"/> named <c>DataCloneError</c> and nothing is detached.
    /// <paramref name="value"/> and the transfer entries are remote objects (by handle) or values, as for <see cref="CallFunction"/>.
    /// </summary>
    StructuredData Serialize(ScriptArgument value, IReadOnlyList<ScriptArgument>? transfer = null);

    /// <summary>
    /// The value of <paramref name="data"/> recreated in this realm (HTML StructuredDeserialize), possibly made by another
    /// realm on another thread; returned as <see cref="EvaluateValue"/> returns a value.
    /// </summary>
    ScriptValue Deserialize(StructuredData data, ScriptValueOptions options);

    /// <summary>The realm's debugger; null when its options named no <see cref="ScriptRealmOptions.Debugger"/> host.</summary>
    IScriptDebugger? Debugger => null;
}

/// <summary>An entry of a form's entry list (HTML 4.10.21.4): its name and value, and for a file input the chosen file (an empty one when none is chosen).</summary>
public sealed record ScriptFormEntry(string Name, string Value, SelectedFile? File);

/// <summary>
/// How a value comes back: by value as JSON, or as a handle in an object group (released together); with
/// <see cref="AwaitPromise"/> a promise is awaited first.
/// </summary>
public sealed record ScriptValueOptions(bool ReturnByValue = false, bool AwaitPromise = false, string? ObjectGroup = null);

/// <summary>
/// A value for a tool, as CDP's RemoteObject: its type (<c>"object"</c>, <c>"function"</c>, <c>"undefined"</c>,
/// <c>"string"</c>, <c>"number"</c>, <c>"boolean"</c>, <c>"symbol"</c>, <c>"bigint"</c>), subtype (<c>"null"</c>,
/// <c>"array"</c>, <c>"node"</c>, <c>"error"</c>, ...), class name, description, the value as JSON text (primitives and
/// values returned by value), a value JSON cannot hold (<c>"NaN"</c>, <c>"Infinity"</c>, <c>"-Infinity"</c>, <c>"-0"</c>,
/// <c>"1n"</c>), and the handle of a remote object.
/// </summary>
public sealed record ScriptValue(string Type, string? Subtype = null, string? ClassName = null, string? Description = null,
    string? Json = null, string? Unserializable = null, string? ObjectId = null);

/// <summary>
/// An argument (or <c>this</c>) of <see cref="IScriptRealm.CallFunction"/>: a remote object by its handle, a value as JSON
/// text, or a value JSON cannot hold; all null is <c>undefined</c>.
/// </summary>
public sealed record ScriptArgument(string? Json = null, string? Unserializable = null, string? ObjectId = null)
{
    public static ScriptArgument Undefined { get; } = new();
}

/// <summary>A property of a remote object: its name, its value and whether it is the object's own.</summary>
public sealed record ScriptProperty(string Name, ScriptValue Value, bool IsOwn, bool Enumerable, bool Configurable, bool Writable);

/// <summary>The value of an evaluation, or the exception it threw: its message and position, and the thrown value.</summary>
public sealed record ScriptEvaluation(ScriptValue? Value, ScriptError? Exception = null, ScriptValue? ExceptionValue = null);

/// <summary>
/// A host function callable from script. The arguments arrive as null (undefined and null), <see cref="bool"/>,
/// <see cref="double"/>, <see cref="string"/>, <see cref="ScriptCallback"/> (a function) or, for anything else, its string
/// conversion. The return value follows the types of <see cref="IScriptRealm.DefineGlobal"/>.
/// </summary>
public delegate object? ScriptFunction(IReadOnlyList<object?> arguments);

/// <summary>A script function the host keeps to call later through <see cref="IScriptRealm.Invoke"/>; opaque to the host.</summary>
public abstract class ScriptCallback
{
}

/// <summary>
/// A script: its text, the URL it came from, and the number of lines before it in that resource. For a module script,
/// <see cref="Url"/> is the requested URL (its key in the module map, and the URL errors name) and
/// <see cref="BaseUrl"/>, if set, the URL its relative imports resolve against: the response URL after a redirect.
/// </summary>
public sealed record ScriptSource(string Text, string Url, int LineOffset = 0, string? BaseUrl = null);

/// <summary>The outcome of an evaluation: <see cref="Error"/> is null on success.</summary>
public sealed record ScriptResult(ScriptError? Error)
{
    public static ScriptResult Success { get; } = new((ScriptError?)null);

    public bool Succeeded => Error is null;
}

/// <summary>
/// A script that did not finish: the message as a browser console shows it (for example
/// <c>"SyntaxError: Unexpected token"</c> or <c>"TypeError: x is not a function"</c>), the script stack as text, and the
/// position in the resource (line 1-based, line offset applied; 0 if unknown).
/// </summary>
public sealed record ScriptError(ScriptErrorKind Kind, string Message, string? Stack, string Url, int Line, int Column)
{
    /// <summary>
    /// The name of the error's constructor, as script sees it in <c>error.name</c>: <c>"SyntaxError"</c> for a script that
    /// does not parse, <c>"TypeError"</c>, <c>"ReferenceError"</c>, ... or a script's own error class for a thrown error,
    /// <c>"RangeError"</c> for the recursion limit. Null when the thrown value is no error object (for example
    /// <c>throw 1</c>) and for the time, statement and memory limits.
    /// </summary>
    public string? Name { get; init; }
}

public enum ScriptErrorKind
{
    /// <summary>The script does not parse.</summary>
    Syntax,

    /// <summary>The script threw (an Error or any other value) and nothing caught it.</summary>
    Runtime,

    /// <summary>The script ran into one of the <see cref="ScriptLimits"/> and was stopped.</summary>
    Limit,
}

/// <summary>
/// Limits per evaluation or callback, so a runaway script cannot freeze a page. Null switches a limit off.
/// </summary>
public sealed record ScriptLimits
{
    /// <summary>
    /// Default: 5 s per script, 30 s per WebAssembly call, no statement limit, 256 MB held, and no counted call depth: the
    /// depth is bounded by the thread's stack, with a catchable RangeError as in browsers (#1450).
    /// </summary>
    public static ScriptLimits Default { get; } = new();

    /// <summary>The time of a script, without the time of the WebAssembly code it calls (#1258).</summary>
    public TimeSpan? Timeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The WebAssembly time of one outermost call from a script into WebAssembly, without the scripts it calls in turn (#1258):
    /// longer than <see cref="Timeout"/>, so a .NET runtime starting on a busy machine is not stopped.
    /// </summary>
    public TimeSpan? WasmCallTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public long? MaxStatements { get; init; }

    /// <summary>
    /// The memory a script holds (#1450): what it kept since the evaluation or callback began, estimated from the heap after
    /// garbage collections and the thread's allocations since, not every byte it allocated; garbage does not count.
    /// </summary>
    public long? MaxMemoryBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>
    /// A counted call depth (null by default since #1450). Null: only the thread's stack bounds the depth, and deep recursion
    /// is a RangeError the page can catch. Set: in Script.Jint a hard limit that stops the script (ScriptErrorKind.Limit); in
    /// Script.IL a catchable RangeError.
    /// </summary>
    public int? MaxRecursionDepth { get; init; }
}

/// <summary>
/// What a new realm gets: the document URL (for <c>location.href</c>), the host side, the limits and the document its
/// DOM bindings work on.
/// </summary>
public sealed record ScriptRealmOptions(string DocumentUrl, IScriptHost Host)
{
    public ScriptLimits Limits { get; init; } = ScriptLimits.Default;

    /// <summary>
    /// The document of the realm: <c>document</c> in script, and the tree the bindings read and change directly (on the
    /// engine thread, without locks). Null: a realm without DOM (no <c>document</c> global).
    /// </summary>
    public Document? Document { get; init; }

    /// <summary>
    /// Set: the realm is an AudioWorkletGlobalScope (#1511, without <see cref="Document"/> and <see cref="Worker"/>):
    /// <c>registerProcessor</c>, <c>AudioWorkletProcessor</c>, <c>sampleRate</c>, <c>currentFrame</c>, <c>currentTime</c>,
    /// the event interfaces and MessagePort; no network interfaces.
    /// </summary>
    public ScriptAudioWorkletScope? AudioWorklet { get; init; }

    /// <summary>
    /// Set: the realm is a dedicated worker's global scope (without <see cref="Document"/>): <c>self</c> (no <c>window</c>),
    /// <c>name</c>, <c>postMessage</c>, <c>onmessage</c>, <c>close</c> and <c>importScripts</c>, the event interfaces and
    /// the network interfaces; messages to the scope arrive on <see cref="ScriptWorkerScope.Port"/>.
    /// </summary>
    public ScriptWorkerScope? Worker { get; init; }

    /// <summary>
    /// Canceled: the running script, callback or listener stops at once (<c>worker.terminate()</c>) and comes back as a
    /// <see cref="ScriptErrorKind.Limit"/>; every later one stops at once too.
    /// </summary>
    public CancellationToken Cancellation { get; init; }

    /// <summary>
    /// Set: the realm can be debugged (<see cref="IScriptRealm.Debugger"/>) and reports its scripts and pauses to this host.
    /// An engine may run scripts slower with a debugger, so the host names one only where it wants to debug.
    /// </summary>
    public IScriptDebugHost? Debugger { get; init; }

    /// <summary>
    /// Whether the realm is a secure context (Secure Contexts, <c>isSecureContext</c>): the host decides it from the
    /// document's or worker's URL (https, loopback, file). Only a secure context has <c>crypto.subtle</c>.
    /// </summary>
    public bool SecureContext { get; init; }

    /// <summary>
    /// Whether the realm is cross-origin isolated (<c>crossOriginIsolated</c>): the host decides it from the document's
    /// COOP and COEP headers, a worker inherits its owner's. Only an isolated realm has <c>SharedArrayBuffer</c> on its
    /// global object and may post one, as in Chrome.
    /// </summary>
    public bool CrossOriginIsolated { get; init; }
}

/// <summary>The kind of a script dialog (<see cref="IScriptHost.ShowDialog"/>).</summary>
public enum ScriptDialogKind { Alert, Confirm, Prompt }

/// <summary>
/// The answer to a script dialog: Accepted is OK (false: Cancel); Text is what <c>prompt</c> returns when accepted (null: an
/// empty string).
/// </summary>
public readonly record struct ScriptDialogAnswer(bool Accepted, string? Text);

/// <summary>The engine side the standard globals call into; implemented by Core on the engine's event loop.</summary>
/// <summary>
/// The identity values of <c>navigator</c> (<see cref="IScriptHost.Navigator"/>). <paramref name="Languages"/> is
/// <c>navigator.languages</c> (<c>navigator.language</c> is its first entry, #1295).
/// </summary>
public sealed record ScriptNavigator(string UserAgent, string AppVersion, string Platform, string? Oscpu, IReadOnlyList<string> Languages);

public interface IScriptHost
{
    /// <summary>A console call: the arguments formatted to one text, and the script position of the call (0 if unknown).</summary>
    void Console(ScriptConsoleLevel level, string text, string url, int line);

    /// <summary>
    /// <c>eval</c>, <c>new Function</c> and the other ways of compiling a string to code ask first (the document's Content
    /// Security Policy, 'unsafe-eval'): null allows it, else the message of the <c>EvalError</c> the call throws. The host
    /// reports the refusal itself.
    /// </summary>
    string? CheckStringCompilation() => null;

    /// <summary>
    /// An event handler attribute (<c>onclick="..."</c>) of <paramref name="element"/> is about to be compiled from
    /// <paramref name="source"/>: false blocks it (the document's Content Security Policy), the handler stays null. The host
    /// reports the refusal itself.
    /// </summary>
    bool AllowsEventHandlerAttribute(Element element, string source) => true;

    /// <summary>
    /// An outermost script, callback (timer, microtask, animation frame and the like) or event listener the host called ran from
    /// <paramref name="startTimestamp"/> to <paramref name="endTimestamp"/> (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>);
    /// <paramref name="scriptUrl"/> is its script's URL (for a listener or callback, the script that handed it over), null if
    /// unknown. For the page's performance counters (#1326); scripts inside a running script are part of its time.
    /// </summary>
    void ScriptRan(long startTimestamp, long endTimestamp, string? scriptUrl)
    {
    }

    /// <summary>
    /// As <see cref="ScriptRan(long, long, string?)"/>, with the part of the time the engine spent compiling (#1650):
    /// <paramref name="compileTicks"/> in <see cref="System.Diagnostics.Stopwatch"/> ticks (parsing, compiling the script and
    /// the functions called for the first time, the JIT), the rest ran. An engine without that split calls the other overload.
    /// </summary>
    void ScriptRan(long startTimestamp, long endTimestamp, string? scriptUrl, long compileTicks) =>
        ScriptRan(startTimestamp, endTimestamp, scriptUrl);

    /// <summary><c>setTimeout</c> (<paramref name="repeat"/> false) and <c>setInterval</c>; returns the timer id (above 0).</summary>
    int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat);

    /// <summary><c>clearTimeout</c> and <c>clearInterval</c>; unknown ids are ignored.</summary>
    void ClearTimer(int id);

    /// <summary>
    /// <c>queueMicrotask</c>: the callback runs at the next microtask checkpoint of the event loop. An engine with shared
    /// memory (Script.IL, #1469) also calls it from another thread: an <c>Atomics.notify</c> in another agent settles this
    /// realm's <c>Atomics.waitAsync</c> promise through it. A host whose realms share memory accepts that call from any thread.
    /// The host runs a realm's microtasks in the order they were queued and drops them only all at once (Core after a time
    /// limit); the engines rely on that to tell a dropped mutation observer notification (#1475).
    /// </summary>
    void QueueMicrotask(ScriptCallback callback);

    /// <summary>
    /// <c>element.matches(selectors)</c>: true if <paramref name="element"/> matches the selector list. Throws a
    /// <see cref="DomException"/> named <c>SyntaxError</c> if <paramref name="selectors"/> does not parse.
    /// </summary>
    bool MatchesSelector(Element element, string selectors);

    /// <summary>
    /// <c>querySelector</c>: the first element in tree order among the descendants of <paramref name="root"/> that matches,
    /// or null. Throws a <see cref="DomException"/> named <c>SyntaxError</c> if <paramref name="selectors"/> does not parse.
    /// </summary>
    Element? QuerySelector(Node root, string selectors);

    /// <summary>
    /// <c>querySelectorAll</c>: all descendants of <paramref name="root"/> that match, in tree order. Throws a
    /// <see cref="DomException"/> named <c>SyntaxError</c> if <paramref name="selectors"/> does not parse.
    /// </summary>
    IReadOnlyList<Element> QuerySelectorAll(Node root, string selectors);

    /// <summary>
    /// <c>innerHTML</c>, <c>outerHTML</c> and <c>insertAdjacentHTML</c>: <paramref name="markup"/> parsed with the HTML
    /// fragment parsing algorithm in <paramref name="context"/>, the nodes owned by the context's node document, in a new
    /// <see cref="DocumentFragment"/> that is not in any tree. Never throws on markup. Script elements in it never run.
    /// With <paramref name="allowDeclarativeShadowRoots"/> (<c>setHTMLUnsafe</c>) a <c>&lt;template shadowrootmode&gt;</c>
    /// attaches a declarative shadow root to its parent; without it (innerHTML and the others) it stays a template.
    /// </summary>
    DocumentFragment ParseFragment(string markup, Element context, bool allowDeclarativeShadowRoots = false);

    /// <summary>
    /// <c>Document.parseHTMLUnsafe</c>: <paramref name="html"/> parsed as a new HTML document (URL about:blank, not
    /// rendered, scripts never run), with declarative shadow roots.
    /// </summary>
    Document ParseHtmlUnsafe(string html);

    /// <summary>
    /// The HTML serialization of <paramref name="node"/>: its children only (<c>innerHTML</c>, a template's content for a
    /// template), or the node itself with them (<paramref name="includeNode"/>, <c>outerHTML</c>).
    /// </summary>
    string SerializeNode(Node node, bool includeNode);

    /// <summary>
    /// <c>getHTML</c>: the HTML serialization of the children of <paramref name="node"/> (an element or a shadow root), with
    /// each shadow host's shadow root as a <c>&lt;template shadowrootmode&gt;</c> first in the host when it is serializable
    /// and <paramref name="serializableShadowRoots"/> is set, or when it is one of <paramref name="shadowRoots"/>.
    /// </summary>
    string GetHtml(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots);

    /// <summary>
    /// <c>element.style</c>: the declarations of a declaration block (the text of a <c>style</c> attribute) as the cascade
    /// parses it, in source order. Declarations the CSS parser drops (an unknown property, an invalid value) are left out;
    /// a property declared twice keeps its last declaration.
    /// </summary>
    IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text);

    /// <summary>
    /// Whether a selector list parses as the cascade parses it (CSSOM <c>insertRule</c> and <c>selectorText</c>, #1452).
    /// </summary>
    bool IsValidSelector(string selectors) => true;

    /// <summary>
    /// The <c>document.domain</c> setter (HTML, with Chrome's restrictions, #1452): throws a <see cref="DomException"/>
    /// SecurityError when the value is not the document's host or a suffix of it that is not a public suffix; else, as pages
    /// are origin-keyed in Chrome, nothing changes.
    /// </summary>
    void SetDocumentDomain(Document document, string value) =>
        throw new DomException("SecurityError", "Failed to set the 'domain' property on 'Document': Assignment is forbidden.");

    /// <summary>
    /// The absolute URL a module specifier names, resolved against <paramref name="referrerUrl"/> (the URL of the importing
    /// module, or the document's URL for inline module scripts and classic scripts) and the document's import map; null if
    /// the specifier cannot be resolved (for example a bare specifier the import map does not name).
    /// </summary>
    string? ResolveModule(string specifier, string referrerUrl);

    /// <summary>
    /// The module script at <paramref name="url"/> (a URL <see cref="ResolveModule"/> gave), fetched by the host so the
    /// page's proxy, cookies and cache apply: its <see cref="ScriptSource.Url"/> is <paramref name="url"/>, its
    /// <see cref="ScriptSource.BaseUrl"/> the response URL after a redirect. Null if it could not be loaded (the host
    /// reports why), also when it did not arrive within the time left of the running script's time limit. Called on the
    /// engine thread while a module graph is evaluated, and blocks it until the module is there or the time is up.
    /// </summary>
    ScriptSource? LoadModule(string url);

    // Window and layout (#1173). Every query that needs style or layout first brings the dirty part of the document up to
    // date synchronously (style, then layout); lengths are CSS px.

    /// <summary>
    /// <c>getComputedStyle(element, pseudoElement)</c>: the computed value of every property as text (lengths in px, colours as
    /// <c>rgb()</c>/<c>rgba()</c>, keywords in CSS spelling), keyed by the property name in lower case with hyphens, and the
    /// custom properties as declared. <paramref name="pseudoElement"/> is null, <c>::before</c> or <c>::after</c>. Empty for an
    /// element without a computed style (not in the document, or display: none above it).
    /// </summary>
    IReadOnlyDictionary<string, string> GetComputedStyle(Element element, string? pseudoElement);

    /// <summary>
    /// <c>innerText</c> and <c>outerText</c> (#1403): the element's text as rendered (HTML, "rendered text collection steps":
    /// hidden content left out, block boundaries, <c>&lt;br&gt;</c> and table rows as line feeds, tabs between table cells, a
    /// blank line around <c>&lt;p&gt;</c>, white-space processing and text-transform applied); its text content when it is
    /// not being rendered (as without a layout).
    /// </summary>
    string GetInnerText(Element element) => element.TextContent ?? string.Empty;

    /// <summary>The layout of an element (<c>getClientRects</c>, <c>offset*</c>, <c>client*</c>, <c>scroll*</c>); null if it has no box.</summary>
    ElementLayout? GetElementLayout(Element element);

    /// <summary>
    /// The rectangles of the text a range selects (<c>Range.getClientRects</c>, #1383), viewport coordinates in CSS px: one
    /// per text fragment (so one per line of wrapped text), only the selected part of it. Empty without a layout.
    /// </summary>
    IReadOnlyList<Rect> GetRangeTextRects(Dom.Range range) => [];

    /// <summary>
    /// Sets the scroll offset of an element's scroll container (<c>scrollTop</c>/<c>scrollLeft</c>, <c>element.scrollTo</c>),
    /// clamped; for the document's root element (and the body in quirks mode) it scrolls the viewport. Ignored for an element
    /// that is no scroll container. <paramref name="behavior"/> is the call's <c>behavior</c> (#1292): smooth, or auto on a
    /// scroller with <c>scroll-behavior: smooth</c>, animates; a scroll snap container snaps (<paramref name="relative"/> for
    /// <c>scrollBy</c>, which snaps in its direction).
    /// </summary>
    void ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior = ScriptScrollBehavior.Auto,
        bool relative = false);

    /// <summary>
    /// <c>element.scrollIntoView</c>: scrolls the viewport so the element's border box starts at the top (or ends at the
    /// bottom), with the call's <c>behavior</c> as for <see cref="ScrollElement"/>.
    /// </summary>
    void ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior = ScriptScrollBehavior.Auto);

    /// <summary>The viewport: <c>innerWidth</c>, <c>innerHeight</c>, <c>devicePixelRatio</c>, <c>scrollX</c> and <c>scrollY</c>.</summary>
    ScriptViewport GetViewport();

    /// <summary>
    /// The element at a point of the viewport (CSS px), the topmost one the hit test finds; null outside the document or
    /// before its first layout (document.elementFromPoint).
    /// </summary>
    Element? ElementFromPoint(double x, double y) => null;

    /// <summary>
    /// <c>document.execCommand(command, showUI, value)</c> (#1421) on the realm's document: the editing command at the
    /// document's selection, with beforeinput and input at its editing host. False for an unsupported command, outside an
    /// editing host, or when a listener canceled the beforeinput.
    /// </summary>
    bool ExecCommand(string command, string value) => false;

    /// <summary>
    /// <c>queryCommandSupported</c>, <c>queryCommandEnabled</c>, <c>queryCommandState</c> and <c>queryCommandValue</c> (#1421):
    /// <paramref name="query"/> says which; the answer as text ("true"/"false" for the first three).
    /// </summary>
    string QueryCommand(EditingQuery query, string command) => query == EditingQuery.Value ? string.Empty : "false";

    /// <summary>
    /// <c>canvas.getContext('2d')</c>: the bitmap of a &lt;canvas&gt; element, created by the host at the canvas's width and
    /// height on the first call and kept with the element; the host paints it where the canvas is. Null where the host has
    /// no canvas backend (then getContext returns null).
    /// </summary>
    ICanvas2DSurface? GetCanvas2D(Element canvas) => null;

    /// <summary>navigator.gpu (#1219): the WebGPU backend; null where the host has none (requestAdapter() resolves to null).</summary>
    IGpu? Gpu => null;

    /// <summary>
    /// The <c>WebAssembly</c> global of window and worker realms (#1253): the engine that validates, compiles and instantiates
    /// modules. Null where the host has none: the realm defines no <c>WebAssembly</c> global.
    /// </summary>
    ManagedWebEngine.Wasm.IWasmEngine? Wasm => null;

    /// <summary>
    /// <c>WebAssembly.compile</c>, <c>instantiate</c> and the streaming variants: compiles <paramref name="bytes"/> with
    /// <see cref="Wasm"/> off the realm's thread and returns at once. The returned task holds the module, or faults with the
    /// <see cref="ManagedWebEngine.Wasm.WasmCompileError"/>. Once it is complete, the host runs <paramref name="completion"/> as a
    /// task of its own on the realm's thread (<see cref="IScriptRealm.Invoke"/>, then a microtask checkpoint), never inside the
    /// call that started it; the completion reads the outcome from the task. Not run when the realm is gone.
    /// </summary>
    Task<ManagedWebEngine.Wasm.IWasmModule> CompileWasm(byte[] bytes, ScriptCallback completion) =>
        throw new NotSupportedException("This host does not compile WebAssembly.");

    /// <summary>
    /// Every compilation of a WebAssembly module asks first (the document's Content Security Policy: 'wasm-unsafe-eval' or
    /// 'unsafe-eval'): null allows it, else the message of the <c>CompileError</c> it fails with. The host reports the refusal
    /// itself.
    /// </summary>
    string? CheckWasmCompilation() => null;

    /// <summary>
    /// <c>canvas.getContext('webgpu')</c>: the WebGPU context of a &lt;canvas&gt; element, created by the host at the canvas's
    /// size on the first call and kept with the element. Null without a WebGPU backend or when the canvas has a 2D context.
    /// </summary>
    IGpuCanvasContext? GetGpuCanvas(Element canvas) => null;

    /// <summary>The script took the WebGPU context's current texture: the next frame presents it, without a new layout.</summary>
    void GpuCanvasDrawn(Element canvas)
    {
    }

    /// <summary>
    /// <c>canvas.getContext('webgl')</c> (#1220): the WebGL context of a &lt;canvas&gt; element, created by the host with
    /// <paramref name="attributes"/> on the first call (later calls get the same context, resized to the canvas's current
    /// width and height). Null where the host has no WebGL backend, the platform has no GL, or the canvas has a 2D context.
    /// <paramref name="webgl2"/> asks for a WebGL 2 context (<c>getContext('webgl2')</c>, #1221), an <see cref="Gpu.IWebGl2Context"/>.
    /// </summary>
    Gpu.IWebGlContext? GetWebGl(Element canvas, Gpu.WebGlContextAttributes attributes, bool webgl2 = false) => null;

    /// <summary>The script drew on the canvas's bitmap: the next frame shows it, without a new layout.</summary>
    void CanvasDrawn(Element canvas)
    {
    }

    /// <summary>
    /// The pixels of an image source for <c>drawImage</c>, <c>createPattern</c> and <c>createImageBitmap</c>: a decoded
    /// &lt;img&gt;, a &lt;canvas&gt; (its current bitmap), or a &lt;video&gt; (its current frame, #1512). Null while the image is
    /// loading or broken, the video has no frame, or for other elements.
    /// </summary>
    Bitmap? GetCanvasImageSource(Element element) => null;

    /// <summary>A CSS colour as the color property takes it (fillStyle, strokeStyle, shadowColor); null if it does not parse.</summary>
    Color? ParseCanvasColor(string text) => null;

    /// <summary>
    /// The state of a &lt;video&gt; or &lt;audio&gt; element for HTMLMediaElement's attributes (#1202); null where the host
    /// has no media elements (then the attributes show the initial state).
    /// </summary>
    ScriptMediaState? GetMediaState(Element media) => null;

    /// <summary>
    /// A method or attribute setter of HTMLMediaElement: load, play, pause, a seek, volume, muted or a playback rate. The
    /// host changes the state at once and queues the events.
    /// </summary>
    void MediaCommand(Element media, ScriptMediaCommand command, double value)
    {
    }

    /// <summary>Whether the host shows a video in a Picture-in-Picture window (#1508); false where it has none.</summary>
    bool PictureInPictureSupported => false;

    /// <summary>
    /// Whether <paramref name="document"/> (the video's, or the one pictureInPictureEnabled is read on) is allowed to use the
    /// "picture-in-picture" feature (Permissions Policy, #1508).
    /// </summary>
    bool PictureInPictureAllowed(Document document) => false;

    /// <summary>The element of the document (or of its shadow roots' hosts) that is in Picture-in-Picture now, if any (#1508).</summary>
    Element? PictureInPictureElement(Document document) => null;

    /// <summary>
    /// Enters Picture-in-Picture with the video once the bindings' checks passed (#1508): takes the page's transient activation
    /// (none is needed when the video is in it already), leaves the previous element, fires enterpictureinpicture and returns
    /// the window; null when there was no activation (NotAllowedError).
    /// </summary>
    PictureInPictureWindow? RequestPictureInPicture(Element video) => null;

    /// <summary>Leaves Picture-in-Picture and fires leavepictureinpicture (#1508); false when no element of the document is in it.</summary>
    bool ExitPictureInPicture(Document document) => false;

    /// <summary><c>canPlayType</c>: "probably", "maybe" or "" as the media backend answers; "" without one.</summary>
    string CanPlayMediaType(string type) => string.Empty;

    /// <summary>
    /// WebCodecs' <c>isConfigSupported</c> (#1512): true if the media backend's codecs decode or encode <paramref name="config"/>
    /// on this system; false without codecs.
    /// </summary>
    bool IsCodecSupported(ManagedWebEngine.Media.MediaCodecConfig config) => false;

    /// <summary>
    /// A decoder or encoder of WebCodecs (#1512) for a supported <paramref name="config"/>: its outputs are queued, and
    /// <paramref name="onOutput"/> runs as a task (with no arguments) when there are new ones, which the realm takes with
    /// <see cref="IScriptCodec.TakeOutput"/>. Null where the host has no codecs or the configuration is not supported.
    /// </summary>
    IScriptCodec? CreateCodec(ManagedWebEngine.Media.MediaCodecConfig config, ScriptCallback onOutput) => null;

    /// <summary><c>MediaSource.isTypeSupported</c> (#1205): true if the media backend takes segments of the MIME type.</summary>
    bool IsMediaSourceTypeSupported(string type) => false;

    /// <summary>
    /// <c>new MediaSource()</c> (#1205): the host's media source, closed until a media element attaches it through an object
    /// URL. Its events ("sourceopen", "sourceended", "sourceclose") reach <paramref name="onEvent"/> as tasks, with the event
    /// type as the argument. Null where the host has no media elements (then MediaSource is still constructible but never opens).
    /// </summary>
    IScriptMediaSource? CreateMediaSource(ScriptCallback onEvent) => null;

    /// <summary><c>URL.createObjectURL(mediaSource)</c> (#1205): a new blob: URL a media element's src attaches the source with.</summary>
    string CreateObjectUrl(IScriptMediaSource source) => throw new NotSupportedException("Object URLs are not available.");

    /// <summary>
    /// <c>URL.createObjectURL(blob)</c> (#1272): a new blob: URL of the realm's document or worker for the blob's bytes and
    /// type, which fetch, XHR, images, links and navigations load until it is revoked or its document or worker ends.
    /// </summary>
    string CreateBlobUrl(byte[] bytes, string type) => throw new NotSupportedException("Object URLs are not available.");

    /// <summary><c>URL.revokeObjectURL(url)</c>: the URL no longer attaches its object (a MediaSource or a blob); unknown URLs are ignored.</summary>
    void RevokeObjectUrl(string url)
    {
    }

    /// <summary>
    /// <c>navigator.requestMediaKeySystemAccess</c> (EME, #1206): the first of the configurations the host's key system of
    /// that name supports, as EME's "get supported configuration" narrows it; null if there is no such key system or none fits.
    /// </summary>
    ScriptKeySystemConfiguration? RequestMediaKeySystemAccess(string keySystem, IReadOnlyList<ScriptKeySystemConfiguration> configurations) => null;

    /// <summary><c>MediaKeySystemAccess.createMediaKeys()</c>: the MediaKeys of the key system; null without one.</summary>
    IScriptMediaKeys? CreateMediaKeys(string keySystem) => null;

    /// <summary>
    /// <c>HTMLMediaElement.setMediaKeys</c>: the MediaKeys the element decrypts with, or null. <see cref="InvalidOperationException"/>
    /// if the MediaKeys are already used by another element (a QuotaExceededError for the page).
    /// </summary>
    void SetMediaKeys(Element media, IScriptMediaKeys? keys)
    {
    }

    /// <summary>
    /// <c>window.scrollTo</c> (and <c>scrollBy</c> with the current position added by the realm, <paramref name="relative"/>):
    /// clamped by the engine, with the call's <c>behavior</c> as for <see cref="ScrollElement"/>.
    /// </summary>
    void ScrollViewport(double x, double y, ScriptScrollBehavior behavior = ScriptScrollBehavior.Auto, bool relative = false);

    /// <summary>
    /// <c>requestAnimationFrame</c>: the callback runs once, in the next rendering update before the frame is painted, with
    /// the frame's time stamp (ms since the document's time origin) as its argument. Returns the id (above 0).
    /// </summary>
    int RequestAnimationFrame(ScriptCallback callback);

    /// <summary><c>cancelAnimationFrame</c>; unknown ids are ignored.</summary>
    void CancelAnimationFrame(int id);

    // The observers of the rendering update (#1245): IntersectionObserver and ResizeObserver keep their observations in the
    // host, which computes them in every rendering update after layout (HTML, "update the rendering") and calls the
    // observer's callback with the entries. Hosts without layout keep the defaults: nothing is ever observed.

    /// <summary>
    /// <c>new IntersectionObserver(callback, options)</c>: an observer with its root, root margin and thresholds (sorted,
    /// each 0 to 1). In every rendering update after layout the host computes each observed target's intersection with the
    /// root and calls <paramref name="callback"/> with one argument, the <see cref="ScriptIntersectionEntry"/> list (in the
    /// order the targets were observed), when a target crossed a threshold or started or stopped intersecting; the first
    /// update after <see cref="ObserveIntersection"/> always reports the target. Returns the observer's id (above 0).
    /// </summary>
    int CreateIntersectionObserver(ScriptIntersectionOptions options, ScriptCallback callback) => 0;

    /// <summary><c>observe(target)</c>; a target observed already is ignored.</summary>
    void ObserveIntersection(int observer, Element target)
    {
    }

    /// <summary><c>unobserve(target)</c>: its observation and its queued entries go.</summary>
    void UnobserveIntersection(int observer, Element target)
    {
    }

    /// <summary><c>disconnect()</c>: every observation and every queued entry of the observer go; it can observe again.</summary>
    void DisconnectIntersectionObserver(int observer)
    {
    }

    /// <summary><c>takeRecords()</c>: the observer's queued entries, which its callback then no longer gets.</summary>
    IReadOnlyList<ScriptIntersectionEntry> TakeIntersectionRecords(int observer) => [];

    /// <summary>
    /// <c>new ResizeObserver(callback)</c>. In every rendering update after layout the host gathers the observations whose
    /// box size changed since they last reported (a new observation always reports once) and calls
    /// <paramref name="callback"/> with one argument, the <see cref="ScriptResizeEntry"/> list, observer by observer in the
    /// order they were created; then it lays out again and repeats for the targets deeper in the tree than the shallowest
    /// one reported, as the Resize Observer spec does, and reports "ResizeObserver loop completed with undelivered
    /// notifications." to the console when changes remain. Returns the observer's id (above 0).
    /// </summary>
    int CreateResizeObserver(ScriptCallback callback) => 0;

    /// <summary><c>observe(target, { box })</c>; observing a target again replaces its box option.</summary>
    void ObserveResize(int observer, Element target, ScriptResizeBox box)
    {
    }

    /// <summary><c>unobserve(target)</c>.</summary>
    void UnobserveResize(int observer, Element target)
    {
    }

    /// <summary><c>disconnect()</c>: every observation of the observer goes.</summary>
    void DisconnectResizeObserver(int observer)
    {
    }

    /// <summary>
    /// <c>requestIdleCallback(callback, { timeout })</c>: the callback runs once, when the event loop has no other task
    /// before the next frame, with two arguments: false and the idle time left in ms (at most 50); or, once
    /// <paramref name="timeoutMilliseconds"/> passed (0 or less: no timeout), as a task of its own with true and 0. Returns
    /// the id (above 0).
    /// </summary>
    int RequestIdleCallback(ScriptCallback callback, double timeoutMilliseconds) => 0;

    /// <summary><c>cancelIdleCallback</c>; unknown ids are ignored.</summary>
    void CancelIdleCallback(int id)
    {
    }

    /// <summary>
    /// <c>matchMedia(query).matches</c>: true if the media query list matches the viewport now, evaluated as the cascade
    /// evaluates <c>@media</c>; a query that does not parse is <c>not all</c> (false).
    /// </summary>
    bool MatchMedia(string query);

    /// <summary>
    /// <c>img.currentSrc</c> (#1290): the absolute URL of the source the img shows, chosen from its src, srcset, sizes and
    /// picture; the empty string before one was chosen.
    /// </summary>
    string ImageCurrentSrc(Element img) => string.Empty;

    /// <summary>
    /// <c>form.requestSubmit(submitter)</c> (<paramref name="requested"/> true): the engine's submission with constraint
    /// validation (invalid events, the message bubble) and the submit event; <c>form.submit()</c> (false): the submission without
    /// either (HTML 4.10.21.3). The realm has checked <paramref name="submitter"/>.
    /// </summary>
    void SubmitForm(Element form, Element? submitter, bool requested)
    {
    }

    /// <summary><c>form.reset()</c> after its reset event was not canceled: the engine's reset of every control of the form (HTML 4.10.21.4).</summary>
    void ResetForm(Element form)
    {
    }

    /// <summary>
    /// The entry list of <paramref name="form"/> with <paramref name="submitter"/> (HTML 4.10.21.4), the same one a submission
    /// sends: <c>new FormData(form, submitter)</c>.
    /// </summary>
    IReadOnlyList<ScriptFormEntry> FormEntryList(Element form, Element? submitter) => [];

    /// <summary>
    /// <c>reportValidity()</c> of an invalid control whose invalid event was not canceled: the engine shows
    /// <paramref name="message"/> in its message bubble at the control and focuses it.
    /// </summary>
    void ReportValidity(Element control, string message)
    {
    }

    /// <summary>
    /// The URL of the document as script sees it in <c>location</c> and <c>document.URL</c>; it changes with
    /// <c>history.pushState</c> and fragment navigations.
    /// </summary>
    string DocumentUrl { get; }

    /// <summary><c>location.reload</c>: asks the host to load the document's URL again, replacing the current history entry.</summary>
    void Reload();

    /// <summary>
    /// <c>location.assign</c>, <c>replace</c> and setting <c>location.href</c> (already resolved against the
    /// document's URL). A URL that differs from the document's only in its fragment is a fragment navigation in the document
    /// (a new history entry, or the current one replaced, scrolled to the fragment, <c>hashchange</c> fired); anything else asks
    /// the host to load it (the engine never navigates the page on its own).
    /// </summary>
    void Navigate(string url, bool replace);

    /// <summary>
    /// <c>history.pushState</c> (<paramref name="replace"/> false) and <c>replaceState</c>: <paramref name="url"/> (resolved
    /// and same-origin, checked by the realm) becomes the document's URL and the host adds or replaces the history entry with
    /// <paramref name="state"/>, the state serialized as JSON (null for none).
    /// </summary>
    void PushHistory(string url, string? state, bool replace);

    /// <summary><c>history.go(delta)</c>, <c>back</c> (-1) and <c>forward</c> (1): the host moves through its history.</summary>
    void TraverseHistory(int delta);

    /// <summary>
    /// <c>alert</c>, <c>confirm</c> and <c>prompt</c> of a window (#1271): blocks until the host answered. Without a host that
    /// shows dialogs the defaults apply: alert OK, confirm false, prompt null.
    /// </summary>
    ScriptDialogAnswer ShowDialog(ScriptDialogKind kind, string message, string? defaultText) => new(kind == ScriptDialogKind.Alert, null);

    /// <summary>
    /// <c>print()</c> of a window (#1301): asks the host to print the document; returns at once. Without a host that prints,
    /// nothing happens.
    /// </summary>
    void Print()
    {
    }

    /// <summary>
    /// <c>new KeyframeEffect(target, keyframes, options)</c> of the Web Animations API (#1429): a keyframe effect on the
    /// document's animation engine. The keyframes' property names are CSS names (<c>background-color</c>), their values CSS
    /// text. Throws <see cref="ArgumentException"/> for an easing that does not parse (the realm's TypeError). Null without
    /// an animation engine (bindings without a browsing context).
    /// </summary>
    IScriptAnimationEffect? CreateKeyframeEffect(Element? target, IReadOnlyList<ScriptKeyframe> keyframes, ScriptEffectTiming timing) => null;

    /// <summary>
    /// <c>new Animation(effect)</c> (#1429): an idle animation on the document's timeline. Null without an animation engine.
    /// </summary>
    IScriptAnimation? CreateAnimation(IScriptAnimationEffect? effect) => null;

    /// <summary>
    /// <c>document.getAnimations()</c> and <c>element.getAnimations({subtree})</c> (#1429): the relevant animations whose
    /// effect targets <paramref name="root"/> (or, with <paramref name="subtree"/>, an element under it), the running CSS
    /// transitions and animations included, in composite order.
    /// </summary>
    IReadOnlyList<IScriptAnimation> GetAnimations(Node root, bool subtree) => [];

    /// <summary><c>document.timeline.currentTime</c> in ms (#1429); null when the document has no active timeline.</summary>
    double? AnimationTimelineTime => null;

    /// <summary><c>history.length</c>: the number of entries in the host's session history (1 until the host tells otherwise).</summary>
    int HistoryLength { get; }

    /// <summary><c>history.state</c> serialized as JSON, null for none.</summary>
    string? HistoryState { get; }

    /// <summary>
    /// The identity <c>navigator</c> shows (#1274): <c>userAgent</c> is exactly the User-Agent header of the document's
    /// requests, with <c>appVersion</c>, <c>platform</c> and <c>oscpu</c> (null: no <c>navigator.oscpu</c>) of that identity.
    /// </summary>
    ScriptNavigator Navigator { get; }

    /// <summary>
    /// <c>fetch</c> and <c>XMLHttpRequest</c>: sends <paramref name="request"/> through the page's resource loader (its
    /// cookies, cache and proxy apply; redirects are followed) and returns at once. The returned task holds the outcome: the
    /// <see cref="ScriptResponse"/> (any HTTP status), faulted for a network error, canceled after
    /// <paramref name="abort"/>. Once it is complete, the host runs <paramref name="completion"/> as a task of its own on the
    /// engine thread (<see cref="IScriptRealm.Invoke"/>, then a microtask checkpoint), never inside the call that started
    /// the request; the completion reads the outcome from the task. Not run when the realm is gone. Cross-origin requests
    /// are not restricted yet (CORS comes with the epic Security).
    /// </summary>
    Task<ScriptResponse> Fetch(ScriptRequest request, ScriptCallback completion, CancellationToken abort);

    /// <summary>
    /// WebAuthn (#1386): <c>navigator.credentials.create</c> or <c>get</c> with publicKey, or
    /// <c>PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable()</c>, of a document in a secure context. The
    /// host checks the options, builds the client data and asks the host's authenticator; it returns at once. The returned
    /// task holds the outcome: the <see cref="ScriptCredential"/>, faulted with a <see cref="ScriptCredentialException"/>
    /// (the DOMException to reject with), canceled after <paramref name="abort"/>. As with <see cref="Fetch"/> the host runs
    /// <paramref name="completion"/> on the engine thread once it is complete. Null: no WebAuthn here (the bindings reject
    /// NotAllowedError, and the availability is false).
    /// </summary>
    Task<ScriptCredential>? WebAuthn(ScriptCredentialRequest request, ScriptCallback completion, CancellationToken abort) => null;

    /// <summary>
    /// <c>navigator.clipboard</c> (#1423, a secure context's): null when the realm's document may read
    /// (<paramref name="read"/>) or write the clipboard now, else the NotAllowedError's message. Both need transient user
    /// activation and a top-level document or a same-origin frame; a cross-origin frame never may. Activation is not used up.
    /// </summary>
    string? ClipboardDenied(bool read) => "The clipboard is not available.";

    /// <summary><c>navigator.clipboard.write</c> and <c>writeText</c> after <see cref="ClipboardDenied"/>: the text and HTML go to the host's clipboard.</summary>
    void ClipboardWrite(string text, string html)
    {
    }

    /// <summary>
    /// <c>navigator.clipboard.read</c> and <c>readText</c> after <see cref="ClipboardDenied"/>: asks the host, which asks the
    /// person each time, and returns at once. The task holds the outcome (<see cref="ScriptClipboardData.Allowed"/> false: the
    /// person refused); as with <see cref="Fetch"/> the host runs <paramref name="completion"/> on the engine thread once it is
    /// complete. Null: no clipboard here.
    /// </summary>
    Task<ScriptClipboardData>? ClipboardRead(ScriptCallback completion) => null;

    /// <summary>
    /// <c>navigator.permissions.query</c> of a window (#1504) for <paramref name="name"/> ("camera", "microphone" or
    /// "display-capture"): returns at once; the task holds the state ("granted", "denied" or "prompt") and
    /// <paramref name="completion"/> runs as a task of its own once it is known. Null: no permissions (a worker).
    /// </summary>
    Task<string>? PermissionQuery(string name, ScriptCallback completion) => null;

    /// <summary>
    /// The realm's handler of permission changes (#1504): the host invokes <paramref name="onChange"/> as a task of its own
    /// with (name, state) when a new decision changed the state of a permission of the document's origin.
    /// </summary>
    void SetPermissionListener(ScriptCallback onChange)
    {
    }

    /// <summary>
    /// <c>navigator.mediaDevices.getUserMedia</c> of a window (#1506) with <paramref name="constraintsJson"/> (a MediaStreamConstraints
    /// object as JSON: audio and video, each false, true or a MediaTrackConstraints object): returns at once; the task holds the
    /// answer as JSON, <c>{"tracks":[…]}</c> (each with id, kind, label, settings, capabilities and constraints) or
    /// <c>{"error":name,"message":…,"constraint":…}</c> (NotAllowedError, NotFoundError, OverconstrainedError, NotReadableError),
    /// and <paramref name="completion"/> runs as a task of its own once it is known. Null: no media devices (a worker).
    /// </summary>
    Task<string>? GetUserMedia(string constraintsJson, ScriptCallback completion) => null;

    /// <summary>
    /// <c>navigator.mediaDevices.getDisplayMedia</c> of a window (#1515) with <paramref name="optionsJson"/> (a
    /// DisplayMediaStreamOptions object as JSON: video and audio): as <see cref="GetUserMedia"/>, the answer holds one video track
    /// whose settings have displaySurface and cursor, or an error (TypeError, InvalidStateError, NotAllowedError,
    /// NotReadableError). Null: no media devices (a worker).
    /// </summary>
    Task<string>? GetDisplayMedia(string optionsJson, ScriptCallback completion) => null;

    /// <summary>
    /// <c>enumerateDevices</c> (#1506): the cameras and microphones as a JSON array of MediaDeviceInfo (deviceId, kind, label,
    /// groupId); before the document was given a device, one entry per kind with empty ids and labels.
    /// </summary>
    string EnumerateMediaDevices() => "[]";

    /// <summary>
    /// A method of a getUserMedia track (#1506): "stop", "enable" or "disable" (answer <c>{}</c>), "describe" (the track's
    /// JSON), "clone" (the new track's JSON) or "apply" with <paramref name="argumentJson"/> the MediaTrackConstraints (the
    /// track's JSON, or <c>{"error":"OverconstrainedError","constraint":…}</c>; the track may switch to another device).
    /// An unknown or ended track answers <c>{"ended":true}</c>.
    /// </summary>
    string MediaTrackCommand(string trackId, string command, string argumentJson) => "{\"ended\":true}";

    /// <summary>
    /// The realm's handler of capture events (#1506): the host invokes <paramref name="onEvent"/> as a task of its own with
    /// ("devicechange", "") when the devices changed, and ("ended", track id) when a track ended without stop() (the host
    /// ended it, or its device went away).
    /// </summary>
    void SetMediaCaptureListener(ScriptCallback onEvent)
    {
    }

    /// <summary>
    /// <c>HTMLMediaElement.srcObject</c> (#1506): <paramref name="trackIds"/> are the live tracks of the MediaStream the element
    /// now shows (empty for a stream without them), null for no stream; the element loads again either way.
    /// </summary>
    void SetMediaSourceObject(Element media, IReadOnlyList<string>? trackIds)
    {
    }

    /// <summary>
    /// <c>document.fullscreenEnabled</c> (#1507): whether the realm's document may use fullscreen (the Permissions Policy's
    /// "fullscreen"; an iframe needs <c>allowfullscreen</c>).
    /// </summary>
    bool FullscreenEnabled => false;

    /// <summary>
    /// <c>element.requestFullscreen()</c> (#1507) for an element of the realm's document; returns at once. The task holds null
    /// once the element is fullscreen, else the TypeError's message (the host fired fullscreenerror before); as with
    /// <see cref="Fetch"/> the host runs <paramref name="completion"/> on the engine thread once it is complete. Null: no
    /// fullscreen here.
    /// </summary>
    Task<string?>? RequestFullscreen(Element element, ScriptCallback completion) => null;

    /// <summary><c>document.exitFullscreen()</c> (#1507): as <see cref="RequestFullscreen"/>, for leaving fullscreen.</summary>
    Task<string?>? ExitFullscreen(ScriptCallback completion) => null;

    /// <summary>
    /// <c>new AudioContext()</c> (#1510): a real-time context of the realm's document at <paramref name="sampleRate"/> (null: the
    /// engine's rate), rendered on an audio thread to the audio output. It starts "running" only where the autoplay rule
    /// allows it, else "suspended". The host invokes <paramref name="onStateChange"/> with the new state as a task of its own
    /// whenever the state changes, and <paramref name="onEnded"/> with a source node's id once it ended. Null: no Web Audio here.
    /// </summary>
    IScriptAudioContext? CreateAudioContext(float? sampleRate, ScriptCallback onStateChange, ScriptCallback onEnded) => null;

    /// <summary>
    /// <c>new OfflineAudioContext()</c> (#1510): a graph of <paramref name="channels"/> channels; <paramref name="onEnded"/> as
    /// with <see cref="CreateAudioContext"/>. Null: no Web Audio here.
    /// </summary>
    ManagedWebEngine.WebAudio.IAudioGraph? CreateOfflineAudioGraph(int channels, float sampleRate, ScriptCallback onEnded) => null;

    /// <summary>
    /// <c>startRendering()</c> (#1510): renders <paramref name="length"/> frames of <paramref name="graph"/> off the realm's
    /// thread; the task holds the planar channels, and the host runs <paramref name="completion"/> on the engine thread once it is complete.
    /// </summary>
    Task<float[][]>? RenderOfflineAudio(ManagedWebEngine.WebAudio.IAudioGraph graph, int length, ScriptCallback completion) => null;

    /// <summary>
    /// <c>decodeAudioData()</c> (#1510): decodes a whole audio file at <paramref name="sampleRate"/> off the realm's thread; the
    /// task holds the samples, or null when the format is not supported; <paramref name="completion"/> as with <see cref="Fetch"/>.
    /// </summary>
    Task<ManagedWebEngine.WebAudio.AudioBufferData?>? DecodeAudioData(byte[] data, float sampleRate, ScriptCallback completion) => null;

    /// <summary>
    /// <c>audioWorklet.addModule(url)</c> (#1511): loads the module and evaluates it in the AudioWorkletGlobalScope of
    /// <paramref name="graph"/>'s context, a realm without document on its rendering thread; the task holds null once done,
    /// else the error message; <paramref name="completion"/> as with <see cref="Fetch"/>. Null: no AudioWorklet here.
    /// </summary>
    Task<string?>? AddAudioWorkletModule(ManagedWebEngine.WebAudio.IAudioGraph graph, string url, ScriptCallback completion) => null;

    /// <summary>The parameters of the processor registered as <paramref name="name"/> in <paramref name="graph"/>'s worklet scope; null when none is.</summary>
    IReadOnlyList<ManagedWebEngine.WebAudio.AudioParamDescriptor>? AudioWorkletProcessor(ManagedWebEngine.WebAudio.IAudioGraph graph, string name) => null;

    /// <summary>
    /// <c>new AudioWorkletNode()</c> (#1511): the node with a new processor <paramref name="name"/> of the worklet scope, which
    /// gets <paramref name="data"/> (its options and its end of the node's port); <paramref name="onProcessorError"/> once its
    /// constructor or process() throws or hits a limit, after which the node is silent. Null: no AudioWorklet here.
    /// </summary>
    ManagedWebEngine.WebAudio.IAudioNode? CreateAudioWorkletNode(ManagedWebEngine.WebAudio.IAudioGraph graph, string name,
        ManagedWebEngine.WebAudio.AudioNodeOptions options, StructuredData data, ScriptCallback onProcessorError) => null;

    /// <summary>
    /// A MediaStreamAudioSourceNode or MediaStreamTrackAudioSourceNode (#1511) of the document's live audio track
    /// <paramref name="trackId"/> (getUserMedia) in <paramref name="graph"/>. Null: the document has no such track.
    /// </summary>
    ManagedWebEngine.WebAudio.IAudioNode? CreateAudioTrackSource(ManagedWebEngine.WebAudio.IAudioGraph graph, string trackId) => null;

    /// <summary>
    /// A MediaElementAudioSourceNode (#1511) of the document's media element <paramref name="element"/> in <paramref name="graph"/>:
    /// from then on the element's sound goes into the graph instead of the device. Null: the element has one already (or is no
    /// media element of this document).
    /// </summary>
    ManagedWebEngine.WebAudio.IAudioNode? CreateMediaElementSource(ManagedWebEngine.WebAudio.IAudioGraph graph, Element element) => null;

    /// <summary>
    /// A MediaStreamAudioDestinationNode (#1511) in <paramref name="graph"/> with <paramref name="channels"/> channels: the node,
    /// and in <paramref name="trackJson"/> its new live audio track of the document as the capture API describes a track
    /// (<see cref="MediaTrackCommand"/> works on it); the track carries what the node's input renders. Null: not here.
    /// </summary>
    ManagedWebEngine.WebAudio.IAudioNode? CreateAudioStreamDestination(ManagedWebEngine.WebAudio.IAudioGraph graph, int channels, out string? trackJson)
    {
        trackJson = null;
        return null;
    }

    /// <summary>
    /// Permissions Policy (#1425): the policy-controlled features the host knows (<c>document.featurePolicy.features()</c>),
    /// null where the realm's document has no policy (a worker; then <c>document.featurePolicy</c> is missing).
    /// </summary>
    IReadOnlyList<string>? PolicyFeatures => null;

    /// <summary>
    /// <c>document.featurePolicy.allowsFeature(feature, origin)</c> (#1425): whether the feature is enabled in the realm's
    /// document for <paramref name="origin"/> (a URL; null: the document's own origin). False for an unknown feature or a
    /// text that is no URL.
    /// </summary>
    bool AllowsFeature(string feature, string? origin) => false;

    // Workers and messaging (#1197).

    /// <summary>
    /// An uncaught error of a listener or callback the realm called itself (HTML "report the exception"): by default a console
    /// error (<c>"Uncaught "</c> and the message; a hit limit with its message only). In a worker it also fires the error
    /// event at the Worker object.
    /// </summary>
    void ReportError(ScriptError error) =>
        Console(ScriptConsoleLevel.Error, error.Kind == ScriptErrorKind.Limit ? error.Message : $"Uncaught {error.Message}", error.Url,
            error.Line);

    /// <summary>
    /// <c>new Worker(url, options)</c>: starts a dedicated worker for the script at <paramref name="url"/> (absolute, resolved by
    /// the realm) on a thread of its own, with a realm of its own. Its uncaught errors call <paramref name="onError"/> on this
    /// realm's thread (message, script URL, line, column) and its console calls reach the page's console under the worker's
    /// script URL. The returned worker's port is not started yet (<see cref="StartPort"/>).
    /// </summary>
    IScriptWorker StartWorker(string url, ScriptWorkerOptions options, ScriptCallback onError) =>
        throw new NotSupportedException("This host does not run workers.");

    /// <summary><c>new MessageChannel()</c>: two entangled ports, not started yet.</summary>
    (IScriptMessagePort Port1, IScriptMessagePort Port2) CreateMessageChannel() =>
        throw new NotSupportedException("This host has no message channels.");

    /// <summary>
    /// Starts delivering the messages of <paramref name="port"/> to this realm: each one (also those that arrived before)
    /// as a task of its own on this realm's thread, <see cref="IScriptRealm.Invoke"/> of <paramref name="onMessage"/> with the
    /// <see cref="StructuredData"/>, then a microtask checkpoint. Null stops delivering: messages wait until it is started
    /// again, in this realm or, after a transfer, in another one.
    /// </summary>
    void StartPort(IScriptMessagePort port, ScriptCallback? onMessage) =>
        throw new NotSupportedException("This host has no message channels.");

    /// <summary>
    /// <c>importScripts(url)</c> in a worker: the classic script at <paramref name="url"/>, fetched through the page's loader
    /// while the worker's thread waits (at most the time left of the running script's time limit); null if it could not be
    /// loaded.
    /// </summary>
    ScriptSource? ImportScript(string url) => null;

    /// <summary><c>close()</c> in a worker: the worker ends after the running task; nothing is delivered to it any more.</summary>
    void CloseWorker()
    {
    }

    /// <summary>
    /// <c>new BroadcastChannel(name)</c> (#1247): joins the channel <paramref name="name"/> of the document's (or worker's)
    /// origin. A message posted on the returned channel reaches every other open channel of the same name and origin in the
    /// engine (other pages, frames and workers, not the sender itself), in the order of posting: the host invokes
    /// <paramref name="onMessage"/> of each of them with the <see cref="StructuredData"/> as a task of its own on that realm's
    /// thread, then a microtask checkpoint. Nothing reaches a closed channel or a realm that is gone. A document or worker
    /// with an opaque origin reaches no other realm.
    /// </summary>
    IScriptBroadcastChannel OpenBroadcastChannel(string name, ScriptCallback onMessage) =>
        throw new NotSupportedException("This host has no broadcast channels.");

    /// <summary>
    /// The request of an <c>EventSource</c> (#1247): sends <paramref name="request"/> through the page's resource loader like
    /// <see cref="Fetch"/> (its cookies, proxy, CORS and redirects apply; never from the HTTP cache) and returns at once. The
    /// response body is not collected: the host reports it while the response is open by invoking
    /// <paramref name="onEvent"/>, each time as a task of its own on this realm's thread followed by a microtask checkpoint,
    /// never inside the call that started the request, in this order: ("response", status, content type or null) once the
    /// headers arrived, ("data", bytes as a binary string, one character per byte) for every chunk as it arrives, and at the
    /// end ("end") when the server closed the body, or ("error", text) for a network error or a failed CORS check. Nothing
    /// is invoked after <see cref="IScriptStream.Close"/> or when the realm is gone.
    /// </summary>
    IScriptStream FetchStream(ScriptRequest request, ScriptCallback onEvent) =>
        throw new NotSupportedException("This host cannot stream responses.");

    /// <summary>
    /// <c>new WebSocket(url, protocols)</c>: opens a connection to <paramref name="url"/> (absolute ws: or wss:, checked by the
    /// realm) offering <paramref name="protocols"/>, through the page's proxy with the page's cookies, and returns at once. The
    /// host reports what happens by invoking <paramref name="onEvent"/>, each time as a task of its own on the engine thread
    /// followed by a microtask checkpoint, never inside the call that opened the connection, in this order:
    /// ("open", subprotocol, extensions), then ("message", "text" or "binary", data) per message (binary data as a binary
    /// string, one character per byte) and ("sent", byte count) per message sent, and at the end ("error", text) when the
    /// connection failed or was lost, then ("close", code, reason, wasClean) once. Nothing is invoked when the realm is gone.
    /// </summary>
    IScriptWebSocket OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent);

    // Web storage and cookies (#1195).

    /// <summary>
    /// <c>localStorage</c> (<paramref name="session"/> false) or <c>sessionStorage</c> (true) of the document's origin; null
    /// when the document may not have one (an opaque origin other than a file: document, or an engine without storage), so
    /// the realm throws a SecurityError.
    /// </summary>
    IScriptStorage? GetStorage(bool session) => null;

    /// <summary>
    /// The realm's handler of storage events: the host invokes <paramref name="onStorage"/> as a task of its own on the engine
    /// thread, followed by a microtask checkpoint, when a script of another document of the same origin changed a storage area
    /// this document sees, with ("local" or "session", key, old value, new value, URL of the changing document); key, old
    /// and new value are null for <c>clear()</c>, the old value for a new item, the new value for a removed one.
    /// </summary>
    void SetStorageListener(ScriptCallback onStorage)
    {
    }

    /// <summary>
    /// <c>document.cookie</c>: the cookies of the document's URL a script may see (no HttpOnly ones) as "name=value" pairs
    /// joined with "; "; empty for a document without cookies (not http or https).
    /// </summary>
    string GetCookie() => string.Empty;

    /// <summary>
    /// <c>document.cookie = text</c>: stores <paramref name="text"/> like one Set-Cookie header of the document's URL, as a
    /// script (a cookie with HttpOnly, or one replacing an HttpOnly cookie, is ignored).
    /// </summary>
    void SetCookie(string text)
    {
    }

    // Windows and popups (#1270).

    /// <summary>
    /// <c>window.open(url, target, features)</c>: <paramref name="url"/> is absolute (resolved by the realm; "about:blank" for
    /// none), <paramref name="target"/> the target name ("_blank" when none was given), <paramref name="features"/> the features
    /// string as given. The host picks the window by the HTML rules (<c>_self</c>, <c>_parent</c>, <c>_top</c>, a named window,
    /// else a new one), navigates it and returns it; null when no window was opened: a popup blocked for lack of transient user
    /// activation (with a console warning), <c>noopener</c> or <c>noreferrer</c>, or a host without windows.
    /// </summary>
    IScriptWindow? OpenWindow(string url, string target, string features) => null;

    /// <summary>
    /// The realm's own window as other realms see it (the top-level page's window), so a message's <c>source</c> that is the
    /// realm itself becomes its global object; null in a frame and where the host has no windows.
    /// </summary>
    IScriptWindow? OwnWindow => null;

    /// <summary>
    /// <c>window.parent</c> (#1287): the window of the document that embeds this one. The realm's own window (<see cref="OwnWindow"/>)
    /// for a top-level document, the realm itself where the host has no windows (null); in a frame a window the realm sees through
    /// the restricted proxy of <see cref="IScriptWindow"/>: the documents of different frames live in realms of their own.
    /// </summary>
    IScriptWindow? ParentWindow => OwnWindow;

    /// <summary><c>window.top</c> (#1287): the top-level window of the frame tree; as <see cref="ParentWindow"/>, the realm's own window for a top-level document.</summary>
    IScriptWindow? TopWindow => OwnWindow;

    /// <summary><c>window.length</c> and <c>frames.length</c> (#1287): the number of iframes of the document.</summary>
    int FrameCount => 0;

    /// <summary>
    /// <c>iframe.contentWindow</c> (#1324): the window of the frame of <paramref name="iframe"/>, the restricted proxy of
    /// <see cref="IScriptWindow"/> whatever the frame's origin, the same object while the iframe keeps its frame (also after the
    /// frame navigated); null for an iframe that is not in this realm's document or has no frame, and for a host without frames.
    /// </summary>
    IScriptWindow? ContentWindow(Element iframe) => null;

    /// <summary>
    /// <c>window[index]</c> and <c>frames[index]</c> (#1324): the window of the document's <paramref name="index"/>-th frame in
    /// document order, the same object as <see cref="ContentWindow"/> of its iframe; null past <see cref="FrameCount"/> and for a
    /// host without frames.
    /// </summary>
    IScriptWindow? FrameAt(int index) => null;

    /// <summary>
    /// <c>window.frameElement</c> (#1287): the &lt;iframe&gt; element that embeds this document, when the document around it is
    /// of the same origin; null for a top-level document, a cross-origin frame and a host without frames.
    /// </summary>
    Element? FrameElement => null;

    /// <summary><c>window.opener</c>: the window that opened this one; null for none, after noopener or after <see cref="DisownOpener"/>.</summary>
    IScriptWindow? Opener => null;

    /// <summary><c>window.opener = null</c>: the window forgets its opener for good.</summary>
    void DisownOpener()
    {
    }

    /// <summary><c>window.name</c>: the name of the top-level window (a frame's own name in a frame); targets find a window by it.</summary>
    string WindowName
    {
        get => string.Empty;
        set { }
    }

    /// <summary>
    /// Starts delivering the messages posted to this realm's window (<c>postMessage</c> of another window, or its own): the host
    /// invokes <paramref name="onMessage"/> with the <see cref="StructuredData"/>, the sender's origin (serialized) and the
    /// sender's window (<see cref="IScriptWindow"/>, or null) as a task of its own on this realm's thread, then a microtask checkpoint.
    /// </summary>
    void ListenWindowMessages(ScriptCallback onMessage)
    {
    }

    // IndexedDB (#1196).

    /// <summary>
    /// The IndexedDB databases of the document's origin (keyed like <see cref="GetStorage"/>); null when the document may not
    /// have them (an opaque origin other than a file: document, or an engine without an IndexedDB backend), so
    /// <c>indexedDB.open</c> fails with a SecurityError.
    /// </summary>
    ManagedWebEngine.WebApi.IIndexedDbOrigin? GetIndexedDb() => null;
}

/// <summary>
/// A storage area of <see cref="IScriptHost.GetStorage"/>, used on the engine thread. Its changes reach the other documents
/// of the same origin as storage events.
/// </summary>
public interface IScriptStorage
{
    /// <summary>The keys in their order.</summary>
    IReadOnlyList<string> Keys { get; }

    /// <summary>The value of <paramref name="key"/>; null if there is none.</summary>
    string? GetItem(string key);

    /// <summary>Sets an item; false if the origin's quota does not allow it (nothing changes; the realm throws QuotaExceededError).</summary>
    bool SetItem(string key, string value);

    void RemoveItem(string key);

    void Clear();
}

/// <summary>
/// Another top-level window of the engine as a realm sees it (#1270): the WindowProxy of <c>window.open</c>,
/// <c>window.opener</c> and a message's <c>source</c>; also a frame's window (<c>parent</c>, <c>top</c>, #1287;
/// <c>iframe.contentWindow</c> and <c>frames[i]</c>, #1324). The host keeps one object per window and realm, so the realm can keep
/// identity. Used on the realm's thread.
/// </summary>
public interface IScriptWindow
{
    /// <summary><c>closed</c>: the window was closed (or its popup declined by the host, or the page is gone).</summary>
    bool Closed { get; }

    /// <summary>The window's name.</summary>
    string Name { get; }

    /// <summary>The window's own opener as this realm sees it; null for none.</summary>
    IScriptWindow? Opener { get; }

    /// <summary>
    /// <c>parent</c> of the window as this realm sees it (#1287): the window of the document around it, null for the window itself
    /// (a top-level window, or one the host does not link to a frame tree).
    /// </summary>
    IScriptWindow? Parent => null;

    /// <summary><c>top</c> of the window (#1287): the top-level window of its frame tree; null for the window itself.</summary>
    IScriptWindow? Top => null;

    /// <summary><c>length</c> of the window (#1324): the number of frames of its document; 0 where the host does not know it.</summary>
    int Length => 0;

    /// <summary>
    /// Whether the window is of the realm's own page's frame tree (#1325): a frame of it, its parent or its top-level window. Such
    /// a window gives full access while <see cref="SameOriginRealm"/> is there and throws a SecurityError for all but the
    /// restricted properties otherwise; another top-level window keeps the restricted proxy only. False by default.
    /// </summary>
    bool SamePage => false;

    /// <summary>
    /// The realm of the window's current document when that document is of the same origin as the realm's own document and runs
    /// in the same process (#1325): the realm reaches its document and global object then. Null otherwise (cross-origin, no
    /// document, a frame in another renderer, a host without frames). Asked on every access, since the window can navigate.
    /// </summary>
    IScriptRealm? SameOriginRealm => null;

    /// <summary><c>close()</c>: asks the host to close the window, if a script may close it (it was opened by a script).</summary>
    void Close();

    /// <summary><c>location.href = url</c> on the window: <paramref name="url"/> (absolute) loads in it.</summary>
    void Navigate(string url);

    /// <summary>
    /// <c>postMessage(message, targetOrigin)</c>: delivers <paramref name="data"/> to the window's document when its origin
    /// matches <paramref name="targetOrigin"/> (a serialized origin, or "*" for any); otherwise it is dropped.
    /// </summary>
    void PostMessage(StructuredData data, string targetOrigin);
}

/// <summary>A channel of <see cref="IScriptHost.OpenBroadcastChannel"/>, used on its realm's thread.</summary>
public interface IScriptBroadcastChannel
{
    /// <summary>Sends <paramref name="data"/> to the other open channels of the same name and origin.</summary>
    void PostMessage(StructuredData data);

    /// <summary>Leaves the channel: nothing is delivered to it any more; posting does nothing.</summary>
    void Close();
}

/// <summary>A streamed response of <see cref="IScriptHost.FetchStream"/>, used on its realm's thread.</summary>
public interface IScriptStream
{
    /// <summary>Aborts the request; no further event is reported.</summary>
    void Close();
}

/// <summary>A WebSocket connection of <see cref="IScriptHost.OpenWebSocket"/>, used on the engine thread.</summary>
public interface IScriptWebSocket
{
    /// <summary>Queues one message (UTF-8 text or binary) after the ones queued before; only once "open" was reported.</summary>
    void Send(bool text, byte[] data);

    /// <summary>
    /// Starts the closing handshake with <paramref name="code"/> (null: none) and <paramref name="reason"/> after the queued
    /// messages; before "open" it fails the connection instead ("error", then "close" 1006).
    /// </summary>
    void Close(int? code, string reason);
}

/// <summary>
/// The layout of an element for script, CSS px. ClientRects are the border boxes of its fragments relative to the viewport
/// (<c>getClientRects</c>; <c>getBoundingClientRect</c> is their union). OffsetParent is the nearest positioned ancestor (or the
/// body, or a table cell); Offset is the border box relative to the offset parent's padding edge (<c>offsetLeft</c>,
/// <c>offsetTop</c>, <c>offsetWidth</c>, <c>offsetHeight</c>). Client is the padding box without scrollbars relative to the
/// border box (<c>clientLeft</c>, <c>clientTop</c> are the border widths). ScrollLeft and ScrollTop are the scroll offset,
/// ScrollWidth and ScrollHeight the size of the scrollable overflow (at least the client size).
/// </summary>
public sealed record ElementLayout(Primitives.Rect[] ClientRects, Element? OffsetParent, Primitives.Rect Offset, Primitives.Rect Client,
    double ScrollLeft, double ScrollTop, double ScrollWidth, double ScrollHeight)
{
    public bool Equals(ElementLayout? other) =>
        other is not null && ClientRects.AsSpan().SequenceEqual(other.ClientRects) && OffsetParent == other.OffsetParent
        && Offset == other.Offset && Client == other.Client && ScrollLeft == other.ScrollLeft && ScrollTop == other.ScrollTop
        && ScrollWidth == other.ScrollWidth && ScrollHeight == other.ScrollHeight;

    public override int GetHashCode() => HashCode.Combine(ClientRects.Length, OffsetParent, Offset, Client, ScrollLeft, ScrollTop);
}

/// <summary>A length of IntersectionObserver's <c>rootMargin</c>: CSS px, or a percentage of the root's width or height.</summary>
public readonly record struct ScriptMarginLength(double Value, bool Percent);

/// <summary>
/// The options of an IntersectionObserver (#1245): its root (null for the implicit root, the top-level viewport; else the
/// document, whose viewport is the root, or an element), its root margin (top, right, bottom, left) and its thresholds,
/// sorted ascending, each from 0 to 1.
/// </summary>
public sealed record ScriptIntersectionOptions(Node? Root, ScriptMarginLength[] RootMargin, double[] Thresholds);

/// <summary>
/// An IntersectionObserverEntry: the target, the time (ms since the document's time origin), the root's intersection
/// rectangle with the root margin (null for the implicit root when the target's document is not same origin with the
/// top-level one), the target's border box and the visible part of it, all in the viewport coordinates of the target's
/// document, whether it intersects (also edge-adjacent), and the visible share of its area.
/// </summary>
public sealed record ScriptIntersectionEntry(Element Target, double Time, Rect? RootBounds, Rect BoundingClientRect,
    Rect IntersectionRect, bool IsIntersecting, double IntersectionRatio);

/// <summary>The box a ResizeObserver observation watches (the <c>box</c> option of <c>observe</c>).</summary>
public enum ScriptResizeBox
{
    ContentBox,
    BorderBox,
    DevicePixelContentBox,
}

/// <summary>
/// A ResizeObserverEntry: the target, its content rectangle (the content box, its origin at the padding's top left), and
/// the sizes of its border box, content box and content box in device pixels (CSS px, horizontal writing mode: width is
/// the inline size).
/// </summary>
public sealed record ScriptResizeEntry(Element Target, Rect ContentRect, Size BorderBoxSize, Size ContentBoxSize,
    Size DevicePixelContentBoxSize);

/// <summary>The <c>behavior</c> of a scroll call's options (CSSOM View 1, ScrollBehavior): auto follows the scroller's scroll-behavior.</summary>
public enum ScriptScrollBehavior
{
    Auto,
    Instant,
    Smooth,
}

/// <summary>The viewport for script, CSS px: its size, the device pixel ratio and the scroll position.</summary>
public readonly record struct ScriptViewport(double InnerWidth, double InnerHeight, double DevicePixelRatio, double ScrollX, double ScrollY);

/// <summary>
/// A request of <see cref="IScriptHost.Fetch"/>: the method (upper case for the standard methods), the absolute URL, the
/// request headers in order, the body bytes (empty for none) and the credentials mode.
/// </summary>
public sealed record ScriptRequest(string Method, string Url, IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body,
    ScriptCredentials Credentials);

/// <summary>
/// Whether a request sends cookies and stores the cookies of its response: never, only for a URL of the document's origin
/// (the default of <c>fetch</c>), or always (<c>credentials: 'include'</c>, <c>withCredentials</c>).
/// </summary>
public enum ScriptCredentials
{
    Omit,
    SameOrigin,
    Include,
}

/// <summary>
/// The response of <see cref="IScriptHost.Fetch"/>: the HTTP status and status text, the URL after redirects, whether a
/// redirect was followed, the response headers in order and the decoded body.
/// </summary>
public sealed record ScriptResponse(int Status, string StatusText, string Url, bool Redirected,
    IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body);

/// <summary>
/// One declaration of a declaration block: the property name (lower case; a custom property <c>--*</c> as written), the
/// value as written without <c>!important</c> (trimmed), and whether it was <c>!important</c>.
/// </summary>
public sealed record StyleDeclaration(string Property, string Value, bool Important);

public enum ScriptConsoleLevel
{
    Log,
    Info,
    Warn,
    Error,
    Debug,
}

/// <summary>The state of a media element as HTMLMediaElement reports it (#1202). Times in seconds.</summary>
public sealed record ScriptMediaState(int NetworkState, int ReadyState, bool Paused, bool Ended, bool Seeking, string CurrentSrc,
    double CurrentTime, double Duration, double PlaybackRate, double DefaultPlaybackRate, double Volume, bool Muted,
    int ErrorCode, string ErrorMessage, int VideoWidth, int VideoHeight, IReadOnlyList<double> Buffered);

/// <summary>
/// A MediaSource of <see cref="IScriptHost.CreateMediaSource"/> (#1205), used on the engine thread. The realm checks the
/// states the standard names (InvalidStateError) before it calls; the host throws <see cref="NotSupportedException"/> for a
/// type its backend does not take and <see cref="InvalidOperationException"/> for a call in the wrong state.
/// </summary>
public interface IScriptMediaSource
{
    /// <summary>"closed", "open" or "ended".</summary>
    string ReadyState { get; }

    /// <summary>NaN while closed or unknown.</summary>
    double Duration { get; set; }

    /// <summary>
    /// <c>addSourceBuffer(type)</c>: a source buffer whose events ("update", "updateend", "error") reach
    /// <paramref name="onEvent"/> as tasks, with the event type as the argument.
    /// </summary>
    IScriptSourceBuffer AddSourceBuffer(string type, ScriptCallback onEvent);

    void RemoveSourceBuffer(IScriptSourceBuffer buffer);

    /// <summary><c>endOfStream(error)</c>: <paramref name="error"/> is null, "network" or "decode".</summary>
    void EndOfStream(string? error);
}

/// <summary>
/// A WebCodecs decoder or encoder of <see cref="IScriptHost.CreateCodec"/> (#1512), used on the realm's thread. Its inputs go
/// to the media backend's codec in order; outputs, flush completions and an error come back in that order through
/// <see cref="TakeOutput"/>.
/// </summary>
public interface IScriptCodec
{
    void Decode(ManagedWebEngine.Media.EncodedMediaChunk chunk);

    void Encode(ManagedWebEngine.Media.CodecVideoFrame frame, bool keyFrame);

    void Encode(ManagedWebEngine.Media.CodecAudioData data);

    /// <summary><c>flush()</c>: an output with <see cref="ScriptCodecOutput.Flushed"/> <paramref name="id"/> follows the last output of the inputs before it.</summary>
    void Flush(int id);

    /// <summary><c>reset()</c>: drops the queued inputs, the outputs not taken yet and the pending flushes.</summary>
    void Reset();

    /// <summary><c>close()</c>: frees the codec; nothing is delivered after it.</summary>
    void Close();

    /// <summary>The next output, or null when there is none.</summary>
    ScriptCodecOutput? TakeOutput();
}

/// <summary>
/// An output of an <see cref="IScriptCodec"/>: a decoded frame or audio, an encoded chunk with the stream's decoder description
/// (empty without one), the id of a completed flush, or an error message (the codec is unusable then). One of them is set.
/// </summary>
public sealed record ScriptCodecOutput
{
    public ManagedWebEngine.Media.CodecVideoFrame? Frame { get; init; }

    public ManagedWebEngine.Media.CodecAudioData? Audio { get; init; }

    public ManagedWebEngine.Media.EncodedMediaChunk? Chunk { get; init; }

    public ReadOnlyMemory<byte> Description { get; init; }

    public int? Flushed { get; init; }

    public string? Error { get; init; }
}

/// <summary>A SourceBuffer of <see cref="IScriptMediaSource.AddSourceBuffer"/> (#1205), used on the engine thread.</summary>
public interface IScriptSourceBuffer
{
    /// <summary>True from an append or remove until its "updateend".</summary>
    bool Updating { get; }

    double TimestampOffset { get; set; }

    /// <summary>The buffered ranges as start, end pairs in seconds.</summary>
    IReadOnlyList<double> Buffered { get; }

    /// <summary><c>appendBuffer(data)</c>: "update" (or "error") and "updateend" follow as tasks.</summary>
    void AppendBuffer(byte[] data);

    /// <summary><c>remove(start, end)</c>: "update" and "updateend" follow as tasks.</summary>
    void Remove(double start, double end);

    /// <summary><c>abort()</c>: a running append stops without its events (the realm fires "abort" and "updateend").</summary>
    void Abort();
}

/// <summary>A media capability of a key system configuration (MediaKeySystemMediaCapability).</summary>
public sealed record ScriptMediaCapability(string ContentType, string Robustness);

/// <summary>A key system configuration (MediaKeySystemConfiguration) of EME, as the page passes it and as it is accepted.</summary>
public sealed record ScriptKeySystemConfiguration(string Label, IReadOnlyList<string> InitDataTypes,
    IReadOnlyList<ScriptMediaCapability> AudioCapabilities, IReadOnlyList<ScriptMediaCapability> VideoCapabilities,
    string DistinctiveIdentifier, string PersistentState, IReadOnlyList<string>? SessionTypes);

/// <summary>The MediaKeys of <see cref="IScriptHost.CreateMediaKeys"/> (EME, #1206), used on the engine thread.</summary>
public interface IScriptMediaKeys
{
    /// <summary>
    /// <c>createSession(type)</c>: a session whose events reach <paramref name="onEvent"/> as tasks, with the arguments type
    /// ("message", "keystatuseschange"), the message type and the message as a binary string; <see cref="NotSupportedException"/>
    /// for a session type the key system does not have.
    /// </summary>
    IScriptKeySession CreateSession(string sessionType, ScriptCallback onEvent);

    /// <summary><c>setServerCertificate</c>: false if the key system uses no server certificate.</summary>
    bool SetServerCertificate(byte[] certificate);
}

/// <summary>A MediaKeySession of <see cref="IScriptMediaKeys.CreateSession"/>, used on the engine thread.</summary>
public interface IScriptKeySession
{
    string SessionId { get; }

    /// <summary>The key ids and their MediaKeyStatus ("usable", "released", ...).</summary>
    IReadOnlyList<ScriptKeyStatus> KeyStatuses { get; }

    /// <summary>
    /// <c>generateRequest</c>: the license request follows as a "message" event. <see cref="ArgumentException"/> for
    /// initialization data that does not parse (a TypeError), <see cref="NotSupportedException"/> for an unsupported type.
    /// </summary>
    void GenerateRequest(string initDataType, byte[] initData);

    /// <summary><c>update</c>: the keys of the response; "keystatuseschange" follows. <see cref="ArgumentException"/> if it does not parse.</summary>
    void Update(byte[] response);

    /// <summary><c>close</c>: the keys are gone.</summary>
    void Close();

    /// <summary><c>remove</c>: the keys are dropped; "keystatuseschange" follows.</summary>
    void Remove();
}

/// <summary>A key id and its MediaKeyStatus.</summary>
public sealed record ScriptKeyStatus(byte[] KeyId, string Status);

/// <summary>The methods and setters of HTMLMediaElement that reach the host.</summary>
public enum ScriptMediaCommand : byte { Load, Play, Pause, Seek, Volume, Muted, PlaybackRate, DefaultPlaybackRate }

/// <summary>The WebAuthn operation of <see cref="IScriptHost.WebAuthn"/>.</summary>
public enum ScriptCredentialOperation
{
    Create,
    Get,
    IsUserVerifyingPlatformAuthenticatorAvailable,

    /// <summary>A get with <c>mediation: 'conditional'</c> (#1427): it waits for the person's choice in a webauthn field.</summary>
    ConditionalGet,

    /// <summary><c>PublicKeyCredential.isConditionalMediationAvailable()</c> (#1427).</summary>
    IsConditionalMediationAvailable,
}

/// <summary>
/// A WebAuthn call of a page (#1386): the publicKey member of its options as JSON, with every BufferSource as a base64url
/// string (challenge, user.id, the credential IDs); empty for the availability.
/// </summary>
/// <summary>The host's clipboard as <c>navigator.clipboard.read</c> got it (#1423): Allowed false when the person refused.</summary>
public sealed record ScriptClipboardData(bool Allowed, string Text, string Html, IReadOnlyList<SelectedFile> Files);

public sealed record ScriptCredentialRequest(ScriptCredentialOperation Operation, string OptionsJson);

/// <summary>
/// The outcome of a WebAuthn call (#1386): the credential's raw ID, the clientDataJSON, for create the attestation object,
/// the authenticator data in either case, for get the signature and user handle, the transports ("usb", "internal", ...),
/// the attachment, for create the public key as SubjectPublicKeyInfo (null for an algorithm the engine cannot express) and
/// its COSE algorithm, credProps' rk (null without), and for the availability call only Available.
/// </summary>
public sealed record ScriptCredential(byte[] RawId, byte[] ClientDataJson, byte[]? AttestationObject, byte[] AuthenticatorData,
    byte[]? Signature, byte[]? UserHandle, IReadOnlyList<string> Transports, string? Attachment, byte[]? PublicKey,
    int PublicKeyAlgorithm, bool? ResidentKey, bool Available = false);

/// <summary>A failed WebAuthn call: <see cref="Name"/> is the DOMException's name (NotAllowedError, SecurityError, ...).</summary>
public sealed class ScriptCredentialException(string name, string message) : Exception(message)
{
    public string Name { get; } = name;
}

/// <summary>Which of the queryCommand* methods asks (#1421).</summary>
public enum EditingQuery
{
    Supported,
    Enabled,
    State,
    Value,
}

/// <summary>
/// A real-time <c>AudioContext</c> the host keeps (#1510): its graph, its state ("suspended", "running", "closed"), its
/// latencies, and the state changes, each completing on the engine thread with the completion the bindings pass in.
/// </summary>
public interface IScriptAudioContext
{
    ManagedWebEngine.WebAudio.IAudioGraph Graph { get; }

    string State { get; }

    /// <summary>The seconds rendered so far (<c>currentTime</c>).</summary>
    double CurrentTime { get; }

    double BaseLatency { get; }

    double OutputLatency { get; }

    /// <summary><c>resume()</c>: completes once running; waits for the person's activation where the autoplay rule asks for it.</summary>
    Task Resume(ScriptCallback completion);

    Task Suspend(ScriptCallback completion);

    Task Close(ScriptCallback completion);
}

/// <summary>
/// The AudioWorkletGlobalScope of a realm (#1511, <see cref="ScriptRealmOptions.AudioWorklet"/>): the context's rate and clock,
/// where the realm reports <c>registerProcessor</c>, and how the host makes processors in it.
/// </summary>
public sealed class ScriptAudioWorkletScope(float sampleRate, Func<long> currentFrame,
    Action<string, IReadOnlyList<ManagedWebEngine.WebAudio.AudioParamDescriptor>> registered)
{
    public float SampleRate { get; } = sampleRate;

    /// <summary>The first frame of the quantum being rendered (<c>currentFrame</c>).</summary>
    public long CurrentFrame => currentFrame();

    /// <summary>The realm's <c>registerProcessor(name, ...)</c> succeeded with these parameters.</summary>
    public void Registered(string name, IReadOnlyList<ManagedWebEngine.WebAudio.AudioParamDescriptor> parameters) => registered(name, parameters);

    /// <summary>
    /// Set by the realm: constructs the processor registered as the name, with the node's options and port in the structured
    /// data, under the realm's limits; the processor, or the error of its constructor.
    /// </summary>
    public Func<string, StructuredData, (IScriptAudioProcessor? Processor, ScriptResult Result)>? CreateProcessor { get; set; }
}

/// <summary>An AudioWorkletProcessor of a worklet realm (#1511): its process() under the realm's limits.</summary>
public interface IScriptAudioProcessor
{
    /// <summary>
    /// Calls process(inputs, outputs, parameters) with copies of the samples and copies the outputs back; <paramref name="keepAlive"/>
    /// is its return value. A failed result: it threw or hit a limit.
    /// </summary>
    ScriptResult Process(float[][][] inputs, float[][][] outputs, IReadOnlyDictionary<string, float[]> parameters, out bool keepAlive);
}
