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
    }

    public override string NodeName => TagName;

    public string? NamespaceUri { get; }

    public string? Prefix { get; }

    /// <summary>The local name, interned.</summary>
    public string LocalName { get; }

    /// <summary>The qualified name, upper-cased for HTML elements in an HTML document.</summary>
    public string TagName => IsHtml && NodeDocument.IsHtmlDocument ? _upperQualifiedName : _qualifiedName;

    /// <summary>True if the element is in the HTML namespace (cached).</summary>
    public bool IsHtml { get; }

    public AttributeList Attributes { get; }

    /// <summary>The value of the id attribute, interned; null if there is none.</summary>
    public string? Id { get; private set; }

    /// <summary>The split class attribute, interned tokens.</summary>
    public ClassList ClassList => _classList;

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
    /// become slottables; the shadow root starts empty.
    /// </summary>
    public ShadowRoot AttachShadow(ShadowRootMode mode, bool delegatesFocus = false, SlotAssignmentMode slotAssignment = SlotAssignmentMode.Named)
    {
        NodeDocument.VerifyAccess();
        if (!IsHtml || !(ShadowHostNames.Contains(LocalName) || NameValidation.IsValidCustomElementName(LocalName)))
        {
            throw new DomException("NotSupportedError", $"<{LocalName}> cannot have a shadow root.");
        }

        if (ShadowRoot is not null)
        {
            throw new DomException("NotSupportedError", "The element has a shadow root already.");
        }

        var root = new ShadowRoot(this, mode, delegatesFocus, slotAssignment);
        ShadowRoot = root;
        NodeDocument.HasShadowRoots = true;
        root.MarkStyleSheetsDirty();
        SlotAssignment.AssignSlottablesForTree(root);
        MarkSubtreeStyleDirty();
        NodeDocument.MarkLayoutDirty();
        return root;
    }

    private static readonly HashSet<string> ShadowHostNames = new(StringComparer.Ordinal)
    {
        "article", "aside", "blockquote", "body", "div", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "main", "nav",
        "p", "section", "span",
    };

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

    /// <summary>Called by the style engine after it handled the state changes.</summary>
    public void ClearChangedState() => ChangedState = ElementState.None;

    /// <summary>
    /// The 1-based line of the element's start tag in the document's source, set by the HTML parser for the inspector (the
    /// line of a style element's rules); 0 if unknown (created by script, from a fragment).
    /// </summary>
    public int SourceLine { get; set; }

    /// <summary>Style slot (design section 2.5): written only by the style engine.</summary>
    public object? StyleData { get; set; }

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
        if (attribute.NamespaceUri is null)
        {
            switch (attribute.LocalName)
            {
                case AttributeNames.Id:
                    UpdateId(newValue);
                    affectsSubtree = true;
                    break;
                case AttributeNames.Class:
                    _classList = ClassList.Parse(newValue);
                    affectsSubtree = true;
                    break;
                case AttributeNames.Style:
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
            }
        }

        if (affectsSubtree)
        {
            MarkSubtreeStyleDirty();
        }
        else
        {
            MarkStyleDirty();
        }

        NodeDocument.MarkLayoutDirty();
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
    }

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
