using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The automation peer of a <see cref="WebView"/> (UI Automation on Windows, AT-SPI on Linux through Avalonia): its children
/// are the page's accessibility tree as <see cref="PageNodeAutomationPeer"/>s (the document node first) and the scrollbar. It
/// maps the core's <see cref="AccessibilityMirror"/> (the engine's tree with every change applied, the focused node included)
/// onto Avalonia's automation peers. Avalonia 12.1 raises the platform's focus event only for controls (its embedded-root interface is not
/// implementable outside Avalonia), so the page surface gives the keyboard focus to a focus proxy whose peer is the focused
/// node's peer, and the window announces it.
/// </summary>
internal sealed class WebViewAutomationPeer : ControlAutomationPeer
{
    private readonly Dictionary<int, PageNodeAutomationPeer> _peers = [];
    private Control? _anchor;

    public WebViewAutomationPeer(WebView owner) : base(owner)
    {
        Mirror.Changed += OnMirrorChanged;
    }

    public new WebView Owner => (WebView)base.Owner;

    /// <summary>The core's mirror of the page's accessibility tree.</summary>
    private AccessibilityMirror Mirror => Owner.Core.Accessibility;

    /// <summary>The node of the mirrored tree with this id, if it is there.</summary>
    internal AccessibilityNode? NodeOf(int id) => Mirror.NodeOf(id);

    /// <summary>The ids of a node's children in order (0: the document node).</summary>
    internal IReadOnlyList<int> ChildIdsOf(int id) => Mirror.ChildIdsOf(id);

    /// <summary>The peer of a node of the mirrored tree, created on first use; null for an unknown id.</summary>
    internal PageNodeAutomationPeer? PeerOf(int id)
    {
        if (_peers.TryGetValue(id, out var peer))
        {
            return peer;
        }

        if (!Mirror.Contains(id) || _anchor is null)
        {
            return null;
        }

        peer = new PageNodeAutomationPeer(_anchor, this, id);
        _peers[id] = peer;
        return peer;
    }

    /// <summary>The peer of the page's focused node (null if none has the focus).</summary>
    internal PageNodeAutomationPeer? FocusedPeer => Mirror.FocusedId != 0 ? PeerOf(Mirror.FocusedId) : null;

    /// <summary>The core applied the engine's nodes: raises the children, property and focus events of the peers that changed.</summary>
    private void OnMirrorChanged(object? sender, AccessibilityMirrorChangedEventArgs e)
    {
        foreach (var id in _peers.Keys.Where(id => !Mirror.Contains(id)).ToList())
        {
            _peers.Remove(id);
        }

        if (e.DocumentReplaced)
        {
            // A new document: new peers on a new anchor, so the old document's peers go with the old one.
            _peers.Clear();
            ReplaceAnchor(Mirror.RootId != 0);
            InvalidateChildren();
        }
        else
        {
            foreach (var parent in e.ChildrenChanged)
            {
                if (_peers.TryGetValue(parent, out var peer))
                {
                    peer.OnChildrenChanged();
                }
            }

            foreach (var (old, node) in e.Updated)
            {
                if (_peers.TryGetValue(node.Id, out var peer))
                {
                    peer.OnNodeChanged(old, node);
                }
            }
        }

        Owner.SetFocusedNode(FocusedPeer);
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

    protected override string GetClassNameCore() => nameof(WebView);

    protected override string? GetNameCore() => base.GetNameCore() is { Length: > 0 } name ? name : Owner.Title;

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
    {
        var children = new List<AutomationPeer>();
        if (PeerOf(Mirror.RootId) is { } root)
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
