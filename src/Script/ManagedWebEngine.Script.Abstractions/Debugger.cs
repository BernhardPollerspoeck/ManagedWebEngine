namespace ManagedWebEngine.Script;

// The debugger contract (#1212): scripts parsed, breakpoints by URL and line, pause on exceptions, pause, resume and steps, the
// paused state with call frames, scopes and remote objects, and evaluation on a frame. No type of an engine library leaks in, so
// another script engine (the own IL engine) can implement it. Lines and columns are 1-based, as in ScriptError; column 0 is
// "anywhere on the line". A realm gets a debugger when its options name a ScriptRealmOptions.Debugger host.

/// <summary>
/// The debugger of one realm, reached through <see cref="IScriptRealm.Debugger"/>. Every member runs on the realm's thread,
/// except <see cref="RequestPause"/>, which any thread may call.
/// </summary>
public interface IScriptDebugger
{
    /// <summary>Every script the realm parsed so far (classic scripts, modules, event handler code), in parse order.</summary>
    IReadOnlyList<ScriptInfo> Scripts { get; }

    /// <summary>
    /// Sets a breakpoint: the realm pauses before the first statement that starts on <paramref name="line"/> at or after
    /// <paramref name="column"/> (0: anywhere on the line) in a script of <paramref name="url"/>; if no statement starts on
    /// that line, before the first one on a later line. A breakpoint for a script that is not parsed yet waits for it.
    /// Setting the same breakpoint twice is the same as once.
    /// </summary>
    void SetBreakpoint(string url, int line, int column = 0);

    /// <summary>Removes the breakpoint set with these values; an unknown one is ignored.</summary>
    void RemoveBreakpoint(string url, int line, int column = 0);

    /// <summary>Removes every breakpoint.</summary>
    void ClearBreakpoints();

    /// <summary>Which thrown exceptions pause the realm before they are thrown; <see cref="ScriptExceptionPause.None"/> at first.</summary>
    ScriptExceptionPause PauseOnExceptions { get; set; }

    /// <summary>The realm pauses before the next statement it runs (the pause button). Thread-safe.</summary>
    void RequestPause();
}

/// <summary>
/// The host side of a realm's debugger (<see cref="ScriptRealmOptions.Debugger"/>), called on the realm's thread.
/// </summary>
public interface IScriptDebugHost
{
    /// <summary>The realm parsed a script, before it runs.</summary>
    void ScriptParsed(ScriptInfo script);

    /// <summary>
    /// The realm paused: the call blocks the script until it returns how to go on. While it runs the host may evaluate on the
    /// frames (<see cref="IScriptPause.EvaluateOnFrame"/>), read remote objects (<see cref="IScriptRealm.GetProperties"/>) and
    /// change breakpoints. The remote objects of the pause (object group <see cref="IScriptPause.ObjectGroup"/>) are released
    /// when it returns.
    /// </summary>
    ScriptResumeAction Paused(IScriptPause pause);
}

/// <summary>
/// A parsed script: its id (unique in the realm), the URL it came from (the document's URL for an inline script), its text and
/// the number of lines before it in that resource (its first line is <see cref="LineOffset"/> + 1).
/// </summary>
public sealed record ScriptInfo(string Id, string Url, string Source, int LineOffset);

/// <summary>A paused realm, valid only during <see cref="IScriptDebugHost.Paused"/>.</summary>
public interface IScriptPause
{
    ScriptPauseReason Reason { get; }

    /// <summary>The call frames, the innermost (where the realm stopped) first.</summary>
    IReadOnlyList<ScriptCallFrame> CallFrames { get; }

    /// <summary>
    /// The exception about to be thrown, for <see cref="ScriptPauseReason.Exception"/>; null otherwise, and null where the
    /// engine pauses before the <c>throw</c> statement evaluated its value (Jint).
    /// </summary>
    ScriptValue? Exception { get; }

    /// <summary>The object group of the remote objects of the pause.</summary>
    string ObjectGroup { get; }

    /// <summary>
    /// Evaluates an expression in a call frame (0 the innermost) with its scopes: the innermost frame in its own execution
    /// context (assignments change the variables), an outer frame on its variables as they are now (read only). A thrown
    /// exception comes back as <see cref="ScriptEvaluation.Exception"/>; promises are not awaited.
    /// </summary>
    ScriptEvaluation EvaluateOnFrame(int frameIndex, string expression, ScriptValueOptions options);
}

/// <summary>
/// A call frame: the function's name (empty for the top level of a script), the script and the position (1-based) where it
/// is, <c>this</c>, and its scope chain, innermost first.
/// </summary>
public sealed record ScriptCallFrame(string FunctionName, string ScriptId, string Url, int Line, int Column, ScriptValue This,
    IReadOnlyList<ScriptScope> Scopes);

/// <summary>A scope of a call frame: its kind and an object whose properties are its variables (a remote object).</summary>
public sealed record ScriptScope(ScriptScopeType Type, ScriptValue Object);

public enum ScriptScopeType { Global, Script, Local, Block, Catch, Closure, With, Eval, Module }

public enum ScriptPauseReason
{
    /// <summary>A breakpoint was hit.</summary>
    Breakpoint,

    /// <summary>A step ended.</summary>
    Step,

    /// <summary>A <c>debugger</c> statement.</summary>
    DebuggerStatement,

    /// <summary>An exception is about to be thrown (<see cref="IScriptDebugger.PauseOnExceptions"/>).</summary>
    Exception,

    /// <summary><see cref="IScriptDebugger.RequestPause"/>.</summary>
    Requested,
}

/// <summary>How a paused realm goes on.</summary>
public enum ScriptResumeAction
{
    /// <summary>Runs to the next breakpoint.</summary>
    Resume,

    /// <summary>Pauses at the next statement of this frame (or of a caller, when the frame returns).</summary>
    StepOver,

    /// <summary>Pauses at the next statement, also in a function called from this one.</summary>
    StepInto,

    /// <summary>Pauses at the next statement of the caller.</summary>
    StepOut,
}

/// <summary>
/// Which exceptions pause: none, those no <c>try</c> of the call stack catches, or all. The realm pauses before a
/// <c>throw</c> statement runs; errors the engine raises itself (a TypeError of a call) do not pause.
/// </summary>
public enum ScriptExceptionPause { None, Uncaught, All }
