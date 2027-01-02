namespace ManagedWebEngine.Dom;

/// <summary>The type of a node; values as in the DOM standard.</summary>
public enum NodeType : ushort
{
    Element = 1,
    Text = 3,
    CDataSection = 4,
    ProcessingInstruction = 7,
    Comment = 8,
    Document = 9,
    DocumentType = 10,
    DocumentFragment = 11,
}

/// <summary>The document's mode, set by the parser.</summary>
public enum DocumentMode : byte { NoQuirks, LimitedQuirks, Quirks }

/// <summary>The document's readiness (HTML "current document readiness"); document.readyState gives it in lower case.</summary>
public enum DocumentReadyState : byte { Loading, Interactive, Complete }

/// <summary>
/// Why the whole document's style is computed again (#1613), as the DOM and the style engine note it: the document's first
/// style, a change of its style sheets, of the viewport or media, nodes inserted or removed directly under the document, its
/// root element or the body, an attribute of the root element or the body that its subtree depends on, something else.
/// </summary>
[Flags]
public enum FullStyleCause : byte
{
    None = 0,
    Initial = 1,
    StyleSheets = 2,
    Viewport = 4,
    Insertion = 8,
    Attribute = 16,
    Other = 32,
}

/// <summary>Invalidation state of a node (design section 2.6).</summary>
[Flags]
public enum NodeFlags : ushort
{
    None = 0,

    /// <summary>This element's computed style must be recomputed.</summary>
    StyleDirty = 1 << 0,

    /// <summary>Some descendant has <see cref="StyleDirty"/> or <see cref="SubtreeStyleDirty"/>.</summary>
    ChildStyleDirty = 1 << 1,

    /// <summary>The whole subtree must be recomputed.</summary>
    SubtreeStyleDirty = 1 << 2,

    /// <summary>Set on the Document only: the document must be laid out again (the nodes whose boxes changed carry <see cref="SelfLayoutDirty"/>).</summary>
    LayoutDirty = 1 << 3,

    /// <summary>
    /// An <see cref="ElementState"/> flag of this element changed; the style engine decides what to recompute (the element,
    /// its subtree, its following siblings), as only it knows which selectors depend on the state.
    /// </summary>
    StateStyleDirty = 1 << 4,

    /// <summary>
    /// This node's boxes must be built again (#1478): its children, its attributes, its text, its form state or its computed
    /// style changed. The layout clears it when it builds the node's boxes.
    /// </summary>
    SelfLayoutDirty = 1 << 5,

    /// <summary>Some flat-tree descendant has <see cref="SelfLayoutDirty"/>: the boxes of this node are built again, its clean children's are kept.</summary>
    ChildLayoutDirty = 1 << 6,

    /// <summary>
    /// A class, the id or another attribute of this element changed (#1615), recorded in <see cref="Element.ChangedClasses"/>,
    /// <see cref="Element.ChangedIds"/> and <see cref="Element.ChangedAttributes"/>; the style engine decides what to recompute
    /// (the element, its subtree, its siblings), as only it knows which selectors use them.
    /// </summary>
    AttributeStyleDirty = 1 << 7,

    /// <summary>
    /// A child of this node was inserted or removed (#1615); the inserted node carries <see cref="SubtreeStyleDirty"/> itself.
    /// The style engine restyles the other children only for structural or sibling selectors, the node itself for selectors
    /// that depend on its children (:empty, the validity of a form, :checked of a select's options, :dir() under dir=auto, ...).
    /// </summary>
    ChildListStyleDirty = 1 << 8,

    /// <summary>
    /// The rules that can match this element changed (a style sheet appended or one rule inserted or deleted, #1616): its
    /// style is recomputed (its subtree too, if the style changed), but unlike <see cref="StyleDirty"/> its following
    /// siblings are not, as the element itself did not change.
    /// </summary>
    RuleStyleDirty = 1 << 9,
}

/// <summary>The dynamic state of an element that the dynamic pseudo-classes match (:hover, :active, :focus, ...); set by Core from input.</summary>
[Flags]
public enum ElementState : ushort
{
    None = 0,

    /// <summary>:hover: the pointer is over the element or one of its descendants.</summary>
    Hover = 1 << 0,

    /// <summary>:active: the element or one of its descendants is being pressed.</summary>
    Active = 1 << 1,

    /// <summary>:focus: the element has the focus.</summary>
    Focus = 1 << 2,

    /// <summary>:focus-visible: the element has the focus and it came from the keyboard.</summary>
    FocusVisible = 1 << 3,

