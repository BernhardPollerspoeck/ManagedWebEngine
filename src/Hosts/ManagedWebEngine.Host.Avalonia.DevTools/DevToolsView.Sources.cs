using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Avalonia.DevTools;

/// <summary>
/// The Sources tab: the scripts of the page (<see cref="DebuggerScriptParsed"/>; only of documents loaded while the inspector is
/// open, otherwise a hint asks for a reload), the source of the selected one with line
/// numbers (a click on a number sets or removes a breakpoint), and while the page is paused (<see cref="DebuggerPaused"/>) a
/// banner with Resume and the step buttons (also F8, F10, F11 and Shift+F11), the current line, the call stack and the scopes of
/// the selected frame. The console evaluates on the selected frame while paused (<see cref="EvaluateOnCallFrame"/>).
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8));
    private static readonly IBrush PausedLineBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xB0));
    private static readonly IBrush BannerBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xF8, 0xD6));

    private static readonly string[] ExceptionModes = ["Don't pause on exceptions", "Pause on uncaught exceptions", "Pause on all exceptions"];

    private readonly List<DebuggerScriptParsed> _scripts = [];
    private readonly HashSet<(string Url, int Line)> _breakpoints = [];
    private readonly ListBox _scriptList = new() { FontSize = 12 };
    private readonly StackPanel _sourceLines = new() { Margin = new Thickness(0, 2) };
    private readonly ScrollViewer _sourceScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border _pausedBanner = new() { Background = BannerBrush, Padding = new Thickness(6, 3), IsVisible = false };
    private readonly TextBlock _pausedText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _resume = new() { Content = "Pause (F8)", Margin = new Thickness(2) };
    private readonly Button _stepOver = new() { Content = "Step over (F10)", Margin = new Thickness(2), IsEnabled = false };
    private readonly Button _stepInto = new() { Content = "Step into (F11)", Margin = new Thickness(2), IsEnabled = false };
    private readonly Button _stepOut = new() { Content = "Step out (Shift+F11)", Margin = new Thickness(2), IsEnabled = false };
    private readonly ComboBox _exceptionMode = new() { Margin = new Thickness(2), ItemsSource = ExceptionModes, SelectedIndex = 0 };
    private readonly TextBlock _noScripts = new()
    {
        Text = "No scripts. The debugger sees the scripts of pages loaded while the inspector is open: reload the page to debug it.",
        TextWrapping = TextWrapping.Wrap,
        Foreground = MutedBrush,
        Margin = new Thickness(8),
    };
    private readonly ListBox _callStack = new() { FontSize = 12 };
    private readonly TreeView _scopes = new() { FontFamily = Monospace, FontSize = 12 };
    private DebuggerPaused? _paused;
    private int _selectedFrame;
    private DebuggerScriptParsed? _shownScript;

    internal ListBox ScriptList => _scriptList;

    internal StackPanel SourceLines => _sourceLines;

    internal Border PausedBanner => _pausedBanner;

    internal TextBlock PausedText => _pausedText;

    internal ListBox CallStack => _callStack;

    internal TextBlock NoScriptsHint => _noScripts;

    internal ComboBox ExceptionMode => _exceptionMode;

    internal TreeView Scopes => _scopes;

    internal IReadOnlyCollection<(string Url, int Line)> Breakpoints => _breakpoints;

    private Control CreateSources()
    {
        _resume.Click += (_, _) => ResumeOrPause();
        _stepOver.Click += (_, _) => Step(ResumeAction.StepOver);
        _stepInto.Click += (_, _) => Step(ResumeAction.StepInto);
        _stepOut.Click += (_, _) => Step(ResumeAction.StepOut);
        _exceptionMode.SelectionChanged += (_, _) => Send(new SetPauseOnExceptions(Page, (PauseOnExceptions)Math.Max(0, _exceptionMode.SelectedIndex)));
        _scriptList.SelectionChanged += (_, _) =>
        {
            if (_scriptList.SelectedItem is ListBoxItem { Tag: DebuggerScriptParsed script } && script != _shownScript)
            {
                ShowSource(script);
            }
        };
        _callStack.SelectionChanged += (_, _) =>
        {
            if (_callStack.SelectedIndex >= 0 && _callStack.SelectedIndex != _selectedFrame)
            {
                SelectFrame(_callStack.SelectedIndex);
            }
        };
        AddHandler(KeyDownEvent, OnDebuggerKeyDown, RoutingStrategies.Tunnel);

        var banner = new StackPanel { Orientation = Orientation.Horizontal, Children = { _pausedText } };
        _pausedBanner.Child = banner;
        var toolbar = new WrapPanel { Children = { _resume, _stepOver, _stepInto, _stepOut, _exceptionMode } };
        _sourceScroll.Content = _sourceLines;
        var center = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_pausedBanner, Dock.Top);
        DockPanel.SetDock(_noScripts, Dock.Top);
        center.Children.AddRange([toolbar, _pausedBanner, _noScripts, _sourceScroll]);

        var side = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,2*") };
        var stackHeader = SectionHeader("Call stack");
        var scopesHeader = SectionHeader("Scope");
        var scopes = new ScrollViewer { Content = _scopes };
        Grid.SetRow(_callStack, 1);
        Grid.SetRow(scopesHeader, 2);
        Grid.SetRow(scopes, 3);
        side.Children.AddRange([stackHeader, _callStack, scopesHeader, scopes]);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("160,4,3*,4,2*") };
        var list = new DockPanel { Children = { SectionHeader("Scripts"), _scriptList } };
        DockPanel.SetDock(list.Children[0], Dock.Top);
        var leftSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = MutedBrush };
        var rightSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = MutedBrush };
        Grid.SetColumn(leftSplitter, 1);
        Grid.SetColumn(center, 2);
        Grid.SetColumn(rightSplitter, 3);
        Grid.SetColumn(side, 4);
        grid.Children.AddRange([list, leftSplitter, center, rightSplitter, side]);
        return grid;
    }

    private static TextBlock SectionHeader(string text) =>
        new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 4), Foreground = MutedBrush };

    private void OnDebuggerKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F8:
                ResumeOrPause();
                e.Handled = true;
                break;
            case Key.F10 when _paused is not null:
                Step(ResumeAction.StepOver);
                e.Handled = true;
                break;
            case Key.F11 when _paused is not null:
                Step(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? ResumeAction.StepOut : ResumeAction.StepInto);
                e.Handled = true;
                break;
        }
    }

    /// <summary>F8: resumes a paused page, pauses a running one.</summary>
    internal void ResumeOrPause() => Send(_paused is null ? new PauseScript(Page) : new ResumeScript(Page, ResumeAction.Resume));

    internal void Step(ResumeAction action)
    {
        if (_paused is not null)
        {
            Send(new ResumeScript(Page, action));
        }
    }

    /// <summary>Sets or removes the breakpoint on a line of the shown script (a click on its line number).</summary>
    internal void ToggleBreakpoint(int line)
    {
        if (_shownScript is not { } script)
        {
            return;
        }

        if (_breakpoints.Remove((script.Url, line)))
        {
            Send(new RemoveBreakpoint(Page, script.Url, line, 0));
        }
        else
        {
            _breakpoints.Add((script.Url, line));
            Send(new SetBreakpoint(Page, script.Url, line, 0));
        }

        ShowSource(script);
    }

    private void HandleDebuggerMessage(EngineMessage message)
    {
        switch (message)
        {
            case DebuggerScriptParsed script:
                _scripts.Add(script);
                _noScripts.IsVisible = false;
                var count = _scripts.Count(s => s.Url == script.Url);
                _scriptList.Items.Add(new ListBoxItem
                {
                    Tag = script,
                    Content = SourceName(script.Url) + (count > 1 || script.LineOffset > 0 ? $" ({script.LineOffset + 1})" : ""),
                });
                ToolTip.SetTip((Control)_scriptList.Items[^1]!, script.Url);
                if (_shownScript is null)
                {
                    _scriptList.SelectedIndex = 0;
                }

                break;

            case DebuggerPaused paused:
                _paused = paused;
                _resume.Content = "Resume (F8)";
                _stepOver.IsEnabled = _stepInto.IsEnabled = _stepOut.IsEnabled = true;
                _pausedText.Text = paused.Reason switch
                {
                    PauseReason.Breakpoint => "Paused on breakpoint",
                    PauseReason.Exception => "Paused on exception",
                    PauseReason.DebuggerStatement => "Paused on debugger statement",
                    _ => "Paused in debugger",
                };
                _pausedBanner.IsVisible = true;
                _callStack.Items.Clear();
                foreach (var frame in paused.CallFrames)
                {
                    _callStack.Items.Add(new ListBoxItem
                    {
                        Content = $"{(frame.FunctionName.Length > 0 ? frame.FunctionName : "(anonymous)")}   {SourceName(frame.Url)}:{frame.Line}",
                    });
                }

                _tabs.SelectedIndex = SourcesTabIndex;
                SelectFrame(0);
                break;

            case DebuggerResumed:
                EndPause();
                if (_shownScript is { } shown)
                {
                    ShowSource(shown);
                }

                break;
        }
    }

    /// <summary>The view is no longer paused: banner, step buttons, call stack and scopes go, F8 pauses again.</summary>
    private void EndPause()
    {
        _paused = null;
        _selectedFrame = 0;
        _resume.Content = "Pause (F8)";
        _stepOver.IsEnabled = _stepInto.IsEnabled = _stepOut.IsEnabled = false;
        _pausedBanner.IsVisible = false;
        _callStack.Items.Clear();
        _scopes.Items.Clear();
    }

    /// <summary>
    /// Opening the inspector and a new document start without scripts and unpaused. Closing the inspector also ends the
    /// view's pause: the engine resumes the page then, but the view no longer gets its <see cref="DebuggerResumed"/>.
    /// </summary>
    private void ResetSources()
    {
        EndPause();
        _scripts.Clear();
        _noScripts.IsVisible = true;
        _scriptList.Items.Clear();
        _sourceLines.Children.Clear();
        _shownScript = null;
    }

    private void SelectFrame(int index)
    {
        if (_paused is not { } paused || index >= paused.CallFrames.Length)
        {
            return;
        }

        _selectedFrame = index;
        _callStack.SelectedIndex = index;
        var frame = paused.CallFrames[index];
        _scopes.Items.Clear();
        foreach (var scope in paused.Scopes.Where(s => s.FrameIndex == index))
        {
            var item = PropertyItem(scope.Kind.ToString(), scope.Object with { Description = null, ClassName = null });
            item.Header = scope.Kind.ToString();
            // The innermost scope opens at once, as in other browsers.
            item.IsExpanded = scope.Kind != DebugScopeKind.Global && _scopes.Items.Count == 0;
            _scopes.Items.Add(item);
        }

        if (_scripts.FirstOrDefault(s => s.ScriptId == frame.ScriptId) is { } script)
        {
            _scriptList.SelectedIndex = _scripts.IndexOf(script);
            ShowSource(script);
        }
    }

    private void ShowSource(DebuggerScriptParsed script)
    {
        _shownScript = script;
        _sourceLines.Children.Clear();
        var pausedLine = _paused is { } paused && paused.CallFrames[_selectedFrame].ScriptId == script.ScriptId
            ? paused.CallFrames[_selectedFrame].Line
            : 0;
        var lines = script.Source.Split('\n');
        var width = (script.LineOffset + lines.Length).ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        Control? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = script.LineOffset + i + 1;
            var hasBreakpoint = _breakpoints.Contains((script.Url, line));
            var number = new Border
            {
                Background = hasBreakpoint ? BreakpointBrush : Brushes.Transparent,
                Padding = new Thickness(6, 0, 6, 0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new TextBlock
                {
                    Text = line.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width),
                    FontFamily = Monospace,
                    Foreground = hasBreakpoint ? Brushes.White : MutedBrush,
                },
            };
            number.PointerPressed += (_, _) => ToggleBreakpoint(line);
            var code = new TextBlock { Text = lines[i].TrimEnd('\r'), FontFamily = Monospace, Margin = new Thickness(8, 0, 0, 0) };
            var row = new DockPanel { Tag = line, Children = { number, code } };
            DockPanel.SetDock(number, Dock.Left);
            if (line == pausedLine)
            {
                row.Background = PausedLineBrush;
                current = row;
            }

            _sourceLines.Children.Add(row);
        }

        current?.BringIntoView();
    }
}
