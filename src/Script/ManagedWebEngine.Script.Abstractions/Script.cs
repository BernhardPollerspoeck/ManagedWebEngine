using ManagedWebEngine.Dom;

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

    /// <summary>Calls a callback the script handed to the host (a timer or microtask callback) under the same limits.</summary>
    ScriptResult Invoke(ScriptCallback callback);

    /// <summary>
    /// The registration point for host-defined globals (the later DOM bindings): defines <paramref name="name"/> on the
    /// global object. <paramref name="value"/> is null, a <see cref="bool"/>, an <see cref="int"/>, a <see cref="double"/>,
    /// a <see cref="string"/> or a <see cref="ScriptFunction"/>.
    /// </summary>
    void DefineGlobal(string name, object? value);
}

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
    /// <summary>Default: 5 s per script, no statement limit, 256 MB, a call depth of 256.</summary>
    public static ScriptLimits Default { get; } = new();

    public TimeSpan? Timeout { get; init; } = TimeSpan.FromSeconds(5);

    public long? MaxStatements { get; init; }

    public long? MaxMemoryBytes { get; init; } = 256L * 1024 * 1024;

    public int? MaxRecursionDepth { get; init; } = 256;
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
}

/// <summary>The engine side the standard globals call into; implemented by Core on the engine's event loop.</summary>
public interface IScriptHost
{
    /// <summary>A console call: the arguments formatted to one text, and the script position of the call (0 if unknown).</summary>
    void Console(ScriptConsoleLevel level, string text, string url, int line);

    /// <summary><c>setTimeout</c> (<paramref name="repeat"/> false) and <c>setInterval</c>; returns the timer id (above 0).</summary>
    int SetTimer(ScriptCallback callback, double delayMilliseconds, bool repeat);

    /// <summary><c>clearTimeout</c> and <c>clearInterval</c>; unknown ids are ignored.</summary>
    void ClearTimer(int id);

    /// <summary><c>queueMicrotask</c>: the callback runs at the next microtask checkpoint of the event loop.</summary>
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
    /// </summary>
    DocumentFragment ParseFragment(string markup, Element context);

    /// <summary>
    /// The HTML serialization of <paramref name="node"/>: its children only (<c>innerHTML</c>, a template's content for a
    /// template), or the node itself with them (<paramref name="includeNode"/>, <c>outerHTML</c>).
    /// </summary>
    string SerializeNode(Node node, bool includeNode);

    /// <summary>
    /// <c>element.style</c>: the declarations of a declaration block (the text of a <c>style</c> attribute) as the cascade
    /// parses it, in source order. Declarations the CSS parser drops (an unknown property, an invalid value) are left out;
    /// a property declared twice keeps its last declaration.
    /// </summary>
    IReadOnlyList<StyleDeclaration> ParseStyleDeclarations(string text);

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
}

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
