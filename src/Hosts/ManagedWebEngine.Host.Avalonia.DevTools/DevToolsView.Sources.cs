using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ManagedWebEngine.Host.DevTools;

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

    internal ListBox ScriptList => _scriptList;

    internal StackPanel SourceLines => _sourceLines;

    internal Border PausedBanner => _pausedBanner;

    internal TextBlock PausedText => _pausedText;

    internal ListBox CallStack => _callStack;

    internal TextBlock NoScriptsHint => _noScripts;

    internal ComboBox ExceptionMode => _exceptionMode;

    internal TreeView Scopes => _scopes;

    internal IReadOnlyCollection<(string Url, int Line)> Breakpoints => _inspector.Sources.Breakpoints;

    private Control CreateSources()
    {
        var sources = _inspector.Sources;
        _resume.Click += (_, _) => ResumeOrPause();
        _stepOver.Click += (_, _) => Step(ResumeAction.StepOver);
        _stepInto.Click += (_, _) => Step(ResumeAction.StepInto);
        _stepOut.Click += (_, _) => Step(ResumeAction.StepOut);
        _exceptionMode.SelectionChanged += (_, _) => sources.PauseOnExceptions = (PauseOnExceptions)Math.Max(0, _exceptionMode.SelectedIndex);
        _scriptList.SelectionChanged += (_, _) =>
        {
            if (_scriptList.SelectedItem is ListBoxItem { Tag: DebuggerScriptParsed script } && script != sources.ShownScript)
            {
                sources.ShowScript(script);
            }
        };
        _callStack.SelectionChanged += (_, _) =>
        {
            if (_callStack.SelectedIndex >= 0 && _callStack.SelectedIndex != sources.SelectedFrame)
            {
                sources.SelectFrame(_callStack.SelectedIndex);
            }
        };
        sources.Scripts.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (DebuggerScriptParsed script in added)
                {
                    var item = new ListBoxItem { Tag = script, Content = sources.ScriptLabel(script) };
                    ToolTip.SetTip(item, script.Url);
                    _scriptList.Items.Add(item);
                }
            }
            else
            {
                _scriptList.Items.Clear();
            }

            _noScripts.IsVisible = sources.Scripts.Count == 0;
        };
        sources.Scopes.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (RemoteObjectNode scope in added)
                {
                    _scopes.Items.Add(PropertyItem(scope));
                }
            }
            else
            {
                _scopes.Items.Clear();
            }
        };
        sources.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(SourcesModel.Paused):
                    ShowPause(sources.Paused);
                    break;
                case nameof(SourcesModel.SelectedFrame):
                    _callStack.SelectedIndex = sources.Paused is null ? -1 : sources.SelectedFrame;
                    break;
                case nameof(SourcesModel.ShownScript):
                    if (sources.ShownScript is { } shown)
                    {
                        _scriptList.SelectedIndex = sources.Scripts.IndexOf(shown);
                        ShowSource(shown);
                    }
                    else
                    {
                        _sourceLines.Children.Clear();
                    }

                    break;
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
        if (DevToolsCommands.ForKey(e.Key.ToString(), e.KeyModifiers.HasFlag(KeyModifiers.Shift)) is { } command && _inspector.Execute(command))
        {
            e.Handled = true;
        }
    }

    /// <summary>F8: resumes a paused page, pauses a running one.</summary>
    internal void ResumeOrPause() => _inspector.Sources.ResumeOrPause();

    internal void Step(ResumeAction action) => _inspector.Sources.Step(action);

    /// <summary>Sets or removes the breakpoint on a line of the shown script (a click on its line number).</summary>
    internal void ToggleBreakpoint(int line) => _inspector.Sources.ToggleBreakpoint(line);

    /// <summary>
    /// A pause shows the banner, enables the steps, fills the call stack and brings the Sources tab forward; without a pause the
    /// banner, step buttons, call stack and scopes go, and F8 pauses again.
    /// </summary>
    private void ShowPause(DebuggerPaused? paused)
    {
        _resume.Content = paused is null ? "Pause (F8)" : "Resume (F8)";
        _stepOver.IsEnabled = _stepInto.IsEnabled = _stepOut.IsEnabled = paused is not null;
        _pausedText.Text = _inspector.Sources.PauseText;
        _pausedBanner.IsVisible = paused is not null;
        _callStack.Items.Clear();
        if (paused is null)
        {
            return;
        }

        foreach (var frame in paused.CallFrames)
        {
            _callStack.Items.Add(new ListBoxItem { Content = SourcesModel.FrameLabel(frame) });
        }

        _tabs.SelectedIndex = SourcesTabIndex;
    }

    private void ShowSource(DebuggerScriptParsed script)
    {
        _sourceLines.Children.Clear();
        var pausedLine = _inspector.Sources.PausedLine;
        var lines = script.Source.Split('\n');
        var width = (script.LineOffset + lines.Length).ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        Control? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = script.LineOffset + i + 1;
            var hasBreakpoint = _inspector.Sources.HasBreakpoint(script.Url, line);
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
