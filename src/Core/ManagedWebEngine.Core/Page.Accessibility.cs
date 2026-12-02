using ManagedWebEngine.Accessibility;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The accessibility tree of the page (<see cref="AccessibilityTree"/>): computed on request from the top-level document and
/// its fragments of the last frame; once the host asked for it, the rendering update compares the tree after every frame and sends the nodes
/// that changed (<see cref="AccessibilityTreeChanged"/>), so updates come at most once per frame.
/// </summary>
internal sealed partial class Page
{
    private readonly AccessibilityTreeBuilder _accessibility = new(InputState.IsFocusable);

    // The nodes the host knows, by id; null until the host asks for the tree.
    private Dictionary<int, AccessibilityNode>? _accessibilityNodes;
    private IReadOnlyDictionary<int, Node> _accessibilityTargets = new Dictionary<int, Node>();

    /// <summary>Publishes the whole tree (empty without a document) and starts the updates after every frame.</summary>
    public void PublishAccessibilityTree(long requestId)
    {
        var nodes = BuildAccessibilityTree();
        _accessibilityNodes = nodes.ToDictionary(node => node.Id);
        Publish(new AccessibilityTree(_id, requestId, nodes));
    }

    /// <summary>
    /// Performs an action on a node of the last published tree: Focus moves the focus to it (if focusable), Click is its
    /// default action (the focus for a focusable node, <see cref="LinkClicked"/> for a link), ScrollIntoView scrolls the
    /// viewport so its bounds are visible. Unknown ids and nodes no longer in the document are ignored.
    /// </summary>
    public void PerformAccessibilityAction(int nodeId, AccessibilityAction action)
    {
        if (!_accessibilityTargets.TryGetValue(nodeId, out var target) || !target.IsConnected)
        {
            return;
        }

        var element = target as Element ?? target.ParentElement;
        switch (action)
        {
            case AccessibilityAction.Focus when element is not null:
                FocusTopElement(element, visible: true);
                break;

            case AccessibilityAction.Click when element is not null:
                FocusTopElement(element, visible: false);
                if (_top.BaseUrl is { } baseUrl && ResolveLink(element, baseUrl) is { } link)
                {
                    Publish(new LinkClicked(_id, link));
                }

                break;

            case AccessibilityAction.ScrollIntoView when _accessibilityNodes?.GetValueOrDefault(nodeId) is { } node:
                var viewport = Viewport;
                var scroll = _top.Scroll;
                var x = node.X < scroll.X || node.X + node.Width > scroll.X + viewport.Width ? node.X : scroll.X;
                var y = node.Y < scroll.Y || node.Y + node.Height > scroll.Y + viewport.Height ? node.Y : scroll.Y;
                ScrollTo(new Point(x, y));
                break;
        }
    }

    // The focus moves to an element of the top-level document (if focusable), which becomes the focused context; a text
    // field's caret starts blinking.
    private void FocusTopElement(Element element, bool visible)
    {
        _top.Input.FocusElement(element, visible);
        if (_top.Input.Focused == element)
        {
            _focusedContext = _top;
        }

        UpdateCaret();
    }

    // After a frame: the changed and the removed nodes since the tree the host knows, if it asked for one.
    private void UpdateAccessibilityTree(Document? document)
    {
        if (_accessibilityNodes is not { } known || document is null)
        {
            return;
        }

        var snapshot = _accessibility.Build(document, _top.Fragments);
        _accessibilityTargets = snapshot.Targets;
        var changed = snapshot.Nodes.Where(node => !known.TryGetValue(node.Id, out var old) || old != node).ToArray();
        var current = snapshot.Nodes.ToDictionary(node => node.Id);
        var removed = known.Keys.Where(id => !current.ContainsKey(id)).Order().ToArray();
        _accessibilityNodes = current;
        if (changed.Length > 0 || removed.Length > 0)
        {
            Publish(new AccessibilityTreeChanged(_id, changed, removed));
        }
    }

    private AccessibilityNode[] BuildAccessibilityTree()
    {
        if (_top.Document is not { } document)
        {
            _accessibilityTargets = new Dictionary<int, Node>();
            return [];
        }

        var snapshot = _accessibility.Build(document, _top.Fragments);
        _accessibilityTargets = snapshot.Targets;
        return snapshot.Nodes;
    }
}
