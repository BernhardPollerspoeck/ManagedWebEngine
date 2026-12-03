using Acornima;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The debugger contract on Jint's debug mode. Jint's own breakpoints match exact columns and its step modes are not used:
/// the realm listens to Jint's <c>Skip</c> event (before every statement) while it has anything to stop for, and decides
/// itself: resolved breakpoints, steps by the depth of the call stack, a requested pause and <c>throw</c> statements. A
/// <c>debugger</c> statement arrives as Jint's <c>Break</c> event.
/// </summary>
internal sealed partial class JintRealm
{
    private JintDebugger? _debugger;

    public IScriptDebugger? Debugger => _debugger;

    /// <summary>A classic script is about to run: the debugger learns it (and resolves its breakpoints).</summary>
    private void ScriptParsing(ScriptSource source, string sourceFile, Node program) =>
        _debugger?.Parsed(sourceFile, DisplayUrl(sourceFile), source.Text, source.LineOffset, program);

    private sealed class JintDebugger : IScriptDebugger
    {
        private const string PauseGroup = "debugger-paused";

        // The global the variables of an outer frame are under while an expression is evaluated on it.
        private const string FrameScopeName = "__managedWebEngineDebuggerFrame";

        private readonly JintRealm _realm;
        private readonly IScriptDebugHost _host;
        private readonly List<ScriptInfo> _scripts = [];

        // Per Jint source file (a script's URL, a module's key): its scripts, statement starts and the blocks of its try
        // statements that have a catch clause.
        private readonly Dictionary<string, SourceData> _sources = new(StringComparer.Ordinal);

        // The breakpoints as set (URL, line, column), and the statement starts they resolved to.
        private readonly HashSet<(string Url, int Line, int Column)> _breakpoints = [];
        private readonly HashSet<(string Source, int Line, int Column)> _resolved = [];

        private ScriptResumeAction? _step;
        private int _stepDepth;
        private volatile bool _pauseRequested;
        // Guards the subscription to Skip: RequestPause runs on any thread, UpdateListening on the realm's.
        private readonly Lock _listenLock = new();
        private bool _listening;
        private int _lastScript;
        private ScriptExceptionPause _pauseOnExceptions;

        public JintDebugger(JintRealm realm, IScriptDebugHost host)
        {
            _realm = realm;
            _host = host;
            realm._engine.Debugger.Break += OnBreak;
        }

        public IReadOnlyList<ScriptInfo> Scripts => _scripts;

        public ScriptExceptionPause PauseOnExceptions
        {
            get => _pauseOnExceptions;
            set
            {
                _pauseOnExceptions = value;
                UpdateListening();
            }
        }

        public void SetBreakpoint(string url, int line, int column = 0)
        {
            ArgumentNullException.ThrowIfNull(url);
            if (_breakpoints.Add((url, line, column)))
            {
                Resolve();
            }
        }

        public void RemoveBreakpoint(string url, int line, int column = 0)
        {
            if (_breakpoints.Remove((url, line, column)))
            {
                Resolve();
            }
        }

        public void ClearBreakpoints()
        {
            _breakpoints.Clear();
            Resolve();
        }

        public void RequestPause()
        {
            lock (_listenLock)
            {
                _pauseRequested = true;
                if (!_listening)
                {
                    // Jint reads the handler before every statement.
                    _listening = true;
                    _realm._engine.Debugger.Skip += OnSkip;
                }
            }
        }

        public void Parsed(string sourceFile, string url, string text, int lineOffset, Node program)
        {
            var script = new ScriptInfo($"{_realm._realmNumber}.{++_lastScript}", url, text, lineOffset);
            _scripts.Add(script);
            if (!_sources.TryGetValue(sourceFile, out var data))
            {
                _sources[sourceFile] = data = new SourceData(url);
            }

            data.Scripts.Add(script);
            Collect(program, data);
            data.Statements.Sort();
            Resolve();
            _host.ScriptParsed(script);
        }

        /// <summary>Parses a module's text for its statement starts (Jint parses it again to run it).</summary>
        public void ParsedModule(string key, string url, string text)
        {
            try
            {
                Parsed(key, url, text, 0, new Parser().ParseModule(text, key));
            }
            catch (ParseErrorException)
            {
                // A syntax error: the realm reports it when it runs the module.
            }
        }

        private static void Collect(Node node, SourceData data)
        {
            if (node is Statement and not BlockStatement)
            {
                data.Statements.Add((node.Location.Start.Line, node.Location.Start.Column + 1));
            }

            if (node is TryStatement { Handler: not null } tryStatement)
            {
                data.TryBlocks.Add((tryStatement.Block.Location.Start, tryStatement.Block.Location.End));
            }

            foreach (var child in node.ChildNodes)
            {
                Collect(child, data);
            }
        }

