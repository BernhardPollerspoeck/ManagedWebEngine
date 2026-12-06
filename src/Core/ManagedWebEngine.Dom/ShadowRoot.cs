namespace ManagedWebEngine.Dom;

/// <summary>The mode of a shadow root (DOM standard): a closed one is hidden from script outside it.</summary>
public enum ShadowRootMode : byte
{
    Open,
    Closed,
}

/// <summary>How a shadow root's slots get their slottables: by name (the slot attribute) or by <c>slot.assign()</c>.</summary>
public enum SlotAssignmentMode : byte
{
    Named,
    Manual,
}

/// <summary>
/// A shadow root (DOM standard 4.8): a document fragment attached to its <see cref="Host"/>, the root of a shadow tree.
/// Its children replace the host's children in the flat tree; the host's children appear where they are slotted.
/// </summary>
public sealed class ShadowRoot : DocumentFragment
{
    private IReadOnlyList<ConstructedStyleSheet> _adoptedStyleSheets = [];

    internal ShadowRoot(Element host, ShadowRootMode mode, bool delegatesFocus, SlotAssignmentMode slotAssignment, bool clonable, bool serializable)
        : base(host.NodeDocument)
    {
        Host = host;
        Mode = mode;
        DelegatesFocus = delegatesFocus;
        SlotAssignment = slotAssignment;
        Clonable = clonable;
        Serializable = serializable;
    }

    public Element Host { get; }

    public ShadowRootMode Mode { get; }

    public bool DelegatesFocus { get; }

    public SlotAssignmentMode SlotAssignment { get; }

    /// <summary>The clonable flag: <c>cloneNode</c> on the host clones this shadow root with its children.</summary>
    public bool Clonable { get; }

    /// <summary>The serializable flag: <c>getHTML({serializableShadowRoots: true})</c> serializes this shadow root.</summary>
    public bool Serializable { get; }

    /// <summary>
    /// The declarative flag: the parser attached this root for a <c>&lt;template shadowrootmode&gt;</c>. A later
    /// <c>attachShadow</c> of the same mode empties it, clears the flag and returns it.
    /// </summary>
    public bool IsDeclarative { get; internal set; }

    /// <summary>
    /// The shadow root was attached to a custom element while its constructor ran or later, so the element's
    /// ElementInternals hands it out (internals.shadowRoot, #1307).
    /// </summary>
    public bool AvailableToElementInternals { get; set; }

    /// <summary>
    /// The constructed style sheets adopted by this shadow root (CSSOM <c>adoptedStyleSheets</c>), after its own
    /// <c>&lt;style&gt;</c> and <c>&lt;link&gt;</c> sheets in the cascade.
    /// </summary>
    public IReadOnlyList<ConstructedStyleSheet> AdoptedStyleSheets
    {
        get => _adoptedStyleSheets;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            NodeDocument.VerifyAccess();
            foreach (var sheet in _adoptedStyleSheets)
            {
                sheet.Adopters.Remove(this);
            }

            _adoptedStyleSheets = [.. value];
            foreach (var sheet in _adoptedStyleSheets)
            {
                sheet.Adopters.Add(this);
            }

            MarkStyleSheetsDirty();
        }
    }


    /// <summary>The first element with the id in this shadow tree, in tree order.</summary>
    public Element? GetElementById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id.Length == 0 ? null : FindById(this, id);
    }

    /// <summary>
    /// The shadow root's style sheets may have changed (a style or link element inside it, a loaded linked sheet, its adopted
    /// sheets): it joins the document's list that Core collects again before the next style update.
    /// </summary>
    public void MarkStyleSheetsDirty()
    {
        NodeDocument.ShadowRootsWithDirtySheets.Add(this);
        Host.MarkSubtreeStyleDirty();
        NodeDocument.MarkLayoutDirty();
    }

    private static Element? FindById(Node parent, string id)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.Id == id)
                {
                    return element;
                }

                if (FindById(element, id) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }
}

