using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Dom;

/// <summary>The beforetoggle and toggle events of popovers (HTML 6.12; #1236): "open" or "closed".</summary>
public class ToggleEvent(string type) : Event(type)
{
    public string OldState { get; init; } = string.Empty;

    public string NewState { get; init; } = string.Empty;
}

/// <summary>
/// The dialog element (HTML 4.11.4; #1236): show, showModal, close and requestClose, its return value, and the cancel and
/// close events. A modal dialog goes into the document's top layer and blocks the rest of the document
/// (<see cref="Document.IsInert"/>). The events fire at once, after the state has changed.
/// </summary>
public static class Dialogs
{
    private static readonly ConditionalWeakTable<Element, DialogData> Data = new();

    private sealed class DialogData
    {
        public string ReturnValue { get; set; } = string.Empty;

        public Element? PreviouslyFocused { get; set; }
    }

    public static bool IsDialog(Element element) => element.IsHtml && element.LocalName == "dialog";

    public static bool IsOpen(Element dialog) => dialog.HasAttribute("open");

    public static bool IsModal(Element dialog) => (dialog.State & ElementState.Modal) != 0;

    public static string ReturnValue(Element dialog) => Data.GetOrCreateValue(dialog).ReturnValue;

    public static void SetReturnValue(Element dialog, string value) => Data.GetOrCreateValue(dialog).ReturnValue = value;

    /// <summary>show(): opens the dialog non-modal, in place.</summary>
    public static void Show(Element dialog)
    {
        if (IsOpen(dialog))
        {
            if (IsModal(dialog))
            {
                throw new DomException("InvalidStateError", "The dialog is already open as a modal dialog.");
            }

            return;
        }

        if (Popovers.IsShowing(dialog))
        {
            throw new DomException("InvalidStateError", "The dialog is a showing popover.");
        }

        dialog.SetAttribute("open", string.Empty);
        var document = dialog.NodeDocument;
        Data.GetOrCreateValue(dialog).PreviouslyFocused = document.FocusedElement?.Invoke();
        Popovers.HideAllUntil(document, Popovers.NearestShowingAncestor(dialog, null));
        FocusInside(dialog);
    }

    /// <summary>showModal(): opens the dialog in the top layer, with its ::backdrop, and makes the rest of the document inert.</summary>
    public static void ShowModal(Element dialog)
    {
        if (IsOpen(dialog))
        {
            if (!IsModal(dialog))
            {
                throw new DomException("InvalidStateError", "The dialog is already open as a non-modal dialog.");
            }

            return;
        }

        if (!dialog.IsConnected)
        {
            throw new DomException("InvalidStateError", "The dialog is not connected.");
        }

        if (Popovers.IsShowing(dialog))
        {
            throw new DomException("InvalidStateError", "The dialog is a showing popover.");
        }

        var document = dialog.NodeDocument;
        dialog.SetAttribute("open", string.Empty);
        dialog.SetState(ElementState.Modal, on: true);
        Data.GetOrCreateValue(dialog).PreviouslyFocused = document.FocusedElement?.Invoke();
        Popovers.HideAllUntil(document, null);
        document.AddToTopLayer(dialog);
        FocusInside(dialog);
    }

    /// <summary>close(result): closes the dialog, sets the return value when one is given, gives the focus back and fires close.</summary>
    public static void Close(Element dialog, string? result)
    {
        if (!IsOpen(dialog))
        {
            return;
        }

        var document = dialog.NodeDocument;
        var wasModal = IsModal(dialog);
        dialog.RemoveAttribute("open");
        dialog.SetState(ElementState.Modal, on: false);
        document.RemoveFromTopLayer(dialog);
        var data = Data.GetOrCreateValue(dialog);
        if (result is not null)
        {
            data.ReturnValue = result;
        }

        // The focus returns to where it was when the focus is inside the dialog (or the dialog was modal).
        var previous = data.PreviouslyFocused;
        data.PreviouslyFocused = null;
        var focused = document.FocusedElement?.Invoke();
        if ((wasModal || (focused is not null && dialog.Contains(focused))) && previous is { IsConnected: true })
        {
            document.FocusRequested?.Invoke(previous);
        }
        else if (focused is not null && dialog.Contains(focused))
        {
            document.FocusRequested?.Invoke(null);
        }

        dialog.DispatchEvent(new Event("close") { IsTrusted = true });
    }

    /// <summary>requestClose(result) and Esc: fires a cancelable cancel event, then closes unless it was canceled.</summary>
    public static void RequestClose(Element dialog, string? result)
    {
        if (!IsOpen(dialog))
        {
            return;
        }

        if (!dialog.DispatchEvent(new Event("cancel") { Cancelable = true, IsTrusted = true }))
        {
            return;
        }

        Close(dialog, result);
    }

