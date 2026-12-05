using System.Collections.ObjectModel;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The Sources tab over the debugger messages (contracts.md 9.51): the scripts of the page (<see cref="DebuggerScriptParsed"/>;
/// only of documents loaded while the inspector is open), the shown script, the breakpoints, pausing on exceptions, and while
/// the page is paused (<see cref="DebuggerPaused"/>) the call stack, the selected frame and its scopes, with resume and steps.
/// </summary>
public sealed class SourcesModel : ObservableModel
{
    private readonly DevToolsInspector _inspector;
    private readonly HashSet<(string Url, int Line)> _breakpoints = [];
    private DebuggerPaused? _paused;
    private int _selectedFrame;
    private DebuggerScriptParsed? _shown;
    private PauseOnExceptions _pauseOnExceptions;

    internal SourcesModel(DevToolsInspector inspector) => _inspector = inspector;

    /// <summary>The scripts of the page in the order the engine parsed them.</summary>
    public ObservableCollection<DebuggerScriptParsed> Scripts { get; } = [];

    /// <summary>The breakpoints by script URL and 1-based line; they survive closing and new documents.</summary>
    public IReadOnlyCollection<(string Url, int Line)> Breakpoints => _breakpoints;

    /// <summary>The script whose source shows, null without scripts.</summary>
    public DebuggerScriptParsed? ShownScript
    {
        get => _shown;
        private set
        {
            // Raised every time: a view redraws the source (breakpoints, current line).
            _shown = value;
            Notify();
        }
    }

    /// <summary>The pause, null while the page runs.</summary>
    public DebuggerPaused? Paused
    {
        get => _paused;
        private set
        {
            _paused = value;
            Notify();
        }
    }

    /// <summary>The selected frame of the call stack while paused (0 is the innermost).</summary>
    public int SelectedFrame
    {
        get => _selectedFrame;
        private set
        {
            _selectedFrame = value;
            Notify();
        }
    }

    /// <summary>The scopes of the selected frame, innermost first.</summary>
    public ObservableCollection<RemoteObjectNode> Scopes { get; } = [];

    /// <summary>When the page pauses on exceptions; the choice holds across closing the inspector.</summary>
    public PauseOnExceptions PauseOnExceptions
    {
        get => _pauseOnExceptions;
        set
        {
            _pauseOnExceptions = value;
            _inspector.Send(new SetPauseOnExceptions(_inspector.Page, value));
            Notify();
        }
    }

    /// <summary>The 1-based line of the selected frame in the shown script, 0 if it is not paused there.</summary>
    public int PausedLine => _paused is { } paused && _shown is { } shown && paused.CallFrames[_selectedFrame].ScriptId == shown.ScriptId
        ? paused.CallFrames[_selectedFrame].Line
        : 0;

    /// <summary>The banner text of the pause ("Paused on breakpoint").</summary>
    public string PauseText => _paused?.Reason switch
    {
        null => string.Empty,
        PauseReason.Breakpoint => "Paused on breakpoint",
        PauseReason.Exception => "Paused on exception",
        PauseReason.DebuggerStatement => "Paused on debugger statement",
        _ => "Paused in debugger",
    };

    /// <summary>The list name of a script: "app.js", with its first line for a further script of the same URL ("page.html (10)").</summary>
    public string ScriptLabel(DebuggerScriptParsed script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var index = Scripts.IndexOf(script);
        var count = Scripts.Take(index < 0 ? Scripts.Count : index + 1).Count(s => s.Url == script.Url);
        return DevToolsText.SourceName(script.Url) + (count > 1 || script.LineOffset > 0 ? $" ({script.LineOffset + 1})" : "");
    }

    /// <summary>A frame's line of the call stack: "twice   app.js:2".</summary>
    public static string FrameLabel(DebugCallFrame frame)
    {
        return $"{(frame.FunctionName.Length > 0 ? frame.FunctionName : "(anonymous)")}   {DevToolsText.SourceName(frame.Url)}:{frame.Line}";
    }

    /// <summary>Whether a line of a script has a breakpoint.</summary>
    public bool HasBreakpoint(string url, int line) => _breakpoints.Contains((url, line));

    /// <summary>Shows a script's source.</summary>
    public void ShowScript(DebuggerScriptParsed script) => ShownScript = script;

    /// <summary>F8: resumes a paused page, pauses a running one.</summary>
    public void ResumeOrPause() =>
        _inspector.Send(_paused is null ? new PauseScript(_inspector.Page) : new ResumeScript(_inspector.Page, ResumeAction.Resume));

    /// <summary>A step (or resume) while paused; nothing while the page runs.</summary>
    public void Step(ResumeAction action)
    {
        if (_paused is not null)
        {
            _inspector.Send(new ResumeScript(_inspector.Page, action));
        }
    }

    /// <summary>Sets or removes the breakpoint on a line of the shown script.</summary>
    public void ToggleBreakpoint(int line)
    {
        if (_shown is not { } script)
        {
            return;
        }

        if (_breakpoints.Remove((script.Url, line)))
        {
            _inspector.Send(new RemoveBreakpoint(_inspector.Page, script.Url, line, 0));
        }
        else
        {
            _breakpoints.Add((script.Url, line));
            _inspector.Send(new SetBreakpoint(_inspector.Page, script.Url, line, 0));
        }

        Notify(nameof(Breakpoints));
        ShownScript = script;
    }

    /// <summary>Selects a frame of the call stack: its scopes show (the innermost expanded) and its script with the current line.</summary>
    public void SelectFrame(int index)
    {
        if (_paused is not { } paused || index < 0 || index >= paused.CallFrames.Length)
        {
            return;
        }

        SelectedFrame = index;
        var frame = paused.CallFrames[index];
        Scopes.Clear();
        foreach (var scope in paused.Scopes.Where(s => s.FrameIndex == index))
        {
            var node = new RemoteObjectNode(_inspector.Console, string.Empty, scope.Object with { Description = null, ClassName = null }, scope.Kind.ToString());
            var innermost = scope.Kind != DebugScopeKind.Global && Scopes.Count == 0;
            Scopes.Add(node);
            // The innermost scope opens at once, as in other browsers.
            node.IsExpanded = innermost;
        }

        if (Scripts.FirstOrDefault(s => s.ScriptId == frame.ScriptId) is { } script)
        {
            ShownScript = script;
        }
    }

    /// <summary>Opening: the engine's debugger goes on, the breakpoints and the exception choice are sent again.</summary>
    internal void Open()
    {
        Reset();
        _inspector.Send(new SetDebuggerEnabled(_inspector.Page, true));
        foreach (var (url, line) in _breakpoints)
        {
            _inspector.Send(new SetBreakpoint(_inspector.Page, url, line, 0));
        }

        // Closing turned pausing on exceptions off in the engine: the choice holds again.
        if (_pauseOnExceptions != PauseOnExceptions.None)
        {
            _inspector.Send(new SetPauseOnExceptions(_inspector.Page, _pauseOnExceptions));
        }
    }

    /// <summary>
    /// Closing turns the engine's debugger off and ends the pause: the engine resumes the page then, but the inspector no longer
    /// gets its <see cref="DebuggerResumed"/>.
    /// </summary>
    internal void Close()
    {
        _inspector.Send(new SetDebuggerEnabled(_inspector.Page, false));
        EndPause();
    }

    /// <summary>Opening the inspector and a new document start without scripts and unpaused.</summary>
    internal void Reset()
    {
        EndPause();
        Scripts.Clear();
        ShownScript = null;
    }

    internal void Handle(EngineMessage message)
    {
        switch (message)
        {
            case DebuggerScriptParsed script:
                Scripts.Add(script);
                if (_shown is null)
                {
                    ShownScript = Scripts[0];
                }

                break;

            case DebuggerPaused paused:
                _selectedFrame = 0;
                Paused = paused;
                SelectFrame(0);
                break;

            case DebuggerResumed:
                EndPause();
                if (_shown is { } shown)
                {
                    ShownScript = shown;
                }

                break;
        }
    }

    private void EndPause()
    {
        _selectedFrame = 0;
        Scopes.Clear();
        Paused = null;
        SelectedFrame = 0;
    }
}