/// <summary>
/// A constructed style sheet (CSSOM <c>new CSSStyleSheet()</c>): its text, replaced by <c>replace</c>/<c>replaceSync</c>.
/// The DOM keeps only the text; Core parses it for the shadow roots that adopt it.
/// </summary>
public sealed class ConstructedStyleSheet
{
    private string _text = string.Empty;

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _text = value;
            Version++;
            foreach (var root in Adopters)
            {
                root.MarkStyleSheetsDirty();
            }
        }
    }

    /// <summary>The shadow roots that adopt this sheet.</summary>
    internal List<ShadowRoot> Adopters { get; } = [];

    /// <summary>Counts the replacements of <see cref="Text"/>.</summary>
    public int Version { get; private set; }

    /// <summary>The engine's parsed sheet for <see cref="Version"/>; opaque to the DOM.</summary>
    public object? EngineData { get; set; }

    /// <summary>The script binding's wrapper of this sheet, as <see cref="EventTarget.ScriptWrapper"/>.</summary>
    public object? ScriptWrapper { get; set; }
}

/// <summary>
/// &lt;slot&gt; in the HTML namespace: in a shadow tree it shows the host's children assigned to it (its assigned nodes),
/// or its own children as fallback when none are.
/// </summary>
public sealed class SlotElement : Element
{
    private List<Node> _assignedNodes = [];

    internal SlotElement(Document document, string? prefix)
        : base(document, Namespaces.Html, prefix, HtmlNames.Slot)
    {
    }

    /// <summary>The slot's name: its name attribute, empty for the default slot.</summary>
    public string SlotName => GetAttribute("name") ?? string.Empty;

    /// <summary>The slottables assigned to this slot (DOM standard "assigned nodes"), in assignment order.</summary>
    public IReadOnlyList<Node> AssignedNodes => _assignedNodes;

    /// <summary>The nodes given to <see cref="Assign"/> (manual slot assignment), whether or not they are slotted.</summary>
    internal List<Node> ManuallyAssignedNodes { get; } = [];

    /// <summary>
    /// The DOM standard's "find flattened slottables": the assigned nodes, with assigned slots replaced by their own
    /// flattened slottables; a slot without assigned nodes contributes its fallback children.
    /// </summary>
    public IReadOnlyList<Node> FlattenedAssignedNodes()
    {
        var result = new List<Node>();
        if (GetRoot() is not Dom.ShadowRoot)
        {
            return result;
        }

        var slottables = _assignedNodes.Count > 0 ? _assignedNodes : FallbackSlottables();
        foreach (var node in slottables)
        {
            if (node is SlotElement { } inner && inner.GetRoot() is Dom.ShadowRoot)
            {
                result.AddRange(inner.FlattenedAssignedNodes());
            }
            else
            {
                result.Add(node);
            }
        }

        return result;
    }

    /// <summary>
    /// <c>slot.assign(...nodes)</c>: the manually assigned nodes become <paramref name="nodes"/> (each taken from the slot it
    /// was given to before), then the slots of the tree are assigned again.
    /// </summary>
    public void Assign(IReadOnlyList<Node> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        NodeDocument.VerifyAccess();
        foreach (var node in ManuallyAssignedNodes)
        {
            node.ManualSlot = null;
        }

        ManuallyAssignedNodes.Clear();
        foreach (var node in nodes)
        {
            if (node is not (Element or Text) || ManuallyAssignedNodes.Contains(node))
            {
                continue;
            }

            if (node.ManualSlot is { } previous && previous != this)
            {
                previous.ManuallyAssignedNodes.Remove(node);
                if (previous.GetRoot() is Dom.ShadowRoot previousRoot)
                {
                    SlotAssignment.AssignSlottablesForTree(previousRoot);
                }
            }

            node.ManualSlot = this;
            ManuallyAssignedNodes.Add(node);
        }

        if (GetRoot() is Dom.ShadowRoot root)
        {
            SlotAssignment.AssignSlottablesForTree(root);
        }
    }

    internal void SetAssignedNodes(List<Node> nodes) => _assignedNodes = nodes;

    private List<Node> FallbackSlottables()
    {
        var result = new List<Node>();
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element or Text)
            {
                result.Add(child);
            }
        }

        return result;
    }
}

