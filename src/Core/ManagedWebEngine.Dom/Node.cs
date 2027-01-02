using System.Text;

namespace ManagedWebEngine.Dom;

/// <summary>
/// A node of the own DOM. Tree links are plain fields behind non-virtual properties (fine seam, design section 3).
/// A document and its nodes are single-threaded (design section 2.7).
/// </summary>
public abstract partial class Node : EventTarget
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
    private List<MutationObserverRegistration>? _registeredObservers;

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

    /// <summary>
    /// The style engine's cache of the element children's positions (for :nth-child and its kin, #1619): written only by
    /// the style engine, dropped on every insertion and removal of a child.
    /// </summary>
    public object? ChildIndexCache { get; set; }

    /// <summary>The children, as a struct enumerable without allocation.</summary>
    public ChildNodeEnumerable ChildNodes => new(this);

    /// <summary>True if the node's shadow-including root is a Document (DOM standard "connected").</summary>
    public bool IsConnected => GetShadowIncludingRoot() is Document;

    /// <summary>The slot this slottable (an element or text child of a shadow host) is assigned to, null if none.</summary>
    public SlotElement? AssignedSlot { get; internal set; }

    /// <summary>The slot whose <c>assign()</c> named this node last (manual slot assignment).</summary>
    internal SlotElement? ManualSlot { get; set; }

    /// <summary>The shadow root this node is in (its root), null in a document tree or a detached tree.</summary>
    public ShadowRoot? ContainingShadowRoot => GetRoot() as ShadowRoot;

    /// <summary>The children of this node in the flat tree (CSS Scoping 2.2): see <see cref="FlatTreeChildEnumerable"/>.</summary>
    public FlatTreeChildEnumerable FlatTreeChildren => new(this);

    /// <summary>
    /// The parent in the flat tree: a slotted node's slot, a shadow tree's top node's host, else the parent node. Null at the
    /// top, and for a host's child that is in no slot (it is not in the flat tree).
    /// </summary>
    public Node? FlatTreeParent
    {
        get
        {
            if (AssignedSlot is { } slot)
            {
                return slot;
            }

            if (_parent is Element { ShadowRoot: not null })
            {
                return null;
            }

            return _parent is ShadowRoot root ? root.Host : _parent;
        }
    }

    /// <summary>The DOM standard's <c>getRootNode()</c>: the root, or with <paramref name="composed"/> the shadow-including root.</summary>
    public Node GetRootNode(bool composed = false) => composed ? GetShadowIncludingRoot() : GetRoot();

    /// <summary>
    /// The DOM standard's "shadow-including inclusive ancestor": true if <paramref name="other"/> is this node or reachable
    /// from it through parents and the hosts of shadow roots.
    /// </summary>
    public bool IsShadowIncludingInclusiveAncestorOf(Node other)
    {
        for (Node? current = other; current is not null; current = current._parent ?? (current as ShadowRoot)?.Host)
        {
            if (current == this)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True if the node is in a Document's own tree (not in a shadow tree): ids of these are in the id map.</summary>
    internal bool InDocumentTree => GetRoot() is Document;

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

    /// <summary>
    /// Sets SubtreeStyleDirty on this node and ChildStyleDirty on its ancestors. On the document, its root element or the body
    /// (whose subtree is the whole page) the document notes <paramref name="cause"/> as a cause of a full style recalculation
    /// (<see cref="Document.TakeFullStyleCauses"/>, #1613).
    /// </summary>
    public void MarkSubtreeStyleDirty(FullStyleCause cause = FullStyleCause.Other)
    {
        _flags |= NodeFlags.SubtreeStyleDirty;
        if (this is Document || _parent is Document || (_parent?._parent is Document && this is Element { IsHtml: true, LocalName: "body" }))
        {
            _document.FullStyleCauses |= cause;
        }

        MarkAncestorsChildStyleDirty();
    }

    /// <summary>Sets RuleStyleDirty on this node and ChildStyleDirty on its ancestors (the style engine, after a sheet change).</summary>
    public void MarkRuleStyleDirty()
    {
        _flags |= NodeFlags.RuleStyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    /// <summary>
    /// Clears StyleDirty, ChildStyleDirty, SubtreeStyleDirty, StateStyleDirty, AttributeStyleDirty, ChildListStyleDirty and
    /// RuleStyleDirty; called by the style engine after recomputing.
    /// </summary>
    public void ClearStyleFlags() =>
        _flags &= ~(NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty | NodeFlags.StateStyleDirty
            | NodeFlags.AttributeStyleDirty | NodeFlags.ChildListStyleDirty | NodeFlags.RuleStyleDirty);

    /// <summary>
    /// The layout's data of this node (#1478): the boxes it generated in the last layout, which the next layout keeps while the
    /// node and its flat-tree descendants carry no <see cref="NodeFlags.SelfLayoutDirty"/>. Only the layout reads and writes it.
    /// </summary>
    public object? LayoutData { get; set; }

    /// <summary>
    /// Sets SelfLayoutDirty on this node, ChildLayoutDirty on its flat-tree ancestors (as the style flags) and, unless
    /// <paramref name="layout"/> is false, LayoutDirty on its document: the next layout builds this node's boxes again and
    /// keeps those of unchanged subtrees. Without <paramref name="layout"/> the boxes are built again only when something else
    /// asks for a layout (a paint-only change, which the compositor shows without one).
    /// </summary>
    public void MarkSelfLayoutDirty(bool layout = true)
    {
        _flags |= NodeFlags.SelfLayoutDirty;
        for (var ancestor = StyleParent(this); ancestor is not null; ancestor = StyleParent(ancestor))
        {
            if ((ancestor._flags & NodeFlags.ChildLayoutDirty) != 0)
            {
                break;
            }

            ancestor._flags |= NodeFlags.ChildLayoutDirty;
        }

        if (layout)
        {
            NodeDocument.MarkLayoutDirty();
        }
    }

    /// <summary>Clears SelfLayoutDirty and ChildLayoutDirty; called by the layout when it built the node's boxes.</summary>
    public void ClearLayoutFlags() => _flags &= ~(NodeFlags.SelfLayoutDirty | NodeFlags.ChildLayoutDirty);

    /// <summary>Sets StateStyleDirty on this node and ChildStyleDirty on its ancestors.</summary>
    internal void MarkStateStyleDirty()
    {
        _flags |= NodeFlags.StateStyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    /// <summary>Sets AttributeStyleDirty on this node and ChildStyleDirty on its ancestors.</summary>
    internal void MarkAttributeStyleDirty()
    {
        _flags |= NodeFlags.AttributeStyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    // A child was inserted or removed (#1615): ChildListStyleDirty and ChildStyleDirty on this node (its :has() results are
    // checked again), ChildStyleDirty on its ancestors. A shadow host's children are assigned to slots again, which can move
    // them anywhere in its shadow tree: the host keeps restyling its subtree.
    private void MarkChildListStyleDirty()
    {
        if (this is Element { ShadowRoot: not null })
        {
            MarkSubtreeStyleDirty(FullStyleCause.Insertion);
            return;
        }

        _flags |= NodeFlags.ChildListStyleDirty | NodeFlags.ChildStyleDirty;
        MarkAncestorsChildStyleDirty();
    }

    internal void SetFlag(NodeFlags flag) => _flags |= flag;

    /// <summary>The registered observers of this node (DOM standard), null without any.</summary>
    internal List<MutationObserverRegistration>? RegisteredObservers => _registeredObservers;

    internal void AddRegisteredObserver(MutationObserverRegistration registration)
    {
        if (_registeredObservers is null)
        {
            _registeredObservers = [];
            _document.ObservedNodes++;
        }

        _registeredObservers.Add(registration);
    }

    internal void RemoveRegisteredObservers(Predicate<MutationObserverRegistration> match)
    {
        if (_registeredObservers is not null && _registeredObservers.RemoveAll(match) > 0 && _registeredObservers.Count == 0)
        {
            _registeredObservers = null;
            _document.ObservedNodes--;
        }
    }

    internal bool HasRegistrationOf(MutationObserver observer) =>
        _registeredObservers is not null && _registeredObservers.Exists(registration => registration.Observer == observer);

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

        var previous = child._previousSibling;
        if (previous == node)
        {
            previous = node._previousSibling;
        }

        _document.Adopt(node);
        if (!_document.HasMutationObservers)
        {
            if (child._parent is not null)
            {
                RemoveCore(child);
            }

            InsertCore(node, reference);
            return child;
        }

        // One record for the whole replacement (DOM standard, "replace").
        IReadOnlyList<Node> removed = [];
        if (child._parent is not null)
        {
            removed = [child];
            RemoveCore(child, suppressObservers: true);
        }

        IReadOnlyList<Node> added = node is DocumentFragment ? ChildList(node) : [node];
        InsertCore(node, reference, suppressObservers: true);
        MutationRecords.QueueChildList(this, added, removed, previous, reference);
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

    /// <summary>The DOM standard's "clone a node" into <paramref name="document"/> (cloneNode, and importNode, #1624).</summary>
    internal Node CloneCore(Document document, bool deep)
    {
        Node copy;
        switch (this)
        {
            case Element element:
            {
                var clone = document.CreateElementCore(element.NamespaceUri, element.Prefix, element.LocalName);
                clone.IsValue = element.IsValue;
                // HTML "cloning steps" of a script element: the clone keeps the "already started" flag.
                clone.ScriptStarted = element.ScriptStarted;
                foreach (var attribute in element.Attributes)
                {
                    clone.AppendAttribute(attribute);
                }

                // HTML "cloning steps" of HTMLOrSVGElement: the clone keeps the cryptographic nonce, even a hidden one.
                clone.Nonce = element.Nonce;

                // A clonable shadow root is cloned with the host, its children always (DOM standard "clone a node").
                if (element.ShadowRoot is { Clonable: true } shadow)
                {
                    var shadowClone = clone.AttachShadow(shadow.Mode, shadow.DelegatesFocus, shadow.SlotAssignment, clonable: true, shadow.Serializable);
                    shadowClone.IsDeclarative = shadow.IsDeclarative;
                    for (var child = shadow.FirstChild; child is not null; child = child._nextSibling)
                    {
                        shadowClone.InsertCore(child.CloneCore(document, deep: true), null);
                    }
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
            case ShadowRoot:
                throw new DomException("NotSupportedError", "A shadow root cannot be cloned.");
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

    /// <summary>
    /// The DOM standard's <c>normalize()</c>: removes empty text nodes and merges runs of adjacent text nodes into the first,
    /// moving the live ranges' boundary points along.
    /// </summary>
    public void Normalize()
    {
        _document.VerifyAccess();
        var texts = new List<Text>();
        for (var node = _firstChild; node is not null; node = Range.Following(node, this))
        {
            if (node.NodeType == NodeType.Text)
            {
                texts.Add((Text)node);
            }
        }

        foreach (var text in texts)
        {
            if (text._parent is null)
            {
                continue;
            }

            var length = text.Length;
            if (length == 0)
            {
                text._parent.RemoveChild(text);
                continue;
            }

            var following = new List<Text>();
            var data = new StringBuilder();
            for (var next = text._nextSibling; next is { NodeType: NodeType.Text }; next = next._nextSibling)
            {
                following.Add((Text)next);
                data.Append(((Text)next).Data);
            }

            if (following.Count == 0)
            {
                continue;
            }

            text.ReplaceData(length, 0, data.ToString());
            var parent = text._parent;
            foreach (var current in following)
            {
                if (_document.HasLiveRanges)
                {
                    _document.ForEachLiveRange((Node: text, Length: length, Current: current, Parent: parent, Index: Range.IndexOf(current)),
                        static (range, state) => range.TextMerged(state.Node, state.Length, state.Current, state.Parent, state.Index));
                }

                length += current.Length;
            }

            foreach (var current in following)
            {
                parent.RemoveChild(current);
            }
        }
    }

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

    internal Node GetShadowIncludingRoot()
    {
        var root = GetRoot();
        while (root is ShadowRoot shadow)
        {
            root = shadow.Host.GetRoot();
        }

        return root;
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
        if (_registeredObservers is not null)
        {
            _document.ObservedNodes--;
            document.ObservedNodes++;
        }

        _document = document;
        if (this is TemplateElement template)
        {
            document.TemplateContentsOwner.AdoptTemplateContent(template.Content);
        }

        if (this is Element { IsHtml: true } withForm && withForm.HasAttribute("form"))
        {
            document.HasFormAttributes = true;
        }

        if (this is Element { ShadowRoot: { } shadow })
        {
            document.HasShadowRoots = true;
            shadow.SetNodeDocumentRecursive(document);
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
        ReplaceAll(text.Length > 0 ? _document.CreateTextNode(text) : null);
    }

    /// <summary>
    /// The DOM standard's "replace all": <paramref name="node"/> (a fragment's children, if it is one) becomes the only
    /// content of this node, or nothing does for null. No validity checks (the caller's); one mutation record for the whole
    /// replacement, none if nothing is removed or added.
    /// </summary>
    public void ReplaceAll(Node? node)
    {
        _document.VerifyAccess();
        if (node is not null)
        {
            _document.Adopt(node);
        }

        if (!_document.HasMutationObservers)
        {
            while (_firstChild is not null)
            {
                RemoveCore(_firstChild);
            }

            if (node is not null)
            {
                InsertCore(node, null);
            }

            return;
        }

        var removed = ChildList(this);
        while (_firstChild is not null)
        {
            RemoveCore(_firstChild, suppressObservers: true);
        }

        IReadOnlyList<Node> added = [];
        if (node is not null)
        {
            added = node is DocumentFragment ? ChildList(node) : [node];
            InsertCore(node, null, suppressObservers: true);
        }

        if (removed.Count > 0 || added.Count > 0)
        {
            MutationRecords.QueueChildList(this, added, removed, null, null);
        }
    }

    /// <summary>
    /// ParentNode.replaceChildren's pre-insertion check: the checks of "ensure pre-insertion validity" of
    /// <paramref name="node"/> before null in this node (HierarchyRequestError).
    /// </summary>
    public void EnsureCanReplaceAllWith(Node node)
    {
        _document.VerifyAccess();
        EnsurePreInsertionValidity(node, null);
    }

    private static List<Node> ChildList(Node parent)
    {
        var children = new List<Node>(parent._childCount);
        for (var child = parent._firstChild; child is not null; child = child._nextSibling)
        {
            children.Add(child);
        }

        return children;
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

    // Along the style traversal's tree (the flat tree): a slotted node's slot, a shadow root's host, otherwise the parent.
    private void MarkAncestorsChildStyleDirty()
    {
        for (var ancestor = StyleParent(this); ancestor is not null; ancestor = StyleParent(ancestor))
        {
            if ((ancestor._flags & NodeFlags.ChildStyleDirty) != 0)
            {
                return;
            }

            ancestor._flags |= NodeFlags.ChildStyleDirty;
        }
    }

    private static Node? StyleParent(Node node) => node.AssignedSlot ?? node._parent ?? (node as ShadowRoot)?.Host;

    // Slots and shadow style sheets after a child of this node was inserted or removed: a host's children are assigned
    // again; a slot inserted into or removed from a shadow tree assigns the tree again; a style or link element of a shadow
    // tree (or text in one) changes its style sheets.
    private void ShadowTreeChildrenChanged(Node child, ShadowRoot? oldRoot)
    {
        if (this is Element { ShadowRoot: { } own })
        {
            if (child._parent != this)
            {
                SlotAssignment.Unassign(child);
            }

            SlotAssignment.AssignSlottablesForTree(own);
        }

        var root = oldRoot ?? GetRoot() as ShadowRoot;
        if (root is null)
        {
            return;
        }

        if (SlotAssignment.ContainsSlot(child))
        {
            SlotAssignment.AssignSlottablesForTree(root);
        }

        if (this is Element { IsHtml: true, LocalName: HtmlNames.Style } || ContainsStyleSheetElement(child))
        {
            root.MarkStyleSheetsDirty();
        }
    }

    private static void ForgetStyleSheets(Node node)
    {
        if (node is Element { IsHtml: true, LocalName: HtmlNames.Style } style)
        {
            style.CssSheet = null;
        }

        for (var child = node._firstChild; child is not null; child = child._nextSibling)
        {
            ForgetStyleSheets(child);
        }
    }

    private static bool ContainsStyleSheetElement(Node node)
    {
        if (node is Element { IsStyleSheetElement: true })
        {
            return true;
        }

        for (var child = node._firstChild; child is not null; child = child._nextSibling)
        {
            if (ContainsStyleSheetElement(child))
            {
                return true;
            }
        }

        return false;
    }

    // "insert": node is already adopted and has no parent; a fragment moves its children. With observers, a fragment's
    // children make one record on the fragment and one on this node (unless the caller queues its own: suppressObservers).
    private void InsertCore(Node node, Node? reference, bool suppressObservers = false)
    {
        if (node is DocumentFragment fragment)
        {
            if (!_document.HasMutationObservers)
            {
                while (fragment._firstChild is { } moved)
                {
                    fragment.RemoveCore(moved);
                    InsertSingle(moved, reference);
                }

                return;
            }

            var nodes = ChildList(fragment);
            if (nodes.Count == 0)
            {
                return;
            }

            var previous = reference is null ? _lastChild : reference._previousSibling;
            while (fragment._firstChild is { } moved)
            {
                fragment.RemoveCore(moved, suppressObservers: true);
            }

            MutationRecords.QueueChildList(fragment, [], nodes, null, null);
            foreach (var moved in nodes)
            {
                InsertSingle(moved, reference, suppressObservers: true);
            }

            if (!suppressObservers)
            {
                MutationRecords.QueueChildList(this, nodes, [], previous, reference);
            }

            return;
        }

        InsertSingle(node, reference, suppressObservers);
    }

    private void InsertSingle(Node node, Node? reference, bool suppressObservers = false)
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
        ChildIndexCache = null;
        if (_document.HasLiveRanges)
        {
            // The live range steps of "insert" (DOM standard): offsets after the new child's index move up by one.
            _document.ForEachLiveRange((Parent: this, Node: node), static (range, state) => range.NodeInserted(state.Parent, state.Node));
        }

        if (InDocumentTree)
        {
            _document.RegisterIds(node);
        }

        if (_document.HasShadowRoots)
        {
            ShadowTreeChildrenChanged(node, null);
        }

        if (this is Element { IsHtml: true, LocalName: HtmlNames.Style } style)
        {
            // Its text changed: a new sheet from the text, without the CSSOM changes of the old one (#1452).
            style.CssSheet = null;
        }

        if (InDocumentTree && (this is Element { IsHtml: true, LocalName: HtmlNames.Style } || ContainsStyleSheetElement(node)))
        {
            _document.MarkDocumentStyleSheetsDirty();
        }

        // Only the inserted node is restyled, with its subtree; the style engine adds this node and its other children where
        // structural selectors, :empty or :has() need them (#1615). An inserted root element or body is a full recalculation.
        // A style or link element changes no other element: the style engine marks what its sheet's rules can match (#1616).
        MarkChildListStyleDirty();
        if (node is Element)
        {
            node.MarkSubtreeStyleDirty(FullStyleCause.Insertion);
        }

        // The parent's boxes are built again; the inserted node's too, as its place, inherited style and counters are new.
        node.MarkSelfLayoutDirty();
        MarkSelfLayoutDirty();
        _document.MutationListener?.ChildrenChanged(this, node, null, previous, reference);
        if (!suppressObservers && _document.HasMutationObservers)
        {
            MutationRecords.QueueChildList(this, [node], [], previous, reference);
        }

        if (node is Element)
        {
            // HTML "nonce hiding" when the element becomes connected, before its scripts and style sheets are prepared.
            if (_document.HidesNonces && IsConnected)
            {
                Document.HideNonces(node);
            }

            _document.DetailsGroupChanged?.Invoke(node);
            if (_document.MetaRefreshChanged is { } metaChanged && InDocumentTree)
            {
                metaChanged(node);
            }

            // Connected (shadow-including): an iframe in a shadow tree whose host is in the document gets its context too (#1401).
            if (_document.FrameInserted is { } frameInserted && IsConnected)
            {
                frameInserted(node);
            }

            if (_document.ScriptInserted is { } scriptInserted && InDocumentTree)
            {
                scriptInserted(node);
            }
        }

        // A connected script element that has not started yet starts once it gets its text (HTML "children changed steps").
        if (this is Element { IsHtml: true, LocalName: "script" } && _document.ScriptInserted is { } scriptChildrenChanged && InDocumentTree)
        {
            scriptChildrenChanged(this);
        }

        if (node is Element { IsHtml: true, LocalName: "link" } insertedLink)
        {
            _document.LinkChanged?.Invoke(insertedLink);
        }

        if (_document.CustomElementReactions is { } reactions)
        {
            if (IsConnected)
            {
                reactions.Connected(node);
            }

            reactions.FormAssociationMayHaveChanged(node);
        }
    }

    private void RemoveCore(Node child, bool suppressObservers = false)
    {
        if (_document.HasLiveRanges)
        {
            // The live range steps of "remove" (DOM standard), before the child leaves.
            _document.ForEachLiveRange((Parent: this, Child: child), static (range, state) => range.NodeRemoving(state.Parent, state.Child));
        }

        var wasConnected = InDocumentTree;
        var frameWasConnected = _document.FrameRemoved is not null && IsConnected;
        var oldShadowRoot = _document.HasShadowRoots ? GetRoot() as ShadowRoot : null;
        var previous = child._previousSibling;
        var next = child._nextSibling;
        ChildIndexCache = null;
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

        if (_document.HasShadowRoots)
        {
            ShadowTreeChildrenChanged(child, oldShadowRoot);
        }

        if (this is Element { IsHtml: true, LocalName: HtmlNames.Style } style)
        {
            style.CssSheet = null;
        }

        if (wasConnected && InDocumentTree && (this is Element { IsHtml: true, LocalName: HtmlNames.Style } || ContainsStyleSheetElement(child)))
        {
            // A removed style element loses its sheet with the CSSOM changes; inserted again, it gets a new one from its text.
            ForgetStyleSheets(child);
            _document.MarkDocumentStyleSheetsDirty();
        }

        MarkChildListStyleDirty();
        MarkSelfLayoutDirty();
        _document.MutationListener?.ChildrenChanged(this, null, child, previous, next);
        if (child is Element { IsHtml: true, LocalName: "link" } removedLink)
        {
            _document.LinkChanged?.Invoke(removedLink);
        }

        if (frameWasConnected && child is Element && _document.FrameRemoved is { } frameRemoved)
        {
            frameRemoved(child);
        }

        if (_document.HasMutationObservers)
        {
            MutationRecords.AddTransientRegistrations(this, child);
            if (!suppressObservers)
            {
                MutationRecords.QueueChildList(this, [], [child], previous, next);
            }
        }

        if (_document.CustomElementReactions is { } reactions)
        {
            if (wasConnected)
            {
                reactions.Disconnected(child);
            }

            reactions.FormAssociationMayHaveChanged(child);
        }
    }

    private void EnsureParentCanHaveChildren()
    {
        if (this is not (Document or DocumentFragment or Element))
        {
            throw new DomException("HierarchyRequestError", $"A {NodeName} node cannot have children.");
        }
    }

    internal void EnsurePreInsertionValidity(Node node, Node? child)
    {
        EnsureParentCanHaveChildren();
        if (node.IsShadowIncludingInclusiveAncestorOf(this))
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
        if (node.IsShadowIncludingInclusiveAncestorOf(this))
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

/// <summary>
/// The children of a node in the flat tree, enumerable without allocation: a shadow host's shadow root's children, a slot's
/// assigned nodes (its own children as fallback when none are assigned), otherwise the node's children.
/// </summary>
public readonly struct FlatTreeChildEnumerable
{
    private readonly Node _node;

    internal FlatTreeChildEnumerable(Node node) => _node = node;

    public FlatTreeChildEnumerator GetEnumerator()
    {
        switch (_node)
        {
            case Element { ShadowRoot: { } root }:
                return new FlatTreeChildEnumerator(root.FirstChild, null);
            case SlotElement { AssignedNodes.Count: > 0 } slot:
                return new FlatTreeChildEnumerator(null, slot.AssignedNodes);
            default:
                return new FlatTreeChildEnumerator(_node.FirstChild, null);
        }
    }
}

/// <summary>Struct enumerator over the flat tree children of a node (a sibling chain or a slot's assigned nodes).</summary>
public struct FlatTreeChildEnumerator
{
    private readonly IReadOnlyList<Node>? _list;
    private Node? _next;
    private Node? _current;
    private int _index;

    internal FlatTreeChildEnumerator(Node? first, IReadOnlyList<Node>? list)
    {
        _next = first;
        _list = list;
        _current = null;
        _index = -1;
    }

    public readonly Node Current => _current!;

    public bool MoveNext()
    {
        if (_list is not null)
        {
            if (++_index >= _list.Count)
            {
                return false;
            }

            _current = _list[_index];
            return true;
        }

        if (_next is null)
        {
            return false;
        }

        _current = _next;
        _next = _next.NextSibling;
        return true;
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
