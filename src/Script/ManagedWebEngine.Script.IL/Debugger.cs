namespace ManagedWebEngine.Script.IL;

// The debugger of the own engine (contracts.md 9.102 "debugger", #1497): a realm with a ScriptRealmOptions.Debugger host
// compiles its scripts and modules with sequence points (Runtime.DebugStep before every statement, Runtime.DebugAt before every
// call), its script functions push a DebugFrame each, and the debugger decides at each sequence point whether to pause: a
// breakpoint, a step by the depth of the frame stack, a requested pause, a thrown exception. A realm without a debug host
// compiles without any of it.

/// <summary>A script compiled with sequence points: its contract info and where its statements start.</summary>
internal sealed class DebugScript(ScriptInfo info, Parser.Program program)
{
    // The properties of each node type that hold nodes, for the walk that finds the statement starts.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, System.Reflection.PropertyInfo[]> s_children = new();

    public ScriptInfo Info { get; } = info;

    /// <summary>The lines of the resource the script covers: a breakpoint outside them belongs to another script of the URL.</summary>
    public (int First, int Last) Lines { get; } = (info.LineOffset + 1, info.LineOffset + 1 + info.Source.Count(c => c == '\n'));

    /// <summary>A parser position as the debugger counts it: the resource's line (1-based) and a 1-based column.</summary>
    public (int Line, int Column) Position(Parser.SourcePosition position) => (position.Line + Info.LineOffset, position.Column + 1);

    /// <summary>
    /// The starts of every statement that gets a sequence point (in the resource's lines, 1-based columns), sorted: a
    /// breakpoint resolves to the first at or after it, also in functions that are not compiled yet.
    /// </summary>
    public List<(int Line, int Column)> StatementStarts => _starts ??= Starts(program);

    private List<(int Line, int Column)>? _starts;

    private List<(int Line, int Column)> Starts(Parser.Program program)
    {
        var starts = new List<(int Line, int Column)>();
        var pending = new Stack<object>();
        pending.Push(program);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is System.Collections.IEnumerable list and not string)
            {
                foreach (var item in list)
                {
                    if (item is not null)
                    {
                        pending.Push(item);
                    }
                }

                continue;
            }

            if (current is not Parser.Node node)
            {
                continue;
            }

            // The compiler gives a module's import and export declarations no point of their own (an exported declaration has one).
            if (node is Parser.Statement and not (Parser.BlockStatement or Parser.EmptyStatement or Parser.DebuggerStatement
                or Parser.ImportDeclaration or Parser.ExportNamedDeclaration or Parser.ExportDefaultDeclaration or Parser.ExportAllDeclaration))
            {
                starts.Add(Position(node.Start));
            }

            var properties = s_children.GetOrAdd(node.GetType(), type => type.GetProperties()
                .Where(p => p.GetIndexParameters().Length == 0 && (typeof(Parser.Node).IsAssignableFrom(p.PropertyType)
                    || typeof(Parser.IFunction).IsAssignableFrom(p.PropertyType)
                    || (p.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType)
                        && p.PropertyType.IsGenericType)))
                .ToArray());
            foreach (var property in properties)
            {
                if (property.GetValue(node) is { } child)
                {
                    pending.Push(child);
                }
            }
        }

        starts.Sort();
        return starts;
    }
}

/// <summary>
/// A sequence point: the start of a statement (or of a call) in the resource's lines (1-based) and columns (1-based), and whether
/// a <c>try</c> with a catch clause of its function encloses it (for pausing on uncaught exceptions).
/// </summary>
internal sealed class DebugPoint(DebugScript script, int line, int column, bool inTry, CallSite site)
{
    public DebugScript Script { get; } = script;

    /// <summary>The same place as a call site of Error.prototype.stack (Realm.Frames.cs).</summary>
    public CallSite Site { get; } = site;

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
    private const string PauseGroup = "debugger-paused";

    private readonly List<ScriptInfo> _scripts = [];
    private readonly HashSet<(string Url, int Line, int Column)> _breakpoints = [];
    private int _version;
    private int _lastScript;
    private ScriptResumeAction? _step;
    private int _stepDepth;
    private volatile bool _pauseRequested;
    private bool _paused;

    public Realm Realm { get; } = realm;

    /// <summary>The realm is paused: the host's tool calls run now, each under fresh limits (Realm.Execute).</summary>
    public bool IsPaused => _paused;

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

    /// <summary>A classic script or a module is about to be compiled: the host learns it.</summary>
    public DebugScript Parsed(string url, string text, int lineOffset, Parser.Program program)
    {
        var script = new DebugScript(new ScriptInfo($"{Realm.Number}.{++_lastScript}", url, text, lineOffset), program);
        _scripts.Add(script.Info);
        host.ScriptParsed(script.Info);
        return script;
    }

    /// <summary>A sequence point of a script, made when its code is compiled.</summary>
    public static DebugPoint NewPoint(DebugScript script, Parser.SourcePosition position, bool inTry)
    {
        var (line, column) = script.Position(position);
        return new DebugPoint(script, line, column, inTry, new CallSite(position.Line, position.Column + 1));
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

    /// <summary>A job of the realm ended: a step still pending ends with it (the next task does not pause for it).</summary>
    public void EndOfJob() => _step = null;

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
    /// column (0: anywhere on the line); on a line without one, the first statement of a later line.
    /// </summary>
    private static bool Resolves(int line, int column, DebugPoint point)
    {
        if (line < point.Script.Lines.First || line > point.Script.Lines.Last)
        {
            return false;
        }

        foreach (var start in point.Script.StatementStarts)
        {
            if (start.Line > line || (start.Line == line && start.Column >= column))
            {
                return start == (point.Line, point.Column);
            }
        }

        return false;
    }

    private void Pause(ScriptPauseReason reason, object? exception)
    {
        _pauseRequested = false;
        _step = null;
        _paused = true;
        var depth = Frames.Count;
        ScriptResumeAction action;
        PausedState? pause = null;
        Realm.SuspendLimits();
        try
        {
            pause = new PausedState(this, reason, exception);
            action = host.Paused(pause);
        }
        finally
        {
            pause?.End();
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
        private bool _ended;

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

        /// <summary>The realm goes on: the pause's frames and environments are no longer valid.</summary>
        public void End() => _ended = true;

        public ScriptEvaluation EvaluateOnFrame(int frameIndex, string expression, ScriptValueOptions options)
        {
            if (_ended)
            {
                throw new InvalidOperationException("The realm is no longer paused.");
            }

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
            // Only the variables of environments with a scope are listed; the script's own environment holds only its this.
            var sawFunction = false;
            for (var env = frame.Env; env is not null; env = env.Parent)
            {
                if (env.Scope is not { } scope)
                {
                    continue;
                }

                if (env.Parent is null && !scope.VarScope)
                {
                    continue;
                }

                // The function's own environment is its Local scope, environments inside it are blocks, those around it closures.
                ScriptScopeType type;
                if (env.With is not null)
                {
                    type = ScriptScopeType.With;
                }
                else if (scope.Module is not null)
                {
                    type = ScriptScopeType.Module;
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
                foreach (var (name, (index, _, _)) in scope.Names.Where(n => !n.Key.StartsWith('%')))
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
