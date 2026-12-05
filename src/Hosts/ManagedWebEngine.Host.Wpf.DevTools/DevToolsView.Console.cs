using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Wpf.DevTools;

/// <summary>
/// The Console tab: the page's console lines (<see cref="ConsoleMessage"/>) filtered by level, with a link to their source, and
/// an input line (with history) that evaluates JavaScript in the page (<see cref="EvaluateScript"/>); objects in a result
/// expand through <see cref="GetRemoteProperties"/>.
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly Brush ErrorBrush = Frozen(0xD0, 0x1B, 0x1B);
    private static readonly Brush WarnBrush = Frozen(0xA6, 0x5F, 0x00);
    private static readonly Brush LinkBrush = Frozen(0x1A, 0x5F, 0xB4);

    private static readonly string[] LevelFilters = ["All levels", "Errors", "Warnings", "Info", "Logs", "Debug"];
    private static readonly ConsoleLevel?[] FilterLevels = [null, ConsoleLevel.Error, ConsoleLevel.Warn, ConsoleLevel.Info, ConsoleLevel.Log, ConsoleLevel.Debug];

    private readonly StackPanel _consoleLines = new() { Margin = new Thickness(4) };
    private readonly ScrollViewer _consoleScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ComboBox _levelFilter = new() { Margin = new Thickness(4), MinWidth = 110, ItemsSource = LevelFilters, SelectedIndex = 0 };
    private readonly TextBox _consoleInput = new()
    {
        FontFamily = Monospace,
        BorderThickness = new Thickness(0),
        VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Evaluate JavaScript",
    };

    /// <summary>
    /// The source link of a console line was clicked: the script's URL and 1-based line. The host opens the source where it
    /// shows sources.
    /// </summary>
    public event EventHandler<DevToolsSourceEventArgs>? SourceLinkClicked;

    internal StackPanel ConsoleLines => _consoleLines;

    internal TextBox ConsoleInput => _consoleInput;

    internal ComboBox LevelFilter => _levelFilter;

    private DockPanel CreateConsole()
    {
        var console = _inspector.Console;
        var clear = new Button { Content = "Clear", Margin = new Thickness(4), Padding = new Thickness(6, 2, 6, 2) };
        clear.Click += (_, _) => console.Clear();
        _levelFilter.SelectionChanged += (_, _) => console.LevelFilter = FilterLevels[Math.Max(0, _levelFilter.SelectedIndex)];
        _consoleInput.PreviewKeyDown += OnConsoleKeyDown;
        _consoleScroll.Content = _consoleLines;
        console.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ConsoleModel.Input) when _consoleInput.Text != console.Input:
                    _consoleInput.Text = console.Input;
                    _consoleInput.CaretIndex = console.Input.Length;
                    break;
                case nameof(ConsoleModel.LevelFilter):
                    foreach (FrameworkElement line in _consoleLines.Children)
                    {
                        line.Visibility = line.Tag is ConsoleEntry entry && console.Shows(entry) ? Visibility.Visible : Visibility.Collapsed;
                    }

                    break;
            }
        };
        console.Entries.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (ConsoleEntry entry in added)
                {
                    AddConsoleLine(entry);
                }
            }
            else
            {
                _consoleLines.Children.Clear();
                foreach (var entry in console.Entries)
                {
                    AddConsoleLine(entry);
                }
            }
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Children = { clear, _levelFilter } };
        var prompt = new TextBlock { Text = "›", FontFamily = Monospace, Foreground = LinkBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        var input = new DockPanel { Children = { prompt, _consoleInput } };
        DockPanel.SetDock(prompt, Dock.Left);
        var inputBorder = new Border { BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = input };
        var panel = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(inputBorder, Dock.Bottom);
        panel.Children.Add(toolbar);
        panel.Children.Add(inputBorder);
        panel.Children.Add(_consoleScroll);
        return panel;
    }

    private void OnConsoleKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                SubmitConsoleInput();
                e.Handled = true;
                break;
            case Key.Up when _inspector.Console.History.Count > 0:
                StepHistory(-1);
                e.Handled = true;
                break;
            case Key.Down when _inspector.Console.History.Count > 0:
                StepHistory(1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Evaluates the input line in the page (Enter): echoes it, keeps it in the history and clears the line.</summary>
    internal void SubmitConsoleInput()
    {
        _inspector.Console.Input = _consoleInput.Text ?? string.Empty;
        _inspector.Console.Submit();
    }

    /// <summary>Up (-1) and Down (+1) walk the history; past its end the input line is empty again.</summary>
    internal void StepHistory(int delta)
    {
        _inspector.Console.Input = _consoleInput.Text ?? string.Empty;
        _inspector.Console.StepHistory(delta);
        // Also when the history gives the text already in the line (no change to report): the caret goes to its end.
        _consoleInput.Text = _inspector.Console.Input;
        _consoleInput.CaretIndex = _consoleInput.Text.Length;
    }

    /// <summary>A console line: a page line with its level's colour and source link, an echoed input, a result or an exception.</summary>
    private void AddConsoleLine(ConsoleEntry entry)
    {
        UIElement line = entry.Kind switch
        {
            ConsoleEntryKind.Message => ConsoleLine(entry),
            ConsoleEntryKind.Input => new TextBlock { Text = "› " + entry.Text, FontFamily = Monospace, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap },
            ConsoleEntryKind.Exception => new TextBlock { Text = entry.Text, FontFamily = Monospace, Foreground = ErrorBrush, TextWrapping = TextWrapping.Wrap },
            _ => ValueView(entry.Value!),
        };
        var border = new Border
        {
            Tag = entry,
            BorderBrush = MutedBrush,
            BorderThickness = new Thickness(0, 0, 0, 0.5),
            Padding = new Thickness(0, 1, 0, 1),
            Child = line,
            Visibility = _inspector.Console.Shows(entry) ? Visibility.Visible : Visibility.Collapsed,
        };
        _consoleLines.Children.Add(border);
        _consoleScroll.ScrollToEnd();
    }

    /// <summary>A page line: the text in the level's colour, the source link on the right.</summary>
    private DockPanel ConsoleLine(ConsoleEntry line)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        if (line.Source.Length > 0)
        {
            var source = new TextBlock
            {
                Text = line.SourceLink,
                Foreground = LinkBrush,
                TextDecorations = TextDecorations.Underline,
                Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 0, 0),
                ToolTip = line.Source,
            };
            source.MouseLeftButtonDown += (_, _) => SourceLinkClicked?.Invoke(this, new DevToolsSourceEventArgs(line.Source, line.Line));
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
    private static UIElement ValueView(RemoteObjectNode value)
    {
        if (!value.IsExpandable)
        {
            return new TextBlock { Text = value.Header, FontFamily = Monospace, TextWrapping = TextWrapping.Wrap };
        }

        var tree = new TreeView { FontFamily = Monospace, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        tree.Items.Add(PropertyItem(value));
        return tree;
    }

    /// <summary>The item of a value: an object shows a placeholder until it is expanded and its properties arrive.</summary>
    private static TreeViewItem PropertyItem(RemoteObjectNode node)
    {
        var item = new TreeViewItem { Header = node.Header };
        if (node.IsError)
        {
            item.Foreground = ErrorBrush;
        }

        void Sync()
        {
            item.Items.Clear();
            if (node.HasUnloadedChildren)
            {
                item.Items.Add(Placeholder());
            }

            foreach (var child in node.Children)
            {
                item.Items.Add(PropertyItem(child));
            }
        }

        Sync();
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RemoteObjectNode.HasUnloadedChildren))
            {
                Sync();
            }
            else if (e.PropertyName == nameof(RemoteObjectNode.IsExpanded))
            {
                item.IsExpanded = node.IsExpanded;
            }
        };
        item.IsExpanded = node.IsExpanded;
        // Expanded and Collapsed bubble up from the items below: only the item's own count.
        void ExpandedChanged(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, item))
            {
                node.IsExpanded = item.IsExpanded;
            }
        }

        item.Expanded += ExpandedChanged;
        item.Collapsed += ExpandedChanged;
        return item;
    }
}

/// <summary>The source of a console line: the script's URL and its 1-based line (0 if unknown).</summary>
public sealed class DevToolsSourceEventArgs(string url, int line) : EventArgs
{
    public string Url { get; } = url;

    public int Line { get; } = line;
}
