namespace ManagedWebEngine.Dom;

/// <summary>The DOM standard's AbstractRange: a start and an end boundary point (a node and an offset in it).</summary>
public abstract class AbstractRange
{
    private protected Node _startNode;
    private protected int _startOffset;
    private protected Node _endNode;
    private protected int _endOffset;

    private protected AbstractRange(Node startNode, int startOffset, Node endNode, int endOffset)
    {
        _startNode = startNode;
        _startOffset = startOffset;
        _endNode = endNode;
        _endOffset = endOffset;
    }

    public Node StartContainer => _startNode;

    public int StartOffset => _startOffset;

    public Node EndContainer => _endNode;

    public int EndOffset => _endOffset;

    public bool Collapsed => _startNode == _endNode && _startOffset == _endOffset;

    /// <summary>The DOM standard's node length: 0 for a doctype, the data length of character data, else the child count.</summary>
    public static int NodeLength(Node node) => node switch
    {
        DocumentType => 0,
        CharacterData data => data.Length,
        _ => node.ChildCount,
    };

    /// <summary>The DOM standard's index of a node: the number of its preceding siblings.</summary>
    public static int IndexOf(Node node)
    {
        var index = 0;
        for (var sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// The DOM standard's "position of a boundary point relative to another": negative if (<paramref name="nodeA"/>,
    /// <paramref name="offsetA"/>) is before (<paramref name="nodeB"/>, <paramref name="offsetB"/>), 0 if equal, positive if
    /// after. Both nodes must have the same root.
    /// </summary>
    public static int ComparePoints(Node nodeA, int offsetA, Node nodeB, int offsetB)
    {
        if (nodeA == nodeB)
        {
            return offsetA.CompareTo(offsetB);
        }

        if (CompareTreeOrder(nodeA, nodeB) > 0)
        {
            return -ComparePoints(nodeB, offsetB, nodeA, offsetA);
        }

        if (IsInclusiveAncestor(nodeA, nodeB))
        {
            var child = nodeB;
            while (child.ParentNode != nodeA)
            {
                child = child.ParentNode!;
            }

            if (IndexOf(child) < offsetA)
            {
                return 1;
            }
        }

        return -1;
    }

    /// <summary>DOM tree order of two nodes of one tree: negative if <paramref name="a"/> precedes <paramref name="b"/>.</summary>
    public static int CompareTreeOrder(Node a, Node b)
    {
        if (a == b)
        {
            return 0;
        }

        var pathA = PathFromRoot(a);
        var pathB = PathFromRoot(b);
        var i = 0;
        while (i < pathA.Count && i < pathB.Count && pathA[i] == pathB[i])
        {
            i++;
        }

        if (i == pathA.Count)
        {
            return -1;
        }

        if (i == pathB.Count)
        {
            return 1;
        }

        if (i == 0)
        {
            return 0;
        }

        for (var sibling = pathA[i].NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling == pathB[i])
            {
                return -1;
            }
        }

        return 1;
    }

    internal static bool IsInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node? current = node; current is not null; current = current.ParentNode)
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    private static List<Node> PathFromRoot(Node node)
    {
        var path = new List<Node>();
        for (Node? current = node; current is not null; current = current.ParentNode)
        {
            path.Add(current);
        }

        path.Reverse();
        return path;
    }
}

/// <summary>The DOM standard's StaticRange: boundary points that do not follow mutations and are not checked against them.</summary>
public sealed class StaticRange : AbstractRange
{
    /// <summary>The StaticRange constructor: a doctype or attribute container is an InvalidNodeTypeError.</summary>
    public StaticRange(Node startContainer, int startOffset, Node endContainer, int endOffset)
        : base(startContainer, startOffset, endContainer, endOffset)
    {
        if (startContainer is DocumentType || endContainer is DocumentType)
        {
            throw new DomException("InvalidNodeTypeError", "A doctype cannot be a boundary point of a range.");
        }
    }
}

