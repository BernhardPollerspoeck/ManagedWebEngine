using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The engine-neutral tables and steps of custom elements and ElementInternals (HTML 4.13, #1572), which both engines bind:
/// the elements a customized built-in element may extend, the callbacks a definition reads, the tree walk of the reactions,
/// the ARIAMixin properties of ElementInternals, the ValidityStateFlags members and the validation rules of a
/// form-associated custom element.
/// </summary>
public static class CustomElementRules
{
    // The HTML elements with an own interface (HTML's element index; an unknown name would be HTMLUnknownElement): what a
    // customized built-in element may extend.
    private static readonly HashSet<string> ExtendableElements = new(StringComparer.Ordinal)
    {
        "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br",
        "button", "canvas", "caption", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn",
        "dialog", "div", "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3",
        "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label",
        "legend", "li", "link", "main", "map", "mark", "menu", "meta", "meter", "nav", "noscript", "object", "ol",
        "optgroup", "option", "output", "p", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s", "samp", "script",
        "search", "section", "select", "slot", "small", "source", "span", "strong", "style", "sub", "summary", "sup",
        "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "track", "u", "ul",
        "var", "video", "wbr", "acronym", "basefont", "big", "center", "dir", "font", "frame", "frameset", "listing",
        "marquee", "nobr", "noembed", "noframes", "plaintext", "rb", "rtc", "strike", "tt", "xmp", "param",
    };

    /// <summary>Whether define's <c>extends</c> names an element a customized built-in element may extend.</summary>
    public static bool IsExtendableElement(string localName) =>
        !Element.IsValidCustomElementName(localName) && ExtendableElements.Contains(localName);

    /// <summary>The lifecycle callbacks define reads from the prototype (HTML 4.13.4, element definition step 14.4).</summary>
    public static IReadOnlyList<string> LifecycleCallbacks { get; } =
        ["connectedCallback", "disconnectedCallback", "adoptedCallback", "attributeChangedCallback"];

    /// <summary>The callbacks define reads in addition for a form-associated class (step 14.11).</summary>
    public static IReadOnlyList<string> FormCallbacks { get; } =
        ["formAssociatedCallback", "formResetCallback", "formDisabledCallback", "formStateRestoreCallback"];

    /// <summary>The ARIAMixin string attributes (ARIA 1.2, 10.1) of ElementInternals.</summary>
    public static IReadOnlyList<string> AriaProperties { get; } =
    [
        "ariaAtomic", "ariaAutoComplete", "ariaBrailleLabel", "ariaBrailleRoleDescription", "ariaBusy", "ariaChecked",
        "ariaColCount", "ariaColIndex", "ariaColIndexText", "ariaColSpan", "ariaCurrent", "ariaDescription", "ariaDisabled",
        "ariaExpanded", "ariaHasPopup", "ariaHidden", "ariaInvalid", "ariaKeyShortcuts", "ariaLabel", "ariaLevel", "ariaLive",
        "ariaModal", "ariaMultiLine", "ariaMultiSelectable", "ariaOrientation", "ariaPlaceholder", "ariaPosInSet",
        "ariaPressed", "ariaReadOnly", "ariaRelevant", "ariaRequired", "ariaRoleDescription", "ariaRowCount", "ariaRowIndex",
        "ariaRowIndexText", "ariaRowSpan", "ariaSelected", "ariaSetSize", "ariaSort", "ariaValueMax", "ariaValueMin",
        "ariaValueNow", "ariaValueText",
    ];

    /// <summary>The content attribute of an ARIAMixin property: ariaChecked is aria-checked.</summary>
    public static string AriaAttribute(string property) => "aria-" + property[4..].ToLowerInvariant();

    /// <summary>The ARIAMixin element reference attributes: kept as set, not read by the accessibility tree.</summary>
    public static IReadOnlyList<string> AriaElementProperties { get; } =
    [
        "ariaActiveDescendantElement", "ariaControlsElements", "ariaDescribedByElements", "ariaDetailsElements",
        "ariaErrorMessageElements", "ariaFlowToElements", "ariaLabelledByElements", "ariaOwnsElements",
    ];

    /// <summary>The ValidityStateFlags members in their order, with the flag each sets.</summary>
    public static IReadOnlyList<(string Name, ValidityFlags Flag)> ValidityMembers { get; } =
    [
        ("valueMissing", ValidityFlags.ValueMissing), ("typeMismatch", ValidityFlags.TypeMismatch),
        ("patternMismatch", ValidityFlags.PatternMismatch), ("tooLong", ValidityFlags.TooLong), ("tooShort", ValidityFlags.TooShort),
        ("rangeUnderflow", ValidityFlags.RangeUnderflow), ("rangeOverflow", ValidityFlags.RangeOverflow),
        ("stepMismatch", ValidityFlags.StepMismatch), ("badInput", ValidityFlags.BadInput), ("customError", ValidityFlags.CustomError),
    ];

    /// <summary>setValidity's message with its newlines normalized (CRLF and CR become LF).</summary>
    public static string ValidationMessage(string message) => message.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>The inclusive descendant elements of <paramref name="root"/> in tree order (a snapshot, so callers may mutate).</summary>
    public static List<Element> InclusiveDescendantElements(Node root)
    {
        var elements = new List<Element>();
        var node = root;
        while (node is not null)
        {
            if (node is Element element)
            {
                elements.Add(element);
            }

            if (node.FirstChild is { } first)
            {
                node = first;
                continue;
            }

            while (node is not null && node != root && node.NextSibling is null)
            {
                node = node.ParentNode;
            }

            node = node is null || node == root ? null : node.NextSibling;
        }

        return elements;
    }

    /// <summary>Whether <paramref name="node"/> is a shadow-including inclusive descendant of <paramref name="ancestor"/> (setValidity's anchor).</summary>
    public static bool IsShadowIncludingInclusiveDescendant(Node node, Element ancestor)
    {
        for (Node? current = node; current is not null; current = current is ShadowRoot shadow ? shadow.Host : current.ParentNode)
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A form-associated custom element is a candidate for constraint validation: not disabled, not readonly, not in a datalist.</summary>
    public static bool IsValidationCandidate(Element element)
    {
        if (FormValidation.IsDisabled(element) || element.HasAttribute("readonly"))
        {
            return false;
        }

        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.IsHtml && ancestor.LocalName == "datalist")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The labels of a form-associated custom element (internals.labels) in tree order.</summary>
    public static List<Element> Labels(Element element) =>
        [.. FormValidation.Descendants(element.GetRootNode(false)).Where(e => e.IsHtml && e.LocalName == "label" && FormValidation.LabeledControl(e) == element)];

    /// <summary>
    /// checkValidity and reportValidity of ElementInternals after the candidate check: fires a cancelable invalid at the
    /// element and, for reportValidity, focuses the anchor (or the element; a shadow host with delegatesFocus hands it to its
    /// first focusable element). False: invalid; true: valid or no candidate.
    /// </summary>
    public static bool CheckValidity(Element target, bool report)
    {
        if (!IsValidationCandidate(target) || target.Internals!.Validity == ValidityFlags.None)
        {
            return true;
        }

        var notCanceled = target.DispatchEvent(new Event("invalid") { Cancelable = true });
        if (report && notCanceled && target.IsConnected)
        {
            var focus = target.Internals.ValidationAnchor ?? target;
            var document = focus.NodeDocument;
            if (document.IsFocusable?.Invoke(focus) != true && focus.ShadowRoot is { DelegatesFocus: true } shadow)
            {
                focus = FormValidation.Descendants(shadow).FirstOrDefault(e => document.IsFocusable?.Invoke(e) == true) ?? focus;
            }

            if (document.IsFocusable?.Invoke(focus) == true)
            {
                document.FocusRequested?.Invoke(focus);
            }
        }

        return false;
    }
}