    /// <summary>
    /// The dialog focusing steps (HTML 4.11.4.3, simplified): the first focusable descendant with autofocus, else the
    /// first focusable descendant, else the dialog itself.
    /// </summary>
    private static void FocusInside(Element dialog)
    {
        var document = dialog.NodeDocument;
        if (document.FocusRequested is not { } focus || document.IsFocusable is not { } focusable)
        {
            return;
        }

        Element? first = null;
        foreach (var element in Descendants(dialog))
        {
            if (!focusable(element))
            {
                continue;
            }

            if (element.HasAttribute("autofocus"))
            {
                focus(element);
                return;
            }

            first ??= element;
        }

        focus(first ?? dialog);
    }

    internal static IEnumerable<Element> Descendants(Node parent)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                yield return element;
                foreach (var inner in Descendants(element))
                {
                    yield return inner;
                }
            }
        }
    }
}

/// <summary>
/// The popover attribute (HTML 6.12; #1236): auto popovers light-dismiss and close the other auto popovers that are not
/// their ancestors; manual popovers stay open until hidden. A showing popover is in the top layer and matches :popover-open.
/// hint popovers are out of scope and behave as manual.
/// </summary>
public static class Popovers
{
    private static readonly ConditionalWeakTable<Document, List<Element>> AutoStacks = new();
    private static readonly ConditionalWeakTable<Element, Element> Invokers = new();
    private static readonly ConditionalWeakTable<Element, Element> PreviouslyFocused = new();

    /// <summary>The popover state of the attribute: "auto", "manual" or null (no popover).</summary>
    public static string? State(Element element)
    {
        if (!element.IsHtml || element.GetAttribute("popover") is not { } value)
        {
            return null;
        }

        return value.Length == 0 || value.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "auto" : "manual";
    }

    public static bool IsShowing(Element element) => (element.State & ElementState.PopoverOpen) != 0;

    /// <summary>The auto popovers that show, the last one on top.</summary>
    public static IReadOnlyList<Element> AutoStack(Document document) => AutoStacks.GetOrCreateValue(document);

    /// <summary>showPopover(): shows the popover; <paramref name="invoker"/> is the button that showed it, if any.</summary>
    public static void Show(Element element, Element? invoker = null)
    {
        if (!Check(element, expectShowing: false))
        {
            return;
        }

        var before = new ToggleEvent("beforetoggle") { Cancelable = true, IsTrusted = true, OldState = "closed", NewState = "open" };
        if (!element.DispatchEvent(before) || !Check(element, expectShowing: false))
        {
            return;
        }

        var document = element.NodeDocument;
        if (invoker is not null)
        {
            Invokers.AddOrUpdate(element, invoker);
        }

        if (State(element) == "auto")
        {
            HideAllUntil(document, NearestShowingAncestor(element, invoker));
            AutoStacks.GetOrCreateValue(document).Add(element);
        }

        if (document.FocusedElement?.Invoke() is { } focused)
        {
            PreviouslyFocused.AddOrUpdate(element, focused);
        }

        element.SetState(ElementState.PopoverOpen, on: true);
        document.AddToTopLayer(element);
        // The popover focusing steps: only an autofocus descendant (or the popover itself with autofocus) takes the focus.
        if (document.FocusRequested is { } focus && document.IsFocusable is { } focusable)
        {
            var target = element.HasAttribute("autofocus") && focusable(element) ? element
                : Dialogs.Descendants(element).FirstOrDefault(e => e.HasAttribute("autofocus") && focusable(e));
            if (target is not null)
            {
                focus(target);
            }
        }

        element.DispatchEvent(new ToggleEvent("toggle") { IsTrusted = true, OldState = "closed", NewState = "open" });
    }

    /// <summary>hidePopover(): hides the popover and, for an auto popover, every auto popover above it.</summary>
    public static void Hide(Element element)
    {
        if (!Check(element, expectShowing: true))
        {
            return;
        }

        HideNoChecks(element);
    }

    /// <summary>togglePopover(force): hides a showing popover, shows a hidden one; returns whether it shows afterwards.</summary>
    public static bool Toggle(Element element, bool? force, Element? invoker = null)
    {
        var showing = IsShowing(element);
        if (showing && force != true)
        {
            Hide(element);
        }
        else if (!showing && force != false)
        {
            Show(element, invoker);
        }
        else
        {
            Check(element, expectShowing: showing);
        }

        return IsShowing(element);
    }