/// <summary>
/// The DOM standard's live Range: its boundary points follow the mutations of their tree (the "live range" steps of insert,
/// remove, replace data, split text and normalize run through <see cref="Document"/>'s list of live ranges).
/// </summary>
public sealed class Range : AbstractRange
{
    public const int StartToStart = 0;
    public const int StartToEnd = 1;
    public const int EndToEnd = 2;
    public const int EndToStart = 3;

    private Document _registeredIn;

    /// <summary><c>new Range()</c> / <c>document.createRange()</c>: collapsed at the start of <paramref name="document"/>.</summary>
    public Range(Document document) : base(document, 0, document, 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        _registeredIn = document;
        document.RegisterLiveRange(this);
    }

    /// <summary>The selection whose range this is; its changes are the selection's changes.</summary>
    internal Selection? Owner { get; set; }

    /// <summary>The root of the range: the root of its start node.</summary>
    public Node Root => _startNode.GetRoot();

    public Node CommonAncestorContainer
    {
        get
        {
            var container = _startNode;
            while (!IsInclusiveAncestor(container, _endNode))
            {
                container = container.ParentNode!;
            }

            return container;
        }
    }

    public void SetStart(Node node, int offset) => SetBoundary(node, offset, start: true);

    public void SetEnd(Node node, int offset) => SetBoundary(node, offset, start: false);

    public void SetStartBefore(Node node) => SetBoundary(ParentOf(node), IndexOf(node), start: true);

    public void SetStartAfter(Node node) => SetBoundary(ParentOf(node), IndexOf(node) + 1, start: true);

    public void SetEndBefore(Node node) => SetBoundary(ParentOf(node), IndexOf(node), start: false);

    public void SetEndAfter(Node node) => SetBoundary(ParentOf(node), IndexOf(node) + 1, start: false);

    public void Collapse(bool toStart)
    {
        if (toStart)
        {
            Set(_startNode, _startOffset, _startNode, _startOffset);
        }
        else
        {
            Set(_endNode, _endOffset, _endNode, _endOffset);
        }
    }

    public void SelectNode(Node node)
    {
        var parent = ParentOf(node);
        var index = IndexOf(node);
        Set(parent, index, parent, index + 1);
    }

    public void SelectNodeContents(Node node)
    {
        if (node is DocumentType)
        {
            throw new DomException("InvalidNodeTypeError", "A doctype cannot be a boundary point of a range.");
        }

        Set(node, 0, node, NodeLength(node));
    }

    public int CompareBoundaryPoints(int how, Range source)
    {
        if (how is < StartToStart or > EndToStart)
        {
            throw new DomException("NotSupportedError", "The comparison method is not one of the four.");
        }

        if (Root != source.Root)
        {
            throw new DomException("WrongDocumentError", "The two ranges are not in the same tree.");
        }

        return how switch
        {
            StartToStart => Sign(ComparePoints(_startNode, _startOffset, source._startNode, source._startOffset)),
            StartToEnd => Sign(ComparePoints(_endNode, _endOffset, source._startNode, source._startOffset)),
            EndToEnd => Sign(ComparePoints(_endNode, _endOffset, source._endNode, source._endOffset)),
            _ => Sign(ComparePoints(_startNode, _startOffset, source._endNode, source._endOffset)),
        };
    }

    public int ComparePoint(Node node, int offset)
    {
        if (node.GetRoot() != Root)
        {
            throw new DomException("WrongDocumentError", "The node is not in the range's tree.");
        }

        CheckPoint(node, offset);
        if (ComparePoints(node, offset, _startNode, _startOffset) < 0)
        {
            return -1;
        }

        return ComparePoints(node, offset, _endNode, _endOffset) > 0 ? 1 : 0;
    }

    public bool IsPointInRange(Node node, int offset)
    {
        if (node.GetRoot() != Root)
        {
            return false;
        }

        CheckPoint(node, offset);
        return ComparePoints(node, offset, _startNode, _startOffset) >= 0 && ComparePoints(node, offset, _endNode, _endOffset) <= 0;
    }

    public bool IntersectsNode(Node node)
    {
        if (node.GetRoot() != Root)
        {
            return false;
        }

        if (node.ParentNode is not { } parent)
        {
            return true;
        }

        var offset = IndexOf(node);
        return ComparePoints(parent, offset, _endNode, _endOffset) < 0 && ComparePoints(parent, offset + 1, _startNode, _startOffset) > 0;
    }

