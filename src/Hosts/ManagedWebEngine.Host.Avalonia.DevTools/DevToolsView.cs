using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Avalonia.DevTools;

/// <summary>
/// The F12 inspector: the DOM tree of a page and the matched rules, box model and computed style of the selected element
/// (Elements tab), the page's console with an input line (Console tab), its requests (Network tab) and the JavaScript debugger (Sources tab). It talks to the engine only through the host messages: it sends on <see cref="Connection"/>, and the
/// host passes the engine's messages of the page to <see cref="HandleMessage"/> (the connection has one reader, usually
/// the web view, which forwards them).
/// </summary>
public sealed partial class DevToolsView : UserControl
{
    private static readonly IBrush TagBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x12, 0x80));
    private static readonly IBrush AttributeBrush = new SolidColorBrush(Color.FromRgb(0x99, 0x45, 0x00));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
    private static readonly FontFamily Monospace = new("Cascadia Mono, Consolas, DejaVu Sans Mono, Noto Sans Mono, monospace");

    private const int SourcesTabIndex = 3;

    private readonly TabControl _tabs = new();
    private readonly ToggleButton _inspect = new() { Content = "Select element", Margin = new Thickness(4) };
    private readonly TreeView _tree = new() { FontFamily = Monospace, FontSize = 12 };
    private readonly StackPanel _styles = new() { Margin = new Thickness(6) };
    private readonly Dictionary<long, TreeViewItem> _items = [];
    private readonly HashSet<long> _requested = [];
    private readonly Dictionary<long, long> _childRequests = [];
    private bool _open;
    private long _nextRequest;
    private long _stylesRequest;
    private long _boxRequest;
    private NodeBoxModel? _box;
    private NodeStyles? _nodeStyles;
    private DomNode[]? _reveal;

    public DevToolsView()
    {
        _inspect.IsCheckedChanged += (_, _) =>
        {
            var on = _inspect.IsChecked == true;
            Send(new SetInspectMode(Page, on));
            // Switched off without a pick: the page highlights the selected node again (an inspected element selects itself).
            if (!on && _reveal is null && SelectedNodeId is { } selected)
            {
                Send(new HighlightNode(Page, selected));
            }
        };
        ToolTip.SetTip(_inspect, "Select an element in the page to inspect it");
        _tree.SelectionChanged += (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: long nodeId })
            {
                Select(nodeId);
            }
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Children = { _inspect } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,4,2*"), RowDefinitions = new RowDefinitions("Auto,*") };
        var tree = new ScrollViewer { Content = _tree, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = MutedBrush };
        var styles = new ScrollViewer { Content = _styles, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumnSpan(toolbar, 3);
        Grid.SetRow(tree, 1);
        Grid.SetRow(splitter, 1);
        Grid.SetColumn(splitter, 1);
        Grid.SetRow(styles, 1);
        Grid.SetColumn(styles, 2);
        grid.Children.AddRange([toolbar, tree, splitter, styles]);
        _tabs.Items.Add(new TabItem { Header = "Elements", Content = grid });
        _tabs.Items.Add(new TabItem { Header = "Console", Content = CreateConsole() });
        _tabs.Items.Add(new TabItem { Header = "Network", Content = CreateNetwork() });
        _tabs.Items.Add(new TabItem { Header = "Sources", Content = CreateSources() });
        Content = _tabs;
        ShowStyles();
    }

    /// <summary>The engine connection the inspector sends on; the host reads its messages.</summary>
    public IEngineConnection? Connection { get; set; }

    /// <summary>The inspected page.</summary>
    public PageId Page { get; set; }

    /// <summary>The node selected in the tree, null without selection.</summary>
    public long? SelectedNodeId { get; private set; }

    /// <summary>
    /// Opens the inspector (loads the tree, the engine reports DOM changes) or closes it (clears the highlight and the
    /// select-element mode). The view sends nothing while it is closed.
    /// </summary>
    public bool IsInspectorOpen
    {
        get => _open;
        set
        {
            if (value == _open)
            {
                return;
            }

            if (value)
            {
                _open = true;
                Send(new SetInspectorEnabled(Page, true));
                Reset();
                Send(new SetNetworkEnabled(Page, true));
                ResetSources();
                Send(new SetDebuggerEnabled(Page, true));
                foreach (var (url, line) in _breakpoints)
                {
                    Send(new SetBreakpoint(Page, url, line, 0));
                }

                // Closing turned pausing on exceptions off in the engine: the view's choice holds again.
                if (_exceptionMode.SelectedIndex > 0)
                {
                    Send(new SetPauseOnExceptions(Page, (PauseOnExceptions)_exceptionMode.SelectedIndex));
                }
            }
            else
            {
                Send(new SetDebuggerEnabled(Page, false));
                EndPause();
                Send(new SetNetworkEnabled(Page, false));
                Send(new SetInspectorEnabled(Page, false));
                _open = false;
                _inspect.IsChecked = false;
            }
        }
    }

    internal TabControl Tabs => _tabs;

    internal TreeView Tree => _tree;

    internal StackPanel StylesPanel => _styles;

    internal ToggleButton InspectButton => _inspect;

    internal TreeViewItem? ItemOf(long nodeId) => _items.GetValueOrDefault(nodeId);

    /// <summary>Handles an engine message of the page (the host calls it on the UI thread for every message it reads).</summary>
    public void HandleMessage(EngineMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_open || message.Page != Page)
        {
            return;
        }

        switch (message)
        {
            case DomChildren children when _childRequests.Remove(children.RequestId, out var parent) && parent == children.ParentNodeId:
                ShowChildren(children);
                ContinueReveal();
                break;

            case DomChildrenChanged changed when changed.NodeId == 0 || _items.ContainsKey(changed.NodeId):
                ChildrenChanged(changed);
                break;

            case DomNodeChanged changed when _items.TryGetValue(changed.Node.NodeId, out var item):
                SetHeader(item, changed.Node, changed.Attributes);
                break;

            case DomDocumentReplaced:
                Reset();
                ResetSources();
                break;

            case NodeStyles styles when styles.RequestId == _stylesRequest:
                _nodeStyles = styles;
                ShowStyles();
                break;

            case NodeBoxModel box when box.RequestId == _boxRequest:
                _box = box;
                ShowStyles();
                break;

            case NodeInspected inspected:
                _reveal = inspected.Path;
                _inspect.IsChecked = false;
                ContinueReveal();
                break;

            default:
                HandleConsoleMessage(message);
                HandleNetworkMessage(message);
                HandleDebuggerMessage(message);
                break;
        }
    }

    private void Reset()
    {
        _tree.Items.Clear();
        _items.Clear();
        _requested.Clear();
        _childRequests.Clear();
        _reveal = null;
        SelectedNodeId = null;
        _nodeStyles = null;
        _box = null;
        ShowStyles();
        RequestChildren(0);
    }

    private void RequestChildren(long parentNodeId)
    {
        _requested.Add(parentNodeId);
        var request = ++_nextRequest;
        _childRequests[request] = parentNodeId;
        Send(new GetDomChildren(Page, request, parentNodeId));
    }

    private void ShowChildren(DomChildren children)
    {
        var list = children.ParentNodeId == 0 ? _tree.Items : _items.TryGetValue(children.ParentNodeId, out var parent) ? parent.Items : null;
        if (list is null)
        {
            return;
        }

        // Nodes still there keep their items, so subtrees stay expanded and the selection stays; new nodes get new items.
        var desired = new List<TreeViewItem>();
        foreach (var node in children.Children)
        {
            DomAttribute[] attributes = [.. children.Attributes.Where(a => a.NodeId == node.NodeId)];
            if (_items.TryGetValue(node.NodeId, out var existing) && list.Contains(existing))
            {
                SetHeader(existing, node, attributes);
                if (!_requested.Contains(node.NodeId))
                {
                    existing.Items.Clear();
                    if (node.ChildCount > 0)
                    {
                        existing.Items.Add(Placeholder());
                    }
                }

                desired.Add(existing);
            }
            else
            {
                desired.Add(CreateItem(node, attributes));
            }
        }

        foreach (var removed in list.OfType<TreeViewItem>().Where(i => i.Tag is long && !desired.Contains(i)).ToList())
        {
            Forget(removed);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < list.Count && ReferenceEquals(list[i], desired[i]))
            {
                continue;
            }

            list.Remove(desired[i]);
            list.Insert(i, desired[i]);
        }

        while (list.Count > desired.Count)
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    /// <summary>A node left the tree: its item and those below it are forgotten.</summary>
    private void Forget(TreeViewItem item)
    {
        if (item.Tag is long nodeId)
        {
            _items.Remove(nodeId);
            _requested.Remove(nodeId);
            if (SelectedNodeId == nodeId)
            {
                SelectedNodeId = null;
            }
        }

        foreach (var child in item.Items.OfType<TreeViewItem>())
        {
            Forget(child);
        }
    }

    private TreeViewItem CreateItem(DomNode node, DomAttribute[] attributes)
    {
        var item = new TreeViewItem { Tag = node.NodeId };
        SetHeader(item, node, attributes);
        _items[node.NodeId] = item;
        _requested.Remove(node.NodeId);
        if (node.ChildCount > 0)
        {
            item.Items.Add(Placeholder());
        }

        item.PropertyChanged += (_, e) =>
        {
            if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded && !_requested.Contains(node.NodeId))
            {
                RequestChildren(node.NodeId);
            }
        };
        return item;
    }

    /// <summary>The node's line in the tree; hovering it highlights the node in the page, leaving it the selection again.</summary>
    private void SetHeader(TreeViewItem item, DomNode node, DomAttribute[] attributes)
    {
        // A transparent background makes the whole line hit-testable, not only the glyphs.
        var header = new Border { Background = Brushes.Transparent, Child = HeaderOf(node, attributes) };
        header.PointerEntered += (_, _) => Send(new HighlightNode(Page, node.NodeId));
        header.PointerExited += (_, _) =>
            Send(SelectedNodeId is { } selected ? new HighlightNode(Page, selected) : new ClearHighlight(Page));
        item.Header = header;
    }

    private static TreeViewItem Placeholder() => new() { Header = "…", Foreground = MutedBrush };

    private void ChildrenChanged(DomChildrenChanged changed)
    {
        if (changed.NodeId == 0 || (_items.TryGetValue(changed.NodeId, out var item) && _requested.Contains(changed.NodeId)))
        {
            RequestChildren(changed.NodeId);
        }
        else if (_items.TryGetValue(changed.NodeId, out var collapsed))
        {
            collapsed.Items.Clear();
            if (changed.ChildCount > 0)
            {
                collapsed.Items.Add(Placeholder());
            }
        }
    }

    /// <summary>Expands the tree along the path of an inspected element, one level per answer, and selects the element.</summary>
    private void ContinueReveal()
    {
        if (_reveal is not { } path)
        {
            return;
        }

        for (var i = 0; i < path.Length; i++)
        {
            if (!_items.TryGetValue(path[i].NodeId, out var item))
            {
                if (i == 0 && !_requested.Contains(0))
                {
                    RequestChildren(0);
                }

                return;
            }

            if (i == path.Length - 1)
            {
                _reveal = null;
                _tree.SelectedItem = item;
                item.BringIntoView();
                return;
            }

            if (!_requested.Contains(path[i].NodeId) || item.Items.Count == 1 && item.Items[0] is TreeViewItem { Tag: null })
            {
                item.IsExpanded = true;
                if (!_requested.Contains(path[i].NodeId))
                {
                    RequestChildren(path[i].NodeId);
                }

                if (!_items.ContainsKey(path[i + 1].NodeId))
                {
                    return;
                }
            }

            item.IsExpanded = true;
        }
    }

    private void Select(long nodeId)
    {
        SelectedNodeId = nodeId;
        _stylesRequest = ++_nextRequest;
        Send(new GetNodeStyles(Page, _stylesRequest, nodeId));
        _boxRequest = ++_nextRequest;
        Send(new GetBoxModel(Page, _boxRequest, nodeId));
        Send(new HighlightNode(Page, nodeId));
    }

    private void ShowStyles()
    {
        _styles.Children.Clear();
        if (_nodeStyles is not { Found: true } styles)
        {
            _styles.Children.Add(new TextBlock { Text = "Select an element to see its styles.", Foreground = MutedBrush });
            return;
        }

        _styles.Children.Add(Heading("Styles"));
        for (var i = 0; i < styles.Rules.Length; i++)
        {
            var rule = styles.Rules[i];
            var block = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var header = new DockPanel();
            var source = new TextBlock { Text = SourceText(rule), Foreground = MutedBrush, FontSize = 11, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(source, Dock.Right);
            header.Children.Add(source);
            header.Children.Add(new TextBlock { Text = rule.Selector + " {", FontFamily = Monospace, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            block.Children.Add(header);
            foreach (var declaration in styles.Declarations.Where(d => d.RuleIndex == i))
            {
                var line = new TextBlock
                {
                    Text = $"  {declaration.Property}: {declaration.Value}{(declaration.Important ? " !important" : "")};",
                    FontFamily = Monospace,
                    TextWrapping = TextWrapping.Wrap,
                };
                if (declaration.Overridden)
                {
                    // Struck through and grey, as in browser DevTools; the others keep the theme's text colour.
                    line.TextDecorations = TextDecorations.Strikethrough;
                    line.Foreground = MutedBrush;
                }

                block.Children.Add(line);
            }

            block.Children.Add(new TextBlock { Text = "}", FontFamily = Monospace });
            _styles.Children.Add(block);
        }

        if (_box is { Found: true } box)
        {
            _styles.Children.Add(Heading("Box model"));
            foreach (var (name, rect) in new[] { ("margin", box.Margin), ("border", box.Border), ("padding", box.Padding), ("content", box.Content) })
            {
                _styles.Children.Add(new TextBlock
                {
                    Text = $"{name}: {Number(rect.Width)} × {Number(rect.Height)} at {Number(rect.X)}, {Number(rect.Y)}",
                    FontFamily = Monospace,
                });
            }
        }

        _styles.Children.Add(Heading("Computed"));
        foreach (var property in styles.Computed)
        {
            _styles.Children.Add(new TextBlock { Text = $"{property.Name}: {property.Value}", FontFamily = Monospace, TextWrapping = TextWrapping.Wrap });
        }
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 6, 0, 4) };

    /// <summary>"site.css:12", "user agent stylesheet" or the URL's last segment.</summary>
    internal static string SourceText(MatchedCssRule rule)
    {
        if (rule.Origin == CssRuleOrigin.UserAgent)
        {
            return "user agent stylesheet";
        }

        if (rule.Origin == CssRuleOrigin.StyleAttribute)
        {
            return "style attribute";
        }

        var name = rule.Source;
        if (name.StartsWith("data:", StringComparison.Ordinal))
        {
            name = "(inline)";
        }
        else
        {
            var path = name.Split('?', '#')[0].TrimEnd('/');
            var slash = path.LastIndexOf('/');
            name = slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : path;
        }

        return rule.Line > 0 ? $"{name}:{rule.Line}" : name;
    }

    /// <summary>The tree line of a node: &lt;tag id="x"&gt;, "text", &lt;!-- comment --&gt; or the doctype.</summary>
    internal static TextBlock HeaderOf(DomNode node, DomAttribute[] attributes)
    {
        switch (node.Kind)
        {
            case DomNodeKind.Element:
                var text = new TextBlock();
                text.Inlines!.Add(new global::Avalonia.Controls.Documents.Run("<" + node.Name) { Foreground = TagBrush });
                foreach (var attribute in attributes)
                {
                    text.Inlines.Add(new global::Avalonia.Controls.Documents.Run(" " + attribute.Name) { Foreground = AttributeBrush });
                    text.Inlines.Add(new global::Avalonia.Controls.Documents.Run("=\"" + attribute.Value + "\""));
                }

                text.Inlines.Add(new global::Avalonia.Controls.Documents.Run(">") { Foreground = TagBrush });
                return text;
            case DomNodeKind.Text:
                return new TextBlock { Text = "\"" + Shorten(node.Value.Trim()) + "\"" };
            case DomNodeKind.Comment:
                return new TextBlock { Text = "<!--" + Shorten(node.Value) + "-->", Foreground = MutedBrush };
            case DomNodeKind.DocumentType:
                return new TextBlock { Text = "<!DOCTYPE " + node.Name + ">", Foreground = MutedBrush };
            default:
                return new TextBlock { Text = node.Name };
        }
    }

    private static string Shorten(string text) => text.Length > 120 ? text[..120] + "…" : text;

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private void Send(HostMessage message)
    {
        if (_open && Connection is { } connection)
        {
            _ = connection.SendAsync(message).AsTask();
        }
    }
}
