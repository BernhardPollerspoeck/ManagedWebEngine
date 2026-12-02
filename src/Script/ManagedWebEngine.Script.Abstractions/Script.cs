namespace ManagedWebEngine.Script;

/// <summary>A script engine: creates one realm (global object and its own heap) per document.</summary>
public interface IScriptEngine
{
    /// <summary>
    /// A new realm with the standard globals of this ticket's scope: <c>globalThis</c>, <c>window</c> and <c>self</c>
    /// (the global object), <c>console</c>, <c>setTimeout</c>, <c>setInterval</c>, <c>clearTimeout</c>,
    /// <c>clearInterval</c>, <c>queueMicrotask</c> and a read-only <c>location.href</c>. Console calls, timers and
    /// microtasks go to <see cref="ScriptRealmOptions.Host"/>; the realm never runs anything on its own.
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

/// <summary>A classic script: its text, the URL it came from, and the number of lines before it in that resource.</summary>
public sealed record ScriptSource(string Text, string Url, int LineOffset = 0);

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

/// <summary>What a new realm gets: the document URL (for <c>location.href</c>), the host side and the limits.</summary>
public sealed record ScriptRealmOptions(string DocumentUrl, IScriptHost Host)
{
    public ScriptLimits Limits { get; init; } = ScriptLimits.Default;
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
}

public enum ScriptConsoleLevel
{
    Log,
    Info,
    Warn,
    Error,
    Debug,
}
