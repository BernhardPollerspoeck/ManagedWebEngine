using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>HTMLElement.click() (HTML 6.4.6, #1614), the same steps in both script engines.</summary>
public static class ClickOperations
{
    // HTML's "click in progress flag" of each element whose click() runs, kept with the element for every realm that reaches it.
    private static readonly ConditionalWeakTable<Element, object> InProgress = new();

    /// <summary>
    /// Nothing for a disabled form control or while the element's click is in progress; otherwise a synthetic click (untrusted,
    /// bubbling, cancelable, composed) and, if no listener canceled it, the engine's activation behaviour of the element
    /// (a checkbox or radio toggles and fires input and change, a link is followed, a submit button submits its form).
    /// </summary>
    public static void Click(Element element)
    {
        if (element.LocalName is "button" or "input" or "select" or "textarea" or "fieldset" && FormValidation.IsDisabled(element)
            || !InProgress.TryAdd(element, element))
        {
            return;
        }

        try
        {
            var notCanceled = element.DispatchEvent(new MouseEvent("click")
            {
                Bubbles = true, Cancelable = true, Composed = true, View = element.NodeDocument.DefaultView,
            });
            if (notCanceled)
            {
                element.NodeDocument.ClickActivation?.Invoke(element);
            }
        }
        finally
        {
            InProgress.Remove(element);
        }
    }
}
