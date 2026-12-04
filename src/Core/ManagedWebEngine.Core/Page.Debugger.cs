using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The debugger of the page's top-level document (Sources tab). While the realm is paused, the engine thread stays inside
/// <see cref="DebugHost.Paused"/>: it runs no other task of the event loop (no timers, input, rendering or navigation) but
/// waits for the debugger messages, which <see cref="Engine.Enqueue"/> hands to <see cref="DebugHost.TryDeliver"/> instead of
/// the engine thread's queue while the page is paused. Every other message waits in that queue until the script goes on.
/// </summary>
internal sealed partial class Page
{
    /// <summary>
    /// The debugger side of the page; Core passes it to the realm of every top-level document created while it is
    /// <see cref="DebugHost.Enabled"/>.
    /// </summary>
    public DebugHost Debugging { get; }

    /// <summary>True for the messages the debugger handles, also while the page is paused.</summary>
    public static bool IsDebuggerMessage(HostMessage message) =>
        message is SetDebuggerEnabled or SetBreakpoint or RemoveBreakpoint or SetPauseOnExceptions or PauseScript or ResumeScript
            or EvaluateOnCallFrame;

    internal sealed class DebugHost(Page page) : IScriptDebugHost
    {
        private readonly object _lock = new();
        private readonly Queue<HostMessage> _commands = new();
        private readonly HashSet<(string Url, int Line, int Column)> _breakpoints = [];
        private ScriptExceptionPause _pauseOnExceptions;
        private volatile IScriptDebugger? _debugger;
        private bool _paused;
        private bool _aborted;

        public bool Enabled { get; private set; }

        /// <summary>The realm of a new top-level document: it gets the breakpoints and the exception state.</summary>
        public void Attach(IScriptDebugger? debugger)
        {
            _debugger = debugger;
            if (debugger is null)
            {
                return;
            }

            foreach (var (url, line, column) in _breakpoints)
            {
                debugger.SetBreakpoint(url, line, column);
            }

            debugger.PauseOnExceptions = _pauseOnExceptions;
        }

        /// <summary>
        /// Called on the host's thread: while the page is paused a debugger message (and the messages the paused page answers)
        /// goes to the paused loop. <see cref="PauseScript"/> asks the realm at once, so a running script stops too.
        /// </summary>
        public bool TryDeliver(HostMessage message)
        {
            lock (_lock)
            {
                if (message is ClosePage)
                {
                    // The page goes away: a paused script goes on without the debugger, and the message still closes the page.
                    _aborted = true;
                    Monitor.PulseAll(_lock);
                    return false;
                }

                if (_paused && (IsDebuggerMessage(message) || message is EvaluateScript or Host.GetRemoteProperties or Host.ReleaseRemoteObjects))
                {
                    _commands.Enqueue(message);
                    Monitor.PulseAll(_lock);
                    return true;
                }
            }

            if (message is PauseScript && Enabled && _debugger is { } debugger)
            {
                debugger.RequestPause();
                return true;
            }

            return false;
        }

