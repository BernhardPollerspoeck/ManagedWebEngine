using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Wpf.DevTools;

/// <summary>
/// The Sources tab: the scripts of the page (<see cref="DebuggerScriptParsed"/>; only of documents loaded while the inspector is
/// open, otherwise a hint asks for a reload), the source of the selected one with line numbers (a click on a number in the
/// gutter sets or removes a breakpoint), and while the page is paused (<see cref="DebuggerPaused"/>) a banner, Resume and the
/// step buttons (also F8, F10, F11 and Shift+F11), the current line, the call stack and the scopes of the selected frame. The
/// console evaluates on the selected frame while paused (<see cref="EvaluateOnCallFrame"/>).
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly Brush BreakpointBrush = Frozen(0x1A, 0x73, 0xE8);
    private static readonly Brush PausedLineBrush = Frozen(0xFF, 0xF3, 0xB0);
    private static readonly Brush BannerBrush = Frozen(0xFF, 0xF8, 0xD6);

    private static readonly string[] ExceptionModes = ["Don't pause on exceptions", "Pause on uncaught exceptions", "Pause on all exceptions"];

    private readonly ListBox _scriptList = new() { FontSize = 12, BorderThickness = new Thickness(0) };
    private readonly StackPanel _sourceLines = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly ScrollViewer _sourceScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border _pausedBanner = new() { Background = BannerBrush, Padding = new Thickness(6, 3, 6, 3), Visibility = Visibility.Collapsed };
    private readonly TextBlock _pausedText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _resume = new() { Content = "Pause (F8)", Margin = new Thickness(2), Padding = new Thickness(6, 2, 6, 2) };
    private readonly Button _stepOver = new() { Content = "Step over (F10)", Margin = new Thickness(2), Padding = new Thickness(6, 2, 6, 2), IsEnabled = false };
    private readonly Button _stepInto = new() { Content = "Step into (F11)", Margin = new Thickness(2), Padding = new Thickness(6, 2, 6, 2), IsEnabled = false };
    private readonly Button _stepOut = new() { Content = "Step out (Shift+F11)", Margin = new Thickness(2), Padding = new Thickness(6, 2, 6, 2), IsEnabled = false };
    private readonly ComboBox _exceptionMode = new() { Margin = new Thickness(2), ItemsSource = ExceptionModes, SelectedIndex = 0 };
    private readonly TextBlock _noScripts = new()
    {
        Text = "No scripts. The debugger sees the scripts of pages loaded while the inspector is open: reload the page to debug it.",
        TextWrapping = TextWrapping.Wrap,
        Foreground = MutedBrush,
        Margin = new Thickness(8),
    };
    private readonly ListBox _callStack = new() { FontSize = 12, BorderThickness = new Thickness(0) };
    private readonly TreeView _scopes = new() { FontFamily = Monospace, FontSize = 12, BorderThickness = new Thickness(0) };

    internal ListBox ScriptList => _scriptList;

    internal StackPanel SourceLines => _sourceLines;

    internal Border PausedBanner => _pausedBanner;

    internal TextBlock PausedText => _pausedText;

    internal ListBox CallStack => _callStack;

    internal TextBlock NoScriptsHint => _noScripts;

    internal ComboBox ExceptionMode => _exceptionMode;

    internal TreeView Scopes => _scopes;

    internal IReadOnlyCollection<(string Url, int Line)> Breakpoints => _inspector.Sources.Breakpoints;

    private Grid CreateSources()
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
                    _scriptList.Items.Add(new ListBoxItem { Tag = script, Content = sources.ScriptLabel(script), ToolTip = script.Url });
                }
            }
            else
            {
                _scriptList.Items.Clear();
            }

            _noScripts.Visibility = sources.Scripts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        PreviewKeyDown += OnDebuggerKeyDown;

        _pausedBanner.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _pausedText } };
        var toolbar = new WrapPanel { Children = { _resume, _stepOver, _stepInto, _stepOut, _exceptionMode } };
        _sourceScroll.Content = _sourceLines;
        var center = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_pausedBanner, Dock.Top);
        DockPanel.SetDock(_noScripts, Dock.Top);
        center.Children.Add(toolbar);
        center.Children.Add(_pausedBanner);
        center.Children.Add(_noScripts);
        center.Children.Add(_sourceScroll);

        var side = new Grid();
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        var stackHeader = SectionHeader("Call stack");
        var scopesHeader = SectionHeader("Scope");
        var scopes = new ScrollViewer { Content = _scopes, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(_callStack, 1);
        Grid.SetRow(scopesHeader, 2);
        Grid.SetRow(scopes, 3);
        side.Children.Add(stackHeader);
        side.Children.Add(_callStack);
        side.Children.Add(scopesHeader);
        side.Children.Add(scopes);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var scriptsHeader = SectionHeader("Scripts");
        var list = new DockPanel();
        DockPanel.SetDock(scriptsHeader, Dock.Top);
        list.Children.Add(scriptsHeader);
        list.Children.Add(_scriptList);
        var leftSplitter = ColumnSplitter();
        var rightSplitter = ColumnSplitter();
        Grid.SetColumn(leftSplitter, 1);
        Grid.SetColumn(center, 2);
        Grid.SetColumn(rightSplitter, 3);
        Grid.SetColumn(side, 4);
        grid.Children.Add(list);
        grid.Children.Add(leftSplitter);
        grid.Children.Add(center);
        grid.Children.Add(rightSplitter);
        grid.Children.Add(side);
        return grid;
    }

    private static TextBlock SectionHeader(string text) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 4, 6, 4), Foreground = MutedBrush };

    /// <summary>F8, F10, F11 and Shift+F11 anywhere in the inspector (WPF reports F10 as a system key).</summary>
    private void OnDebuggerKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (HandleDebuggerKey(key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>Runs the debugger command of a key; false when the key has none or it does not apply now.</summary>
    internal bool HandleDebuggerKey(Key key, ModifierKeys modifiers) =>
        DevToolsCommands.ForKey(key.ToString(), modifiers.HasFlag(ModifierKeys.Shift)) is { } command && _inspector.Execute(command);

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
        _pausedBanner.Visibility = paused is null ? Visibility.Collapsed : Visibility.Visible;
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
        var width = (script.LineOffset + lines.Length).ToString(CultureInfo.InvariantCulture).Length;
        FrameworkElement? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = script.LineOffset + i + 1;
            var hasBreakpoint = _inspector.Sources.HasBreakpoint(script.Url, line);
            var number = new Border
            {
                Background = hasBreakpoint ? BreakpointBrush : Brushes.Transparent,
                Padding = new Thickness(6, 0, 6, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = line.ToString(CultureInfo.InvariantCulture).PadLeft(width),
                    FontFamily = Monospace,
                    Foreground = hasBreakpoint ? Brushes.White : MutedBrush,
                },
            };
            number.MouseLeftButtonDown += (_, e) =>
            {
                ToggleBreakpoint(line);
                e.Handled = true;
            };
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
