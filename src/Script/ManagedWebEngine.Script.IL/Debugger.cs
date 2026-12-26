namespace ManagedWebEngine.Script.IL;

// The debugger of the own engine (contracts.md 9.102 "debugger", #1497): a realm with a ScriptRealmOptions.Debugger host
// compiles its scripts with sequence points (Runtime.DebugStep before every statement, Runtime.DebugAt before every call), its
// script functions push a DebugFrame each, and the debugger decides at each sequence point whether to pause: a breakpoint, a
// step by the depth of the frame stack, a requested pause. A realm without a debug host compiles without any of it.

/// <summary>A script compiled with sequence points: its contract info and the points compiled so far (functions compile lazily).</summary>
internal sealed class DebugScript(ScriptInfo info)
{
    public ScriptInfo Info { get; } = info;

    public List<DebugPoint> Points { get; } = [];
}

/// <summary>
/// A sequence point: the start of a statement (or of a call) in the resource's lines (1-based) and columns (1-based), and whether
/// a <c>try</c> with a catch clause of its function encloses it (for pausing on uncaught exceptions).
/// </summary>
internal sealed class DebugPoint(DebugScript script, int line, int column, bool inTry)
{
    public DebugScript Script { get; } = script;

    public int Line { get; } = line;

    public int Column { get; } = column;

    public bool InTry { get; } = inTry;

    /// <summary>The breakpoint state as worked out at <see cref="Version"/> of the debugger's breakpoints.</summary>
    public bool Breakpoint;

    public int Version = -1;
}

/// <summary>A call frame of a realm with a debugger: its function (null for a script's top level), this, and where it is.</summary>
internal sealed class DebugFrame(ScriptFunctionObject? function, object thisValue)
{
    public ScriptFunctionObject? Function { get; } = function;

    public object This { get; } = thisValue;

    public DebugPoint? Point;

    public Env? Env;
}

/// <summary>The debugger of one realm of the own engine (<see cref="IScriptDebugger"/>).</summary>
internal sealed class ILDebugger(Realm realm, IScriptDebugHost host) : IScriptDebugger
{
    public Realm Realm { get; } = realm;

    private const string PauseGroup = "debugger-paused";

    private readonly List<ScriptInfo> _scripts = [];
    private readonly Dictionary<string, List<DebugScript>> _byUrl = new(StringComparer.Ordinal);
    private readonly HashSet<(string Url, int Line, int Column)> _breakpoints = [];
    private int _version;
    private int _lastScript;
    private ScriptResumeAction? _step;
    private int _stepDepth;
    private volatile bool _pauseRequested;
    private bool _paused;

    /// <summary>The frames of the running code, the outermost first.</summary>
    public List<DebugFrame> Frames { get; } = [];

    public IReadOnlyList<ScriptInfo> Scripts => _scripts;

    public ScriptExceptionPause PauseOnExceptions { get; set; }

    public void SetBreakpoint(string url, int line, int column = 0)
    {
        if (_breakpoints.Add((url, line, column)))
        {
            _version++;
        }
    }

    public void RemoveBreakpoint(string url, int line, int column = 0)
    {
        if (_breakpoints.Remove((url, line, column)))
        {
            _version++;
        }
    }

    public void ClearBreakpoints()
    {
        _breakpoints.Clear();
        _version++;
    }

    public void RequestPause() => _pauseRequested = true;

    /// <summary>A classic script is about to be compiled: the host learns it.</summary>
    public DebugScript Parsed(string url, string text, int lineOffset)
    {
        var script = new DebugScript(new ScriptInfo($"{Realm.Number}.{++_lastScript}", url, text, lineOffset));
        _scripts.Add(script.Info);
        if (!_byUrl.TryGetValue(url, out var list))
        {
            _byUrl[url] = list = [];
        }

        list.Add(script);
        host.ScriptParsed(script.Info);
        return script;
    }

    /// <summary>A sequence point compiled: breakpoints are worked out again with it.</summary>
    public static DebugPoint NewPoint(DebugScript script, Parser.SourcePosition position, bool inTry)
    {
        var point = new DebugPoint(script, position.Line + script.Info.LineOffset, position.Column + 1, inTry);
        script.Points.Add(point);
        return point;
    }

