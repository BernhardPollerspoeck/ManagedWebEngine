namespace ManagedWebEngine.Host;

// The debugger messages (F12 Sources tab; the CDP Debugger domain can map to them later): the scripts of the page's top-level
// document, breakpoints by URL and line, pause on exceptions, pause, resume and steps, the paused state and evaluation on a
// call frame. Lines and columns are 1-based; column 0 is "anywhere on the line".
//
// While the page is paused its engine thread stays inside the script (the event loop runs no other task: no timers, input,
// rendering or navigation), but it still answers the debugger messages below, GetRemoteProperties, ReleaseRemoteObjects and
// EvaluateScript (evaluated on the innermost call frame); every other message waits until the script goes on.

// Host to engine

/// <summary>
/// Starts (true) or stops (false) the debugger of the page. Only a top-level document created while the debugger is on can be
/// debugged (the script engine runs slower and needs more memory then), so a page loaded before has to be reloaded. Starting
/// sends <see cref="DebuggerScriptParsed"/> for every script of a debuggable current document parsed so far, and for each later
/// one. Stopping removes every breakpoint, turns pausing on
/// exceptions off and resumes a paused page.
/// </summary>
public sealed record SetDebuggerEnabled(PageId Page, bool Enabled) : HostMessage(Page);

/// <summary>
/// Sets a breakpoint in the scripts of a URL: the page pauses before the first statement on the line (at or after the column);
/// it also applies to scripts parsed later and to the next document of the page, until it is removed.
/// </summary>
public sealed record SetBreakpoint(PageId Page, string Url, int Line, int Column) : HostMessage(Page);

/// <summary>Removes a breakpoint set with the same URL, line and column.</summary>
public sealed record RemoveBreakpoint(PageId Page, string Url, int Line, int Column) : HostMessage(Page);

/// <summary>Which exceptions pause the page before they are thrown.</summary>
public sealed record SetPauseOnExceptions(PageId Page, PauseOnExceptions State) : HostMessage(Page);

public enum PauseOnExceptions : byte { None, Uncaught, All }

/// <summary>Pauses the page before the next statement its scripts run.</summary>
public sealed record PauseScript(PageId Page) : HostMessage(Page);

/// <summary>Lets a paused page go on: run to the next breakpoint, or step over, into or out of the current function.</summary>
public sealed record ResumeScript(PageId Page, ResumeAction Action) : HostMessage(Page);

public enum ResumeAction : byte { Resume, StepOver, StepInto, StepOut }

/// <summary>
/// Evaluates an expression on a call frame of the paused page (0 the innermost); the answer is <see cref="ScriptEvaluated"/>
/// with the same RequestId. The result's remote objects live until the page resumes (or the object group is released).
/// </summary>
public sealed record EvaluateOnCallFrame(PageId Page, long RequestId, int FrameIndex, string Expression, string? ObjectGroup)
    : HostMessage(Page);

// Engine to host

/// <summary>
/// A script of the page's top-level document was parsed: its id (unique in the engine), the URL (the document's URL for an
/// inline script), its text and the number of lines before it in that resource.
/// </summary>
public sealed record DebuggerScriptParsed(PageId Page, string ScriptId, string Url, string Source, int LineOffset) : EngineMessage(Page);

/// <summary>
/// The page paused: why, its call frames (innermost first) with their scopes (flat, each with the index of its frame) and,
/// for an exception, the exception if it is known. The remote objects live until <see cref="DebuggerResumed"/>.
/// </summary>
public sealed record DebuggerPaused(PageId Page, PauseReason Reason, DebugCallFrame[] CallFrames, DebugScope[] Scopes, RemoteValue? Exception)
    : EngineMessage(Page)
{
    public bool Equals(DebuggerPaused? other) =>
        other is not null && base.Equals(other) && Reason == other.Reason && CallFrames.AsSpan().SequenceEqual(other.CallFrames)
        && Scopes.AsSpan().SequenceEqual(other.Scopes) && Exception == other.Exception;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Reason, CallFrames.Length, Scopes.Length);
}

public enum PauseReason : byte { Breakpoint, Step, DebuggerStatement, Exception, Requested }

/// <summary>A call frame: the function's name (empty at the top level of a script), the script, the position and <c>this</c>.</summary>
public readonly record struct DebugCallFrame(string FunctionName, string ScriptId, string Url, int Line, int Column, RemoteValue This);

/// <summary>A scope of the call frame FrameIndex, innermost first: its kind and the object that holds its variables.</summary>
public readonly record struct DebugScope(int FrameIndex, DebugScopeKind Kind, RemoteValue Object);

public enum DebugScopeKind : byte { Global, Script, Local, Block, Catch, Closure, With, Eval, Module }

/// <summary>The paused page goes on; the remote objects of the pause are gone.</summary>
public sealed record DebuggerResumed(PageId Page) : EngineMessage(Page);
