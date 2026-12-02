using System.Text;

namespace ManagedWebEngine.Dom;

/// <summary>
/// A node of the own DOM. Tree links are plain fields behind non-virtual properties (fine seam, design section 3).
/// A document and its nodes are single-threaded (design section 2.7).
/// </summary>
public abstract partial class Node
{
    private static long s_lastNodeId;
    private Document _document;
    private Node? _parent;
    private Node? _firstChild;
    private Node? _lastChild;
    private Node? _previousSibling;
    private Node? _nextSibling;
    private int _childCount;
    private NodeFlags _flags;

    // Only Document passes null: it is its own node document.
    private protected Node(Document? document, NodeType nodeType)
    {
        _document = document ?? (Document)this;
        NodeType = nodeType;
        NodeId = Interlocked.Increment(ref s_lastNodeId);
    }

    /// <summary>
    /// The node's id: unique among all nodes of the process, never reused, from 1 up; it stays when the node moves. The one
    /// node id of the engine for the inspector, the accessibility tree and the CDP server.
    /// </summary>
    public long NodeId { get; }

    public NodeType NodeType { get; }

    public abstract string NodeName { get; }

    /// <summary>As in the DOM standard: null for a Document.</summary>
    public Document? OwnerDocument => NodeType == NodeType.Document ? null : _document;

    /// <summary>The standard's "node document": never null, a Document returns itself.</summary>
    public Document NodeDocument => _document;

    public Node? ParentNode => _parent;

    public Element? ParentElement => _parent as Element;

    public Node? FirstChild => _firstChild;

    public Node? LastChild => _lastChild;

    public Node? PreviousSibling => _previousSibling;

    public Node? NextSibling => _nextSibling;

    public bool HasChildNodes => _firstChild is not null;

    /// <summary>The children, as a struct enumerable without allocation.</summary>
    public ChildNodeEnumerable ChildNodes => new(this);

    /// <summary>True if the node is in a Document's tree.</summary>
    public bool IsConnected => GetRoot() is Document;

    /// <summary>
    /// The script binding's wrapper of this node (design section 3.3): set once by the bindings, so the same node is always
    /// the same script object. The DOM stores it and never looks into it; no script engine type enters the DOM.
    /// </summary>
    public object? ScriptWrapper { get; set; }

    public virtual string? NodeValue
    {
        get => null;
        set { }
    }

    public virtual string? TextContent
    {
        get
        {
            var builder = new StringBuilder();
            AppendDescendantText(this, builder);
            return builder.ToString();
        }
        set => ReplaceAllChildrenWithText(value ?? string.Empty);
    }

    /// <summary>Invalidation state (design section 2.6).</summary>
    public NodeFlags Flags => _flags;

    internal int ChildCount => _childCount;