        /// <summary>The engine (or the page) ends: a paused script goes on.</summary>
        public void Abort()
        {
            lock (_lock)
            {
                _aborted = true;
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>A debugger message on the engine thread while the page is not paused.</summary>
        public void Handle(HostMessage message)
        {
            switch (message)
            {
                case SetDebuggerEnabled enabled:
                    SetEnabled(enabled.Enabled);
                    break;
                case SetBreakpoint set:
                    _breakpoints.Add((set.Url, set.Line, set.Column));
                    _debugger?.SetBreakpoint(set.Url, set.Line, set.Column);
                    break;
                case RemoveBreakpoint remove:
                    _breakpoints.Remove((remove.Url, remove.Line, remove.Column));
                    _debugger?.RemoveBreakpoint(remove.Url, remove.Line, remove.Column);
                    break;
                case SetPauseOnExceptions exceptions:
                    _pauseOnExceptions = (ScriptExceptionPause)exceptions.State;
                    if (_debugger is { } debugger)
                    {
                        debugger.PauseOnExceptions = _pauseOnExceptions;
                    }

                    break;
                case PauseScript when Enabled:
                    _debugger?.RequestPause();
                    break;
                case EvaluateOnCallFrame evaluate:
                    page.Publish(new ScriptEvaluated(page._id, evaluate.RequestId, null,
                        new RemoteException("Can only perform operation while paused.", string.Empty, 0, 0, null)));
                    break;
            }
        }

        public void ScriptParsed(ScriptInfo script)
        {
            if (Enabled)
            {
                page.Publish(new DebuggerScriptParsed(page._id, script.Id, script.Url, script.Source, script.LineOffset));
            }
        }

        public ScriptResumeAction Paused(IScriptPause pause)
        {
            lock (_lock)
            {
                if (!Enabled || _aborted)
                {
                    return ScriptResumeAction.Resume;
                }

                _paused = true;
            }

            var frames = pause.CallFrames;
            page.Publish(new DebuggerPaused(page._id, (PauseReason)pause.Reason,
                [.. frames.Select(f => new DebugCallFrame(f.FunctionName, f.ScriptId, f.Url, f.Line, f.Column, ToRemote(f.This)))],
                [.. frames.SelectMany((f, index) => f.Scopes.Select(s => new DebugScope(index, (DebugScopeKind)s.Type, ToRemote(s.Object))))],
                pause.Exception is { } exception ? ToRemote(exception) : null));
            var action = ScriptResumeAction.Resume;
            try
            {
                while (Next() is { } message)
                {
                    if (Command(message, pause) is { } resume)
                    {
                        action = resume;
                        break;
                    }
                }
            }
            finally
            {
                List<HostMessage> left;
                lock (_lock)
                {
                    _paused = false;
                    left = [.. _commands];
                    _commands.Clear();
                }

                page.Publish(new DebuggerResumed(page._id));

                // What came after the resume (a second click on Resume, a breakpoint) is handled as if not paused.
                left.ForEach(HandleLater);
            }

            return action;
        }

        private HostMessage? Next()
        {
            lock (_lock)
            {
                while (_commands.Count == 0 && !_aborted)
                {
                    Monitor.Wait(_lock);
                }

                return _aborted ? null : _commands.Dequeue();
            }
        }

        /// <summary>A message while paused; returns how to go on for a message that ends the pause.</summary>
        private ScriptResumeAction? Command(HostMessage message, IScriptPause pause)
        {
            switch (message)
            {
                case ResumeScript resume:
                    return (ScriptResumeAction)resume.Action;
                case SetDebuggerEnabled { Enabled: false }:
                    SetEnabled(false);
                    return ScriptResumeAction.Resume;
                case EvaluateOnCallFrame evaluate:
                    page.Publish(Evaluate(pause, evaluate.RequestId, evaluate.FrameIndex, evaluate.Expression, evaluate.ObjectGroup));
                    break;
                case EvaluateScript evaluate:
                    // The console of a paused page evaluates on the innermost frame.
                    page.Publish(Evaluate(pause, evaluate.RequestId, 0, evaluate.Expression, evaluate.ObjectGroup));
                    break;
                case Host.GetRemoteProperties request:
                    page.GetRemoteProperties(request);
                    break;
                case Host.ReleaseRemoteObjects release:
                    page.ReleaseRemoteObjects(release);
                    break;
                default:
                    Handle(message);
                    break;
            }

            return null;
        }

        private ScriptEvaluated Evaluate(IScriptPause pause, long requestId, int frameIndex, string expression, string? group)
        {
            if (frameIndex < 0 || frameIndex >= pause.CallFrames.Count)
            {
                return new ScriptEvaluated(page._id, requestId, null, new RemoteException("Invalid call frame.", string.Empty, 0, 0, null));
            }

            return page.ToMessage(requestId, pause.EvaluateOnFrame(frameIndex, expression, new ScriptValueOptions(ObjectGroup: group)));
        }

        private void HandleLater(HostMessage message)
        {
            switch (message)
            {
                case EvaluateScript evaluate:
                    page.Evaluate(evaluate);
                    break;
                case Host.GetRemoteProperties request:
                    page.GetRemoteProperties(request);
                    break;
                case Host.ReleaseRemoteObjects release:
                    page.ReleaseRemoteObjects(release);
                    break;
                default:
                    Handle(message);
                    break;
            }
        }

        private void SetEnabled(bool enabled)
        {
            if (enabled == Enabled)
            {
                return;
            }

            Enabled = enabled;
            if (enabled)
            {
                foreach (var script in _debugger?.Scripts ?? [])
                {
                    ScriptParsed(script);
                }

                return;
            }

            _breakpoints.Clear();
            _pauseOnExceptions = ScriptExceptionPause.None;
            if (_debugger is { } debugger)
            {
                debugger.ClearBreakpoints();
                debugger.PauseOnExceptions = ScriptExceptionPause.None;
            }
        }
    }
}