    public Range CloneRange()
    {
        var clone = new Range(_startNode.NodeDocument);
        clone.Set(_startNode, _startOffset, _endNode, _endOffset);
        return clone;
    }

    /// <summary>The DOM standard's "contained": the whole node lies between the range's start and end.</summary>
    public bool Contains(Node node) =>
        node.GetRoot() == Root && ComparePoints(node, 0, _startNode, _startOffset) > 0
        && ComparePoints(node, NodeLength(node), _endNode, _endOffset) < 0;

    private bool PartiallyContains(Node node) =>
        IsInclusiveAncestor(node, _startNode) != IsInclusiveAncestor(node, _endNode);

    public override string ToString()
    {
        if (_startNode == _endNode && _startNode is Text single)
        {
            return single.Data.Substring(_startOffset, _endOffset - _startOffset);
        }

        var text = new System.Text.StringBuilder();
        if (_startNode is Text startText)
        {
            text.Append(startText.Data, _startOffset, startText.Length - _startOffset);
        }

        for (var node = Following(_startNode, Root); node is not null; node = Following(node, Root))
        {
            if (node is Text contained && Contains(contained))
            {
                text.Append(contained.Data);
            }
            else if (ComparePoints(node, 0, _endNode, _endOffset) >= 0)
            {
                break;
            }
        }

        if (_endNode is Text endText)
        {
            text.Append(endText.Data, 0, _endOffset);
        }

        return text.ToString();
    }

    public void DeleteContents()
    {
        if (Collapsed)
        {
            return;
        }

        var (startNode, startOffset, endNode, endOffset) = (_startNode, _startOffset, _endNode, _endOffset);
        if (startNode == endNode && startNode is CharacterData data)
        {
            data.ReplaceData(startOffset, endOffset - startOffset, string.Empty);
            return;
        }

        var toRemove = new List<Node>();
        for (var node = Following(startNode, Root); node is not null; node = Following(node, Root))
        {
            if (Contains(node))
            {
                if (node.ParentNode is not { } parent || !Contains(parent))
                {
                    toRemove.Add(node);
                }
            }
            else if (ComparePoints(node, 0, endNode, endOffset) >= 0)
            {
                break;
            }
        }

        var (newNode, newOffset) = NewPoint(startNode, startOffset, endNode);
        if (startNode is CharacterData startData)
        {
            startData.ReplaceData(startOffset, startData.Length - startOffset, string.Empty);
        }

        foreach (var node in toRemove)
        {
            node.ParentNode?.RemoveChild(node);
        }

        if (endNode is CharacterData endData)
        {
            endData.ReplaceData(0, endOffset, string.Empty);
        }

        Set(newNode, newOffset, newNode, newOffset);
    }

    public DocumentFragment ExtractContents() => Extract(this);

    public DocumentFragment CloneContents() => CloneContentsOf(this);

