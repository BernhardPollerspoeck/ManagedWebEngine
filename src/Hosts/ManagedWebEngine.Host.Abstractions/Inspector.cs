namespace ManagedWebEngine.Host;

// The inspector messages (F12, DevTools): the DOM tree with node ids, its changes, the matched CSS rules and the computed
// style of a node, its box model, the highlight overlay and the inspect-element mode. Node ids are the DOM's own
// (Node.NodeId in ManagedWebEngine.Dom), unique in the engine process; 0 names the document.

// Host to engine

/// <summary>
/// Opens (true) or closes (false) the inspector of the page. While it is open the engine sends <see cref="DomChildrenChanged"/>,
/// <see cref="DomNodeChanged"/> and <see cref="DomDocumentReplaced"/> for the nodes it handed out. Closing also clears the
/// highlight and ends the inspect-element mode.
/// </summary>
public sealed record SetInspectorEnabled(PageId Page, bool Enabled) : HostMessage(Page);

/// <summary>
/// Asks for the children of a node (lazy: one level, children on expand); ParentNodeId 0 is the document. The engine answers
/// with <see cref="DomChildren"/> and the same RequestId. White-space-only text nodes are left out.
/// </summary>
public sealed record GetDomChildren(PageId Page, long RequestId, long ParentNodeId) : HostMessage(Page);

/// <summary>Asks for the matched rules and the computed style of an element; the answer is <see cref="NodeStyles"/>.</summary>
public sealed record GetNodeStyles(PageId Page, long RequestId, long NodeId) : HostMessage(Page);

/// <summary>Asks for the box model of an element; the answer is <see cref="NodeBoxModel"/>.</summary>
public sealed record GetBoxModel(PageId Page, long RequestId, long NodeId) : HostMessage(Page);

/// <summary>
/// The engine paints an overlay over the node's boxes: content, padding, border and margin in the DevTools colours. Replaces
/// the previous highlight.
/// </summary>
public sealed record HighlightNode(PageId Page, long NodeId) : HostMessage(Page);

/// <summary>Removes the highlight overlay.</summary>
public sealed record ClearHighlight(PageId Page) : HostMessage(Page);

/// <summary>
/// Inspect-element mode: while on, the element under the pointer is highlighted and the next click (which the page does not
/// get) selects it, answered with <see cref="NodeInspected"/>; the mode ends with that click.
/// </summary>
public sealed record SetInspectMode(PageId Page, bool Enabled) : HostMessage(Page);

/// <summary>
/// "Inspect" of the context menu (#1296): the engine highlights the node of the top-level document and answers with
/// <see cref="NodeInspected"/>, as a click in inspect mode; an unknown node is ignored.
/// </summary>
public sealed record InspectNode(PageId Page, long NodeId) : HostMessage(Page);

// Engine to host

/// <summary>
/// The answer to <see cref="GetDomChildren"/>: the children in tree order, and the attributes of the element children as a
/// flat list (each with the id of its element). Empty if the parent is unknown or the page has no document.
/// </summary>
public sealed record DomChildren(PageId Page, long RequestId, long ParentNodeId, DomNode[] Children, DomAttribute[] Attributes)
    : EngineMessage(Page)
{
    public bool Equals(DomChildren? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && ParentNodeId == other.ParentNodeId
        && Children.AsSpan().SequenceEqual(other.Children) && Attributes.AsSpan().SequenceEqual(other.Attributes);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, ParentNodeId, Children.Length, Attributes.Length);
}

/// <summary>
/// A node of the inspector's tree. Name: the element's tag name in lower case (HTML), "#text", "#comment" or the doctype's
/// name; Value: the text of a text or comment node, empty otherwise; ChildCount without white-space-only text.
/// </summary>
public readonly record struct DomNode(long NodeId, DomNodeKind Kind, string Name, string Value, int ChildCount);

/// <summary>An attribute of the element NodeId, in the element's attribute order.</summary>
public readonly record struct DomAttribute(long NodeId, string Name, string Value);