        private void Resolve()
        {
            _resolved.Clear();
            foreach (var (url, line, column) in _breakpoints)
            {
                foreach (var (source, data) in _sources)
                {
                    if (data.Url != url)
                    {
                        continue;
                    }

                    // The first statement on the line at or after the column, else the first on a later line.
                    foreach (var (statementLine, statementColumn) in data.Statements)
                    {
                        if (statementLine > line || (statementLine == line && statementColumn >= column))
                        {
                            _resolved.Add((source, statementLine, statementColumn));
                            break;
                        }
                    }
                }
            }

            UpdateListening();
        }

        private void UpdateListening()
        {
            lock (_listenLock)
            {
                var listen = _resolved.Count > 0 || _step is not null || _pauseRequested || _pauseOnExceptions != ScriptExceptionPause.None;
                if (listen == _listening)
                {
                    return;
                }

                _listening = listen;
                if (listen)
                {
                    _realm._engine.Debugger.Skip += OnSkip;
                }
                else
                {
                    _realm._engine.Debugger.Skip -= OnSkip;
                }
            }
        }

        private StepMode OnBreak(object sender, DebugInformation info)
        {
            if (info.PauseType == PauseType.DebuggerStatement)
            {
                Pause(ScriptPauseReason.DebuggerStatement, info, null);
            }

            return StepMode.None;
        }

        private StepMode OnSkip(object sender, DebugInformation info)
        {
            if (info.CurrentNode is not { } node)
            {
                // The return point at the end of a function body: no statement to stop before.
                return StepMode.None;
            }

            var start = info.Location.Start;
            if (_pauseRequested)
            {
                _pauseRequested = false;
                Pause(ScriptPauseReason.Requested, info, null);
            }
            else if (_resolved.Contains((info.Location.SourceFile ?? string.Empty, start.Line, start.Column + 1)))
            {
                Pause(ScriptPauseReason.Breakpoint, info, null);
            }
            else if (_step is { } step && (step == ScriptResumeAction.StepInto
                || (step == ScriptResumeAction.StepOver && info.CallStack.Count <= _stepDepth)
                || (step == ScriptResumeAction.StepOut && info.CallStack.Count < _stepDepth)))
            {
                Pause(ScriptPauseReason.Step, info, null);
            }
            else if (node is ThrowStatement && _pauseOnExceptions != ScriptExceptionPause.None
                && (_pauseOnExceptions == ScriptExceptionPause.All || !IsCaught(info)))
            {
                Pause(ScriptPauseReason.Exception, info, null);
            }

            return StepMode.None;
        }

        /// <summary>True if a frame of the call stack is inside the block of a try statement with a catch clause.</summary>
        private bool IsCaught(DebugInformation info)
        {
            foreach (var frame in info.CallStack)
            {
                var location = frame.Location;
                if (location.SourceFile is { } file && _sources.TryGetValue(file, out var data)
                    && data.TryBlocks.Any(block => block.Start.CompareTo(location.Start) <= 0 && location.Start.CompareTo(block.End) < 0))
                {
                    return true;
                }
            }

            return false;
        }

        private void Pause(ScriptPauseReason reason, DebugInformation info, ScriptValue? exception)
        {
            _step = null;
            var pause = new JintPause(this, reason, info, exception);
            ScriptResumeAction action;
            try
            {
                action = _host.Paused(pause);
            }
            finally
            {
                pause.Valid = false;
                _realm.ReleaseObjectGroup(PauseGroup);
            }

            if (action != ScriptResumeAction.Resume)
            {
                _step = action;
                _stepDepth = info.CallStack.Count;
            }

            UpdateListening();

            // The time limit counts from here: the time the realm was paused does not count.
            _realm._engine.Constraints.Reset();
        }

        private string ScriptIdAt(string? sourceFile, int line)
        {
            if (sourceFile is null || !_sources.TryGetValue(sourceFile, out var data))
            {
                return string.Empty;
            }

            var match = data.Scripts.LastOrDefault(s => s.LineOffset < line) ?? data.Scripts[0];
            return match.Id;
        }

        private ScriptValue Remote(JsValue value) => _realm.Describe(value, false, PauseGroup);

        private sealed class SourceData(string url)
        {
            public string Url { get; } = url;

            public List<ScriptInfo> Scripts { get; } = [];

            public List<(int Line, int Column)> Statements { get; } = [];

            public List<(Position Start, Position End)> TryBlocks { get; } = [];
        }

        private sealed class JintPause : IScriptPause
        {
            private readonly JintDebugger _owner;
            private readonly DebugInformation _info;

            public JintPause(JintDebugger owner, ScriptPauseReason reason, DebugInformation info, ScriptValue? exception)
            {
                _owner = owner;
                _info = info;
                Reason = reason;
                Exception = exception;
                CallFrames = [.. info.CallStack.Select(Frame)];
            }

