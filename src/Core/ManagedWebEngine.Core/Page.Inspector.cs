using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's side of the inspector messages (F12): DOM tree, changes, styles, box model, highlight, inspect mode, all on the
/// top-level document (an iframe shows as its element; the documents inside iframes are not inspected yet).
/// </summary>
internal sealed partial class Page
{
    private bool _inspectorEnabled;
    private DomInspector? _inspector;
    private Node? _highlight;
    private bool _inspectMode;

    /// <summary>The node the overlay is painted over, null without highlight.</summary>
    internal Node? Highlighted => _highlight;

    public void SetInspectorEnabled(bool enabled)
    {
        _inspectorEnabled = enabled;
        if (enabled && _inspector is { } inspector)
        {
            // An inspector created before (by a styles or highlight request) starts reporting the DOM changes now.
            inspector.Document.MutationListener = inspector;
        }
        else if (!enabled)
        {
            DetachInspector();
            SetHighlight(null);
            _inspectMode = false;
        }
    }

    public void PublishDomChildren(long requestId, long parentNodeId) =>
        Publish(Inspector() is { } inspector
            ? inspector.Children(requestId, parentNodeId)
            : new DomChildren(_id, requestId, parentNodeId, [], []));

    public void PublishNodeStyles(long requestId, long nodeId) =>
        Publish(InspectorData.Styles(_id, requestId, nodeId, Inspector()?.Find(nodeId) as Element, _top.StyleEngine));

    public void PublishBoxModel(long requestId, long nodeId) =>
        Publish(InspectorData.BoxModel(_id, requestId, nodeId, Inspector()?.Find(nodeId), _top.Fragments));

    public void Highlight(long nodeId) => SetHighlight(Inspector()?.Find(nodeId));

    public void SetInspectMode(bool enabled)
    {
        // Switched off without a click in the page: the element last hovered in the mode is no longer highlighted.
        if (_inspectMode && !enabled)
        {
            SetHighlight(null);
        }

        _inspectMode = enabled;
    }

    /// <summary>"Inspect" of the host's context menu (#1296): highlights the node and reports it as a click in inspect mode would.</summary>
    public void InspectNode(long nodeId)
    {
        if (Inspector() is { } inspector && inspector.Find(nodeId) is Element element)
        {
            _inspectMode = false;
            SetHighlight(element);
            Publish(new NodeInspected(_id, element.NodeId, inspector.PathTo(element)));
        }
    }

    /// <summary>The inspector of the shown document (created on first use), null without document.</summary>
    private DomInspector? Inspector()
    {
        if (_top.Document is not { } document)
        {
            return null;
        }

        if (_inspector?.Document != document)
        {
            DetachInspector();
            _inspector = new DomInspector(document, Publish, _id);
            if (_inspectorEnabled)
            {
                document.MutationListener = _inspector;
            }
        }

        return _inspector;
    }

    /// <summary>A new document is shown: every node id handed out is gone.</summary>
    private void InspectorDocumentReplaced()
    {
        var hadInspector = _inspector is not null;
        DetachInspector();
        _highlight = null;
        if (_inspectorEnabled && hadInspector)
        {
            Publish(new DomDocumentReplaced(_id));
        }
    }

    private void DetachInspector()
    {
        if (_inspector is { } inspector && ReferenceEquals(inspector.Document.MutationListener, inspector))
        {
            inspector.Document.MutationListener = null;
        }

        _inspector = null;
    }

    private void SetHighlight(Node? node)
    {
        if (!ReferenceEquals(node, _highlight))
        {
            _highlight = node;
            _needsFrame = true;
        }
    }

    /// <summary>In inspect mode the pointer belongs to the inspector: hover highlights, a click selects. True if it took the input.</summary>
    private bool InspectPointer(PointerInput pointer)
    {
        if (!_inspectMode)
        {
            return false;
        }

        // The node of the top-level document under the pointer (over an iframe: the iframe element).
        var target = pointer.Action == PointerAction.Leave ? null : Route(pointer.X, pointer.Y)[0].Node;
        var element = target as Element ?? target?.ParentElement;
        switch (pointer.Action)
        {
            case PointerAction.Move:
                SetHighlight(element);
                break;
            case PointerAction.Down when pointer.Button == MouseButton.Left && element is not null && Inspector() is { } inspector:
                _inspectMode = false;
                SetHighlight(element);
                Publish(new NodeInspected(_id, element.NodeId, inspector.PathTo(element)));
                break;
            case PointerAction.Leave:
                SetHighlight(null);
                break;
        }

        return true;
    }
}
