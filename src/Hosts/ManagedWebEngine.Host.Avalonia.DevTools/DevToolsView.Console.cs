using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Avalonia.DevTools;

/// <summary>
/// The Console tab: the page's console lines (<see cref="ConsoleMessage"/>) filtered by level, with a link to their source, and
/// an input line (with history) that evaluates JavaScript in the page (<see cref="EvaluateScript"/>); objects in a result
/// expand through <see cref="GetRemoteProperties"/>.
/// </summary>
public sealed partial class DevToolsView
{
    private const string ConsoleObjectGroup = "console";

    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0x1B, 0x1B));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.FromRgb(0xA6, 0x5F, 0x00));
    private static readonly IBrush LinkBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x5F, 0xB4));

    private static readonly string[] LevelFilters = ["All levels", "Errors", "Warnings", "Info", "Logs", "Debug"];

    private readonly StackPanel _consoleLines = new() { Margin = new Thickness(4) };
    private readonly ScrollViewer _consoleScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly ComboBox _levelFilter = new() { Margin = new Thickness(4), ItemsSource = LevelFilters, SelectedIndex = 0 };
    private readonly TextBox _consoleInput = new() { FontFamily = Monospace, PlaceholderText = "Evaluate JavaScript", BorderThickness = new Thickness(0) };
    private readonly List<string> _history = [];
    private readonly HashSet<long> _evaluations = [];
    private readonly Dictionary<long, TreeViewItem> _propertyRequests = [];
    private int _historyIndex;

    /// <summary>
    /// The source link of a console line was clicked: the script's URL and 1-based line. The host opens the source where it
    /// shows sources.
    /// </summary>
    public event EventHandler<DevToolsSourceEventArgs>? SourceLinkClicked;

    internal StackPanel ConsoleLines => _consoleLines;

    internal TextBox ConsoleInput => _consoleInput;

    internal ComboBox LevelFilter => _levelFilter;

    private Control CreateConsole()
    {
        var clear = new Button { Content = "Clear", Margin = new Thickness(4) };
        clear.Click += (_, _) => ClearConsole();
        _levelFilter.SelectionChanged += (_, _) => ApplyLevelFilter();
        _consoleInput.AddHandler(KeyDownEvent, OnConsoleKeyDown, RoutingStrategies.Tunnel);
        _consoleScroll.Content = _consoleLines;

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Children = { clear, _levelFilter } };
        var prompt = new TextBlock { Text = "›", FontFamily = Monospace, Foreground = LinkBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        var input = new DockPanel { Children = { prompt, _consoleInput } };
        DockPanel.SetDock(prompt, Dock.Left);
        var inputBorder = new Border { BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = input };
        var panel = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(inputBorder, Dock.Bottom);
        panel.Children.AddRange([toolbar, inputBorder, _consoleScroll]);
        return panel;
    }

    private void OnConsoleKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                SubmitConsoleInput();
                e.Handled = true;
                break;
            case Key.Up when _history.Count > 0:
                StepHistory(-1);
                e.Handled = true;
                break;
            case Key.Down when _history.Count > 0:
                StepHistory(1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Evaluates the input line in the page (Enter): echoes it, keeps it in the history and clears the line.</summary>
    internal void SubmitConsoleInput()
    {
        var expression = _consoleInput.Text?.Trim() ?? string.Empty;
        if (expression.Length == 0)
        {
            return;
        }

        if (_history.Count == 0 || _history[^1] != expression)
        {
            _history.Add(expression);
        }

        _historyIndex = _history.Count;
        _consoleInput.Text = string.Empty;
        AddConsoleLine(null, new TextBlock { Text = "› " + expression, FontFamily = Monospace, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
        var request = ++_nextRequest;
        _evaluations.Add(request);
        Send(_paused is null
            ? new EvaluateScript(Page, request, expression, ReturnByValue: false, AwaitPromise: true, ConsoleObjectGroup)
            : new EvaluateOnCallFrame(Page, request, _selectedFrame, expression, ConsoleObjectGroup));
    }

    /// <summary>Up (-1) and Down (+1) walk the history; past its end the input line is empty again.</summary>
    internal void StepHistory(int delta)
    {
        _historyIndex = Math.Clamp(_historyIndex + delta, 0, _history.Count);
        _consoleInput.Text = _historyIndex < _history.Count ? _history[_historyIndex] : string.Empty;
        _consoleInput.CaretIndex = _consoleInput.Text.Length;
    }

    private void HandleConsoleMessage(EngineMessage message)
    {
        switch (message)
        {
            case ConsoleMessage line:
                AddConsoleLine(line.Level, ConsoleLine(line));
                break;

            case ScriptEvaluated evaluated when _evaluations.Remove(evaluated.RequestId):
                AddConsoleLine(null, evaluated.Exception is { } exception
                    ? new TextBlock { Text = exception.Text, FontFamily = Monospace, Foreground = ErrorBrush, TextWrapping = TextWrapping.Wrap }
                    : ValueView(evaluated.Result ?? new RemoteValue("undefined", null, null, null, null, null, null)));
                break;

            case RemoteProperties properties when _propertyRequests.Remove(properties.RequestId, out var item):
                item.Items.Clear();
                if (properties.Exception is { } failed)
                {
                    item.Items.Add(new TreeViewItem { Header = failed.Text, Foreground = ErrorBrush });
                }

                foreach (var property in properties.Properties.Where(p => p.IsOwn))
                {
                    item.Items.Add(PropertyItem(property.Name + ": ", property.Value));
                }

                break;
        }
    }

    /// <summary>A console line: the text in the level's colour, the source link on the right.</summary>
    private DockPanel ConsoleLine(ConsoleMessage line)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 1) };
        if (line.Source.Length > 0)
        {
            var source = new TextBlock
            {
                Text = SourceName(line.Source) + (line.Line > 0 ? ":" + line.Line : ""),
                Foreground = LinkBrush,
                TextDecorations = TextDecorations.Underline,
                Cursor = new Cursor(StandardCursorType.Hand),
                Margin = new Thickness(8, 0, 0, 0),
            };
            ToolTip.SetTip(source, line.Source);
            source.PointerPressed += (_, _) => SourceLinkClicked?.Invoke(this, new DevToolsSourceEventArgs(line.Source, line.Line));
            DockPanel.SetDock(source, Dock.Right);
            panel.Children.Add(source);
        }

        var text = new TextBlock { Text = line.Text, FontFamily = Monospace, TextWrapping = TextWrapping.Wrap };
        if (line.Level switch { ConsoleLevel.Error => ErrorBrush, ConsoleLevel.Warn => WarnBrush, ConsoleLevel.Debug => MutedBrush, _ => null } is { } brush)
        {
            text.Foreground = brush;
        }

        panel.Children.Add(text);
        return panel;
    }

    /// <summary>A result: a primitive as text, an object as a tree that expands into its own properties.</summary>
    private Control ValueView(RemoteValue value)
    {
        if (value.ObjectId is null)
        {
            return new TextBlock { Text = Preview(value), FontFamily = Monospace, TextWrapping = TextWrapping.Wrap };
        }

        var tree = new TreeView { FontFamily = Monospace };
        tree.Items.Add(PropertyItem(string.Empty, value));
        return tree;
    }

    private TreeViewItem PropertyItem(string label, RemoteValue value)
    {
        var item = new TreeViewItem { Header = label + Preview(value) };
        if (value.ObjectId is { } objectId)
        {
            item.Items.Add(Placeholder());
            item.PropertyChanged += (_, e) =>
            {
                if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded && item.Items.Count == 1
                    && item.Items[0] is TreeViewItem { Tag: null, Header: "…" }
                    && !_propertyRequests.ContainsValue(item))
                {
                    var request = ++_nextRequest;
                    _propertyRequests[request] = item;
                    Send(new GetRemoteProperties(Page, request, objectId, OwnProperties: true));
                }
            };
        }

        return item;
    }

    /// <summary>A value as the console shows it: strings quoted, numbers and booleans as written, objects by description.</summary>
    internal static string Preview(RemoteValue value) => value.Type switch
    {
        "undefined" => "undefined",
        "object" when value.Subtype == "null" => "null",
        "string" or "number" or "boolean" or "bigint" => value.Unserializable ?? value.Json ?? value.Description ?? value.Type,
        _ => value.Description ?? value.ClassName ?? value.Json ?? value.Type,
    };

    private void AddConsoleLine(ConsoleLevel? level, Control line)
    {
        var entry = new Border
        {
            Tag = level,
            BorderBrush = MutedBrush,
            BorderThickness = new Thickness(0, 0, 0, 0.5),
            Padding = new Thickness(0, 1),
            Child = line,
            IsVisible = Shows(level),
        };
        _consoleLines.Children.Add(entry);
        _consoleScroll.ScrollToEnd();
    }

    private bool Shows(ConsoleLevel? level) => level is null || _levelFilter.SelectedIndex switch
    {
        1 => level == ConsoleLevel.Error,
        2 => level == ConsoleLevel.Warn,
        3 => level == ConsoleLevel.Info,
        4 => level == ConsoleLevel.Log,
        5 => level == ConsoleLevel.Debug,
        _ => true,
    };

    private void ApplyLevelFilter()
    {
        foreach (var entry in _consoleLines.Children)
        {
            entry.IsVisible = Shows(entry.Tag as ConsoleLevel?);
        }
    }

    private void ClearConsole()
    {
        _consoleLines.Children.Clear();
        _propertyRequests.Clear();
        Send(new ReleaseRemoteObjects(Page, null, ConsoleObjectGroup));
    }

    /// <summary>The last segment of a URL ("app.js"), "(inline)" for a data: URL.</summary>
    private static string SourceName(string url)
    {
        if (url.StartsWith("data:", StringComparison.Ordinal))
        {
            return "(inline)";
        }

        var path = url.Split('?', '#')[0].TrimEnd('/');
        var slash = path.LastIndexOf('/');
        return slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : path;
    }
}

/// <summary>The source of a console line: the script's URL and its 1-based line (0 if unknown).</summary>
public sealed class DevToolsSourceEventArgs(string url, int line) : EventArgs
{
    public string Url { get; } = url;

    public int Line { get; } = line;
}