    /// <summary>
    /// Hides the auto popovers above <paramref name="until"/> (all of them when it is null), top first.
    /// </summary>
    public static void HideAllUntil(Document document, Element? until)
    {
        var stack = AutoStacks.GetOrCreateValue(document);
        if (until is not null && !stack.Contains(until))
        {
            return;
        }

        while (stack.Count > 0 && stack[^1] != until)
        {
            HideNoChecks(stack[^1]);
        }
    }

    /// <summary>
    /// Light dismiss (HTML 6.12.4): a click on <paramref name="target"/> hides the auto popovers that are not it or its
    /// popover ancestors.
    /// </summary>
    public static void LightDismiss(Document document, Node? target)
    {
        if (AutoStacks.GetOrCreateValue(document).Count == 0)
        {
            return;
        }

        HideAllUntil(document, target is null ? null : NearestShowingAncestor(target, null, inclusive: true));
    }

    /// <summary>Esc: hides the topmost auto popover; true when there was one.</summary>
    public static bool CloseTopmost(Document document)
    {
        var stack = AutoStacks.GetOrCreateValue(document);
        if (stack.Count == 0)
        {
            return false;
        }

        HideNoChecks(stack[^1]);
        return true;
    }

    /// <summary>
    /// The topmost showing auto popover that is an ancestor of <paramref name="node"/> in the tree, or the ancestor of
    /// the button that invoked it (or of <paramref name="invoker"/>); null if none.
    /// </summary>
    public static Element? NearestShowingAncestor(Node node, Element? invoker, bool inclusive = false)
    {
        var stack = AutoStacks.GetOrCreateValue(node.NodeDocument);
        var best = -1;
        void Consider(Node? start, bool includeStart)
        {
            for (var current = includeStart ? start : start?.ParentNode; current is not null; current = current.ParentNode)
            {
                if (current is Element element && stack.IndexOf(element) is var index && index > best)
                {
                    best = index;
                }
            }
        }

        Consider(node, inclusive);
        Consider(invoker, includeStart: true);
        // A press on a button that controls a showing popover keeps that popover (its click then toggles it).
        for (var current = inclusive ? node : null; current is not null; current = current.ParentNode)
        {
            if (current is Element { IsHtml: true } button && button.GetAttribute("popovertarget") is { Length: > 0 } id
                && button.NodeDocument.GetElementById(id) is { } target && stack.IndexOf(target) is var index && index > best)
            {
                best = index;
            }
        }

        for (Node? current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element element && Invokers.TryGetValue(element, out var button) && IsShowing(element))
            {
                Consider(button, includeStart: true);
            }
        }

        return best >= 0 ? stack[best] : null;
    }

    private static void HideNoChecks(Element element)
    {
        var document = element.NodeDocument;
        var stack = AutoStacks.GetOrCreateValue(document);
        var index = stack.IndexOf(element);
        if (index >= 0)
        {
            // The auto popovers above it close first.
            while (stack.Count > index + 1)
            {
                HideNoChecks(stack[^1]);
            }
        }

        if (!IsShowing(element))
        {
            return;
        }

        element.DispatchEvent(new ToggleEvent("beforetoggle") { IsTrusted = true, OldState = "open", NewState = "closed" });
        stack.Remove(element);
        Invokers.Remove(element);
        element.SetState(ElementState.PopoverOpen, on: false);
        document.RemoveFromTopLayer(element);
        var focused = document.FocusedElement?.Invoke();
        if (PreviouslyFocused.TryGetValue(element, out var previous))
        {
            PreviouslyFocused.Remove(element);
            if (focused is not null && element.Contains(focused) && previous.IsConnected)
            {
                document.FocusRequested?.Invoke(previous);
            }
        }

        element.DispatchEvent(new ToggleEvent("toggle") { IsTrusted = true, OldState = "open", NewState = "closed" });
    }

    // The checks of "check popover validity": throws for an element that is no popover, not connected or a modal dialog;
    // false when it is already in the expected state.
    private static bool Check(Element element, bool expectShowing)
    {
        if (State(element) is null)
        {
            throw new DomException("NotSupportedError", "The element is not a popover.");
        }

        if (IsShowing(element) != expectShowing)
        {
            return false;
        }

        if (!element.IsConnected)
        {
            throw new DomException("InvalidStateError", "The popover is not connected.");
        }

        if (Dialogs.IsDialog(element) && Dialogs.IsModal(element))
        {
            throw new DomException("InvalidStateError", "The popover is an open modal dialog.");
        }

        return true;
    }
}
