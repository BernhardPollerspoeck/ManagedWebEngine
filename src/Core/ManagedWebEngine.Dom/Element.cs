using System.Text;

namespace ManagedWebEngine.Dom;

/// <summary>
/// An element. M1 has one element class plus <see cref="TemplateElement"/>; per-interface classes come with the Web APIs.
/// </summary>
public class Element : Node
{
    private readonly string _qualifiedName;
    private readonly string _upperQualifiedName;
    private ClassList _classList;
    private CustomElementState _customElementState;
    private string? _isValue;

    internal Element(Document document, string? namespaceUri, string? prefix, string localName)
        : base(document, NodeType.Element)
    {
        NamespaceUri = namespaceUri is null ? null : DomNames.Intern(namespaceUri);
        Prefix = prefix is null ? null : DomNames.Intern(prefix);
        LocalName = DomNames.Intern(localName);
        IsHtml = NamespaceUri == Namespaces.Html;
        _qualifiedName = prefix is null ? LocalName : DomNames.Intern(prefix + ":" + localName);
        _upperQualifiedName = IsHtml ? NameValidation.ToAsciiUpperCase(_qualifiedName) : _qualifiedName;
        Attributes = new AttributeList();
        _classList = ClassList.Empty;
        _customElementState = IsHtml && NameValidation.IsValidCustomElementName(LocalName)
            ? CustomElementState.Undefined
            : CustomElementState.Uncustomized;
    }

    public override string NodeName => TagName;

    /// <summary>
    /// The CSSOM sheet of a style element (made by <see cref="CssStyleSheet.OfStyleElement"/>) or of a style sheet link (set
    /// by Core once its sheet loaded, #1452); null otherwise.
    /// </summary>
    public CssStyleSheet? CssSheet { get; set; }

    public string? NamespaceUri { get; }

    public string? Prefix { get; }

    /// <summary>The local name, interned.</summary>
    public string LocalName { get; }

    /// <summary>The qualified name, upper-cased for HTML elements in an HTML document.</summary>
    public string TagName => IsHtml && NodeDocument.IsHtmlDocument ? _upperQualifiedName : _qualifiedName;

    /// <summary>
    /// True for an &lt;svg&gt; whose parent is not an SVG element: the root of an SVG fragment in HTML (inline SVG, #1267), which
    /// layout, the image cache and the accessibility tree treat as one image.
    /// </summary>
    public bool IsOuterSvg => NamespaceUri == Namespaces.Svg && LocalName == "svg" && ParentElement?.NamespaceUri != Namespaces.Svg;

    /// <summary>True if the element is in the HTML namespace (cached).</summary>
    public bool IsHtml { get; }

    /// <summary>An HTML style or link element: one that can bring a style sheet into its tree (#1616).</summary>
    internal bool IsStyleSheetElement => IsHtml && LocalName is HtmlNames.Style or HtmlNames.Link;

    public AttributeList Attributes { get; }

    /// <summary>The value of the id attribute, interned; null if there is none.</summary>
    public string? Id { get; private set; }

    /// <summary>The split class attribute, interned tokens.</summary>
    public ClassList ClassList => _classList;

    /// <summary>The split part attribute (CSS Shadow Parts 4.1): the names under which the element is a part of its shadow tree.</summary>
    public ClassList Part => ClassList.Parse(GetAttribute("part"));

