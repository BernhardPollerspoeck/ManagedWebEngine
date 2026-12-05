using System.Collections.Specialized;
using System.Drawing;
using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.WinForms.DevTools;

/// <summary>
/// The Console tab: the page's console lines (<see cref="ConsoleMessage"/>) filtered by level, with a link to their source, and
/// an input line (with history) that evaluates JavaScript in the page (<see cref="EvaluateScript"/>); objects in a result
/// expand through <see cref="GetRemoteProperties"/>.
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly Color ErrorColor = Color.FromArgb(0xD0, 0x1B, 0x1B);
    private static readonly Color WarnColor = Color.FromArgb(0xA6, 0x5F, 0x00);
    private static readonly Color LinkColor = Color.FromArgb(0x1A, 0x5F, 0xB4);

    private static readonly string[] LevelFilters = ["All levels", "Errors", "Warnings", "Info", "Logs", "Debug"];
    private static readonly ConsoleLevel?[] FilterLevels = [null, ConsoleLevel.Error, ConsoleLevel.Warn, ConsoleLevel.Info, ConsoleLevel.Log, ConsoleLevel.Debug];

    private readonly FlowLayoutPanel _consoleLines = Lines();
    private readonly ComboBox _levelFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly TextBox _consoleInput = new() { Dock = DockStyle.Fill, Font = Monospace, BorderStyle = BorderStyle.None, PlaceholderText = "Evaluate JavaScript" };

    /// <summary>
    /// The source link of a console line was clicked: the script's URL and 1-based line. The host opens the source where it
    /// shows sources.
    /// </summary>
    public event EventHandler<DevToolsSourceEventArgs>? SourceLinkClicked;

    internal FlowLayoutPanel ConsoleLines => _consoleLines;

    internal TextBox ConsoleInput => _consoleInput;

    internal ComboBox LevelFilter => _levelFilter;

    private Control CreateConsole()
    {
        var console = _inspector.Console;
        var clear = new Button { Text = "Clear", AutoSize = true };
        clear.Click += (_, _) => console.Clear();
        _levelFilter.Items.AddRange(LevelFilters);
        _levelFilter.SelectedIndex = 0;
        _levelFilter.SelectedIndexChanged += (_, _) => console.LevelFilter = FilterLevels[Math.Max(0, _levelFilter.SelectedIndex)];
        _consoleInput.KeyDown += OnConsoleKeyDown;
        console.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ConsoleModel.Input) when _consoleInput.Text != console.Input:
                    _consoleInput.Text = console.Input;
                    _consoleInput.SelectionStart = console.Input.Length;
                    break;
                case nameof(ConsoleModel.LevelFilter):
                    foreach (Control line in _consoleLines.Controls)
                    {
                        line.Visible = line.Tag is ConsoleEntry entry && console.Shows(entry);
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
                ClearLines(_consoleLines);
                foreach (var entry in console.Entries)
                {
                    AddConsoleLine(entry);
                }
            }
        };

        var prompt = new Label { Text = "›", Font = Monospace, ForeColor = LinkColor, Dock = DockStyle.Left, Width = 18, TextAlign = ContentAlignment.MiddleCenter };
        var input = new Panel { Dock = DockStyle.Bottom, Height = _consoleInput.PreferredHeight + 8, Padding = new Padding(0, 4, 4, 4), BorderStyle = BorderStyle.FixedSingle };
        input.Controls.AddRange([_consoleInput, prompt]);
        var panel = new Panel();
        panel.Controls.AddRange([_consoleLines, input, Toolbar(clear, _levelFilter)]);
        return panel;
    }

    private void OnConsoleKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter:
                SubmitConsoleInput();
                break;
            case Keys.Up when _inspector.Console.History.Count > 0:
                StepHistory(-1);
                break;
            case Keys.Down when _inspector.Console.History.Count > 0:
                StepHistory(1);
                break;
            default:
                return;
        }

        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    /// <summary>Evaluates the input line in the page (Enter): echoes it, keeps it in the history and clears the line.</summary>
    internal void SubmitConsoleInput()
    {
        _inspector.Console.Input = _consoleInput.Text;
        _inspector.Console.Submit();
    }

    /// <summary>Up (-1) and Down (+1) walk the history; past its end the input line is empty again.</summary>
    internal void StepHistory(int delta)
    {
        _inspector.Console.Input = _consoleInput.Text;
        _inspector.Console.StepHistory(delta);
        // Also when the history gives the text already in the line (no change to report): the caret goes to its end.
        _consoleInput.Text = _inspector.Console.Input;
        _consoleInput.SelectionStart = _consoleInput.Text.Length;
    }

    /// <summary>A console line: a page line with its level's colour and source link, an echoed input, a result or an exception.</summary>
    private void AddConsoleLine(ConsoleEntry entry)
    {
        Control line = entry.Kind switch
        {
            ConsoleEntryKind.Message => ConsoleLine(entry),
            ConsoleEntryKind.Input => CodeLine("› " + entry.Text, MutedColor),
            ConsoleEntryKind.Exception => CodeLine(entry.Text, ErrorColor),
            _ => ValueView(entry.Value!),
        };
        line.Tag = entry;
        line.Visible = _inspector.Console.Shows(entry);
        AddLine(_consoleLines, line);
        _consoleLines.ScrollControlIntoView(line);
    }

    private static Label CodeLine(string text, Color color)
    {
        var line = Code(text);
        line.ForeColor = color;
        return line;
    }

    /// <summary>A page line: the text in the level's colour, the source link on the right.</summary>
    private Panel ConsoleLine(ConsoleEntry line)
    {
        var text = Code(line.Text);
        text.AutoSize = false;
        text.Dock = DockStyle.Fill;
        text.AutoEllipsis = true;
        if (line.Level switch { ConsoleLevel.Error => ErrorColor, ConsoleLevel.Warn => WarnColor, ConsoleLevel.Debug => MutedColor, _ => Color.Empty } is { IsEmpty: false } color)
        {
            text.ForeColor = color;
        }

        var panel = new Panel { Height = Monospace.Height + 4, Margin = new Padding(0, 1, 0, 1) };
        panel.Controls.Add(text);
        if (line.Source.Length > 0)
        {
            var source = new LinkLabel { Text = line.SourceLink, AutoSize = true, Dock = DockStyle.Right, LinkColor = LinkColor, UseMnemonic = false };
            _tips.SetToolTip(source, line.Source);
            // The view keeps one tooltip component: a line that goes (Clear) leaves it.
            source.Disposed += (_, _) => _tips.SetToolTip(source, null);
            source.LinkClicked += (_, _) => SourceLinkClicked?.Invoke(this, new DevToolsSourceEventArgs(line.Source, line.Line));
            panel.Controls.Add(source);
        }

        return panel;
    }

    /// <summary>A result: a primitive as text, an object as a tree that expands into its own properties.</summary>
    private static Control ValueView(RemoteObjectNode value)
    {
        if (!value.IsExpandable)
        {
            return Code(value.Header);
        }

        var tree = new TreeView { Font = Monospace, Height = 120, BorderStyle = BorderStyle.None, Margin = new Padding(0, 1, 0, 1) };
        BindPropertyTree(tree);
        tree.Nodes.Add(PropertyItem(value));
        return tree;
    }

    /// <summary>Expanding or collapsing an item expands or collapses its value.</summary>
    private static void BindPropertyTree(TreeView tree)
    {
        tree.BeforeExpand += (_, e) =>
        {
            if (e.Node?.Tag is RemoteObjectNode node)
            {
                node.IsExpanded = true;
            }
        };
        tree.AfterCollapse += (_, e) =>
        {
            if (e.Node?.Tag is RemoteObjectNode node)
            {
                node.IsExpanded = false;
            }
        };
    }

    /// <summary>The item of a value: an object shows a placeholder until it is expanded and its properties arrive.</summary>
    private static TreeNode PropertyItem(RemoteObjectNode node)
    {
        var item = new TreeNode(node.Header) { Tag = node };
        if (node.IsError)
        {
            item.ForeColor = ErrorColor;
        }

        void Sync()
        {
            // The new items go in before the old ones leave, so an expanded item stays expanded.
            var old = item.Nodes.Cast<TreeNode>().ToList();
            if (node.HasUnloadedChildren)
            {
                item.Nodes.Add(Placeholder());
            }

            foreach (var child in node.Children)
            {
                item.Nodes.Add(PropertyItem(child));
            }

            foreach (var gone in old)
            {
                gone.Remove();
            }

            if (node.IsExpanded && !item.IsExpanded && item.TreeView is not null)
            {
                item.Expand();
            }
        }

        Sync();
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RemoteObjectNode.HasUnloadedChildren))
            {
                Sync();
            }
            else if (e.PropertyName == nameof(RemoteObjectNode.IsExpanded) && node.IsExpanded != item.IsExpanded)
            {
                if (node.IsExpanded)
                {
                    item.Expand();
                }
                else
                {
                    item.Collapse();
                }
            }
        };
        return item;
    }
}

/// <summary>The source of a console line: the script's URL and its 1-based line (0 if unknown).</summary>
public sealed class DevToolsSourceEventArgs(string url, int line) : EventArgs
{
    public string Url { get; } = url;

    public int Line { get; } = line;
}