public enum DomNodeKind : byte { Element, Text, Comment, DocumentType, Other }

/// <summary>The children of a handed-out node changed; the host asks again with <see cref="GetDomChildren"/> if it shows them.</summary>
public sealed record DomChildrenChanged(PageId Page, long NodeId, int ChildCount) : EngineMessage(Page);

/// <summary>An attribute of a handed-out element or the text of a handed-out text node changed: the node as it is now.</summary>
public sealed record DomNodeChanged(PageId Page, DomNode Node, DomAttribute[] Attributes) : EngineMessage(Page)
{
    public bool Equals(DomNodeChanged? other) =>
        other is not null && base.Equals(other) && Node == other.Node && Attributes.AsSpan().SequenceEqual(other.Attributes);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Node, Attributes.Length);
}

/// <summary>A new document replaced the old one (navigation): every node id handed out before is gone.</summary>
public sealed record DomDocumentReplaced(PageId Page) : EngineMessage(Page);

/// <summary>
/// The answer to <see cref="GetNodeStyles"/>. Rules: the rules that match the element, highest precedence first (the style
/// attribute, then author, user and user-agent rules as the cascade orders them); Declarations: their declarations as a flat
/// list (RuleIndex is the rule's index in Rules), longhands as the parser expanded them; Computed: every computed property,
/// sorted by name. Found is false (and the lists empty) if the node is unknown or not an element.
/// </summary>
public sealed record NodeStyles(PageId Page, long RequestId, long NodeId, bool Found, MatchedCssRule[] Rules,
    CssDeclarationEntry[] Declarations, ComputedCssProperty[] Computed) : EngineMessage(Page)
{
    public bool Equals(NodeStyles? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && NodeId == other.NodeId && Found == other.Found
        && Rules.AsSpan().SequenceEqual(other.Rules) && Declarations.AsSpan().SequenceEqual(other.Declarations)
        && Computed.AsSpan().SequenceEqual(other.Computed);

    public override int GetHashCode() =>
        HashCode.Combine(base.GetHashCode(), RequestId, NodeId, Found, Rules.Length, Declarations.Length, Computed.Length);
}

/// <summary>
/// A matched rule. Selector: the rule's selector list as written ("element.style" for the style attribute); Source: the URL
/// of its style sheet ("user agent" for the built-in sheet, the document's URL for a style element or attribute); Line:
/// the 1-based line of the rule in its sheet, 0 if unknown.
/// </summary>
public readonly record struct MatchedCssRule(string Selector, string Source, int Line, CssRuleOrigin Origin);

public enum CssRuleOrigin : byte { UserAgent, User, Author, StyleAttribute }

/// <summary>A declaration of a matched rule; Overridden: a declaration of higher precedence sets the same property.</summary>
public readonly record struct CssDeclarationEntry(int RuleIndex, string Property, string Value, bool Important, bool Overridden);

/// <summary>A computed property: the CSS name and the computed value as text (lengths in px).</summary>
public readonly record struct ComputedCssProperty(string Name, string Value);

/// <summary>
/// The answer to <see cref="GetBoxModel"/>: the element's first box as four rectangles in document CSS px. Found is false if
/// the node is unknown or has no box (display: none, not laid out yet).
/// </summary>
public sealed record NodeBoxModel(PageId Page, long RequestId, long NodeId, bool Found, BoxRect Margin, BoxRect Border, BoxRect Padding,
    BoxRect Content) : EngineMessage(Page);

public readonly record struct BoxRect(float X, float Y, float Width, float Height);

/// <summary>
/// The inspect-element click selected this element; the inspect mode is over. Path: the nodes from a child of the document
/// down to the element itself, so the host can expand its tree to it.
/// </summary>
public sealed record NodeInspected(PageId Page, long NodeId, DomNode[] Path) : EngineMessage(Page)
{
    public bool Equals(NodeInspected? other) =>
        other is not null && base.Equals(other) && NodeId == other.NodeId && Path.AsSpan().SequenceEqual(other.Path);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), NodeId, Path.Length);
}
