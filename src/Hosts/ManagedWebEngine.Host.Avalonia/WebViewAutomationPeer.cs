using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The automation peer of a <see cref="WebView"/> (UI Automation on Windows, AT-SPI on Linux through Avalonia): its children
/// are the page's accessibility tree as <see cref="PageNodeAutomationPeer"/>s (the document node first) and the scrollbar. It
/// mirrors the engine's <see cref="AccessibilityTree"/> and applies every <see cref="AccessibilityTreeChanged"/>, the focused
/// node included. Avalonia 12.1 raises the platform's focus event only for controls (its embedded-root interface is not
/// implementable outside Avalonia), so the page surface gives the keyboard focus to a focus proxy whose peer is the focused
/// node's peer, and the window announces it.
/// </summary>
internal sealed class WebViewAutomationPeer : ControlAutomationPeer
{
    private readonly Dictionary<int, AccessibilityNode> _nodes = [];
    private readonly Dictionary<int, PageNodeAutomationPeer> _peers = [];
    private Dictionary<int, int[]> _children = [];
    private int _rootId;
    private int _focusedId;
    private Control? _anchor;

    public WebViewAutomationPeer(WebView owner) : base(owner)
    {
    }

    public new WebView Owner => (WebView)base.Owner;

    /// <summary>The node of the mirrored tree with this id, if it is there.</summary>
    internal AccessibilityNode? NodeOf(int id) => _nodes.TryGetValue(id, out var node) ? node : null;

    /// <summary>The ids of a node's children in order (0: the document node).</summary>
    internal IReadOnlyList<int> ChildIdsOf(int id) => _children.TryGetValue(id, out var children) ? children : [];

    /// <summary>The peer of a node of the mirrored tree, created on first use; null for an unknown id.</summary>
    internal PageNodeAutomationPeer? PeerOf(int id)
    {
        if (_peers.TryGetValue(id, out var peer))
        {
            return peer;
        }

        if (!_nodes.ContainsKey(id) || _anchor is null)
        {
            return null;
        }

        peer = new PageNodeAutomationPeer(_anchor, this, id);
        _peers[id] = peer;
        return peer;
    }

    /// <summary>
    /// Applies the engine's nodes: the whole tree (<paramref name="replace"/>, from <see cref="AccessibilityTree"/>) or the
    /// changed and removed nodes (from <see cref="AccessibilityTreeChanged"/>). Raises the children, property and focus events
    /// of the peers that changed.
    /// </summary>
    internal void Apply(AccessibilityNode[] changed, int[] removed, bool replace)
    {
        if (replace)
        {
            _nodes.Clear();
        }

        foreach (var id in removed)
        {
            _nodes.Remove(id);
        }

        var updated = new List<(AccessibilityNode Old, AccessibilityNode New)>();
        foreach (var node in changed)
        {
            if (_nodes.TryGetValue(node.Id, out var old))
            {
                updated.Add((old, node));
            }

            _nodes[node.Id] = node;
        }

        foreach (var id in _peers.Keys.Where(id => !_nodes.ContainsKey(id)).ToList())
        {
            _peers.Remove(id);
        }

        var oldChildren = _children;
        _children = _nodes.Values.GroupBy(node => node.Parent)
            .ToDictionary(group => group.Key, group => group.OrderBy(node => node.Index).Select(node => node.Id).ToArray());

        var rootId = ChildIdsOf(0) is [var first, ..] ? first : 0;
        if (rootId != _rootId)
        {
            // A new document: new peers on a new anchor, so the old document's peers go with the old one.
            _rootId = rootId;
            _peers.Clear();
            ReplaceAnchor(rootId != 0);
            InvalidateChildren();
        }
        else
        {
            foreach (var parent in oldChildren.Keys.Union(_children.Keys))
            {
                if (parent != 0 && !ChildIdsOf(parent).SequenceEqual(oldChildren.GetValueOrDefault(parent) ?? [])
                    && _peers.TryGetValue(parent, out var peer))
                {
                    peer.OnChildrenChanged();
                }
            }

            foreach (var (old, node) in updated)
            {
                if (_peers.TryGetValue(node.Id, out var peer))
                {
                    peer.OnNodeChanged(old, node);
                }
            }
        }

        _focusedId = _nodes.Values.FirstOrDefault(node => node.States.HasFlag(AccessibilityStates.Focused)).Id;
        Owner.SetFocusedNode(FocusedPeer);
    }

    /// <summary>The peer of the page's focused node (null if none has the focus).</summary>
    internal PageNodeAutomationPeer? FocusedPeer => _focusedId != 0 ? PeerOf(_focusedId) : null;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

    protected override string GetClassNameCore() => nameof(WebView);

    protected override string? GetNameCore() => base.GetNameCore() is { Length: > 0 } name ? name : Owner.Title;

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
    {
        var children = new List<AutomationPeer>();
        if (PeerOf(_rootId) is { } root)
        {
            children.Add(root);
        }

        children.Add(CreatePeerForElement(Owner.ScrollBar));
        return children;
    }

    private void ReplaceAnchor(bool needed)
    {
        // The node peers are control peers, so Avalonia maps their bounds to the screen; their owner is an empty control on
        // the page surface that exists as long as the document's tree.
        _anchor = needed ? new AutomationAnchor() : null;
        Owner.SetAutomationAnchor(_anchor);
    }

    /// <summary>The owner of the node peers: no size, no hit testing, not part of the automation tree itself.</summary>
    private sealed class AutomationAnchor : Control
    {
        public AutomationAnchor()
        {
            Width = 0;
            Height = 0;
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
            IsHitTestVisible = false;
            Focusable = false;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new NoneAutomationPeer(this);
    }
}
