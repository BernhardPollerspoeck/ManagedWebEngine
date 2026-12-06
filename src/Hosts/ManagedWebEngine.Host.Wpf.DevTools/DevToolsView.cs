using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Wpf.DevTools;

/// <summary>
/// The F12 inspector: the DOM tree of a page and the matched rules, box model and computed style of the selected element
/// (Elements tab), the page's console with an input line (Console tab), its requests (Network tab), the JavaScript debugger
/// (Sources tab), its live performance figures and long tasks (Performance tab) and its memory (Memory tab), a view over the
/// framework-neutral <see cref="DevToolsInspector"/>. It talks to the engine only through the host messages: it sends on
/// <see cref="Connection"/>, and the host passes the engine's messages of the page to <see cref="HandleMessage"/> (the connection
/// has one reader, usually the web view, which forwards them).
/// </summary>
public sealed partial class DevToolsView : UserControl
{
    // Frozen: the brushes are shared by every view, also on other UI threads.
    private static readonly Brush TagBrush = Frozen(0x88, 0x12, 0x80);
    private static readonly Brush AttributeBrush = Frozen(0x99, 0x45, 0x00);
    private static readonly Brush MutedBrush = Frozen(0x80, 0x80, 0x80);
    private static readonly FontFamily Monospace = new("Cascadia Mono, Consolas, Courier New");

    private const int SourcesTabIndex = 3;

    private readonly DevToolsInspector _inspector;
    private readonly TabControl _tabs = new();
    private readonly ToggleButton _inspect = new() { Content = "Select element", Margin = new Thickness(4), Padding = new Thickness(6, 2, 6, 2) };
    private readonly TreeView _tree = new() { FontFamily = Monospace, FontSize = 12, BorderThickness = new Thickness(0) };
    private readonly StackPanel _styles = new() { Margin = new Thickness(6) };
    private readonly Dictionary<DomTreeNode, TreeViewItem> _items = [];
    private readonly Dictionary<TreeViewItem, (DomTreeNode Node, Action Unsubscribe)> _nodes = [];