    // ----- At run time -----

    public void Enter(ScriptFunctionObject? function, object thisValue) => Frames.Add(new DebugFrame(function, thisValue));

    public void Exit()
    {
        if (Frames.Count > 0)
        {
            Frames.RemoveAt(Frames.Count - 1);
        }
    }

    /// <summary>Drops the frames a job left behind when it ended abruptly (a limit, an internal error).</summary>
    public void TrimFrames(int count)
    {
        if (Frames.Count > count)
        {
            Frames.RemoveRange(count, Frames.Count - count);
        }
    }

    /// <summary>A call: the frame's position is the call's, for the call stack while the callee runs.</summary>
    public void At(DebugPoint point)
    {
        if (Frames.Count > 0)
        {
            Frames[^1].Point = point;
        }
    }

    /// <summary>Before a statement: the frame moves there, and the realm pauses if anything says so.</summary>
    public void Step(DebugPoint point, Env? env)
    {
        if (Frames.Count == 0)
        {
            return;
        }

        var frame = Frames[^1];
        frame.Point = point;
        frame.Env = env;
        if (_paused)
        {
            return;
        }

        ScriptPauseReason? reason = null;
        if (_pauseRequested)
        {
            reason = ScriptPauseReason.Requested;
        }
        else if (IsBreakpoint(point))
        {
            reason = ScriptPauseReason.Breakpoint;
        }
        else if (_step is { } step && (step == ScriptResumeAction.StepInto
            || (step == ScriptResumeAction.StepOver && Frames.Count <= _stepDepth)
            || (step == ScriptResumeAction.StepOut && Frames.Count < _stepDepth)))
        {
            reason = ScriptPauseReason.Step;
        }

        if (reason is { } why)
        {
            Pause(why, null);
        }
    }

    /// <summary>A <c>debugger</c> statement.</summary>
    public void DebuggerStatement(DebugPoint point, Env? env)
    {
        if (Frames.Count == 0 || _paused)
        {
            return;
        }

        Frames[^1].Point = point;
        Frames[^1].Env = env;
        Pause(ScriptPauseReason.DebuggerStatement, null);
    }

    /// <summary>A <c>throw</c> statement with its value, before it throws.</summary>
    public void Throw(object value)
    {
        if (PauseOnExceptions == ScriptExceptionPause.None || _paused || Frames.Count == 0)
        {
            return;
        }

        if (PauseOnExceptions == ScriptExceptionPause.Uncaught && Frames.Any(f => f.Point?.InTry == true))
        {
            return;
        }

        Pause(ScriptPauseReason.Exception, value);
    }

    private bool IsBreakpoint(DebugPoint point)
    {
        if (_breakpoints.Count == 0)
        {
            return false;
        }

        if (point.Version != _version)
        {
            point.Breakpoint = _breakpoints.Any(b => b.Url == point.Script.Info.Url && Resolves(b.Line, b.Column, point));
            point.Version = _version;
        }

        return point.Breakpoint;
    }

    /// <summary>
    /// Whether a breakpoint at (line, column) resolves to the point: the first statement starting on that line at or after the
    /// column; on a line without one, the first statement of a later line (among the points compiled so far).
    /// </summary>
    private static bool Resolves(int line, int column, DebugPoint point)
    {
        if (point.Line < line || (point.Line == line && point.Column < column))
        {
            return false;
        }

        foreach (var other in point.Script.Points)
        {
            var afterBreakpoint = other.Line > line || (other.Line == line && other.Column >= column);
            var beforePoint = other.Line < point.Line || (other.Line == point.Line && other.Column < point.Column);
            if (afterBreakpoint && beforePoint)
            {
                return false;
            }
        }

        return true;
    }

    private void Pause(ScriptPauseReason reason, object? exception)
    {
        _pauseRequested = false;
        _step = null;
        _paused = true;
        var depth = Frames.Count;
        ScriptResumeAction action;
        Realm.SuspendLimits();
        try
        {
            var pause = new PausedState(this, reason, exception);
            action = host.Paused(pause);
        }
        finally
        {
            _paused = false;
            Realm.ResumeLimits();
            Realm.ReleaseObjectGroup(PauseGroup);
        }

        if (action != ScriptResumeAction.Resume)
        {
            _step = action;
            _stepDepth = depth;
        }
    }

