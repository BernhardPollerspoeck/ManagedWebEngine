namespace ManagedWebEngine.Dom;

/// <summary>
/// The Selection API's selection of a document: none or one live <see cref="Range"/> and a direction. It holds the user's
/// selection too (Core writes the mouse and keyboard selection into it and paints from it). Every change raises
/// <see cref="Document.SelectionChanged"/>, where the host queues the coalesced <c>selectionchange</c> task.
/// </summary>
public sealed class Selection
{
    private readonly Document _document;
    private Range? _range;

    internal Selection(Document document) => _document = document;

    public Range? Range => _range;

    public SelectionDirection Direction { get; private set; }

    /// <summary>Counts every change of the selection, also of its range's boundary points (the live range steps).</summary>
    public long Version { get; private set; }

    public int RangeCount => _range is null ? 0 : 1;

    public bool IsCollapsed => _range is null || _range.Collapsed;

    /// <summary>"None", "Caret" or "Range".</summary>
    public string Type => _range is null ? "None" : _range.Collapsed ? "Caret" : "Range";

    public Node? AnchorNode => _range is null ? null : Direction == SelectionDirection.Backward ? _range.EndContainer : _range.StartContainer;

    public int AnchorOffset => _range is null ? 0 : Direction == SelectionDirection.Backward ? _range.EndOffset : _range.StartOffset;

    public Node? FocusNode => _range is null ? null : Direction == SelectionDirection.Backward ? _range.StartContainer : _range.EndContainer;

    public int FocusOffset => _range is null ? 0 : Direction == SelectionDirection.Backward ? _range.StartOffset : _range.EndOffset;

    public Range GetRangeAt(int index) =>
        index == 0 && _range is not null ? _range : throw new DomException("IndexSizeError", "The selection has no range at this index.");

    public void AddRange(Range range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (range.Root != _document || _range is not null)
        {
            return;
        }

        SetRange(range, SelectionDirection.Forward);
    }

    public void RemoveRange(Range range)
    {
        if (range != _range || range is null)
        {
            throw new DomException("NotFoundError", "The range is not the selection's range.");
        }

        RemoveAllRanges();
    }

    public void RemoveAllRanges() => SetRange(null, SelectionDirection.None);

    /// <summary><c>collapse(node, offset)</c> and <c>setPosition</c>; a null node removes all ranges.</summary>
    public void Collapse(Node? node, int offset)
    {
        if (node is null)
        {
            RemoveAllRanges();
            return;
        }

        CheckPoint(node, offset);
        if (node.GetRoot() != _document)
        {
            return;
        }

        var range = new Range(_document);
        range.Set(node, offset, node, offset);
        SetRange(range, SelectionDirection.Forward);
    }

    public void CollapseToStart()
    {
        var range = _range ?? throw new DomException("InvalidStateError", "The selection is empty.");
        Collapse(range.StartContainer, range.StartOffset);
    }

    public void CollapseToEnd()
    {
        var range = _range ?? throw new DomException("InvalidStateError", "The selection is empty.");
        Collapse(range.EndContainer, range.EndOffset);
    }

    public void Extend(Node node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.GetRoot() != _document)
        {
            return;
        }

        if (_range is null)
        {
            throw new DomException("InvalidStateError", "The selection is empty.");
        }

        CheckPoint(node, offset);
        var anchorNode = AnchorNode!;
        var anchorOffset = AnchorOffset;
        var range = new Range(_document);
        if (node.GetRoot() != _range.Root)
        {
            range.Set(node, offset, node, offset);
            SetRange(range, SelectionDirection.Forward);
            return;
        }

        var backward = AbstractRange.ComparePoints(node, offset, anchorNode, anchorOffset) < 0;
        if (backward)
        {
            range.Set(node, offset, anchorNode, anchorOffset);
        }
        else
        {
            range.Set(anchorNode, anchorOffset, node, offset);
        }