/// <summary>The DOM standard's slot assignment (4.2.2.3, 4.2.2.4) and "signal a slot change".</summary>
internal static class SlotAssignment
{
    /// <summary>
    /// "Assign slottables for a tree": every slot of the shadow tree gets its slottables (named or manual); a slot whose
    /// assigned nodes change is signalled (slotchange), and every slottable whose slot changed is restyled and laid out.
    /// </summary>
    public static void AssignSlottablesForTree(ShadowRoot root)
    {
        var host = root.Host;
        var slots = new List<SlotElement>();
        CollectSlots(root, slots);
        var newSlotOf = new Dictionary<Node, SlotElement>();
        foreach (var slot in slots)
        {
            var slottables = FindSlottables(slot, root, slots);
            foreach (var slottable in slottables)
            {
                newSlotOf[slottable] = slot;
            }

            if (!slottables.SequenceEqual(slot.AssignedNodes))
            {
                slot.SetAssignedNodes(slottables);
                slot.MarkSubtreeStyleDirty();
                SignalSlotChange(slot);
            }
        }

        for (var child = host.FirstChild; child is not null; child = child.NextSibling)
        {
            var slot = newSlotOf.GetValueOrDefault(child);
            if (child.AssignedSlot != slot)
            {
                if (child.AssignedSlot is { } old)
                {
                    old.MarkSubtreeStyleDirty();
                }

                child.AssignedSlot = slot;
                child.MarkSubtreeStyleDirty();
            }
        }

        host.MarkSubtreeStyleDirty();
        host.NodeDocument.MarkLayoutDirty();
    }

    /// <summary>A node that was a host's child and left it: it is no longer slotted.</summary>
    public static void Unassign(Node node)
    {
        if (node.AssignedSlot is { } slot)
        {
            node.AssignedSlot = null;
            slot.MarkSubtreeStyleDirty();
        }
    }

    // "Find slottables": the host's children whose slot (by name, or manual) is this slot.
    private static List<Node> FindSlottables(SlotElement slot, ShadowRoot root, List<SlotElement> slots)
    {
        var result = new List<Node>();
        var host = root.Host;
        if (root.SlotAssignment == SlotAssignmentMode.Manual)
        {
            foreach (var node in slot.ManuallyAssignedNodes)
            {
                if (node.ParentNode == host)
                {
                    result.Add(node);
                }
            }

            return result;
        }

        var name = slot.SlotName;
        for (var child = host.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not (Element or Text))
            {
                continue;
            }

            var wanted = child is Element element ? element.GetAttribute("slot") ?? string.Empty : string.Empty;
            if (wanted == name && FirstSlotNamed(slots, name) == slot)
            {
                result.Add(child);
            }
        }

        return result;
    }

    private static SlotElement? FirstSlotNamed(List<SlotElement> slots, string name)
    {
        foreach (var slot in slots)
        {
            if (slot.SlotName == name)
            {
                return slot;
            }
        }

        return null;
    }

    private static void CollectSlots(Node parent, List<SlotElement> slots)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is SlotElement slot)
            {
                slots.Add(slot);
            }

            if (child.HasChildNodes)
            {
                CollectSlots(child, slots);
            }
        }
    }

    public static bool ContainsSlot(Node node)
    {
        if (node is SlotElement)
        {
            return true;
        }

        for (var child = node.FirstChild; child is not null; child = child.NextSibling)
        {
            if (ContainsSlot(child))
            {
                return true;
            }
        }

        return false;
    }

    // "Signal a slot change": the slot joins the document's signal slots, fired as slotchange in the next mutation observer
    // microtask (the script layer queues it through Document.SlotChangeNeeded).
    private static void SignalSlotChange(SlotElement slot)
    {
        var document = slot.NodeDocument;
        if (document.SignalSlots.Contains(slot))
        {
            return;
        }

        document.SignalSlots.Add(slot);
        if (document.SignalSlots.Count == 1)
        {
            document.SlotChangeNeeded?.Invoke();
        }
    }
}
