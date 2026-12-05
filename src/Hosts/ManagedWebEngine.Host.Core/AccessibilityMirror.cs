namespace ManagedWebEngine.Host;

/// <summary>
/// The mirror of the page's accessibility tree in a <see cref="WebViewCore"/>: the engine's <see cref="AccessibilityTree"/>
/// with every <see cref="AccessibilityTreeChanged"/> applied, the children of every node in order and the focused node. A
/// wrapper maps it onto its framework's automation API (UI Automation peers, AT-SPI) and follows <see cref="Changed"/>. The
/// core fills it only after <see cref="WebViewCore.EnableAccessibility"/> (when a screen reader reaches the view).
/// </summary>
public sealed class AccessibilityMirror
{
    private readonly Dictionary<int, AccessibilityNode> _nodes = [];
    private Dictionary<int, int[]> _children = [];

    /// <summary>The tree changed; raised on the core's synchronisation context.</summary>
    public event EventHandler<AccessibilityMirrorChangedEventArgs>? Changed;

    /// <summary>The id of the document node (0 while there is no tree).</summary>
    public int RootId { get; private set; }

    /// <summary>The id of the page's focused node (0 if none has the focus).</summary>
    public int FocusedId { get; private set; }

    /// <summary>The number of nodes in the mirror.</summary>
    public int Count => _nodes.Count;

    /// <summary>The node with this id, if it is there.</summary>
    public AccessibilityNode? NodeOf(int id) => _nodes.TryGetValue(id, out var node) ? node : null;

    public bool Contains(int id) => _nodes.ContainsKey(id);

    /// <summary>The ids of a node's children in order (0: the document node).</summary>
    public IReadOnlyList<int> ChildIdsOf(int id) => _children.TryGetValue(id, out var children) ? children : [];

    /// <summary>
    /// Applies the engine's nodes: the whole tree (<paramref name="replace"/>, from <see cref="AccessibilityTree"/>) or the
    /// changed and removed nodes (from <see cref="AccessibilityTreeChanged"/>), and raises <see cref="Changed"/>.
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

        var oldChildren = _children;
        _children = _nodes.Values.GroupBy(node => node.Parent)
            .ToDictionary(group => group.Key, group => group.OrderBy(node => node.Index).Select(node => node.Id).ToArray());

        var rootId = ChildIdsOf(0) is [var first, ..] ? first : 0;
        var documentReplaced = rootId != RootId;
        RootId = rootId;
        var childrenChanged = documentReplaced
            ? []
            : oldChildren.Keys.Union(_children.Keys)
                .Where(parent => parent != 0 && !ChildIdsOf(parent).SequenceEqual(oldChildren.GetValueOrDefault(parent) ?? []))
                .ToArray();

        var oldFocus = FocusedId;
        FocusedId = _nodes.Values.FirstOrDefault(node => node.States.HasFlag(AccessibilityStates.Focused)).Id;
        Changed?.Invoke(this, new AccessibilityMirrorChangedEventArgs(documentReplaced, childrenChanged,
            documentReplaced ? [] : updated, oldFocus != FocusedId));
    }
}

/// <summary>
/// What an update of the <see cref="AccessibilityMirror"/> changed. With <see cref="DocumentReplaced"/> a new document node
/// came (or the tree went): everything is new and the other lists are empty.
/// </summary>
public sealed class AccessibilityMirrorChangedEventArgs(bool documentReplaced, IReadOnlyList<int> childrenChanged,
    IReadOnlyList<(AccessibilityNode Old, AccessibilityNode New)> updated, bool focusChanged) : EventArgs
{
    public bool DocumentReplaced { get; } = documentReplaced;

    /// <summary>The nodes whose list of children changed.</summary>
    public IReadOnlyList<int> ChildrenChanged { get; } = childrenChanged;

    /// <summary>The nodes that were there before and came again, with their old and new versions.</summary>
    public IReadOnlyList<(AccessibilityNode Old, AccessibilityNode New)> Updated { get; } = updated;

    /// <summary>Another node (or none) has the focus now.</summary>
    public bool FocusChanged { get; } = focusChanged;
}
