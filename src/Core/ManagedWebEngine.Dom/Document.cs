using System.Diagnostics;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Dom;

/// <summary>A document: the root of a DOM tree and the factory of its nodes.</summary>
public sealed class Document : Node
{
    private readonly Dictionary<string, List<Element>> _idMap = new(StringComparer.Ordinal);
    private Document? _templateContentsOwner;
    private IDomMutationListener? _mutationListener;
    private int _ownerThreadId;

    public Document(Url url, string contentType = "text/html") : base(null, NodeType.Document)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(contentType);
        Url = url;
        ContentType = contentType;
    }

    public override string NodeName => "#document";

    public override string? TextContent
    {
        get => null;
        set { }
    }

    /// <summary>
    /// The document's URL. It changes without a new document only with the history API (<c>pushState</c>,
    /// <c>replaceState</c>) and fragment navigations, which the engine sets.
    /// </summary>
    public Url Url { get; set; }

    /// <summary>
    /// The document's origin: the origin of its URL unless the engine set another (about:blank and about:srcdoc inherit the
    /// origin of the document that created them). Kept for the document's lifetime, so an opaque origin stays same origin
    /// with itself.
    /// </summary>
    public Origin Origin
    {
        get => _origin ??= Url.Origin;
        set => _origin = value;
    }

    private Origin? _origin;

    /// <summary>
    /// The document's window as an event target (HTML <c>defaultView</c>): the last step of an event's path from a node of
    /// this document, except for <c>load</c>. Null for a document without a browsing context; the script realm of a
    /// document sets it.
    /// </summary>
    public EventTarget? DefaultView { get; set; }

    /// <summary>
    /// HTML "sticky activation" (#1271): the person pressed a mouse button or a key in the document's page since the document
    /// was shown. <c>beforeunload</c> asks the person only then.
    /// </summary>
    public bool HasStickyUserActivation { get; set; }

    /// <summary>
    /// Called after an attribute without namespace whose name starts with "on" was set, changed or removed on an element of
    /// this document (the element, the attribute's local name, the new value or null): the script layer turns event handler
    /// content attributes into event handlers. One callback per document, engine thread.
    /// </summary>
    public Action<Element, string, string?>? EventHandlerAttributeChanged { get; set; }

    /// <summary>
    /// Called after the src attribute of an HTML &lt;video&gt; or &lt;audio&gt; element of this document was set or changed
    /// (not removed): the engine runs the media element load algorithm (#1205). One callback per document, engine thread.
    /// </summary>
    public Action<Element>? MediaSrcChanged { get; set; }

    /// <summary>
    /// Called after the open attribute of an HTML details element was added or removed (the element, open now): the engine
    /// closes the other details elements of its name group and queues the toggle event. One callback per document,
    /// engine thread.
    /// </summary>
    public Action<Element, bool>? DetailsOpenChanged { get; set; }

    /// <summary>
    /// Called after a node was inserted into a node of this document (the inserted node) and after the name attribute of an
    /// HTML details element changed (the element): the engine closes an open details element that joins a name group with
    /// another open one. One callback per document, engine thread.
    /// </summary>
    public Action<Node>? DetailsGroupChanged { get; set; }

    /// <summary>
    /// Called after a node was inserted into the document tree (the inserted node, which may hold meta elements) and after the
    /// http-equiv or content attribute of an HTML meta element in the document tree changed (the element): the engine looks
    /// for a refresh declaration (#1293). Unset, it costs nothing. One callback per document, engine thread.
    /// </summary>
    public Action<Node>? MetaRefreshChanged { get; set; }

    /// <summary>
    /// Called after the src or srcset attribute of an HTML img element of this document was set, changed or removed (#1245):
    /// Core loads the new image and fires load or error at the element. One callback per document, engine thread.
    /// </summary>
    public Action<Element>? ImageSourceChanged { get; set; }

    /// <summary>
    /// Called after an HTML link element was inserted into or removed from a node of this document, and after the rel, href,
    /// sizes or type attribute of one was set, changed or removed (#1298): Core chooses the page's icon again. One callback per
    /// document, engine thread.
    /// </summary>
    public Action<Element>? LinkChanged { get; set; }

    /// <summary>
    /// Called after an element was inserted and is connected, in the document tree or in a shadow tree of a connected host (the
    /// inserted element, which may hold iframes, also in its shadow trees; #1380, #1401): Core creates the nested browsing context
    /// of every HTML iframe in it. Unset, it costs nothing. One callback per document,
    /// engine thread.
    /// </summary>
    public Action<Node>? FrameInserted { get; set; }

    /// <summary>
    /// Called after an element was inserted into the document tree (the inserted element, which may hold script elements;
    /// #1432), and after a node was inserted into a script element in it (the script): Core prepares every script element in
    /// it that has not started yet. Unset, it costs nothing. One callback per
    /// document, engine thread.
    /// </summary>
    public Action<Node>? ScriptInserted { get; set; }

    /// <summary>
    /// Set by Core when the document's CSP list holds a policy from a response header (HTML "nonce hiding"): an element that
    /// becomes connected gets its nonce content attribute emptied and keeps its cryptographic nonce (<see cref="Element.Nonce"/>).
    /// </summary>
    public bool HidesNonces { get; set; }

    /// <summary>
    /// HTML "nonce hiding" for <paramref name="root"/> and the elements in it, in its shadow trees too: called on insertion
    /// while <see cref="HidesNonces"/> is set, and by Core for the parsed document once its policies are known.
    /// </summary>
    public static void HideNonces(Node root)
    {
        if (root is Element element)
        {
            element.HideNonce();
            if (element.ShadowRoot is { } shadow)
            {
                HideNonces(shadow);
            }
        }

        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            HideNonces(child);
        }
    }

    /// <summary>
    /// Called after a connected element was removed, from the document tree or from a shadow tree (the removed element, which
    /// may hold iframes; #1380, #1401): Core ends the nested browsing context of every iframe that is no longer connected. One callback per document, engine thread.
    /// </summary>
    public Action<Node>? FrameRemoved { get; set; }

    /// <summary>
    /// Called after the srcdoc attribute of a connected HTML iframe (also in a shadow tree, #1401) was set, changed or removed, or its src attribute
    /// while it has no srcdoc (#1380): Core navigates the iframe's nested browsing context. One callback per document, engine thread.
    /// </summary>
    public Action<Element>? FrameSourceChanged { get; set; }

    /// <summary>WHATWG encoding name, e.g. "UTF-8"; set by the parser.</summary>
    public string CharacterSet { get; set; } = "UTF-8";

    /// <summary>"text/html" in M1.</summary>
    public string ContentType { get; }

    /// <summary>Set by the parser (quirks).</summary>
    public DocumentMode Mode { get; set; }

    /// <summary>
    /// HTML "scripting is enabled" for this document: the engine has a script engine, its browsing context is not sandboxed
    /// without allow-scripts (iframe sandbox, CSP sandbox) and scripts are not switched off. The parser parses noscript as raw
    /// text then, layout gives noscript no box and the serializer writes its text unescaped. False for a document without a
    /// browsing context (DOMParser, createHTMLDocument). Set by the parser from its options.
    /// </summary>
    public bool ScriptingEnabled { get; set; }

    /// <summary>
    /// The language of the HTTP Content-Language header when it names exactly one (the pragma-set default language, HTML
    /// 3.2.6.2), for :lang() on elements without a lang attribute (#1234); null otherwise. Set by Core when it loads the document.
    /// </summary>
    public string? ContentLanguage { get; set; }

    public DocumentType? Doctype
    {
        get
        {
            for (var child = FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is DocumentType doctype)
                {
                    return doctype;
                }
            }

            return null;
        }
    }

    public Element? DocumentElement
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

    /// <summary>
    /// The document's readiness: complete for a document a script creates, set by the browsing context while it loads a
    /// parsed one (loading while its scripts run, interactive at DOMContentLoaded, complete at load).
    /// </summary>
    public DocumentReadyState ReadyState { get; set; } = DocumentReadyState.Complete;

    /// <summary>The classic script element that is running, set by the browsing context (document.currentScript); null otherwise.</summary>
    public Element? CurrentScript { get; set; }

    public Element? Head => FindHtmlChildOfRoot(HtmlNames.Head, null);

    public Element? Body => FindHtmlChildOfRoot(HtmlNames.Body, HtmlNames.Frameset);

    /// <summary>
    /// The text of the first &lt;title&gt;, with ASCII whitespace stripped and collapsed. Setting it replaces the children
    /// of the first &lt;title&gt; with the text; without one, a new &lt;title&gt; is appended to the head, and without a head
    /// nothing happens (HTML standard, document.title for a non-SVG document element).
    /// </summary>
    public string Title
    {
        get
        {
            var title = FindFirstElement(this, HtmlNames.Title);
            return title is null ? string.Empty : StripAndCollapseAsciiWhitespace(title.ChildTextContent());
        }
        set
        {
            var title = FindFirstElement(this, HtmlNames.Title);
            if (title is null)
            {
                if (Head is not { } head)
                {
                    return;
                }

                title = CreateElementCore(Namespaces.Html, null, HtmlNames.Title);
                head.AppendChild(title);
            }

            title.TextContent = value ?? string.Empty;
        }
    }

    /// <summary>The listener for Core; null while the parser builds a document that is not yet handed to a page.</summary>
    public IDomMutationListener? MutationListener
    {
        get => _mutationListener;
        set
        {
            _mutationListener = value;
            // The page's engine thread attaches the listener; from then on only that thread may mutate (debug check).
            _ownerThreadId = value is null ? 0 : Environment.CurrentManagedThreadId;
        }
    }

    /// <summary>The custom element reactions of the document's window (the script bindings); null without script.</summary>
    public ICustomElementReactions? CustomElementReactions { get; set; }

    /// <summary>True while a node of this document has a registered mutation observer (the cheap check of every mutation).</summary>
    internal bool HasMutationObservers => ObservedNodes > 0;

    /// <summary>The number of nodes of this document with registered mutation observers (moves with a node on adoption).</summary>
    internal int ObservedNodes { get; set; }

    /// <summary>Per-document slot for Core (e.g. style sheets); one owner.</summary>
    public object? EngineData { get; set; }

    internal bool IsHtmlDocument => string.Equals(ContentType, "text/html", StringComparison.Ordinal);

    /// <summary>The inert document that owns the contents of this document's templates.</summary>
    internal Document TemplateContentsOwner => _templateContentsOwner ??= CreateTemplateContentsOwner();

    private bool IsTemplateContentsOwner { get; init; }

    /// <summary>Sets LayoutDirty on the document; DOM mutations call it, Core calls it e.g. after an image finished loading.</summary>
    public void MarkLayoutDirty() => SetFlag(NodeFlags.LayoutDirty);

    private readonly List<Element> _topLayer = [];

    private bool _designMode;

    /// <summary>
    /// designMode (HTML 6.8.2, #1421): the whole document is editable, its body (the document element without one) the editing
    /// host. Turning it on marks layout dirty, as the caret may show.
    /// </summary>
    public bool DesignMode
    {
        get => _designMode;
        set
        {
            if (_designMode != value)
            {
                _designMode = value;
                MarkLayoutDirty();
            }
        }
    }

    private EditingMarks? _editing;

    /// <summary>
    /// The caret and IME composition of the focused editing host (#1385), set by the engine; paint draws them. A change marks
    /// layout dirty, so the next frame shows it (as the caret of a text control does).
    /// </summary>
    public EditingMarks? Editing
    {
        get => _editing;
        set
        {
            if (_editing != value)
            {
                _editing = value;
                MarkLayoutDirty();
            }
        }
    }

    /// <summary>
    /// The engine's activation behaviour of the activation target of a script's click() (#1614: a link, a submit or reset
    /// button, a summary, a file input), after a click no listener canceled; set by the engine. Checkbox, radio and label are
    /// the bindings' own steps.
    /// </summary>
    public Action<Element>? ClickActivation { get; set; }

    /// <summary>The engine's focus (#1236): the focused element of this document; set by the engine.</summary>
    public Func<Element?>? FocusedElement { get; set; }

    /// <summary>Moves the focus to the element (null: to the document); set by the engine.</summary>
    public Action<Element?>? FocusRequested { get; set; }

    /// <summary>Whether the element can take the focus; set by the engine.</summary>
    public Func<Element, bool>? IsFocusable { get; set; }

    /// <summary>
    /// The top layer (CSS Position 4, §3; #1236): modal dialogs and showing popovers, the last one on top. They are laid out
    /// against the viewport and painted above everything else, each after its ::backdrop.
    /// </summary>
    public IReadOnlyList<Element> TopLayer => _topLayer;

    /// <summary>Adds <paramref name="element"/> to the top of the top layer (it moves there if it was in it already).</summary>
    public void AddToTopLayer(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        _topLayer.Remove(element);
        _topLayer.Add(element);
        element.MarkSubtreeStyleDirty();
        element.MarkSelfLayoutDirty();
    }

    /// <summary>Removes <paramref name="element"/> from the top layer; false if it was not in it.</summary>
    public bool RemoveFromTopLayer(Element element)
    {
        if (!_topLayer.Remove(element))
        {
            return false;
        }

        element.MarkSubtreeStyleDirty();
        element.MarkSelfLayoutDirty();
        return true;
    }

    /// <summary>The topmost modal dialog of the top layer that is connected, or null: it blocks the rest of the document.</summary>
    public Element? BlockingModal
    {
        get
        {
            for (var i = _topLayer.Count - 1; i >= 0; i--)
            {
                var element = _topLayer[i];
                if ((element.State & ElementState.Modal) != 0 && element.IsConnected)
                {
                    return element;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="node"/> is inert (HTML 6.3; #1236): it or an ancestor has the inert attribute, or a modal
    /// dialog is open and the node is neither inside it nor inside a top-layer element above it. Inert nodes take no
    /// clicks, no focus, no selection and are left out of the accessibility tree.
    /// </summary>
    public static bool IsInert(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        for (Node? current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element { IsHtml: true } element && element.HasAttribute("inert"))
            {
                return true;
            }
        }

        var document = node as Document ?? node.OwnerDocument;
        if (document?.BlockingModal is not { } modal)
        {
            return false;
        }

        // The document itself stays the target of what the blocked page receives.
        if (node is Document)
        {
            return false;
        }

        var topLayer = document._topLayer;
        for (var i = topLayer.IndexOf(modal); i < topLayer.Count; i++)
        {
            if (topLayer[i].Contains(node))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Called by Core after a layout pass.</summary>
    public void ClearLayoutDirty() => ClearFlag(NodeFlags.LayoutDirty);

    /// <summary>Creates an element in the HTML namespace; the name is lower-cased in an HTML document.</summary>
    public Element CreateElement(string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        NameValidation.EnsureValidElementName(localName);
        var name = DomNames.Intern(IsHtmlDocument ? NameValidation.ToAsciiLowerCase(localName) : localName);
        return CreateElementCore(Namespaces.Html, null, name);
    }

    public Element CreateElementNS(string? namespaceUri, string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var (ns, prefix, localName) = NameValidation.ValidateAndExtract(namespaceUri, qualifiedName, isElement: true);
        return CreateElementCore(ns, prefix, localName);
    }

    public Text CreateTextNode(string data) => new(this, data ?? string.Empty);

    public Comment CreateComment(string data) => new(this, data ?? string.Empty);

    public DocumentFragment CreateDocumentFragment() => new(this);

    /// <summary>
    /// The DOM standard's <c>importNode</c> (#1624): a copy of <paramref name="node"/> in this document, with its children if
    /// <paramref name="deep"/>; the node itself stays where it is. NotSupportedError for a document or a shadow root.
    /// </summary>
    public Node ImportNode(Node node, bool deep = false)
    {
        VerifyAccess();
        if (node is Document or ShadowRoot)
        {
            throw new DomException("NotSupportedError", $"A {(node is Document ? "document" : "shadow root")} cannot be imported.");
        }

        return node.CloneCore(this, deep);
    }

    public DocumentType CreateDocumentType(string name, string publicId, string systemId) =>
        new(this, name ?? string.Empty, publicId ?? string.Empty, systemId ?? string.Empty);

    public ProcessingInstruction CreateProcessingInstruction(string target, string data)
    {
        ArgumentNullException.ThrowIfNull(target);
        data ??= string.Empty;
        NameValidation.EnsureValidAttributeLocalName(target);
        if (data.Contains("?>", StringComparison.Ordinal))
        {
            throw new DomException("InvalidCharacterError", "Processing instruction data must not contain \"?>\".");
        }

        return new ProcessingInstruction(this, target, data);
    }

    /// <summary>The first element in tree order with the given id; backed by an id map.</summary>
    public Element? GetElementById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!_idMap.TryGetValue(id, out var elements))
        {
            return null;
        }

        if (elements.Count == 1)
        {
            return elements[0];
        }

        // Several elements share the id: the first in tree order wins.
        var first = elements[0];
        for (var i = 1; i < elements.Count; i++)
        {
            if (Precedes(elements[i], first))
            {
                first = elements[i];
            }
        }

        return first;
    }

    /// <summary>Checks in debug builds that the thread that attached the mutation listener mutates the document.</summary>
    [Conditional("DEBUG")]
    public void VerifyAccess()
    {
        if (_ownerThreadId != 0 && _ownerThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("The document is owned by another thread.");
        }
    }

    // The DOM standard's "adopt": removes the node from its parent and moves it into this document.
    internal void Adopt(Node node)
    {
        node.DetachFromParent();
        if (node.NodeDocument != this)
        {
            var oldDocument = node.NodeDocument;
            node.SetNodeDocumentRecursive(this);
            (oldDocument.CustomElementReactions ?? CustomElementReactions)?.Adopted(node, oldDocument);
        }
    }

    internal void AdoptTemplateContent(DocumentFragment content)
    {
        if (content.NodeDocument != this)
        {
            content.SetNodeDocumentRecursive(this);
        }
    }

    private readonly HashSet<Element> _styleSheetElements = [];

    /// <summary>
    /// The HTML style and link elements of the document tree (not of shadow trees) in tree order (#1616): kept as they are
    /// inserted and removed, so the document's sheets are collected without walking the document.
    /// </summary>
    public List<Element> StyleSheetElements()
    {
        var elements = _styleSheetElements.ToList();
        elements.Sort(Range.CompareTreeOrder);
        return elements;
    }

    internal void RegisterIds(Node root)
    {
        if (root is Element element && element.Id is { } id)
        {
            AddId(id, element);
        }

        if (root is Element { IsStyleSheetElement: true } sheetElement)
        {
            _styleSheetElements.Add(sheetElement);
        }

        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            RegisterIds(child);
        }
    }

    internal void UnregisterIds(Node root)
    {
        if (root is Element element && element.Id is { } id)
        {
            RemoveId(id, element);
        }

        if (root is Element { IsStyleSheetElement: true } sheetElement)
        {
            _styleSheetElements.Remove(sheetElement);
        }

        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            UnregisterIds(child);
        }
    }

    internal void AddId(string id, Element element)
    {
        if (!_idMap.TryGetValue(id, out var elements))
        {
            elements = new List<Element>(1);
            _idMap.Add(id, elements);
        }

        elements.Add(element);
    }

    internal void RemoveId(string id, Element element)
    {
        if (_idMap.TryGetValue(id, out var elements))
        {
            elements.Remove(element);
            if (elements.Count == 0)
            {
                _idMap.Remove(id);
            }
        }
    }

    internal Element CreateElementCore(string? namespaceUri, string? prefix, string localName) =>
        namespaceUri != Namespaces.Html ? new Element(this, namespaceUri, prefix, localName)
        : localName == HtmlNames.Template ? new TemplateElement(this, prefix)
        : localName == HtmlNames.Slot ? new SlotElement(this, prefix)
        : new Element(this, namespaceUri, prefix, localName);

    /// <summary>True once an element of this document got a shadow root: only then do mutations look at slots (fine seam).</summary>
    public bool HasShadowRoots { get; internal set; }

    /// <summary>
    /// True once an HTML element of this document got a form attribute: only then can a control outside a form belong to it,
    /// so only then does the style engine's :default search more than the form itself (#1619).
    /// </summary>
    public bool HasFormAttributes { get; internal set; }

    internal HashSet<ShadowRoot> ShadowRootsWithDirtySheets { get; } = [];

    private bool _documentStyleSheetsDirty;
    private IReadOnlyList<CssStyleSheet> _adoptedStyleSheets = [];

    /// <summary>
    /// Marks the sheets of the document tree changed (#1452): a style element was inserted, removed or got other text, or a
    /// sheet of its style or link elements changed through CSSOM. Core collects the document's sheets again before the next
    /// style update.
    /// </summary>
    public void MarkDocumentStyleSheetsDirty()
    {
        _documentStyleSheetsDirty = true;
        MarkLayoutDirty();
    }

    /// <summary>
    /// The constructed style sheets adopted by the document (CSSOM <c>adoptedStyleSheets</c>), after the sheets of its style and
    /// link elements in the cascade.
    /// </summary>
    public IReadOnlyList<CssStyleSheet> AdoptedStyleSheets
    {
        get => _adoptedStyleSheets;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            VerifyAccess();
            foreach (var sheet in _adoptedStyleSheets)
            {
                sheet.Adopters.Remove(this);
            }

            _adoptedStyleSheets = [.. value];
            foreach (var sheet in _adoptedStyleSheets)
            {
                sheet.Adopters.Add(this);
            }

            MarkDocumentStyleSheetsDirty();
        }
    }

    /// <summary>The causes of a full style recalculation noted since the last <see cref="TakeFullStyleCauses"/> (#1613).</summary>
    internal FullStyleCause FullStyleCauses { get; set; }

    /// <summary>The causes of a full style recalculation noted since the last call (the style engine takes them when it styles).</summary>
    public FullStyleCause TakeFullStyleCauses()
    {
        var causes = FullStyleCauses;
        FullStyleCauses = FullStyleCause.None;
        return causes;
    }

    /// <summary>True once if the document tree's sheets changed since the last call.</summary>
    public bool TakeDocumentStyleSheetsDirty()
    {
        var dirty = _documentStyleSheetsDirty;
        _documentStyleSheetsDirty = false;
        return dirty;
    }

    /// <summary>The shadow roots whose style sheets changed since the last call (Core parses them again), in no order.</summary>
    public IReadOnlyList<ShadowRoot> TakeShadowRootsWithDirtySheets()
    {
        if (ShadowRootsWithDirtySheets.Count == 0)
        {
            return [];
        }

        var roots = ShadowRootsWithDirtySheets.ToArray();
        ShadowRootsWithDirtySheets.Clear();
        return roots;
    }

    private Selection? _selection;
    private List<WeakReference<Range>>? _liveRanges;

    /// <summary>The document's selection (Selection API): <c>document.getSelection()</c> and <c>window.getSelection()</c>.</summary>
    public Selection Selection => _selection ??= new Selection(this);

    /// <summary>The selection if it was asked for already; null before.</summary>
    public Selection? SelectionIfCreated => _selection;

    /// <summary>
    /// Called on every change of the selection (by script, by the user or by the live range steps): the host repaints and
    /// queues the coalesced selectionchange task.
    /// </summary>
    public Action? SelectionChanged { get; set; }

    internal bool HasLiveRanges => _liveRanges is { Count: > 0 };

    internal void RegisterLiveRange(Range range)
    {
        var ranges = _liveRanges ??= [];
        if (ranges.Count >= 64 && ranges.Count % 64 == 0)
        {
            ranges.RemoveAll(reference => !reference.TryGetTarget(out _));
        }

        ranges.Add(new WeakReference<Range>(range));
    }

    /// <summary>Runs <paramref name="step"/> for every live range of the document; forgets the collected ones.</summary>
    internal void ForEachLiveRange<T>(T state, Action<Range, T> step)
    {
        if (_liveRanges is not { } ranges)
        {
            return;
        }

        var live = new List<Range>(ranges.Count);
        ranges.RemoveAll(reference => !reference.TryGetTarget(out var range) || !Keep(range));
        foreach (var range in live)
        {
            step(range, state);
        }

        bool Keep(Range range)
        {
            if (range.StartContainer.NodeDocument != this)
            {
                return false;
            }

            live.Add(range);
            return true;
        }
    }

    /// <summary>The DOM standard's "signal slots": the slots whose assigned nodes changed, fired as slotchange.</summary>
    internal List<SlotElement> SignalSlots { get; } = [];

    /// <summary>
    /// Called when a slot joins the signal slots and none were pending: the script layer queues a mutation observer
    /// microtask that calls <see cref="FireSlotChanges"/>.
    /// </summary>
    public Action? SlotChangeNeeded { get; set; }

    /// <summary>Fires slotchange (bubbling) at every signalled slot, in order, and empties the list.</summary>
    public void FireSlotChanges()
    {
        var slots = SignalSlots.ToArray();
        SignalSlots.Clear();
        foreach (var slot in slots)
        {
            slot.DispatchEvent(new Event("slotchange") { Bubbles = true, IsTrusted = true });
        }
    }

    private Document CreateTemplateContentsOwner()
    {
        if (IsTemplateContentsOwner)
        {
            return this;
        }

        var owner = new Document(Url, ContentType) { IsTemplateContentsOwner = true };
        owner._templateContentsOwner = owner;
        return owner;
    }

    private Element? FindHtmlChildOfRoot(string localName, string? alternative)
    {
        var root = DocumentElement;
        if (root is null || !root.IsHtml || root.LocalName != HtmlNames.Html)
        {
            return null;
        }

        for (var child = root.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && (child.LocalName == localName || child.LocalName == alternative))
            {
                return child;
            }
        }

        return null;
    }

    private static Element? FindFirstElement(Node parent, string localName)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.IsHtml && element.LocalName == localName)
                {
                    return element;
                }

                if (FindFirstElement(element, localName) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static string StripAndCollapseAsciiWhitespace(string value)
    {
        var parts = value.Split(NameValidation.AsciiWhitespace, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    // True if a precedes b in tree order (both connected in this document).
    private static bool Precedes(Node a, Node b)
    {
        var pathA = AncestorPath(a);
        var pathB = AncestorPath(b);
        var i = 0;
        while (i < pathA.Count && i < pathB.Count && pathA[i] == pathB[i])
        {
            i++;
        }

        if (i == pathA.Count)
        {
            return true; // a is an ancestor of b
        }

        if (i == pathB.Count)
        {
            return false;
        }

        for (var sibling = pathA[i].NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling == pathB[i])
            {
                return true;
            }
        }

        return false;
    }

    private static List<Node> AncestorPath(Node node)
    {
        var path = new List<Node>();
        for (var current = node; current is not null; current = current.ParentNode)
        {
            path.Add(current);
        }

        path.Reverse();
        return path;
    }
}

/// <summary>A doctype node.</summary>
public sealed class DocumentType : Node
{
    internal DocumentType(Document document, string name, string publicId, string systemId)
        : base(document, NodeType.DocumentType)
    {
        Name = name;
        PublicId = publicId;
        SystemId = systemId;
    }

    public override string NodeName => Name;

    public override string? TextContent
    {
        get => null;
        set { }
    }

    public string Name { get; }

    public string PublicId { get; }

    public string SystemId { get; }
}

/// <summary>A document fragment; inserting it moves its children.</summary>
public class DocumentFragment : Node
{
    internal DocumentFragment(Document document) : base(document, NodeType.DocumentFragment)
    {
    }

    public override string NodeName => "#document-fragment";
}
