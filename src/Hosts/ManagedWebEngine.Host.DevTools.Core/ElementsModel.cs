using System.Collections.ObjectModel;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The Elements tab: the DOM tree (loaded one level at a time when a node is expanded, kept up to date while the inspector is
/// open), the hover highlight, the selected node with its matched rules, computed style and box model, and the "Select
/// element" mode.
/// </summary>
public sealed class ElementsModel : ObservableModel
{
    private readonly DevToolsInspector _inspector;
    private readonly Dictionary<long, DomTreeNode> _nodes = [];
    private readonly Dictionary<long, long> _childRequests = [];
    private bool _rootRequested;
    private long _stylesRequest;
    private long _boxRequest;
    private long? _selected;
    private bool _inspectMode;
    private NodeStyles? _styles;
    private NodeBoxModel? _box;
    private DomNode[]? _reveal;

    internal ElementsModel(DevToolsInspector inspector) => _inspector = inspector;

    /// <summary>The top level of the document (doctype, html).</summary>
    public ObservableCollection<DomTreeNode> Roots { get; } = [];

    /// <summary>The selected node, null without selection.</summary>
    public long? SelectedNodeId
    {
        get => _selected;
        private set => Set(ref _selected, value);
    }

    /// <summary>The matched rules and computed style of the selected node, null until they arrive.</summary>
    public NodeStyles? Styles
    {
        get => _styles;
        private set => Set(ref _styles, value);
    }

    /// <summary>The box model of the selected node, null until it arrives.</summary>
    public NodeBoxModel? BoxModel
    {
        get => _box;
        private set => Set(ref _box, value);
    }

    /// <summary>
    /// The "Select element" mode: the next click in the page selects the element under the pointer. Switched off without a pick,
    /// the page highlights the selected node again.
    /// </summary>
    public bool InspectMode
    {
        get => _inspectMode;
        set
        {
            if (!Set(ref _inspectMode, value))
            {
                return;
            }

            _inspector.Send(new SetInspectMode(_inspector.Page, value));
            if (!value && _reveal is null && SelectedNodeId is { } selected)
            {
                _inspector.Send(new HighlightNode(_inspector.Page, selected));
            }
        }
    }

    /// <summary>The node of the tree with this id, null if it is not loaded.</summary>
    public DomTreeNode? Find(long nodeId) => _nodes.GetValueOrDefault(nodeId);

    /// <summary>Selects a node: asks for its styles and box model and highlights it in the page.</summary>
    public void Select(long nodeId)
    {
        SelectedNodeId = nodeId;
        _stylesRequest = _inspector.NextRequest();
        _inspector.Send(new GetNodeStyles(_inspector.Page, _stylesRequest, nodeId));
        _boxRequest = _inspector.NextRequest();
        _inspector.Send(new GetBoxModel(_inspector.Page, _boxRequest, nodeId));
        _inspector.Send(new HighlightNode(_inspector.Page, nodeId));
    }

    /// <summary>
    /// "Inspect" of a context menu (#1296): the engine reports the node with its path, and the tree expands to it and selects
    /// it, as after a pick in the select-element mode. The node id is the context menu's <c>SelectedNodeId</c>.
    /// </summary>
    public void Inspect(long nodeId) => _inspector.Send(new InspectNode(_inspector.Page, nodeId));

    /// <summary>The pointer is over a node's line: the page highlights it.</summary>
    public void Hover(long nodeId) => _inspector.Send(new HighlightNode(_inspector.Page, nodeId));

    /// <summary>The pointer left a node's line: the page highlights the selection again, or nothing.</summary>
    public void EndHover() => _inspector.Send(SelectedNodeId is { } selected
        ? new HighlightNode(_inspector.Page, selected)
        : new ClearHighlight(_inspector.Page));

    /// <summary>A node to reveal was found (an inspected element): the view selects it in its tree and scrolls it into view.</summary>
    public event EventHandler<DomTreeNode>? Revealed;

    internal void Reset()
    {
        Roots.Clear();
        _nodes.Clear();
        _childRequests.Clear();
        _rootRequested = false;
        _reveal = null;
        SelectedNodeId = null;
        Styles = null;
        BoxModel = null;
        RequestChildren(0);
    }

    internal void RequestChildren(long parentNodeId)
    {
        if (parentNodeId == 0)
        {
            _rootRequested = true;
        }
        else if (_nodes.TryGetValue(parentNodeId, out var parent))
        {
            parent.Requested = true;
        }

        var request = _inspector.NextRequest();
        _childRequests[request] = parentNodeId;
        _inspector.Send(new GetDomChildren(_inspector.Page, request, parentNodeId));
    }

    internal bool Handle(EngineMessage message)
    {
        switch (message)
        {
            case DomChildren children when _childRequests.Remove(children.RequestId, out var parent) && parent == children.ParentNodeId:
                ShowChildren(children);
                ContinueReveal();
                return true;

            case DomChildrenChanged changed when changed.NodeId == 0 || _nodes.ContainsKey(changed.NodeId):
                ChildrenChanged(changed);
                return true;

            case DomNodeChanged changed when _nodes.TryGetValue(changed.Node.NodeId, out var node):
                node.Update(changed.Node, changed.Attributes);
                return true;

            case NodeStyles styles when styles.RequestId == _stylesRequest:
                Styles = styles;
                return true;

            case NodeBoxModel box when box.RequestId == _boxRequest:
                BoxModel = box;
                return true;

            case NodeInspected inspected:
                _reveal = inspected.Path;
                InspectMode = false;
                ContinueReveal();
                return true;

            default:
                return false;
        }
    }

    private void ShowChildren(DomChildren children)
    {
        DomTreeNode? parent = null;
        if (children.ParentNodeId != 0 && !_nodes.TryGetValue(children.ParentNodeId, out parent))
        {
            return;
        }

        var list = parent?.Children ?? Roots;
        // Nodes still there stay (so subtrees stay expanded and the selection stays); new nodes are added.
        var desired = new List<DomTreeNode>();
        foreach (var node in children.Children)
        {
            DomAttribute[] attributes = [.. children.Attributes.Where(a => a.NodeId == node.NodeId)];
            if (_nodes.TryGetValue(node.NodeId, out var existing) && list.Contains(existing))
            {
                existing.Update(node, attributes);
                if (!existing.Requested)
                {
                    existing.Unload();
                }

                desired.Add(existing);
            }
            else
            {
                var created = new DomTreeNode(this, node, attributes);
                _nodes[node.NodeId] = created;
                desired.Add(created);
            }
        }

        // Removed nodes go first, so nodes still there only move when the order really changed.
        foreach (var removed in list.Where(n => !desired.Contains(n)).ToList())
        {
            Forget(removed);
            list.Remove(removed);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < list.Count && ReferenceEquals(list[i], desired[i]))
            {
                continue;
            }

            // A node still there moves (it never leaves the list, so a view keeps its item).
            var old = list.IndexOf(desired[i]);
            if (old >= 0)
            {
                list.Move(old, i);
            }
            else
            {
                list.Insert(i, desired[i]);
            }
        }

        while (list.Count > desired.Count)
        {
            list.RemoveAt(list.Count - 1);
        }

        parent?.MarkLoaded();
    }

    /// <summary>A node left the tree: it and those below it are forgotten.</summary>
    private void Forget(DomTreeNode node)
    {
        _nodes.Remove(node.NodeId);
        if (SelectedNodeId == node.NodeId)
        {
            SelectedNodeId = null;
        }

        foreach (var child in node.Children)
        {
            Forget(child);
        }
    }

    private void ChildrenChanged(DomChildrenChanged changed)
    {
        if (changed.NodeId == 0)
        {
            RequestChildren(0);
            return;
        }

        var node = _nodes[changed.NodeId];
        if (node.Requested)
        {
            RequestChildren(changed.NodeId);
        }
        else
        {
            node.Update(node.Node with { ChildCount = changed.ChildCount }, [.. node.Attributes]);
            node.Unload();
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
            if (!_nodes.TryGetValue(path[i].NodeId, out var node))
            {
                if (i == 0 && !_rootRequested)
                {
                    RequestChildren(0);
                }

                return;
            }

            if (i == path.Length - 1)
            {
                _reveal = null;
                Select(node.NodeId);
                Revealed?.Invoke(this, node);
                return;
            }

            if (!node.Requested || !node.IsLoaded)
            {
                node.IsExpanded = true;
                if (!node.Requested)
                {
                    RequestChildren(node.NodeId);
                }

                if (!_nodes.ContainsKey(path[i + 1].NodeId))
                {
                    return;
                }
            }

            node.IsExpanded = true;
        }
    }
}