    /// <summary>The DOM standard's "insert" a node into a range.</summary>
    public void InsertNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_startNode is ProcessingInstruction or Comment || (_startNode is Text && _startNode.ParentNode is null) || _startNode == node)
        {
            throw new DomException("HierarchyRequestError", "The node cannot be inserted at the range's start.");
        }

        Node? reference = _startNode is Text ? _startNode : ChildAt(_startNode, _startOffset);
        var parent = reference is null ? _startNode : reference.ParentNode!;
        parent.EnsurePreInsertionValidity(node, reference);
        if (_startNode is Text text)
        {
            reference = text.SplitText(_startOffset);
        }

        if (node == reference)
        {
            reference = reference.NextSibling;
        }

        node.ParentNode?.RemoveChild(node);
        var newOffset = reference is null ? NodeLength(parent) : IndexOf(reference);
        newOffset += node is DocumentFragment ? NodeLength(node) : 1;
        parent.InsertBefore(node, reference);
        if (Collapsed)
        {
            Set(_startNode, _startOffset, parent, newOffset);
        }
    }

    public void SurroundContents(Node newParent)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        for (var node = CommonAncestorContainer.FirstChild; node is not null; node = Following(node, CommonAncestorContainer))
        {
            if (node is not Text && PartiallyContains(node))
            {
                throw new DomException("InvalidStateError", "The range partially contains a node that is not text.");
            }
        }

        if (newParent is Document or DocumentType or DocumentFragment)
        {
            throw new DomException("InvalidNodeTypeError", "The new parent cannot be a document, a doctype or a fragment.");
        }

        var fragment = ExtractContents();
        while (newParent.FirstChild is { } child)
        {
            newParent.RemoveChild(child);
        }

        InsertNode(newParent);
        newParent.AppendChild(fragment);
        SelectNode(newParent);
    }

    /// <summary>Sets both boundary points without checks (the live range steps and the selection's own updates).</summary>
    internal void Set(Node startNode, int startOffset, Node endNode, int endOffset)
    {
        if (_startNode == startNode && _startOffset == startOffset && _endNode == endNode && _endOffset == endOffset)
        {
            return;
        }

        _startNode = startNode;
        _startOffset = startOffset;
        _endNode = endNode;
        _endOffset = endOffset;
        if (startNode.NodeDocument != _registeredIn)
        {
            _registeredIn = startNode.NodeDocument;
            _registeredIn.RegisterLiveRange(this);
        }

        Owner?.RangeChanged(this);
    }

    // The live range steps, called by the mutation paths of Node and CharacterData.

    internal void NodeInserted(Node parent, Node node)
    {
        if (_startNode != parent && _endNode != parent)
        {
            return;
        }

        var index = IndexOf(node);
        Set(_startNode, _startNode == parent && _startOffset > index ? _startOffset + 1 : _startOffset,
            _endNode, _endNode == parent && _endOffset > index ? _endOffset + 1 : _endOffset);
    }

    internal void NodeRemoving(Node parent, Node child)
    {
        var (startNode, startOffset, endNode, endOffset) = (_startNode, _startOffset, _endNode, _endOffset);
        if (startNode != parent && endNode != parent && !IsInclusiveAncestor(child, startNode) && !IsInclusiveAncestor(child, endNode))
        {
            return;
        }

        var index = IndexOf(child);
        if (IsInclusiveAncestor(child, startNode))
        {
            (startNode, startOffset) = (parent, index);
        }

        if (IsInclusiveAncestor(child, endNode))
        {
            (endNode, endOffset) = (parent, index);
        }

        if (startNode == parent && startOffset > index)
        {
            startOffset--;
        }

        if (endNode == parent && endOffset > index)
        {
            endOffset--;
        }

        Set(startNode, startOffset, endNode, endOffset);
    }

    internal void DataReplaced(CharacterData node, int offset, int count, int dataLength)
    {
        Set(_startNode, Replaced(_startNode, _startOffset), _endNode, Replaced(_endNode, _endOffset));

        int Replaced(Node container, int point) =>
            container != node ? point
            : point > offset + count ? point + dataLength - count
            : point > offset ? offset
            : point;
    }

    internal void TextSplit(Text node, int offset, Text newNode, Node? parent, int nodeIndex)
    {
        var (startNode, startOffset, endNode, endOffset) = (_startNode, _startOffset, _endNode, _endOffset);
        if (startNode == node && startOffset > offset)
        {
            (startNode, startOffset) = (newNode, startOffset - offset);
        }
        else if (startNode == parent && startOffset == nodeIndex + 1)
        {
            startOffset++;
        }

        if (endNode == node && endOffset > offset)
        {
            (endNode, endOffset) = (newNode, endOffset - offset);
        }
        else if (endNode == parent && endOffset == nodeIndex + 1)
        {
            endOffset++;
        }

        Set(startNode, startOffset, endNode, endOffset);
    }

    internal void TextMerged(Text node, int length, Text current, Node parent, int currentIndex)
    {
        var (startNode, startOffset, endNode, endOffset) = (_startNode, _startOffset, _endNode, _endOffset);
        if (startNode == current)
        {
            (startNode, startOffset) = (node, startOffset + length);
        }
        else if (startNode == parent && startOffset == currentIndex)
        {
            (startNode, startOffset) = (node, length);
        }

        if (endNode == current)
        {
            (endNode, endOffset) = (node, endOffset + length);
        }
        else if (endNode == parent && endOffset == currentIndex)
        {
            (endNode, endOffset) = (node, length);
        }

        Set(startNode, startOffset, endNode, endOffset);
    }

    private void SetBoundary(Node node, int offset, bool start)
    {
        ArgumentNullException.ThrowIfNull(node);
        CheckPoint(node, offset);
        if (start)
        {
            var collapse = Root != node.GetRoot() || ComparePoints(node, offset, _endNode, _endOffset) > 0;
            Set(node, offset, collapse ? node : _endNode, collapse ? offset : _endOffset);
        }
        else
        {
            var collapse = Root != node.GetRoot() || ComparePoints(node, offset, _startNode, _startOffset) < 0;
            Set(collapse ? node : _startNode, collapse ? offset : _startOffset, node, offset);
        }
    }

    private static void CheckPoint(Node node, int offset)
    {
        if (node is DocumentType)
        {
            throw new DomException("InvalidNodeTypeError", "A doctype cannot be a boundary point of a range.");
        }

        if (offset > NodeLength(node))
        {
            throw new DomException("IndexSizeError", "The offset is larger than the node's length.");
        }
    }

    private static Node ParentOf(Node node) =>
        node.ParentNode ?? throw new DomException("InvalidNodeTypeError", "The node has no parent.");

    private static int Sign(int value) => Math.Sign(value);

    private static Node? ChildAt(Node parent, int index)
    {
        var child = parent.FirstChild;
        for (var i = 0; i < index && child is not null; i++)
        {
            child = child.NextSibling;
        }

        return child;
    }

    /// <summary>The node after <paramref name="node"/> in tree order inside <paramref name="root"/>, or null.</summary>
    public static Node? Following(Node node, Node root)
    {
        if (node.FirstChild is { } first)
        {
            return first;
        }

        for (Node? current = node; current is not null && current != root; current = current.ParentNode)
        {
            if (current.NextSibling is { } next)
            {
                return next;
            }
        }

        return null;
    }

    // The new boundary point of delete and extract: the start, or just after the start's ancestor below the common ancestor.
    private static (Node Node, int Offset) NewPoint(Node startNode, int startOffset, Node endNode)
    {
        if (IsInclusiveAncestor(startNode, endNode))
        {
            return (startNode, startOffset);
        }

        var reference = startNode;
        while (reference.ParentNode is { } parent && !IsInclusiveAncestor(parent, endNode))
        {
            reference = parent;
        }

        return (reference.ParentNode!, IndexOf(reference) + 1);
    }

    private static DocumentFragment Extract(Range range)
    {
        var fragment = range._startNode.NodeDocument.CreateDocumentFragment();
        if (range.Collapsed)
        {
            return fragment;
        }

        var (startNode, startOffset, endNode, endOffset) = (range._startNode, range._startOffset, range._endNode, range._endOffset);
        if (startNode == endNode && startNode is CharacterData single)
        {
            var clone = (CharacterData)single.CloneNode();
            clone.Data = single.Data.Substring(startOffset, endOffset - startOffset);
            fragment.AppendChild(clone);
            single.ReplaceData(startOffset, endOffset - startOffset, string.Empty);
            return fragment;
        }

        var common = range.CommonAncestorContainer;
        var (first, last, contained) = Children(range, common);
        var (newNode, newOffset) = NewPoint(startNode, startOffset, endNode);
        if (first is CharacterData)
        {
            var startData = (CharacterData)startNode;
            var clone = (CharacterData)startData.CloneNode();
            clone.Data = startData.Data[startOffset..];
            fragment.AppendChild(clone);
            startData.ReplaceData(startOffset, startData.Length - startOffset, string.Empty);
        }
        else if (first is not null)
        {
            var clone = first.CloneNode();
            fragment.AppendChild(clone);
            var subrange = new Range(startNode.NodeDocument);
            subrange.Set(startNode, startOffset, first, NodeLength(first));
            clone.AppendChild(Extract(subrange));
        }

        foreach (var child in contained)
        {
            fragment.AppendChild(child);
        }

        if (last is CharacterData)
        {
            var endData = (CharacterData)endNode;
            var clone = (CharacterData)endData.CloneNode();
            clone.Data = endData.Data[..endOffset];
            fragment.AppendChild(clone);
            endData.ReplaceData(0, endOffset, string.Empty);
        }
        else if (last is not null)
        {
            var clone = last.CloneNode();
            fragment.AppendChild(clone);
            var subrange = new Range(endNode.NodeDocument);
            subrange.Set(last, 0, endNode, endOffset);
            clone.AppendChild(Extract(subrange));
        }

        range.Set(newNode, newOffset, newNode, newOffset);
        return fragment;
    }

    private static DocumentFragment CloneContentsOf(Range range)
    {
        var fragment = range._startNode.NodeDocument.CreateDocumentFragment();
        if (range.Collapsed)
        {
            return fragment;
        }

        var (startNode, startOffset, endNode, endOffset) = (range._startNode, range._startOffset, range._endNode, range._endOffset);
        if (startNode == endNode && startNode is CharacterData single)
        {
            var clone = (CharacterData)single.CloneNode();
            clone.Data = single.Data.Substring(startOffset, endOffset - startOffset);
            fragment.AppendChild(clone);
            return fragment;
        }

        var common = range.CommonAncestorContainer;
        var (first, last, contained) = Children(range, common);
        if (first is CharacterData)
        {
            var startData = (CharacterData)startNode;
            var clone = (CharacterData)startData.CloneNode();
            clone.Data = startData.Data[startOffset..];
            fragment.AppendChild(clone);
        }
        else if (first is not null)
        {
            var clone = first.CloneNode();
            fragment.AppendChild(clone);
            var subrange = new StaticBounds(startNode, startOffset, first, NodeLength(first));
            clone.AppendChild(CloneContentsOf(subrange.ToRange()));
        }

        foreach (var child in contained)
        {
            fragment.AppendChild(child.CloneNode(deep: true));
        }

        if (last is CharacterData)
        {
            var endData = (CharacterData)endNode;
            var clone = (CharacterData)endData.CloneNode();
            clone.Data = endData.Data[..endOffset];
            fragment.AppendChild(clone);
        }
        else if (last is not null)
        {
            var clone = last.CloneNode();
            fragment.AppendChild(clone);
            var subrange = new StaticBounds(last, 0, endNode, endOffset);
            clone.AppendChild(CloneContentsOf(subrange.ToRange()));
        }

        return fragment;
    }

    // A subrange of clone: a range that is not kept in the list of live ranges, as nothing mutates while it is used.
    private readonly record struct StaticBounds(Node StartNode, int StartOffset, Node EndNode, int EndOffset)
    {
        public Range ToRange() => new(StartNode, StartOffset, EndNode, EndOffset);
    }

    private Range(Node startNode, int startOffset, Node endNode, int endOffset) : base(startNode, startOffset, endNode, endOffset) =>
        _registeredIn = startNode.NodeDocument;

    // The first and last partially contained children of the common ancestor and its contained children; a contained
    // doctype is a HierarchyRequestError.
    private static (Node? First, Node? Last, List<Node> Contained) Children(Range range, Node common)
    {
        Node? first = null;
        Node? last = null;
        var contained = new List<Node>();
        for (var child = common.FirstChild; child is not null; child = child.NextSibling)
        {
            if (range.Contains(child))
            {
                contained.Add(child);
            }
            else if (range.PartiallyContains(child))
            {
                if (!IsInclusiveAncestor(range._startNode, range._endNode) && first is null && IsInclusiveAncestor(child, range._startNode))
                {
                    first = child;
                }

                if (!IsInclusiveAncestor(range._endNode, range._startNode) && IsInclusiveAncestor(child, range._endNode))
                {
                    last = child;
                }
            }
        }

        if (contained.Any(child => child is DocumentType))
        {
            throw new DomException("HierarchyRequestError", "The range contains a doctype.");
        }

        return (first, last, contained);
    }
}
