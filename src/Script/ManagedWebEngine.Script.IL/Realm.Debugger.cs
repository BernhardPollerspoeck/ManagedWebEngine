using System.Diagnostics;

namespace ManagedWebEngine.Script.IL;

/// <summary>The realm's side of the debugger (Debugger.cs, contracts.md 9.102 "debugger").</summary>
internal sealed partial class Realm
{
    private long _pausedAt;
    private long _deadlineDuringPause;

    /// <summary>The debugger of a realm with a debug host; null without one, and then no code has sequence points.</summary>
    public ILDebugger? DebugState { get; private set; }

    public IScriptDebugger? Debugger => DebugState;

    /// <summary>The realm's number, unique in the process: the first part of its handles and script ids.</summary>
    public int Number => _realmNumber;

    public ScriptValue DescribeForTool(object value, bool byValue, string? group) => Describe(value, byValue, group);

    /// <summary>
    /// An expression evaluated on a paused frame: eval code on the frame's environments (so assignments change its variables),
    /// without the page's string compilation check, and promises are not awaited.
    /// </summary>
    public ScriptEvaluation EvaluateInFrame(string expression, Env? env, ScriptValueOptions options)
    {
        var error = Execute(_options.DocumentUrl, () => CompileAndRunEval(expression, false, env, false, null), out var value, out var thrown);
        return error is not null
            ? new ScriptEvaluation(null, error, thrown is null ? null : Describe(thrown, false, options.ObjectGroup))
            : new ScriptEvaluation(Describe(value!, options.ReturnByValue, options.ObjectGroup));
    }

    /// <summary>A pause begins: the time the person looks at the paused page does not count against the time limit.</summary>
    public void SuspendLimits()
    {
        _pausedAt = Stopwatch.GetTimestamp();
        _deadlineDuringPause = _deadline;
        _deadline = long.MaxValue;
    }

    /// <summary>The pause ends: the deadline moves on by the time of the pause.</summary>
    public void ResumeLimits()
    {
        _deadline = _deadlineDuringPause == long.MaxValue ? long.MaxValue : _deadlineDuringPause + (Stopwatch.GetTimestamp() - _pausedAt);
    }

    /// <summary>The state of the limits of the paused job, while a tool's call runs under fresh ones.</summary>
    private (long Deadline, long Statements, long HeapBaseline, long AllocatedAtRecount, long Retained, int Collections,
        long NextForcedCollection, bool Measuring) SaveLimits() =>
        (_deadline, _statements, _heapBaseline, _allocatedAtRecount, _retained, _collections, _nextForcedCollection, _measuring);

    private void RestoreLimits((long Deadline, long Statements, long HeapBaseline, long AllocatedAtRecount, long Retained, int Collections,
        long NextForcedCollection, bool Measuring) limits) =>
        (_deadline, _statements, _heapBaseline, _allocatedAtRecount, _retained, _collections, _nextForcedCollection, _measuring) = limits;
}
