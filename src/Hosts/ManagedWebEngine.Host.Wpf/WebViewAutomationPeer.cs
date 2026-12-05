using System.Windows.Automation.Peers;

namespace ManagedWebEngine.Host.Wpf;

/// <summary>
/// The UI Automation peer of a <see cref="WebView"/>: its children are the page's accessibility tree as
/// <see cref="PageNodeAutomationPeer"/>s (the document node first) and the scrollbar. It maps the core's
/// <see cref="AccessibilityMirror"/> (the engine's tree with every change applied, the focused node included) onto WPF's
/// automation peers and raises the focus event on the peer of the page's focused node, so Narrator follows the page's focus.
/// </summary>
internal sealed class WebViewAutomationPeer : FrameworkElementAutomationPeer
{
    private readonly Dictionary<int, PageNodeAutomationPeer> _peers = [];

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

        if (!Mirror.Contains(id))
        {
            return null;
        }

        peer = new PageNodeAutomationPeer(this, id);
        _peers[id] = peer;
        return peer;
    }

    /// <summary>The peer of the page's focused node (null if none has the focus).</summary>
    internal PageNodeAutomationPeer? FocusedPeer => Mirror.FocusedId != 0 ? PeerOf(Mirror.FocusedId) : null;

    /// <summary>The core applied the engine's nodes: raises the structure, property and focus events of the peers that changed.</summary>
    private void OnMirrorChanged(object? sender, AccessibilityMirrorChangedEventArgs e)
    {
        foreach (var id in _peers.Keys.Where(id => !Mirror.Contains(id)).ToList())
        {
            _peers.Remove(id);
        }

        if (e.DocumentReplaced)
        {
            _peers.Clear();
            ResetChildrenCache();
        }
        else
        {
            foreach (var parent in e.ChildrenChanged)
            {
                if (_peers.TryGetValue(parent, out var peer))
                {
                    peer.ResetChildrenCache();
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

        if (e.FocusChanged && Owner.IsKeyboardFocusWithin && FocusedPeer is { } focused)
        {
            focused.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
        }
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

    protected override string GetClassNameCore() => nameof(WebView);

    protected override string GetNameCore() => base.GetNameCore() is { Length: > 0 } name ? name : Owner.Title;

    protected override List<AutomationPeer> GetChildrenCore()
    {
        var children = new List<AutomationPeer>();
        if (PeerOf(Mirror.RootId) is { } root)
        {
            children.Add(root);
        }

        if (CreatePeerForElement(Owner.ScrollBar) is { } scrollBar)
        {
            children.Add(scrollBar);
        }

        return children;
    }
}