        SetRange(range, backward ? SelectionDirection.Backward : SelectionDirection.Forward);
    }

    public void SetBaseAndExtent(Node anchorNode, int anchorOffset, Node focusNode, int focusOffset)
    {
        ArgumentNullException.ThrowIfNull(anchorNode);
        ArgumentNullException.ThrowIfNull(focusNode);
        CheckPoint(anchorNode, anchorOffset);
        CheckPoint(focusNode, focusOffset);
        if (anchorNode.GetRoot() != _document || focusNode.GetRoot() != _document)
        {
            return;
        }

        var range = new Range(_document);
        var backward = AbstractRange.ComparePoints(focusNode, focusOffset, anchorNode, anchorOffset) < 0;
        if (backward)
        {
            range.Set(focusNode, focusOffset, anchorNode, anchorOffset);
        }
        else
        {
            range.Set(anchorNode, anchorOffset, focusNode, focusOffset);
        }

        SetRange(range, backward ? SelectionDirection.Backward : SelectionDirection.Forward);
    }

    /// <summary>
    /// The user's selection from <paramref name="anchorNode"/> to <paramref name="focusNode"/>, which may lie in shadow trees:
    /// an end in a shadow tree moves out to its host in the document tree (before it for the start, after it for the end), as
    /// a selection's range is in the document tree.
    /// </summary>
    public void SelectAcrossTrees(Node anchorNode, int anchorOffset, Node focusNode, int focusOffset)
    {
        ArgumentNullException.ThrowIfNull(anchorNode);
        ArgumentNullException.ThrowIfNull(focusNode);
        if (anchorNode.GetRoot() != focusNode.GetRoot() || anchorNode.GetRoot() != _document)
        {
            // The direction is decided on the original points (each end before its host), then the end that comes first moves
            // out before its host and the one that comes last after it, so the range covers both hosts.
            var anchorBefore = InDocumentTree(anchorNode, anchorOffset, after: false);
            var focusBefore = InDocumentTree(focusNode, focusOffset, after: false);
            if (anchorBefore.Node.GetRoot() != _document || focusBefore.Node.GetRoot() != _document)
            {
                RemoveAllRanges();
                return;
            }

            var order = AbstractRange.ComparePoints(focusBefore.Node, focusBefore.Offset, anchorBefore.Node, anchorBefore.Offset);
            var backward = order < 0 || (order == 0 && anchorNode.GetRoot() == focusNode.GetRoot()
                && AbstractRange.ComparePoints(focusNode, focusOffset, anchorNode, anchorOffset) < 0);
            (anchorNode, anchorOffset) = backward ? InDocumentTree(anchorNode, anchorOffset, after: true) : anchorBefore;
            (focusNode, focusOffset) = backward ? focusBefore : InDocumentTree(focusNode, focusOffset, after: true);
        }

        SetBaseAndExtent(anchorNode, anchorOffset, focusNode, focusOffset);
    }

    public void SelectAllChildren(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is DocumentType)
        {
            throw new DomException("InvalidNodeTypeError", "A doctype cannot be a boundary point of a range.");
        }

        if (node.GetRoot() != _document)
        {
            return;
        }

        var range = new Range(_document);
        range.Set(node, 0, node, node.ChildCount);
        SetRange(range, SelectionDirection.Forward);
    }

    public void DeleteFromDocument() => _range?.DeleteContents();

    public bool ContainsNode(Node node, bool allowPartialContainment)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_range is not { } range || node.GetRoot() != _document || range.Root != _document)
        {
            return false;
        }

        var length = AbstractRange.NodeLength(node);
        return allowPartialContainment
            ? AbstractRange.ComparePoints(range.StartContainer, range.StartOffset, node, length) <= 0
                && AbstractRange.ComparePoints(range.EndContainer, range.EndOffset, node, 0) >= 0
            : AbstractRange.ComparePoints(range.StartContainer, range.StartOffset, node, 0) <= 0
                && AbstractRange.ComparePoints(range.EndContainer, range.EndOffset, node, length) >= 0;
    }

    public override string ToString() => _range?.ToString() ?? string.Empty;

    /// <summary>The range's boundary points changed (by script or by the live range steps).</summary>
    internal void RangeChanged(Range range)
    {
        if (range == _range)
        {
            Changed();
        }
    }

    private void SetRange(Range? range, SelectionDirection direction)
    {
        if (range == _range && direction == Direction)
        {
            return;
        }

        if (_range is not null)
        {
            _range.Owner = null;
        }

        _range = range;
        Direction = range is null ? SelectionDirection.None : direction;
        if (range is not null)
        {
            range.Owner = this;
        }

        Changed();
    }

    private void Changed()
    {
        Version++;
        _document.SelectionChanged?.Invoke();
    }

    private static void CheckPoint(Node node, int offset)
    {
        if (node is DocumentType)
        {
            throw new DomException("InvalidNodeTypeError", "A doctype cannot be a boundary point of a range.");
        }

        if (offset > AbstractRange.NodeLength(node))
        {
            throw new DomException("IndexSizeError", "The offset is larger than the node's length.");
        }
    }

    private static (Node Node, int Offset) InDocumentTree(Node node, int offset, bool after)
    {
        while (node.GetRoot() is ShadowRoot root && root.Host.ParentNode is { } parent)
        {
            offset = AbstractRange.IndexOf(root.Host) + (after ? 1 : 0);
            node = parent;
        }

        return (node, offset);
    }
}
