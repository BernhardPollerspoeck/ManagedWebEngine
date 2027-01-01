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
    /// bubbling, cancelable, composed) with the activation behaviour of its activation target (DOM 2.9, "dispatch"): a checkbox
    /// or radio button changes before the listeners run (legacy-pre-activation), back again when one cancels the click, and
    /// fires input and change otherwise; a label clicks its control; a link, a submit or reset button and a summary go to the
    /// engine's activation (<see cref="Document.ClickActivation"/>).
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
            var target = ActivationTarget(element);
            var toggle = target is not null && IsInput(target, "checkbox") ? target : null;
            var radio = target is not null && IsInput(target, "radio") ? target : null;
            var wasChecked = toggle is not null && FormControlState.IsChecked(toggle);
            var previousRadio = radio is null ? null : FormValidation.RadioGroup(radio).FirstOrDefault(FormControlState.IsChecked);
            if (toggle is not null)
            {
                SetChecked(toggle, !wasChecked);
            }
            else if (radio is not null)
            {
                CheckRadio(radio);
            }

            var notCanceled = element.DispatchEvent(new MouseEvent("click")
            {
                Bubbles = true, Cancelable = true, Composed = true, View = element.NodeDocument.DefaultView,
            });
            if (!notCanceled)
            {
                // Legacy-canceled-activation: the checkbox and the radio group get their checkedness back.
                if (toggle is not null)
                {
                    SetChecked(toggle, wasChecked);
                }
                else if (radio is not null && previousRadio != radio)
                {
                    if (previousRadio is not null && FormValidation.RadioGroup(radio).Contains(previousRadio))
                    {
                        CheckRadio(previousRadio);
                    }
                    else
                    {
                        SetChecked(radio, false);
                    }
                }

                return;
            }

            if (toggle is not null || radio is not null)
            {
                var control = toggle ?? radio!;
                if (control.IsConnected && (toggle is not null || previousRadio != radio))
                {
                    control.DispatchEvent(new Event("input") { Bubbles = true, Composed = true, IsTrusted = true });
                    control.DispatchEvent(new Event("change") { Bubbles = true, IsTrusted = true });
                }
            }
            else if (target is { LocalName: "label" })
            {
                if (FormValidation.LabeledControl(target) is { } labeled)
                {
                    Click(labeled);
                }
            }
            else if (target is not null)
            {
                target.NodeDocument.ClickActivation?.Invoke(target);
            }
        }
        finally
        {
            InProgress.Remove(element);
        }
    }

    // The activation target: the element itself or the nearest inclusive ancestor (across shadow roots, as the event path)
    // that has an activation behaviour: a link, a checkbox, a radio, a submit, reset, button or file input, a button, a label
    // or a details element's summary. Select and option have none for a click() (as in Chrome).
    private static Element? ActivationTarget(Element element)
    {
        for (Node? node = element; node is not null; node = node.ParentNode ?? (node as ShadowRoot)?.Host)
        {
            if (node is Element { IsHtml: true } candidate && HasActivationBehavior(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool HasActivationBehavior(Element element) => element.LocalName switch
    {
        "a" or "area" => element.HasAttribute("href"),
        "input" => FormValidation.InputType(element) is "checkbox" or "radio" or "submit" or "reset" or "button" or "file",
        "button" or "label" => true,
        "summary" => element.ParentElement is { IsHtml: true, LocalName: "details" } details && FirstSummary(details) == element,
        _ => false,
    };

    private static Element? FirstSummary(Element details)
    {
        for (var child = details.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child is { IsHtml: true, LocalName: "summary" })
            {
                return child;
            }
        }

        return null;
    }

    private static bool IsInput(Element element, string type) =>
        element is { IsHtml: true, LocalName: "input" } && FormValidation.InputType(element) == type;

    private static void SetChecked(Element control, bool value)
    {
        control.GetOrCreateFormState(control.GetAttribute("value") ?? string.Empty).Checked = value;
        control.NoteFormStateChanged();
    }

    // Checks the radio button and unchecks the others of its group (HTML 4.10.5.1.18).
    private static void CheckRadio(Element radio)
    {
        foreach (var other in FormValidation.RadioGroup(radio))
        {
            if (other != radio)
            {
                SetChecked(other, false);
            }
        }

        SetChecked(radio, true);
    }
}
