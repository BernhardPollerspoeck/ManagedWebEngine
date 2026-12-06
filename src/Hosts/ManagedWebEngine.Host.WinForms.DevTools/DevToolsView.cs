using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.WinForms.DevTools;

/// <summary>
/// The F12 inspector: the DOM tree of a page and the matched rules, box model and computed style of the selected element
/// (Elements tab), the page's console with an input line (Console tab), its requests (Network tab), the JavaScript debugger
/// (Sources tab) and the live performance and memory figures (Performance and Memory tabs), a view over the framework-neutral
/// <see cref="DevToolsInspector"/>. It talks to the engine only through the host messages: it sends on <see cref="Connection"/>,
/// and the host passes the engine's messages of the page to <see cref="HandleMessage"/> (the connection has one reader, usually
/// the web view, which forwards them).
/// </summary>
[DesignerCategory("Code")]
public sealed partial class DevToolsView : UserControl
{
    private static readonly Color MutedColor = Color.FromArgb(0x80, 0x80, 0x80);
    private static readonly Font Monospace = new(FontFamily.GenericMonospace, 9f);
    private static readonly Font MonospaceBold = new(FontFamily.GenericMonospace, 9f, FontStyle.Bold);
    private static readonly Font MonospaceStruck = new(FontFamily.GenericMonospace, 9f, FontStyle.Strikeout);
    private static readonly Font BoldFont = new(SystemFonts.DefaultFont, FontStyle.Bold);

    private const int SourcesTabIndex = 3;