    // ----- The paused state -----

    private sealed class PausedState : IScriptPause
    {
        private readonly ILDebugger _debugger;
        private readonly List<DebugFrame> _frames;

        public PausedState(ILDebugger debugger, ScriptPauseReason reason, object? exception)
        {
            _debugger = debugger;
            Reason = reason;
            _frames = Enumerable.Reverse(debugger.Frames).ToList();
            var realm = debugger.Realm;
            Exception = exception is null ? null : realm.DescribeForTool(exception, false, PauseGroup);
            CallFrames = _frames.Select(Frame).ToList();
        }

        public ScriptPauseReason Reason { get; }

        public IReadOnlyList<ScriptCallFrame> CallFrames { get; }

        public ScriptValue? Exception { get; }

        public string ObjectGroup => PauseGroup;

        public ScriptEvaluation EvaluateOnFrame(int frameIndex, string expression, ScriptValueOptions options)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frameIndex, _frames.Count);
            var frame = _frames[frameIndex];
            return _debugger.Realm.EvaluateInFrame(expression, frame.Env, options with { ObjectGroup = options.ObjectGroup ?? PauseGroup });
        }

        private ScriptCallFrame Frame(DebugFrame frame)
        {
            var realm = _debugger.Realm;
            var point = frame.Point;
            var scopes = new List<ScriptScope>();
            var sawFunction = false;
            for (var env = frame.Env; env is not null; env = env.Parent)
            {
                if (env.Scope is not { } scope)
                {
                    continue;
                }

                var names = scope.Names.Where(n => !n.Key.StartsWith('%')).ToList();
                if (env.Parent is null && !scope.VarScope)
                {
                    // The script's own environment: only its this.
                    continue;
                }

                // The function's own environment is its Local scope, environments inside it are blocks, those around it closures.
                ScriptScopeType type;
                if (env.With is not null)
                {
                    type = ScriptScopeType.With;
                }
                else if (sawFunction)
                {
                    type = ScriptScopeType.Closure;
                }
                else if (scope.VarScope && frame.Function is not null)
                {
                    type = ScriptScopeType.Local;
                    sawFunction = true;
                }
                else
                {
                    type = ScriptScopeType.Block;
                }

                if (type == ScriptScopeType.With)
                {
                    scopes.Add(new ScriptScope(type, realm.DescribeForTool(env.With!, false, PauseGroup)));
                    continue;
                }

                var variables = new JsObject(realm.ObjectPrototype);
                foreach (var (name, (index, _, _)) in names)
                {
                    if (index < env.Slots.Length && env.Slots[index] is { } value and not Hole)
                    {
                        variables.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));
                    }
                }

                if (env.Extra is { } extra)
                {
                    foreach (var (name, value) in extra)
                    {
                        variables.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));
                    }
                }

                scopes.Add(new ScriptScope(type, realm.DescribeForTool(variables, false, PauseGroup)));
            }

            if (realm.GlobalLexicals.Count > 0)
            {
                var lexicals = new JsObject(realm.ObjectPrototype);
                foreach (var (name, binding) in realm.GlobalLexicals)
                {
                    if (binding.Value is not Hole)
                    {
                        lexicals.DefineOwn(name, new PropertySlot(binding.Value, PropertyFlags.All));
                    }
                }

                scopes.Add(new ScriptScope(ScriptScopeType.Script, realm.DescribeForTool(lexicals, false, PauseGroup)));
            }

            scopes.Add(new ScriptScope(ScriptScopeType.Global, realm.DescribeForTool(realm.GlobalObject, false, PauseGroup)));
            var info = point?.Script.Info;
            return new ScriptCallFrame(frame.Function?.Template.Name ?? string.Empty, info?.Id ?? string.Empty, info?.Url ?? string.Empty, point?.Line ?? 0, point?.Column ?? 0,
                realm.DescribeForTool(frame.This, false, PauseGroup), scopes);
        }
    }
}