/// <summary>A node of the DOM tree: its data, its children once loaded and its expanded state.</summary>
public sealed class DomTreeNode : ObservableModel
{
    private readonly ElementsModel _owner;
    private bool _expanded;
    private bool _loaded;

    internal DomTreeNode(ElementsModel owner, DomNode node, DomAttribute[] attributes)
    {
        _owner = owner;
        Node = node;
        Attributes = attributes;
    }

    public long NodeId => Node.NodeId;

    public DomNode Node { get; private set; }

    public IReadOnlyList<DomAttribute> Attributes { get; private set; }

    /// <summary>The loaded children; empty until the engine answered.</summary>
    public ObservableCollection<DomTreeNode> Children { get; } = [];

    /// <summary>The node has children the tree has not loaded yet (a view shows a placeholder to expand).</summary>
    public bool HasUnloadedChildren => !_loaded && Node.ChildCount > 0;

    /// <summary>Expanding a node the first time asks the engine for its children.</summary>
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (Set(ref _expanded, value) && value && !Requested)
            {
                _owner.RequestChildren(NodeId);
            }
        }
    }

    internal bool Requested { get; set; }

    internal bool IsLoaded => _loaded;

    internal void Update(DomNode node, DomAttribute[] attributes)
    {
        Node = node;
        Attributes = attributes;
        Notify(nameof(Node));
    }

    internal void MarkLoaded()
    {
        if (!_loaded)
        {
            _loaded = true;
            Notify(nameof(HasUnloadedChildren));
        }
    }

    /// <summary>The children are no longer known (changed while collapsed): they load again when the node is expanded.</summary>
    internal void Unload()
    {
        Children.Clear();
        _loaded = false;
        Notify(nameof(HasUnloadedChildren));
    }
}