    public DevToolsView()
    {
        _inspector = new DevToolsInspector(message =>
        {
            if (Connection is { } connection)
            {
                _ = connection.SendAsync(message).AsTask();
            }
        });
        var elements = _inspector.Elements;
        _inspect.Checked += (_, _) => elements.InspectMode = true;
        _inspect.Unchecked += (_, _) => elements.InspectMode = false;
        _inspect.ToolTip = "Select an element in the page to inspect it";
        // The items' own Selected event (it bubbles to the tree), so a selection counts also before the tree laid its items out.
        _tree.AddHandler(TreeViewItem.SelectedEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is TreeViewItem { Tag: long nodeId } && nodeId != elements.SelectedNodeId)
            {
                elements.Select(nodeId);
            }
        }));
        elements.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ElementsModel.InspectMode):
                    _inspect.IsChecked = elements.InspectMode;
                    break;
                case nameof(ElementsModel.Styles) or nameof(ElementsModel.BoxModel):
                    ShowStyles();
                    break;
            }
        };
        elements.Roots.CollectionChanged += (_, _) => SyncItems(_tree.Items, elements.Roots, hasUnloaded: false);
        elements.Revealed += (_, node) =>
        {
            if (_items.TryGetValue(node, out var item))
            {
                item.IsSelected = true;
                item.BringIntoView();
            }
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Children = { _inspect } };
        var styles = new ScrollViewer { Content = _styles, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _tabs.Items.Add(new TabItem { Header = "Elements", Content = SplitPane(toolbar, _tree, styles) });
        _tabs.Items.Add(new TabItem { Header = "Console", Content = CreateConsole() });
        _tabs.Items.Add(new TabItem { Header = "Network", Content = CreateNetwork() });
        _tabs.Items.Add(new TabItem { Header = "Sources", Content = CreateSources() });
        var performanceTab = new TabItem { Header = "Performance", Content = CreatePerformance() };
        var memoryTab = new TabItem { Header = "Memory", Content = CreateMemory() };
        _tabs.Items.Add(performanceTab);
        _tabs.Items.Add(memoryTab);
        // The figures are asked for only while their tab is selected. The lists and boxes inside the tabs raise
        // SelectionChanged too; setting IsActive again to the same value changes nothing.
        _tabs.SelectionChanged += (_, _) =>
        {
            _inspector.Performance.IsActive = _tabs.SelectedItem == performanceTab;
            _inspector.Memory.IsActive = _tabs.SelectedItem == memoryTab;
        };
        _tabs.SelectedIndex = 0;
        Content = _tabs;
        ShowStyles();
    }

    /// <summary>The engine connection the inspector sends on; the host reads its messages.</summary>
    public IEngineConnection? Connection { get; set; }

    /// <summary>The inspected page.</summary>
    public PageId Page
    {
        get => _inspector.Page;
        set => _inspector.Page = value;
    }

    /// <summary>The node selected in the tree, null without selection.</summary>
    public long? SelectedNodeId => _inspector.Elements.SelectedNodeId;

    /// <summary>
    /// Opens the inspector (loads the tree, the engine reports DOM changes) or closes it (clears the highlight and the
    /// select-element mode). The view sends nothing while it is closed.
    /// </summary>
    public bool IsInspectorOpen
    {
        get => _inspector.IsOpen;
        set => _inspector.IsOpen = value;
    }

    /// <summary>The framework-neutral inspector the view shows.</summary>
    internal DevToolsInspector Inspector => _inspector;

    internal TabControl Tabs => _tabs;

    internal TreeView Tree => _tree;

    internal StackPanel StylesPanel => _styles;

    internal ToggleButton InspectButton => _inspect;

    internal TreeViewItem? ItemOf(long nodeId) => _inspector.Elements.Find(nodeId) is { } node ? _items.GetValueOrDefault(node) : null;

    /// <summary>Handles an engine message of the page (the host calls it on the UI thread for every message it reads).</summary>
    public void HandleMessage(EngineMessage message) => _inspector.HandleMessage(message);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>A tab's layout: a toolbar across the top, below it the main pane and a detail pane with a splitter between them.</summary>
    private static Grid SplitPane(UIElement toolbar, UIElement main, UIElement detail)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var splitter = ColumnSplitter();
        Grid.SetColumnSpan(toolbar, 3);
        Grid.SetRow(main, 1);
        Grid.SetRow(splitter, 1);
        Grid.SetColumn(splitter, 1);
        Grid.SetRow(detail, 1);
        Grid.SetColumn(detail, 2);
        grid.Children.Add(toolbar);
        grid.Children.Add(main);
        grid.Children.Add(splitter);
        grid.Children.Add(detail);
        return grid;
    }

    private static GridSplitter ColumnSplitter() => new()
    {
        Width = 4,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ResizeDirection = GridResizeDirection.Columns,
        Background = MutedBrush,
    };

    /// <summary>
    /// Makes a list of tree items show the nodes: items of nodes still there stay (so subtrees stay expanded and the selection
    /// stays), new nodes get new items, a node with unloaded children shows a placeholder.
    /// </summary>
    private void SyncItems(ItemCollection list, IList<DomTreeNode> nodes, bool hasUnloaded)
    {
        var desired = nodes.Select(n => _items.TryGetValue(n, out var item) ? item : CreateItem(n)).ToList();
        // Removed items go first, so items still there only move when the order really changed (a moved item loses the
        // tree's selection).
        foreach (var removed in list.OfType<TreeViewItem>().Where(i => i.Tag is long && !desired.Contains(i)).ToList())
        {
            Forget(removed);
            list.Remove(removed);
        }

        if (hasUnloaded && desired.Count == 0)
        {
            if (list.Count != 1 || list[0] is not TreeViewItem { Tag: null })
            {
                list.Clear();
                list.Add(Placeholder());
            }

            return;
        }

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < list.Count && ReferenceEquals(list[i], desired[i]))
            {
                continue;
            }

            if (list.Contains(desired[i]))
            {
                list.Remove(desired[i]);
            }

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
        if (_nodes.Remove(item, out var known))
        {
            known.Unsubscribe();
            if (_items.TryGetValue(known.Node, out var current) && current == item)
            {
                _items.Remove(known.Node);
            }
        }

        foreach (var child in item.Items.OfType<TreeViewItem>())
        {
            Forget(child);
        }
    }

    private TreeViewItem CreateItem(DomTreeNode node)
    {
        var item = new TreeViewItem { Tag = node.NodeId };
        SetHeader(item, node);
        _items[node] = item;
        SyncItems(item.Items, node.Children, node.HasUnloadedChildren);
        item.IsExpanded = node.IsExpanded;

        void ChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncItems(item.Items, node.Children, node.HasUnloadedChildren);

        void NodeChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(DomTreeNode.Node):
                    SetHeader(item, node);
                    break;
                case nameof(DomTreeNode.HasUnloadedChildren):
                    SyncItems(item.Items, node.Children, node.HasUnloadedChildren);
                    break;
                case nameof(DomTreeNode.IsExpanded):
                    item.IsExpanded = node.IsExpanded;
                    break;
            }
        }

        node.Children.CollectionChanged += ChildrenChanged;
        node.PropertyChanged += NodeChanged;
        _nodes[item] = (node, () =>
        {
            node.Children.CollectionChanged -= ChildrenChanged;
            node.PropertyChanged -= NodeChanged;
        });
        // Expanded and Collapsed bubble up from the items below: only the item's own count.
        void ExpandedChanged(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, item) && _nodes.ContainsKey(item))
            {
                node.IsExpanded = item.IsExpanded;
            }
        }

        item.Expanded += ExpandedChanged;
        item.Collapsed += ExpandedChanged;
        return item;
    }

    /// <summary>The node's line in the tree; hovering it highlights the node in the page, leaving it the selection again.</summary>
    private void SetHeader(TreeViewItem item, DomTreeNode node)
    {
        // A transparent background makes the whole line hit-testable, not only the glyphs.
        var header = new Border { Background = Brushes.Transparent, Child = HeaderOf(node.Node, [.. node.Attributes]) };
        header.MouseEnter += (_, _) => _inspector.Elements.Hover(node.NodeId);
        header.MouseLeave += (_, _) => _inspector.Elements.EndHover();
        item.Header = header;
    }

    private static TreeViewItem Placeholder() => new() { Header = "…", Foreground = MutedBrush };

    private void ShowStyles()
    {
        _styles.Children.Clear();
        if (_inspector.Elements.Styles is not { Found: true } styles)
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
            var source = new TextBlock { Text = DevToolsText.RuleSource(rule), Foreground = MutedBrush, FontSize = 11, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(source, Dock.Right);
            header.Children.Add(source);
            header.Children.Add(new TextBlock { Text = rule.Selector + " {", FontFamily = Monospace, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            block.Children.Add(header);
            foreach (var declaration in styles.Declarations.Where(d => d.RuleIndex == i))
            {
                var line = new TextBlock
                {
                    Text = DevToolsText.Declaration(declaration),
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

        if (_inspector.Elements.BoxModel is { Found: true } box)
        {
            _styles.Children.Add(Heading("Box model"));
            foreach (var (name, rect) in new[] { ("margin", box.Margin), ("border", box.Border), ("padding", box.Padding), ("content", box.Content) })
            {
                _styles.Children.Add(new TextBlock { Text = DevToolsText.Box(name, rect), FontFamily = Monospace });
            }
        }

        _styles.Children.Add(Heading("Computed"));
        foreach (var property in styles.Computed)
        {
            _styles.Children.Add(new TextBlock { Text = $"{property.Name}: {property.Value}", FontFamily = Monospace, TextWrapping = TextWrapping.Wrap });
        }
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 4) };

    /// <summary>The tree line of a node: &lt;tag id="x"&gt;, "text", &lt;!-- comment --&gt; or the doctype.</summary>
    internal static TextBlock HeaderOf(DomNode node, DomAttribute[] attributes)
    {
        switch (node.Kind)
        {
            case DomNodeKind.Element:
                var text = new TextBlock();
                text.Inlines.Add(new Run("<" + node.Name) { Foreground = TagBrush });
                foreach (var attribute in attributes)
                {
                    text.Inlines.Add(new Run(" " + attribute.Name) { Foreground = AttributeBrush });
                    text.Inlines.Add(new Run("=\"" + attribute.Value + "\""));
                }

                text.Inlines.Add(new Run(">") { Foreground = TagBrush });
                return text;
            case DomNodeKind.Text:
                return new TextBlock { Text = "\"" + DevToolsText.Shorten(node.Value.Trim()) + "\"" };
            case DomNodeKind.Comment:
                return new TextBlock { Text = "<!--" + DevToolsText.Shorten(node.Value) + "-->", Foreground = MutedBrush };
            case DomNodeKind.DocumentType:
                return new TextBlock { Text = "<!DOCTYPE " + node.Name + ">", Foreground = MutedBrush };
            default:
                return new TextBlock { Text = node.Name };
        }
    }
}