            public bool Valid { get; set; } = true;

            public ScriptPauseReason Reason { get; }

            public IReadOnlyList<ScriptCallFrame> CallFrames { get; }

            public ScriptValue? Exception { get; }

            public string ObjectGroup => PauseGroup;

            public ScriptEvaluation EvaluateOnFrame(int frameIndex, string expression, ScriptValueOptions options)
            {
                ArgumentNullException.ThrowIfNull(expression);
                ArgumentNullException.ThrowIfNull(options);
                if (!Valid)
                {
                    throw new InvalidOperationException("The realm is no longer paused.");
                }

                if (frameIndex < 0 || frameIndex >= _info.CallStack.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(frameIndex));
                }

                var realm = _owner._realm;
                var group = options.ObjectGroup ?? PauseGroup;
                try
                {
                    // Jint's time limit counts from the start of the paused script and kept running during the pause: each
                    // evaluation gets the full budget, as the realm's other evaluations do.
                    realm._engine.Constraints.Reset();
                    JsValue value;
                    if (frameIndex == 0)
                    {
                        value = realm._engine.Debugger.Evaluate(expression);
                    }
                    else
                    {
                        // An outer frame: its variables (the innermost scope wins) as the object of a with statement around the
                        // expression, in a script the host prepares, not through eval: a page's Content Security Policy that
                        // blocks eval (the host's string compilation check) is for the page's scripts, not for the debugger.
                        var variables = new JsObject(realm._engine);
                        foreach (var scope in _info.CallStack[frameIndex].ScopeChain.Reverse())
                        {
                            if (scope.ScopeType == DebugScopeType.Global)
                            {
                                continue;
                            }

                            foreach (var name in scope.BindingNames)
                            {
                                variables.Set(name, scope.GetBindingValue(name) ?? JsValue.Undefined);
                            }
                        }

                        var global = realm._engine.Global;
                        global.Set(FrameScopeName, variables);
                        try
                        {
                            value = realm._engine.Evaluate(Engine.PrepareScript($"with ({FrameScopeName}) {{\n{expression}\n}}", string.Empty));
                        }
                        finally
                        {
                            global.Delete(FrameScopeName);
                        }
                    }

                    return new ScriptEvaluation(realm.Describe(value, options.ReturnByValue, group));
                }
                catch (Exception exception) when (exception is DebugEvaluationException { InnerException: { } inner }
                    && realm.ToError(inner, realm._documentUrl) is { } innerError)
                {
                    return realm.Thrown(innerError, inner, options with { ObjectGroup = group });
                }
                catch (Exception exception) when (realm.ToError(exception, realm._documentUrl) is { } error)
                {
                    return realm.Thrown(error, exception, options with { ObjectGroup = group });
                }
            }

            private ScriptCallFrame Frame(CallFrame frame)
            {
                var location = frame.Location;
                var scopes = new List<ScriptScope>();
                foreach (var scope in frame.ScopeChain)
                {
                    ObjectInstance variables;
                    if (scope.BindingObject is { } bindingObject)
                    {
                        variables = bindingObject;
                    }
                    else
                    {
                        variables = new JsObject(_owner._realm._engine);
                        foreach (var binding in scope.BindingNames)
                        {
                            variables.Set(binding, scope.GetBindingValue(binding) ?? JsValue.Undefined);
                        }
                    }

                    scopes.Add(new ScriptScope(ToScopeType(scope.ScopeType), _owner.Remote(variables)));
                }

                var name = frame.FunctionName is null or "(anonymous)" && frame.FunctionLocation is null ? string.Empty : frame.FunctionName ?? string.Empty;
                var url = location.SourceFile is { } file && _owner._sources.TryGetValue(file, out var data) ? data.Url
                    : _owner._realm.DisplayUrl(location.SourceFile ?? string.Empty);
                return new ScriptCallFrame(name, _owner.ScriptIdAt(location.SourceFile, location.Start.Line), url, location.Start.Line,
                    location.Start.Column + 1, _owner.Remote(frame.This ?? JsValue.Undefined), scopes);
            }

            private static ScriptScopeType ToScopeType(DebugScopeType type) => type switch
            {
                DebugScopeType.Global => ScriptScopeType.Global,
                DebugScopeType.Script => ScriptScopeType.Script,
                DebugScopeType.Local => ScriptScopeType.Local,
                DebugScopeType.Block => ScriptScopeType.Block,
                DebugScopeType.Catch => ScriptScopeType.Catch,
                DebugScopeType.Closure => ScriptScopeType.Closure,
                DebugScopeType.With => ScriptScopeType.With,
                DebugScopeType.Eval => ScriptScopeType.Eval,
                _ => ScriptScopeType.Module,
            };
        }
    }
}