    public Element? FirstElementChild
    {
        get
        {
            for (var child = FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element element)
                {
                    return element;
                }
            }

            return null;
        }
    }

    public Element? NextElementSibling
    {
        get
        {
            for (var sibling = NextSibling; sibling is not null; sibling = sibling.NextSibling)
            {
                if (sibling is Element element)
                {
                    return element;
                }
            }

            return null;
        }
    }

    public Element? PreviousElementSibling
    {
        get
        {
            for (var sibling = PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
            {
                if (sibling is Element element)
                {
                    return element;
                }
            }

            return null;
        }
    }

    /// <summary>The element's shadow root (open or closed), null if it is no shadow host.</summary>
    public ShadowRoot? ShadowRoot { get; private set; }

    /// <summary>
    /// The DOM standard's <c>attachShadow</c>: NotSupportedError unless the element is an HTML element that can host a
    /// shadow root (a valid custom element name or one of the listed elements) and has none yet. The host's children
    /// become slottables; the shadow root starts empty. A declarative shadow root of the same mode (one the parser
    /// attached) is emptied, loses its declarative flag and is returned instead.
    /// </summary>
    public ShadowRoot AttachShadow(ShadowRootMode mode, bool delegatesFocus = false, SlotAssignmentMode slotAssignment = SlotAssignmentMode.Named,
        bool clonable = false, bool serializable = false)
    {
        NodeDocument.VerifyAccess();
        if (!CanHostShadowRoot)
        {
            throw new DomException("NotSupportedError", $"<{LocalName}> cannot have a shadow root.");
        }

        if (ShadowRoot is { } current)
        {
            if (!current.IsDeclarative || current.Mode != mode)
            {
                throw new DomException("NotSupportedError", "The element has a shadow root already.");
            }

            while (current.FirstChild is { } child)
            {
                current.RemoveChild(child);
            }

            current.IsDeclarative = false;
            return current;
        }

        var root = new ShadowRoot(this, mode, delegatesFocus, slotAssignment, clonable, serializable);
        ShadowRoot = root;
        NodeDocument.HasShadowRoots = true;
        root.MarkStyleSheetsDirty();
        SlotAssignment.AssignSlottablesForTree(root);
        MarkSubtreeStyleDirty();
        MarkSelfLayoutDirty();
        return root;
    }

    /// <summary>
    /// The HTML parser's declarative shadow root (<c>&lt;template shadowrootmode&gt;</c>): attaches a shadow root with the
    /// declarative flag, or returns null when the element cannot host one or is a shadow host already, so the template
    /// stays an ordinary template.
    /// </summary>
    public ShadowRoot? AttachDeclarativeShadow(ShadowRootMode mode, bool delegatesFocus, bool clonable, bool serializable)
    {
        if (!CanHostShadowRoot || ShadowRoot is not null)
        {
            return null;
        }

        var root = AttachShadow(mode, delegatesFocus, SlotAssignmentMode.Named, clonable, serializable);
        root.IsDeclarative = true;
        // HTML "in head", a template start tag: a declarative shadow root is available to element internals.
        root.AvailableToElementInternals = true;
        return root;
    }

    /// <summary>True if <c>attachShadow</c> may attach a shadow root to this element (DOM standard, valid shadow host name).</summary>
    public bool CanHostShadowRoot => IsHtml && (ShadowHostNames.Contains(LocalName) || NameValidation.IsValidCustomElementName(LocalName));

    private static readonly HashSet<string> ShadowHostNames = new(StringComparer.Ordinal)
    {
        "article", "aside", "blockquote", "body", "div", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "main", "nav",
        "p", "section", "span",
    };

    /// <summary>True if <paramref name="name"/> is a valid custom element name (HTML 4.13.2).</summary>
    public static bool IsValidCustomElementName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return NameValidation.IsValidCustomElementName(name);
    }

    /// <summary>
    /// The custom element state: undefined for an HTML element with a valid custom element name until it is upgraded;
    /// a change marks the element's style dirty (<c>:defined</c>).
    /// </summary>
    public CustomElementState CustomElementState
    {
        get => _customElementState;
        set
        {
            if (_customElementState == value)
            {
                return;
            }

            _customElementState = value;
            MarkSubtreeStyleDirty();
            MarkSelfLayoutDirty();
        }
    }

    /// <summary>
    /// The "already started" flag of a script element (HTML "prepare the script element"): set by Core once the element was
    /// prepared (parsed scripts, inserted ones, and those of markup a script parsed), so it never runs a second time.
    /// </summary>
    public bool ScriptStarted { get; set; }

    /// <summary>
    /// The element's cryptographic nonce (HTML "[[CryptographicNonce]]" of HTMLOrSVGElement): the nonce content attribute sets
    /// it, the nonce IDL attribute reads and writes it, a clone keeps it, and the CSP checks read it. Nonce hiding empties the
    /// content attribute but keeps this value. Empty without a nonce.
    /// </summary>
    public string Nonce { get; set; } = string.Empty;

    /// <summary>The custom element definition of a custom element (the script bindings' own object); null otherwise.</summary>
    public object? CustomElementDefinition { get; set; }

    /// <summary>
    /// The is value of a customized built-in element (the <c>is</c> attribute of the parser, or createElement's option); setting
    /// one on an uncustomized HTML element makes it undefined until it is upgraded.
    /// </summary>
    public string? IsValue
    {
        get => _isValue;
        set
        {
            _isValue = value;
            if (value is not null && IsHtml && _customElementState == CustomElementState.Uncustomized)
            {
                CustomElementState = CustomElementState.Undefined;
            }
        }
    }

    /// <summary>The dynamic state (hover, active, focus) the dynamic pseudo-classes match; changed with <see cref="SetState"/>.</summary>
    public ElementState State { get; private set; }

    /// <summary>
    /// Turns the given state flags on or off. A change sets <see cref="NodeFlags.StateStyleDirty"/> on the element and
    /// ChildStyleDirty on its ancestors (design 2.6); no change, no flag.
    /// </summary>
    public void SetState(ElementState state, bool on)
    {
        NodeDocument.VerifyAccess();
        var next = on ? State | state : State & ~state;
        if (next == State)
        {
            return;
        }

        ChangedState ^= State ^ next;
        State = next;
        MarkStateStyleDirty();
    }

    /// <summary>The state flags that differ from the last time the style engine looked (a flag turned on and off again cancels out).</summary>
    public ElementState ChangedState { get; private set; }

    /// <summary>
    /// Notes that the form control's checkedness, selectedness or value changed (#1234): <see cref="ElementState.FormState"/>
    /// goes into <see cref="ChangedState"/> (never into <see cref="State"/>) and the element is marked like a state change, so the
    /// style engine restyles only as far as the sheets' form pseudo-classes reach.
    /// </summary>
    public void NoteFormStateChanged()
    {
        NodeDocument.VerifyAccess();
        ChangedState |= ElementState.FormState;
        MarkStateStyleDirty();
    }

    /// <summary>
    /// The custom validity error message of a form control (HTML 4.10.20.3, setCustomValidity); empty for none. A message makes
    /// the control invalid (:invalid, submission, the message bubble); a change notes a form state change.
    /// </summary>
    public string CustomValidityMessage
    {
        get => _customValidityMessage;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_customValidityMessage != value)
            {
                _customValidityMessage = value;
                NoteFormStateChanged();
            }
        }
    }

    private string _customValidityMessage = string.Empty;

    /// <summary>Called by the style engine after it handled the state changes.</summary>
    public void ClearChangedState() => ChangedState = ElementState.None;

    // More recorded class, id and attribute changes than this restyle the element, its subtree and its parent's subtree.
    private const int MaxRecordedChanges = 32;

    /// <summary>
    /// The class names that were added or removed since the style engine last looked (#1615; a name added and removed again
    /// stays in); null for none. Set with <see cref="NodeFlags.AttributeStyleDirty"/>.
    /// </summary>
    public IReadOnlyList<string>? ChangedClasses => _changedClasses;

    /// <summary>The old and the new id since the style engine last looked (#1615); null for none.</summary>
    public IReadOnlyList<string>? ChangedIds => _changedIds;

    /// <summary>
    /// The local names of the attributes whose value changed since the style engine last looked (#1615), class and id
    /// included (attribute selectors see their whole value); null for none.
    /// </summary>
    public IReadOnlyList<string>? ChangedAttributes => _changedAttributes;

    private List<string>? _changedClasses;
    private List<string>? _changedIds;
    private List<string>? _changedAttributes;

    /// <summary>Called by the style engine after it handled the class, id and attribute changes.</summary>
    public void ClearChangedAttributes()
    {
        _changedClasses = null;
        _changedIds = null;
        _changedAttributes = null;
    }

    private int ChangeCount => (_changedClasses?.Count ?? 0) + (_changedIds?.Count ?? 0) + (_changedAttributes?.Count ?? 0);

    // The classes in one of the lists but not in the other.
    private void RecordChangedClasses(ClassList old, ClassList current)
    {
        for (var i = 0; i < old.Count; i++)
        {
            if (!current.Contains(old[i]))
            {
                Record(_changedClasses ??= [], old[i]);
            }
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (!old.Contains(current[i]))
            {
                Record(_changedClasses ??= [], current[i]);
            }
        }
    }

    private void RecordChangedId(string? id)
    {
        if (id is not null)
        {
            Record(_changedIds ??= [], id);
        }
    }

    private void RecordChangedAttribute(string name) => Record(_changedAttributes ??= [], name);

    private static void Record(List<string> list, string name)
    {
        if (!list.Contains(name))
        {
            list.Add(name);
        }
    }

    /// <summary>
    /// The 1-based line of the element's start tag in the document's source, set by the HTML parser for the inspector (the
    /// line of a style element's rules); 0 if unknown (created by script, from a fragment).
    /// </summary>
    public int SourceLine { get; set; }

    /// <summary>
    /// Style slot (design section 2.5): written only by the style engine (and Core's animations). Another style marks the
    /// element's boxes to be built again on the next layout (#1478), without asking for one itself.
    /// </summary>
    public object? StyleData
    {
        get => _styleData;
        set
        {
            if (!ReferenceEquals(_styleData, value))
            {
                _styleData = value;
                MarkSelfLayoutDirty(layout: false);
            }
        }
    }

    private object? _styleData;

    /// <summary>
    /// The form control state of an input, textarea, select or option (#1179); null until Core first needs it (layout then
    /// shows the attributes). Created by <see cref="GetOrCreateFormState"/>.
    /// </summary>
    public FormControlState? FormState { get; private set; }

    /// <summary>
    /// The form control state, created on first use with <paramref name="initialValue"/> as its value (the value attribute
    /// or a textarea's text) and the caret at its end.
    /// </summary>
    public FormControlState GetOrCreateFormState(string initialValue)
    {
        ArgumentNullException.ThrowIfNull(initialValue);
        NodeDocument.VerifyAccess();
        return FormState ??= new FormControlState(this, initialValue);
    }

    /// <summary>
    /// The state of a custom element's ElementInternals and of a form-associated custom element (#1307): null until the
    /// script bindings create it (a form-associated definition, attachInternals).
    /// </summary>
    public ElementInternals? Internals { get; private set; }

    /// <summary>The element's internals state, created on first use.</summary>
    public ElementInternals GetOrCreateInternals()
    {
        NodeDocument.VerifyAccess();
        return Internals ??= new ElementInternals(this);
    }

    public string? GetAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var index = Attributes.IndexOfQualifiedName(NormalizeQualifiedName(qualifiedName));
        return index < 0 ? null : Attributes[index].Value;
    }

    public string? GetAttributeNS(string? namespaceUri, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        var index = Attributes.IndexOf(EmptyToNull(namespaceUri), localName);
        return index < 0 ? null : Attributes[index].Value;
    }

    public bool HasAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return Attributes.IndexOfQualifiedName(NormalizeQualifiedName(qualifiedName)) >= 0;
    }

    public void SetAttribute(string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        NameValidation.EnsureValidAttributeLocalName(qualifiedName);
        var name = NormalizeQualifiedName(qualifiedName);
        var index = Attributes.IndexOfQualifiedName(name);
        if (index < 0)
        {
            AppendAttribute(new Attribute(null, null, DomNames.Intern(name), value));
        }
        else
        {
            ChangeAttribute(index, value);
        }
    }

    public void SetAttributeNS(string? namespaceUri, string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        var (ns, prefix, localName) = NameValidation.ValidateAndExtract(namespaceUri, qualifiedName, isElement: false);
        var index = Attributes.IndexOf(ns, localName);
        if (index < 0)
        {
            AppendAttribute(new Attribute(
                ns is null ? null : DomNames.Intern(ns),
                prefix is null ? null : DomNames.Intern(prefix),
                DomNames.Intern(localName),
                value));
        }
        else
        {
            ChangeAttribute(index, value);
        }
    }

    public bool RemoveAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        NodeDocument.VerifyAccess();
        var index = Attributes.IndexOfQualifiedName(NormalizeQualifiedName(qualifiedName));
        if (index < 0)
        {
            return false;
        }

        var removed = Attributes[index];
        Attributes.RemoveAt(index);
        AttributeChanged(removed, removed.Value, null);
        return true;
    }

    internal string ChildTextContent()
    {
        var builder = new StringBuilder();
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Text text)
            {
                builder.Append(text.Data);
            }
        }

        return builder.ToString();
    }

    internal void AppendAttribute(Attribute attribute)
    {
        NodeDocument.VerifyAccess();
        Attributes.Add(attribute);
        AttributeChanged(attribute, null, attribute.Value);
    }

    private void ChangeAttribute(int index, string value)
    {
        NodeDocument.VerifyAccess();
        var old = Attributes[index];
        Attributes.SetValue(index, value);
        AttributeChanged(old, old.Value, value);
    }

    // Updates the cached id and class list, the id map, the dirty flags, and notifies the listener.
    private void AttributeChanged(Attribute attribute, string? oldValue, string? newValue)
    {
        var affectsSubtree = false;
        var recorded = false;
        if (attribute.NamespaceUri is null)
        {
            switch (attribute.LocalName)
            {
                case AttributeNames.Id:
                    var oldId = Id;
                    UpdateId(newValue);
                    if (oldId != Id)
                    {
                        RecordChangedId(oldId);
                        RecordChangedId(Id);
                    }

                    if (oldValue != newValue)
                    {
                        RecordChangedAttribute(AttributeNames.Id);
                    }

                    recorded = true;
                    break;
                case AttributeNames.Class:
                    var oldClasses = _classList;
                    _classList = ClassList.Parse(newValue);
                    RecordChangedClasses(oldClasses, _classList);
                    // Attribute selectors on class see the whole value, its order and spaces included.
                    if (oldValue != newValue)
                    {
                        RecordChangedAttribute(AttributeNames.Class);
                    }

                    recorded = true;
                    break;
                // A host's exportparts forwards the parts of its shadow tree to its own tree's ::part() rules (#1306).
                case "exportparts":
                    affectsSubtree = true;
                    break;
                // A details element's open attribute decides which children are rendered and its summary's marker.
                case "open" when IsHtml && LocalName == "details":
                    affectsSubtree = true;
                    break;
                case "slot" when ParentNode is Element { ShadowRoot: { } hostRoot }:
                    SlotAssignment.AssignSlottablesForTree(hostRoot);
                    break;
                case "name" when this is SlotElement && GetRoot() is Dom.ShadowRoot slotRoot:
                    SlotAssignment.AssignSlottablesForTree(slotRoot);
                    break;
                case "rel" or "href" when IsHtml && LocalName == HtmlNames.Link && NodeDocument.HasShadowRoots && GetRoot() is Dom.ShadowRoot linkRoot:
                    linkRoot.MarkStyleSheetsDirty();
                    break;
                // A control can name its form from anywhere in the document (the :default search, #1619).
                case "form" when IsHtml && newValue is not null:
                    NodeDocument.HasFormAttributes = true;
                    break;
                // HTML: the nonce attribute's change steps of an element including HTMLOrSVGElement set its cryptographic nonce.
                case "nonce" when IncludesHtmlOrSvgElement:
                    Nonce = newValue ?? string.Empty;
                    break;
            }
        }

        if (affectsSubtree)
        {
            MarkSubtreeStyleDirty(FullStyleCause.Attribute);
        }
        else
        {
            if (!recorded)
            {
                RecordChangedAttribute(attribute.LocalName);
            }

            if (ChangeCount > MaxRecordedChanges)
            {
                // Too many changes since the last style update (an element out of the document, changed in a loop): the
                // element is restyled as a whole, with its subtree and its siblings.
                ClearChangedAttributes();
                MarkSubtreeStyleDirty(FullStyleCause.Attribute);
                if (ParentNode is { } parent)
                {
                    parent.MarkSubtreeStyleDirty(FullStyleCause.Attribute);
                }
            }
            else
            {
                MarkAttributeStyleDirty();
            }
        }

        MarkSelfLayoutDirty();
        NodeDocument.MutationListener?.AttributeChanged(this, attribute.NamespaceUri, attribute.LocalName, oldValue);
        if (NodeDocument.HasMutationObservers)
        {
            MutationRecords.QueueAttribute(this, attribute.NamespaceUri, attribute.LocalName, oldValue);
        }

        if (attribute.NamespaceUri is null && attribute.LocalName.StartsWith("on", StringComparison.Ordinal))
        {
            NodeDocument.EventHandlerAttributeChanged?.Invoke(this, attribute.LocalName, newValue);
        }

        if (attribute.NamespaceUri is null && newValue is not null && attribute.LocalName == "src" && IsHtml
            && LocalName is HtmlNames.Video or HtmlNames.Audio)
        {
            NodeDocument.MediaSrcChanged?.Invoke(this);
        }

        if (attribute.NamespaceUri is null && attribute.LocalName == "open" && IsHtml && LocalName == "details"
            && (oldValue is null) != (newValue is null))
        {
            NodeDocument.DetailsOpenChanged?.Invoke(this, newValue is not null);
        }

        if (attribute.NamespaceUri is null && attribute.LocalName == "name" && IsHtml && LocalName == "details")
        {
            NodeDocument.DetailsGroupChanged?.Invoke(this);
        }

        if (attribute.NamespaceUri is null && attribute.LocalName is "http-equiv" or "content" && IsHtml && LocalName == HtmlNames.Meta
            && NodeDocument.MetaRefreshChanged is { } metaChanged && InDocumentTree)
        {
            metaChanged(this);
        }

        if (_customElementState == CustomElementState.Custom)
        {
            NodeDocument.CustomElementReactions?.AttributeChanged(this, attribute.NamespaceUri, attribute.LocalName, oldValue, newValue);
        }

        // The form owner (id, form) and the disabled state (disabled) of form-associated custom elements may change (#1307).
        if (attribute.NamespaceUri is null && attribute.LocalName is "id" or "form" or "disabled")
        {
            NodeDocument.CustomElementReactions?.FormAssociationMayHaveChanged(this);
        }

        if (attribute.NamespaceUri is null && IsHtml && LocalName == HtmlNames.Img && attribute.LocalName is "src" or "srcset" or "sizes")
        {
            NodeDocument.ImageSourceChanged?.Invoke(this);
        }

        // A source element of a picture (#1290): the picture's img chooses its source again.
        if (attribute.NamespaceUri is null && IsHtml && LocalName == "source" && attribute.LocalName is "srcset" or "sizes" or "media" or "type"
            && ParentElement is { IsHtml: true, LocalName: "picture" } picture)
        {
            foreach (var child in picture.ChildNodes)
            {
                if (child is Element { IsHtml: true, LocalName: HtmlNames.Img } img)
                {
                    NodeDocument.ImageSourceChanged?.Invoke(img);
                    break;
                }
            }
        }

        if (attribute.NamespaceUri is null && IsHtml && LocalName == "link" && attribute.LocalName is "rel" or "href" or "sizes" or "type")
        {
            NodeDocument.LinkChanged?.Invoke(this);
        }

        // The media of a style or link element decides whether its sheet applies (#1452): its scope's sheets change.
        if (attribute.NamespaceUri is null && IsHtml && LocalName is HtmlNames.Style or HtmlNames.Link && attribute.LocalName == "media")
        {
            if (GetRoot() is ShadowRoot root)
            {
                root.MarkStyleSheetsDirty();
            }
            else if (InDocumentTree)
            {
                NodeDocument.MarkDocumentStyleSheetsDirty();
            }
        }

        // HTML: srcdoc wins over src, so a src change of an iframe with a srcdoc attribute does not navigate it.
        if (attribute.NamespaceUri is null && IsHtml && LocalName == HtmlNames.Iframe
            && (attribute.LocalName == "srcdoc" || (attribute.LocalName == "src" && !HasAttribute("srcdoc")))
            && NodeDocument.FrameSourceChanged is { } frameSourceChanged && IsConnected)
        {
            frameSourceChanged(this);
        }
    }

    /// <summary>
    /// HTML "nonce hiding": empties the nonce content attribute of an element including HTMLOrSVGElement and keeps its
    /// cryptographic nonce, so neither style sheets (attribute selectors) nor getAttribute see it. As Chrome, only an element
    /// with a non-empty nonce attribute changes.
    /// </summary>
    internal void HideNonce()
    {
        if (!IncludesHtmlOrSvgElement || string.IsNullOrEmpty(GetAttribute("nonce")))
        {
            return;
        }

        var nonce = Nonce;
        SetAttribute("nonce", string.Empty);
        Nonce = nonce;
    }

    // HTML, SVG and MathML elements include HTMLOrSVGElement.
    private bool IncludesHtmlOrSvgElement => IsHtml || NamespaceUri is Namespaces.Svg or Namespaces.MathML;

    private void UpdateId(string? newValue)
    {
        var newId = string.IsNullOrEmpty(newValue) ? null : DomNames.Intern(newValue);
        if (newId == Id)
        {
            return;
        }

        var connected = InDocumentTree;
        if (connected && Id is not null)
        {
            NodeDocument.RemoveId(Id, this);
        }

        Id = newId;
        if (connected && newId is not null)
        {
            NodeDocument.AddId(newId, this);
        }
    }

    private string NormalizeQualifiedName(string qualifiedName) =>
        IsHtml && NodeDocument.IsHtmlDocument ? NameValidation.ToAsciiLowerCase(qualifiedName) : qualifiedName;

    private static string? EmptyToNull(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>&lt;template&gt; in the HTML namespace; its contents live in a fragment of an inert template document.</summary>
public sealed class TemplateElement : Element
{
    private DocumentFragment? _content;

    internal TemplateElement(Document document, string? prefix)
        : base(document, Namespaces.Html, prefix, HtmlNames.Template)
    {
    }

    /// <summary>The template contents, owned by the inert template document.</summary>
    public DocumentFragment Content => _content ??= NodeDocument.TemplateContentsOwner.CreateDocumentFragment();
}