    private readonly DevToolsInspector _inspector;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly CheckBox _inspect = new() { Text = "Select element", Appearance = Appearance.Button, AutoSize = true };
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, Font = Monospace, HideSelection = false, BorderStyle = BorderStyle.None };
    private readonly FlowLayoutPanel _styles = Lines();
    private readonly Dictionary<DomTreeNode, TreeNode> _items = [];
    private readonly Dictionary<TreeNode, (DomTreeNode Node, Action Unsubscribe)> _nodes = [];
    private readonly ToolTip _tips = new();
    private TreeNode? _hovered;
    private int _syncing;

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
        _inspect.CheckedChanged += (_, _) => elements.InspectMode = _inspect.Checked;
        _tips.SetToolTip(_inspect, "Select an element in the page to inspect it");
        _tree.AfterSelect += (_, _) =>
        {
            // While the tree follows the model, the selection the tree moves itself (a removed or moved item) is not the
            // person's: SyncItems puts the model's selection back afterwards.
            if (_syncing == 0 && _tree.SelectedNode is { Tag: DomTreeNode node } && node.NodeId != elements.SelectedNodeId)
            {
                elements.Select(node.NodeId);
            }
        };
        _tree.BeforeExpand += (_, e) =>
        {
            if (e.Node is { } item && _nodes.TryGetValue(item, out var known))
            {
                known.Node.IsExpanded = true;
            }
        };
        _tree.AfterCollapse += (_, e) =>
        {
            if (e.Node is { } item && _nodes.TryGetValue(item, out var known))
            {
                known.Node.IsExpanded = false;
            }
        };
        // Hovering a node's line highlights the node in the page; leaving the lines highlights the selection again.
        _tree.MouseMove += (_, e) => HoverItem(_tree.GetNodeAt(e.Location));
        _tree.MouseLeave += (_, _) => HoverItem(null);
        elements.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ElementsModel.InspectMode):
                    _inspect.Checked = elements.InspectMode;
                    break;
                case nameof(ElementsModel.Styles) or nameof(ElementsModel.BoxModel):
                    ShowStyles();
                    break;
            }
        };
        elements.Roots.CollectionChanged += (_, _) => SyncItems(_tree.Nodes, elements.Roots, hasUnloaded: false);
        elements.Revealed += (_, node) =>
        {
            if (_items.TryGetValue(node, out var item))
            {
                _tree.SelectedNode = item;
                item.EnsureVisible();
            }
        };

        var toolbar = Toolbar(_inspect);
        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 4 };
        split.Panel1.Controls.Add(_tree);
        split.Panel2.Controls.Add(_styles);
        var elementsPage = new TabPage("Elements");
        elementsPage.Controls.AddRange([split, toolbar]);
        SplitAt(split, width => width * 3 / 5);
        var performancePage = TabPage("Performance", CreatePerformance());
        var memoryPage = TabPage("Memory", CreateMemory());
        _tabs.TabPages.AddRange([elementsPage, TabPage("Console", CreateConsole()), TabPage("Network", CreateNetwork()), TabPage("Sources", CreateSources()),
            performancePage, memoryPage]);
        // The Performance and Memory models ask the engine for figures only while their tab is selected.
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            _inspector.Performance.IsActive = _tabs.SelectedTab == performancePage;
            _inspector.Memory.IsActive = _tabs.SelectedTab == memoryPage;
        };
        Controls.Add(_tabs);
        ShowStyles();
    }

    /// <summary>The engine connection the inspector sends on; the host reads its messages.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IEngineConnection? Connection { get; set; }

    /// <summary>The inspected page.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PageId Page
    {
        get => _inspector.Page;
        set => _inspector.Page = value;
    }

    /// <summary>The node selected in the tree, null without selection.</summary>
    [Browsable(false)]
    public long? SelectedNodeId => _inspector.Elements.SelectedNodeId;

    /// <summary>
    /// Opens the inspector (loads the tree, the engine reports DOM changes) or closes it (clears the highlight and the
    /// select-element mode). The view sends nothing while it is closed.
    /// </summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsInspectorOpen
    {
        get => _inspector.IsOpen;
        set => _inspector.IsOpen = value;
    }

    /// <summary>The framework-neutral inspector the view shows.</summary>
    internal DevToolsInspector Inspector => _inspector;

    internal TabControl Tabs => _tabs;

    internal TreeView Tree => _tree;

    internal FlowLayoutPanel StylesPanel => _styles;

    internal CheckBox InspectButton => _inspect;

    internal TreeNode? ItemOf(long nodeId) => _inspector.Elements.Find(nodeId) is { } node ? _items.GetValueOrDefault(node) : null;

    /// <summary>Handles an engine message of the page (the host calls it on the UI thread for every message it reads).</summary>
    public void HandleMessage(EngineMessage message)
    {
        NoteSnapshot(message);
        _inspector.HandleMessage(message);
    }

    /// <summary>F8, F10, F11 and Shift+F11 work wherever the focus is in the inspector.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var shift = (keyData & Keys.Modifiers) == Keys.Shift;
        var plain = (keyData & Keys.Modifiers) == Keys.None;
        if ((plain || shift) && DevToolsCommands.ForKey((keyData & Keys.KeyCode).ToString(), shift) is { } command
            && _inspector.Execute(command))
        {
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void HoverItem(TreeNode? item)
    {
        if (item == _hovered)
        {
            return;
        }

        _hovered = item;
        if (item is { Tag: DomTreeNode node })
        {
            _inspector.Elements.Hover(node.NodeId);
        }
        else
        {
            _inspector.Elements.EndHover();
        }
    }

    /// <summary>
    /// Makes a list of tree nodes show the DOM nodes: tree nodes of DOM nodes still there stay (so subtrees stay expanded and
    /// the selection stays), new DOM nodes get new tree nodes, a node with unloaded children shows a placeholder.
    /// </summary>
    private void SyncItems(TreeNodeCollection list, IList<DomTreeNode> nodes, bool hasUnloaded)
    {
        _syncing++;
        try
        {
            SyncItemsCore(list, nodes, hasUnloaded);
        }
        finally
        {
            _syncing--;
        }

        if (_syncing > 0)
        {
            return;
        }

        // Removing or moving the selected item makes the tree select a neighbour; the tree shows the model's selection again
        // (none when the selected node left the document).
        var selected = _inspector.Elements.SelectedNodeId is { } id && _inspector.Elements.Find(id) is { } node
            ? _items.GetValueOrDefault(node)
            : null;
        if (_tree.SelectedNode != selected)
        {
            _syncing++;
            _tree.SelectedNode = selected;
            _syncing--;
        }
    }

    private void SyncItemsCore(TreeNodeCollection list, IList<DomTreeNode> nodes, bool hasUnloaded)
    {
        var desired = nodes.Select(n => _items.TryGetValue(n, out var item) ? item : CreateItem(n)).ToList();
        // Removed items go first, so items still there only move when the order really changed.
        foreach (var removed in list.Cast<TreeNode>().Where(i => i.Tag is DomTreeNode && !desired.Contains(i)).ToList())
        {
            Forget(removed);
            list.Remove(removed);
        }

        if (hasUnloaded && desired.Count == 0)
        {
            if (list.Count != 1 || list[0].Tag is not null)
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

            if (desired[i].TreeView is not null)
            {
                desired[i].Remove();
            }

            list.Insert(i, desired[i]);
            if (_nodes.TryGetValue(desired[i], out var known) && known.Node.IsExpanded)
            {
                desired[i].Expand();
            }
        }

        while (list.Count > desired.Count)
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    /// <summary>A node left the tree: its tree node and those below it are forgotten.</summary>
    private void Forget(TreeNode item)
    {
        if (_nodes.Remove(item, out var known))
        {
            known.Unsubscribe();
            if (_items.TryGetValue(known.Node, out var current) && current == item)
            {
                _items.Remove(known.Node);
            }
        }

        if (item == _hovered)
        {
            _hovered = null;
        }

        foreach (TreeNode child in item.Nodes)
        {
            Forget(child);
        }
    }

    private TreeNode CreateItem(DomTreeNode node)
    {
        var item = new TreeNode { Tag = node };
        SetHeader(item, node);
        _items[node] = item;
        SyncItems(item.Nodes, node.Children, node.HasUnloadedChildren);

        void ChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

        void Sync()
        {
            SyncItems(item.Nodes, node.Children, node.HasUnloadedChildren);
            if (node.IsExpanded && !item.IsExpanded && item.TreeView is not null)
            {
                item.Expand();
            }
        }

        void NodeChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(DomTreeNode.Node):
                    SetHeader(item, node);
                    break;
                case nameof(DomTreeNode.HasUnloadedChildren):
                    Sync();
                    break;
                case nameof(DomTreeNode.IsExpanded) when node.IsExpanded != item.IsExpanded:
                    if (node.IsExpanded)
                    {
                        item.Expand();
                    }
                    else
                    {
                        item.Collapse();
                    }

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
        return item;
    }

    /// <summary>The node's line in the tree: its text, grey for the doctype and comments.</summary>
    private static void SetHeader(TreeNode item, DomTreeNode node)
    {
        item.Text = HeaderOf(node.Node, [.. node.Attributes]);
        item.ForeColor = node.Node.Kind is DomNodeKind.Comment or DomNodeKind.DocumentType ? MutedColor : Color.Empty;
    }

    private static TreeNode Placeholder() => new("…") { ForeColor = MutedColor };

    private void ShowStyles()
    {
        _styles.SuspendLayout();
        ClearLines(_styles);
        if (_inspector.Elements.Styles is not { Found: true } styles)
        {
            AddLine(_styles, PlainLine("Select an element to see its styles.", MutedColor));
            _styles.ResumeLayout();
            return;
        }

        AddLine(_styles, Heading("Styles"));
        for (var i = 0; i < styles.Rules.Length; i++)
        {
            var rule = styles.Rules[i];
            var header = new Panel { Height = Monospace.Height + 4, Margin = new Padding(0, 6, 0, 0) };
            var source = new Label { Text = DevToolsText.RuleSource(rule), ForeColor = MutedColor, AutoSize = true, Dock = DockStyle.Right };
            var selector = new Label { Text = rule.Selector + " {", Font = MonospaceBold, AutoEllipsis = true, Dock = DockStyle.Fill };
            header.Controls.AddRange([selector, source]);
            AddLine(_styles, header);
            foreach (var declaration in styles.Declarations.Where(d => d.RuleIndex == i))
            {
                var line = Code(DevToolsText.Declaration(declaration));
                if (declaration.Overridden)
                {
                    // Struck through and grey, as in browser DevTools.
                    line.Font = MonospaceStruck;
                    line.ForeColor = MutedColor;
                }

                AddLine(_styles, line);
            }

            AddLine(_styles, Code("}"));
        }

        if (_inspector.Elements.BoxModel is { Found: true } box)
        {
            AddLine(_styles, Heading("Box model"));
            foreach (var (name, rect) in new[] { ("margin", box.Margin), ("border", box.Border), ("padding", box.Padding), ("content", box.Content) })
            {
                AddLine(_styles, Code(DevToolsText.Box(name, rect)));
            }
        }

        AddLine(_styles, Heading("Computed"));
        foreach (var property in styles.Computed)
        {
            AddLine(_styles, Code($"{property.Name}: {property.Value}"));
        }

        _styles.ResumeLayout();
    }

    /// <summary>The tree line of a node: &lt;tag id="x"&gt;, "text", &lt;!-- comment --&gt; or the doctype.</summary>
    internal static string HeaderOf(DomNode node, DomAttribute[] attributes) => node.Kind switch
    {
        DomNodeKind.Element => "<" + node.Name + string.Concat(attributes.Select(a => $" {a.Name}=\"{a.Value}\"")) + ">",
        DomNodeKind.Text => "\"" + DevToolsText.Shorten(node.Value.Trim()) + "\"",
        DomNodeKind.Comment => "<!--" + DevToolsText.Shorten(node.Value) + "-->",
        DomNodeKind.DocumentType => "<!DOCTYPE " + node.Name + ">",
        _ => node.Name,
    };

    // The building blocks of the panes: a scrolling column of lines that wrap at its width.

    private static FlowLayoutPanel Lines() => new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(6),
        BackColor = SystemColors.Window,
    };

    /// <summary>Adds a line to a column; it takes the column's width (so long text wraps) and keeps it when the column resizes.</summary>
    private static void AddLine(FlowLayoutPanel lines, Control line)
    {
        if (lines.Tag is null)
        {
            lines.Tag = true;
            lines.ClientSizeChanged += (_, _) =>
            {
                foreach (Control control in lines.Controls)
                {
                    FitLine(lines, control);
                }
            };
        }

        FitLine(lines, line);
        lines.Controls.Add(line);
    }

    private static void FitLine(FlowLayoutPanel lines, Control line)
    {
        var width = Math.Max(80, lines.ClientSize.Width - lines.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        if (line is Label { AutoSize: true } label)
        {
            label.MaximumSize = new Size(width, 0);
        }
        else
        {
            line.Width = width;
        }
    }

    private static void ClearLines(FlowLayoutPanel lines)
    {
        var old = lines.Controls.Cast<Control>().ToList();
        lines.Controls.Clear();
        foreach (var control in old)
        {
            control.Dispose();
        }
    }

    private static Label PlainLine(string text, Color color = default) =>
        new() { Text = text, AutoSize = true, ForeColor = color.IsEmpty ? SystemColors.ControlText : color, Margin = new Padding(0, 1, 0, 1), UseMnemonic = false };

    private static Label Code(string text) => new() { Text = text, AutoSize = true, Font = Monospace, Margin = new Padding(0, 1, 0, 1), UseMnemonic = false };

    private static Label Heading(string text) =>
        new() { Text = text, AutoSize = true, Font = BoldFont, Margin = new Padding(0, 8, 0, 4) };

    private static Label SectionHeader(string text) =>
        new() { Text = text, Dock = DockStyle.Top, Height = 22, ForeColor = MutedColor, Font = BoldFont, Padding = new Padding(4, 4, 0, 0) };

    /// <summary>Puts a splitter where <paramref name="distance"/> says for the width it has when it appears, if that fits.</summary>
    private static void SplitAt(SplitContainer split, Func<int, int> distance)
    {
        split.HandleCreated += (_, _) =>
        {
            var at = distance(split.Width);
            if (at >= split.Panel1MinSize && at <= split.Width - split.Panel2MinSize - split.SplitterWidth)
            {
                split.SplitterDistance = at;
            }
        };
    }

    private static FlowLayoutPanel Toolbar(params Control[] controls)
    {
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2), WrapContents = true };
        toolbar.Controls.AddRange(controls);
        return toolbar;
    }

    private static TabPage TabPage(string title, Control content)
    {
        var page = new TabPage(title);
        content.Dock = DockStyle.Fill;
        page.Controls.Add(content);
        return page;
    }
}