    /// <summary>:focus-within: the element or one of its descendants has the focus.</summary>
    FocusWithin = 1 << 4,

    /// <summary>
    /// Never part of <see cref="Element.State"/>, only of <see cref="Element.ChangedState"/>: the checkedness, selectedness or
    /// value of the form control changed (#1234), which the form pseudo-classes (:checked, :placeholder-shown, :valid,
    /// :in-range, ...) read from <see cref="Element.FormState"/> and the attributes.
    /// </summary>
    FormState = 1 << 5,

    /// <summary>:target: the element is the document's target element (the fragment of its URL names it).</summary>
    Target = 1 << 6,

    /// <summary>:user-valid and :user-invalid: the user changed the control, or tried to submit its form.</summary>
    UserInteracted = 1 << 7,

    /// <summary>:modal: a dialog shown with showModal() (#1236).</summary>
    Modal = 1 << 8,

    /// <summary>:popover-open: a popover in the showing state (#1236).</summary>
    PopoverOpen = 1 << 9,

    /// <summary>:autofill and :-webkit-autofill: the host filled the field (a password manager, #1392) and the person has not edited it since.</summary>
    Autofill = 1 << 10,

    /// <summary>
    /// :fullscreen: the element is fullscreen (#1507): a fullscreen element of its document, in its top layer; the root only
    /// gets this flag and stays out of the top layer.
    /// </summary>
    Fullscreen = 1 << 11,
}

/// <summary>The namespaces of the DOM standard.</summary>
public static class Namespaces
{
    public const string Html = "http://www.w3.org/1999/xhtml";
    public const string Svg = "http://www.w3.org/2000/svg";
    public const string MathML = "http://www.w3.org/1998/Math/MathML";
    public const string XLink = "http://www.w3.org/1999/xlink";
    public const string Xml = "http://www.w3.org/XML/1998/namespace";
    public const string Xmlns = "http://www.w3.org/2000/xmlns/";
}

/// <summary>A DOM mutation error with the specification's error name, e.g. "HierarchyRequestError".</summary>
public sealed class DomException : Exception
{
    public DomException(string name, string message) : base(message) => Name = name;

    /// <summary>The DOM standard's error name.</summary>
    public string Name { get; }
}

/// <summary>
/// One listener per document (Core, later MutationObserver, inspector, accessibility tree).
/// Called synchronously after a mutation completed; it must not mutate the DOM.
/// </summary>
public interface IDomMutationListener
{
    void ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling);

    void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue);

    void CharacterDataChanged(CharacterData node, string oldValue);
}

/// <summary>An element's custom element state (HTML 4.13.4): what <c>:defined</c> and the upgrade look at.</summary>
public enum CustomElementState : byte
{
    /// <summary>A built-in element, or one without a valid custom element name or is value.</summary>
    Uncustomized,

    /// <summary>A valid custom element name or is value, not upgraded yet.</summary>
    Undefined,

    /// <summary>Its constructor threw (or returned another object); it stays this way.</summary>
    Failed,

    /// <summary>Its constructor runs for an upgrade (attachInternals is allowed); custom once it returned (#1307).</summary>
    Precustomized,

    /// <summary>Upgraded or constructed: its definition's constructor ran.</summary>
    Custom,
}

/// <summary>
/// The custom element reactions of a document's window (the script bindings): told synchronously after a mutation
/// completed, they enqueue connectedCallback, disconnectedCallback, adoptedCallback, attributeChangedCallback and upgrades,
/// and run them later. They must not mutate the DOM while being told.
/// </summary>
public interface ICustomElementReactions
{
    /// <summary><paramref name="node"/> was inserted into a connected parent.</summary>
    void Connected(Node node);

    /// <summary><paramref name="node"/> was removed from a connected parent.</summary>
    void Disconnected(Node node);

    /// <summary><paramref name="node"/> moved from <paramref name="oldDocument"/> into its node document.</summary>
    void Adopted(Node node, Document oldDocument);

    void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue, string? newValue);

    /// <summary>
    /// The form owner or the disabled state of form-associated custom elements may have changed (#1307): <paramref name="node"/>
    /// was inserted or removed (connected or not), or its id, form or disabled attribute changed. Told after
    /// <see cref="Connected"/>, <see cref="Disconnected"/> and <see cref="AttributeChanged"/>.
    /// </summary>
    void FormAssociationMayHaveChanged(Node node);

    /// <summary>The form's reset algorithm reached <paramref name="element"/>, a form-associated custom element (formResetCallback).</summary>
    void FormReset(Element element);
}
