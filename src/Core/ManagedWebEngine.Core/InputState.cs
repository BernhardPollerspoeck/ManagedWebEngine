using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core;

/// <summary>
/// The element state that input drives (design 9.7): the hover chain from pointer moves, the active chain while the left
/// button is pressed, and the focus from clicks and Tab. Writes <see cref="Element.State"/>; the DOM's dirty flags then
/// bring the restyle and the new frame. One per document, engine thread.
/// </summary>
internal sealed class InputState
{
    private readonly List<Element> _hovered = [];
    private readonly List<Element> _active = [];
    private readonly List<Element> _focusWithin = [];

    /// <summary>The element with the focus; null if none (the document itself).</summary>
    public Element? Focused { get; private set; }

    /// <summary>
    /// The focused text control the user changed since it got the focus: change fires at it when it loses the focus (HTML
    /// 4.10.5.5), before blur.
    /// </summary>
    public Element? EditedControl { get; set; }

    /// <summary>The pointer is over <paramref name="target"/> (null: over nothing or outside the page): it and its ancestors hover.</summary>
    public void Hover(Node? target) => SetChain(_hovered, target, ElementState.Hover);

    /// <summary>
    /// The left button went down over <paramref name="target"/>: it and its ancestors become active, and the focus moves
    /// to its nearest focusable ancestor (or away, if there is none). Focus from the pointer is not focus-visible, except on
    /// a text control, which takes keyboard input (CSS Selectors 4, :focus-visible heuristics).
    /// </summary>
    /// <param name="focus">False if the mousedown was canceled: the press activates but does not move the focus.</param>
    public void Press(Node? target, bool focus = true)
    {
        SetChain(_active, target, ElementState.Active);
        if (!focus)
        {
            return;
        }

        Element? focusable = null;
        // Along the flat tree (a slotted node's slot, a shadow tree's host). A shadow host with delegatesFocus hands the focus
        // to the first focusable element of its shadow tree (HTML "focus delegate").
        for (var current = target; current is not null && focusable is null; current = current.FlatTreeParent ?? current.ParentNode)
        {
            if (current is Element element && IsFocusable(element))
            {
                focusable = element;
            }
            else if (current is Element { ShadowRoot: { DelegatesFocus: true } shadow })
            {
                focusable = FirstFocusable(shadow);
            }
        }

        // An editing host takes keyboard input like a text control (#1385).
        Focus(focusable, visible: focusable is not null && (TextFields.IsTextControl(focusable) || ContentEditable.IsEditingHost(focusable)));
    }

    /// <summary>The left button went up, or the pointer left the page: nothing is active any more.</summary>
    public void Release() => SetChain(_active, null, ElementState.Active);

    /// <summary>
    /// Tab (or Shift+Tab when <paramref name="backwards"/>): the focus moves to the next (previous) element of the sequential
    /// focus order (HTML 6.6.3: elements with a positive tabindex first, ascending, then those with 0 or none; ties in tree
    /// order), wrapping around at the end. Focus from the keyboard is focus-visible.
    /// </summary>
    public void MoveFocus(Document document, bool backwards)
    {
        var tabbable = new List<Element>();
        CollectTabbable(document, tabbable);
        // OrderBy is stable, so equal tabindex values keep their tree order.
        var order = tabbable.OrderBy(e => TabIndex(e) is { } index and > 0 ? index : int.MaxValue).ToList();
        if (order.Count == 0)
        {
            return;
        }

        // Without a focus, or from an element outside the order (tabindex="-1"), Tab starts at the first, Shift+Tab at the last.
        var index = Focused is null ? -1 : order.IndexOf(Focused);
        var next = index < 0
            ? (backwards ? order.Count - 1 : 0)
            : (index + (backwards ? order.Count - 1 : 1)) % order.Count;
        Focus(order[next], visible: true);
    }

    /// <summary>
    /// Focusable (HTML 6.6.3, the part M1 needs): a and area with href, form controls that are not disabled (input
    /// except type=hidden, button, select, textarea), an open dialog, an editing host, and every element with a valid tabindex;
    /// never an inert one.
    /// </summary>
    internal static bool IsFocusable(Element element)
    {
        // Inert elements (the inert attribute, or outside an open modal dialog; #1236) take no focus.
        if (Document.IsInert(element))
        {
            return false;
        }

        // A disabled form-associated custom element takes no focus, not even with a tabindex (#1307).
        if (FormValidation.IsFormAssociatedCustomElement(element) && FormValidation.IsDisabled(element))
        {
            return false;
        }

        if (TabIndex(element) is not null)
        {
            return true;
        }

        // An editing host (contenteditable, #1385) takes the focus by click and Tab.
        if (ContentEditable.IsEditingHost(element))
        {
            return true;
        }

        if (!element.IsHtml)
        {
            return false;
        }

        return element.LocalName switch
        {
            HtmlNames.A or HtmlNames.Area => element.HasAttribute(AttributeNames.Href),
            "input" => !element.HasAttribute("disabled")
                && !string.Equals(element.GetAttribute("type")?.Trim(), "hidden", StringComparison.OrdinalIgnoreCase),
            "button" or "select" or "textarea" => !element.HasAttribute("disabled"),
            "summary" => Details.IsSummary(element),
            // A dialog takes the focus of its focusing steps when nothing inside it can (#1236).
            "dialog" => element.HasAttribute("open"),
            _ => false,
        };
    }