    /// <summary>Sets StyleDirty on this node and ChildStyleDirty on its ancestors.</summary>
    public void MarkStyleDirty()
    {
        _flags |= NodeFlags.StyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    /// <summary>Sets SubtreeStyleDirty on this node and ChildStyleDirty on its ancestors.</summary>
    public void MarkSubtreeStyleDirty()
    {
        _flags |= NodeFlags.SubtreeStyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    /// <summary>Clears StyleDirty, ChildStyleDirty, SubtreeStyleDirty and StateStyleDirty; called by the style engine after recomputing.</summary>
    public void ClearStyleFlags() =>
        _flags &= ~(NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty | NodeFlags.StateStyleDirty);

    /// <summary>Sets StateStyleDirty on this node and ChildStyleDirty on its ancestors.</summary>
    internal void MarkStateStyleDirty()
    {
        _flags |= NodeFlags.StateStyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    internal void SetFlag(NodeFlags flag) => _flags |= flag;

    internal void ClearFlag(NodeFlags flag) => _flags &= ~flag;

    public Node AppendChild(Node node) => InsertBefore(node, null);

    /// <summary>The DOM standard's "pre-insert".</summary>
    public Node InsertBefore(Node node, Node? child)
    {
        ArgumentNullException.ThrowIfNull(node);
        _document.VerifyAccess();
        EnsurePreInsertionValidity(node, child);

        var reference = child;
        if (reference == node)
        {
            reference = node._nextSibling;
        }

        _document.Adopt(node);
        InsertCore(node, reference);
        return node;
    }

    /// <summary>The DOM standard's "pre-remove".</summary>
    public Node RemoveChild(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        _document.VerifyAccess();
        if (child._parent != this)
        {
            throw new DomException("NotFoundError", "The node to remove is not a child of this node.");
        }

        RemoveCore(child);
        return child;
    }

    /// <summary>The DOM standard's "replace": replaces <paramref name="child"/> with <paramref name="node"/>.</summary>
    public Node ReplaceChild(Node node, Node child)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(child);
        _document.VerifyAccess();
        EnsureReplaceValidity(node, child);

        var reference = child._nextSibling;
        if (reference == node)
        {
            reference = node._nextSibling;
        }

        _document.Adopt(node);
        if (child._parent is not null)
        {
            RemoveCore(child);
        }

        InsertCore(node, reference);
        return child;
    }

    /// <summary>
    /// The DOM standard's "clone a node" for <c>cloneNode</c>: a copy in the same node document, with the attributes of an
    /// element (and, if <paramref name="deep"/>, the children and the contents of a template). The copy has no parent.
    /// </summary>
    public Node CloneNode(bool deep = false)
    {
        _document.VerifyAccess();
        return CloneCore(_document, deep);
    }

    private Node CloneCore(Document document, bool deep)
    {
        Node copy;
        switch (this)
        {
            case Element element:
            {
                var clone = document.CreateElementCore(element.NamespaceUri, element.Prefix, element.LocalName);
                foreach (var attribute in element.Attributes)
                {
                    clone.AppendAttribute(attribute);
                }

                if (deep && element is TemplateElement template && clone is TemplateElement templateClone)
                {
                    for (var child = template.Content.FirstChild; child is not null; child = child._nextSibling)
                    {
                        templateClone.Content.InsertCore(child.CloneCore(templateClone.Content.NodeDocument, deep: true), null);
                    }
                }

                copy = clone;
                break;
            }

            case CDataSection cdata:
                copy = new CDataSection(document, cdata.Data);
                break;
            case Text text:
                copy = new Text(document, text.Data);
                break;
            case Comment comment:
                copy = new Comment(document, comment.Data);
                break;
            case ProcessingInstruction instruction:
                copy = new ProcessingInstruction(document, instruction.Target, instruction.Data);
                break;
            case DocumentType doctype:
                copy = new DocumentType(document, doctype.Name, doctype.PublicId, doctype.SystemId);
                break;
            case DocumentFragment:
                copy = new DocumentFragment(document);
                break;
            case Document source:
                var documentCopy = new Document(source.Url, source.ContentType) { Mode = source.Mode, CharacterSet = source.CharacterSet };
                copy = documentCopy;
                document = documentCopy;
                break;
            default:
                throw new NotSupportedException($"Cloning a {GetType().Name} is not supported.");
        }

        if (deep)
        {
            for (var child = _firstChild; child is not null; child = child._nextSibling)
            {
                copy.InsertCore(child.CloneCore(document, deep: true), null);
            }
        }

        return copy;
    }

    /// <summary>Removes this node from its parent; does nothing without a parent.</summary>
    public void Remove() => _parent?.RemoveChild(this);

    /// <summary>True if <paramref name="other"/> is an inclusive descendant of this node.</summary>
    public bool Contains(Node? other)
    {
        for (var current = other; current is not null; current = current._parent)
        {
            if (current == this)
            {
                return true;
            }
        }

        return false;
    }

    internal Node GetRoot()
    {
        var current = this;
        while (current._parent is not null)
        {
            current = current._parent;
        }

        return current;
    }

    /// <summary>Changes the node document of this node and its descendants (part of "adopt").</summary>
    internal void SetNodeDocumentRecursive(Document document)
    {
        _document = document;
        if (this is TemplateElement template)
        {
            document.TemplateContentsOwner.AdoptTemplateContent(template.Content);
        }

        for (var child = _firstChild; child is not null; child = child._nextSibling)
        {
            child.SetNodeDocumentRecursive(document);
        }
    }

    internal void DetachFromParent()
    {
        if (_parent is not null)
        {
            _parent.RemoveCore(this);
        }
    }

    private protected void ReplaceAllChildrenWithText(string text)
    {
        _document.VerifyAccess();
        while (_firstChild is not null)
        {
            RemoveCore(_firstChild);
        }

        if (text.Length > 0)
        {
            InsertCore(_document.CreateTextNode(text), null);
        }
    }

    private static void AppendDescendantText(Node node, StringBuilder builder)
    {
        for (var child = node._firstChild; child is not null; child = child._nextSibling)
        {
            if (child is Text text)
            {
                builder.Append(text.Data);
            }
            else
            {
                AppendDescendantText(child, builder);
            }
        }
    }

    private void MarkAncestorsChildStyleDirty()
    {
        for (var ancestor = _parent; ancestor is not null; ancestor = ancestor._parent)
        {
            if ((ancestor._flags & NodeFlags.ChildStyleDirty) != 0)
            {
                return;
            }

            ancestor._flags |= NodeFlags.ChildStyleDirty;
        }
    }

    // "insert": node is already adopted and has no parent; a fragment moves its children.
    private void InsertCore(Node node, Node? reference)
    {
        if (node is DocumentFragment fragment)
        {
            while (fragment._firstChild is { } moved)
            {
                fragment.RemoveCore(moved);
                InsertSingle(moved, reference);
            }

            return;
        }

        InsertSingle(node, reference);
    }

    private void InsertSingle(Node node, Node? reference)
    {
        var previous = reference is null ? _lastChild : reference._previousSibling;
        node._parent = this;
        node._previousSibling = previous;
        node._nextSibling = reference;
        if (previous is null)
        {
            _firstChild = node;
        }
        else
        {
            previous._nextSibling = node;
        }

        if (reference is null)
        {
            _lastChild = node;
        }
        else
        {
            reference._previousSibling = node;
        }

        _childCount++;

        if (IsConnected)
        {
            _document.RegisterIds(node);
        }

        MarkSubtreeStyleDirty();
        _document.MarkLayoutDirty();
        _document.MutationListener?.ChildrenChanged(this, node, null, previous, reference);
    }

    private void RemoveCore(Node child)
    {
        var wasConnected = IsConnected;
        var previous = child._previousSibling;
        var next = child._nextSibling;
        if (previous is null)
        {
            _firstChild = next;
        }
        else
        {
            previous._nextSibling = next;
        }

        if (next is null)
        {
            _lastChild = previous;
        }
        else
        {
            next._previousSibling = previous;
        }

        child._parent = null;
        child._previousSibling = null;
        child._nextSibling = null;
        _childCount--;

        if (wasConnected)
        {
            _document.UnregisterIds(child);
        }

        MarkSubtreeStyleDirty();
        _document.MarkLayoutDirty();
        _document.MutationListener?.ChildrenChanged(this, null, child, previous, next);
    }

    private void EnsureParentCanHaveChildren()
    {
        if (this is not (Document or DocumentFragment or Element))
        {
            throw new DomException("HierarchyRequestError", $"A {NodeName} node cannot have children.");
        }
    }

    private void EnsurePreInsertionValidity(Node node, Node? child)
    {
        EnsureParentCanHaveChildren();
        if (node.Contains(this))
        {
            throw new DomException("HierarchyRequestError", "The new child is an inclusive ancestor of the parent.");
        }

        if (child is not null && child._parent != this)
        {
            throw new DomException("NotFoundError", "The reference child is not a child of this node.");
        }

        EnsureInsertableKind(node);
        if (this is Document)
        {
            EnsureDocumentChildValidity(node, child, replaced: null);
        }
    }

    private void EnsureReplaceValidity(Node node, Node child)
    {
        EnsureParentCanHaveChildren();
        if (node.Contains(this))
        {
            throw new DomException("HierarchyRequestError", "The new child is an inclusive ancestor of the parent.");
        }

        if (child._parent != this)
        {
            throw new DomException("NotFoundError", "The node to replace is not a child of this node.");
        }

        EnsureInsertableKind(node);
        if (this is Document)
        {
            EnsureDocumentChildValidity(node, child, replaced: child);
        }
    }

    private void EnsureInsertableKind(Node node)
    {
        if (node is Document)
        {
            throw new DomException("HierarchyRequestError", "A document cannot be inserted.");
        }

        if ((node is Text && this is Document) || (node is DocumentType && this is not Document))
        {
            throw new DomException("HierarchyRequestError", $"A {node.NodeName} node cannot be a child of a {NodeName} node.");
        }
    }

    // The document-specific checks of "ensure pre-insertion validity" and "replace".
    // child: the reference child (insert) or the replaced child (replace); replaced is ignored when counting.
    private void EnsureDocumentChildValidity(Node node, Node? child, Node? replaced)
    {
        switch (node)
        {
            case DocumentFragment fragment:
            {
                var elements = 0;
                for (var c = fragment._firstChild; c is not null; c = c._nextSibling)
                {
                    if (c is Element)
                    {
                        elements++;
                    }
                    else if (c is Text)
                    {
                        throw new DomException("HierarchyRequestError", "A document cannot have text children.");
                    }
                }

                if (elements > 1)
                {
                    throw new DomException("HierarchyRequestError", "A document can have only one element child.");
                }

                if (elements == 1)
                {
                    EnsureElementFits(child, replaced);
                }

                break;
            }

            case Element:
                EnsureElementFits(child, replaced);
                break;

            case DocumentType:
            {
                if (HasChildOfKind<DocumentType>(except: replaced))
                {
                    throw new DomException("HierarchyRequestError", "A document can have only one doctype.");
                }

                var elementBefore = child is null
                    ? HasChildOfKind<Element>(except: replaced)
                    : PrecedingSiblingIs<Element>(child);
                if (elementBefore)
                {
                    throw new DomException("HierarchyRequestError", "A doctype must come before the document element.");
                }

                break;
            }
        }
    }

    private void EnsureElementFits(Node? child, Node? replaced)
    {
        if (HasChildOfKind<Element>(except: replaced)
            || (replaced is null && child is DocumentType)
            || (child is not null && FollowingSiblingIs<DocumentType>(child)))
        {
            throw new DomException("HierarchyRequestError", "A document can have only one element child, after the doctype.");
        }
    }

    private bool HasChildOfKind<T>(Node? except) where T : Node
    {
        for (var c = _firstChild; c is not null; c = c._nextSibling)
        {
            if (c is T && c != except)
            {
                return true;
            }
        }

        return false;
    }

    private static bool PrecedingSiblingIs<T>(Node child) where T : Node
    {
        for (var c = child._previousSibling; c is not null; c = c._previousSibling)
        {
            if (c is T)
            {
                return true;
            }
        }

        return false;
    }

    private static bool FollowingSiblingIs<T>(Node child) where T : Node
    {
        for (var c = child._nextSibling; c is not null; c = c._nextSibling)
        {
            if (c is T)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>The children of a node, enumerable without allocation.</summary>
public readonly struct ChildNodeEnumerable
{
    private readonly Node _parent;

    internal ChildNodeEnumerable(Node parent) => _parent = parent;

    public int Count => _parent.ChildCount;

    public ChildNodeEnumerator GetEnumerator() => new(_parent.FirstChild);
}

/// <summary>Struct enumerator over the children of a node.</summary>
public struct ChildNodeEnumerator
{
    private Node? _next;
    private Node? _current;

    internal ChildNodeEnumerator(Node? first)
    {
        _next = first;
        _current = null;
    }

    public readonly Node Current => _current!;

    public bool MoveNext()
    {
        if (_next is null)
        {
            return false;
        }

        _current = _next;
        _next = _next.NextSibling;
        return true;
    }
}