    /// <summary>Moves the focus to <paramref name="element"/> if it is focusable (an accessibility action).</summary>
    public void FocusElement(Element element, bool visible)
    {
        if (IsFocusable(element))
        {
            Focus(element, visible);
        }
        else if (element.ShadowRoot is { DelegatesFocus: true } shadow && FirstFocusable(shadow) is { } focusDelegate)
        {
            // A shadow host with delegatesFocus hands the focus to its focus delegate, as a click on it does: the label of a
            // form-associated custom element, or its validation at submission (#1307).
            Focus(focusDelegate, visible);
        }
    }

    /// <summary>Moves the focus to <paramref name="element"/> (null: to the document), e.g. for autofocus.</summary>
    /// <remarks>
    /// A change of the focused element fires blur and focusout at the old one, then focus and focusin at the new one
    /// (UI Events focus event order), each with the other as relatedTarget.
    /// </remarks>
    internal void Focus(Element? element, bool visible)
    {
        var old = Focused;
        if (old is not null && old != element)
        {
            old.SetState(ElementState.Focus | ElementState.FocusVisible, on: false);
        }

        Focused = element;
        if (element is not null)
        {
            element.SetState(ElementState.Focus, on: true);
            element.SetState(ElementState.FocusVisible, visible);
        }

        SetChain(_focusWithin, element, ElementState.FocusWithin);
        if (old == element)
        {
            return;
        }

        if (old is not null && old == EditedControl)
        {
            EditedControl = null;
            old.DispatchEvent(new Event("change") { Bubbles = true, IsTrusted = true });
        }

        if (old is not null)
        {
            old.DispatchEvent(new FocusEvent("blur") { RelatedTarget = element, View = old.NodeDocument.DefaultView, IsTrusted = true, Composed = true });
            old.DispatchEvent(new FocusEvent("focusout")
            {
                Bubbles = true, RelatedTarget = element, View = old.NodeDocument.DefaultView, IsTrusted = true, Composed = true,
            });
        }

        if (element is not null)
        {
            element.DispatchEvent(new FocusEvent("focus") { RelatedTarget = old, View = element.NodeDocument.DefaultView, IsTrusted = true, Composed = true });
            element.DispatchEvent(new FocusEvent("focusin")
            {
                Bubbles = true, RelatedTarget = old, View = element.NodeDocument.DefaultView, IsTrusted = true, Composed = true,
            });
        }
    }

    // The chain is the target's element (the parent of a text node) and its ancestor elements. Elements that stay in the
    // chain keep their state untouched, so only the ones that enter or leave it get restyled.
    private static void SetChain(List<Element> chain, Node? target, ElementState state)
    {
        var next = new List<Element>();
        for (var current = target; current is not null; current = current.FlatTreeParent ?? current.ParentNode)
        {
            if (current is Element element)
            {
                next.Add(element);
            }
        }

        foreach (var element in chain)
        {
            if (!next.Contains(element))
            {
                element.SetState(state, on: false);
            }
        }

        foreach (var element in next)
        {
            element.SetState(state, on: true);
        }

        chain.Clear();
        chain.AddRange(next);
    }

    // Sequentially focusable: focusable, tabindex not negative, and rendered (no display: none on it or an ancestor, not
    // in the hidden part of a closed details element).
    private static void CollectTabbable(Node parent, List<Element> order)
    {
        var closedDetails = parent is Element { IsHtml: true, LocalName: "details" } details && !details.HasAttribute("open");
        var shown = closedDetails ? Details.SummaryOf((Element)parent) : null;
        foreach (var child in parent.FlatTreeChildren)
        {
            if (child is not Element element || ElementStyle.Of(element)?.Style.Display == Display.None
                || (closedDetails && element != shown))
            {
                continue;
            }

            if (IsFocusable(element) && TabIndex(element) is null or >= 0)
            {
                order.Add(element);
            }

            CollectTabbable(element, order);
        }
    }

    private static Element? FirstFocusable(Node parent)
    {
        foreach (var child in parent.FlatTreeChildren)
        {
            if (child is Element element && (IsFocusable(element) ? element : FirstFocusable(element)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static int? TabIndex(Element element) =>
        element.GetAttribute("tabindex") is { } text && int.TryParse(text.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
