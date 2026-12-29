using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The engine-neutral parts of ElementInternals and form-associated custom elements (HTML 4.13.7, #1307, #1579): the ARIA
/// reflection's properties, the members of ValidityState and ValidityStateFlags, and the checks of setValidity, the
/// validation members and labels, which both engines' bindings use.
/// </summary>
public static class ElementInternalsRules
{
    /// <summary>The ARIAMixin string attributes (ARIA 1.2, 10.1); each reflects the content attribute aria-{lower-case rest}.</summary>
    public static readonly IReadOnlyList<string> AriaProperties =
    [
        "ariaAtomic", "ariaAutoComplete", "ariaBrailleLabel", "ariaBrailleRoleDescription", "ariaBusy", "ariaChecked",
        "ariaColCount", "ariaColIndex", "ariaColIndexText", "ariaColSpan", "ariaCurrent", "ariaDescription", "ariaDisabled",
        "ariaExpanded", "ariaHasPopup", "ariaHidden", "ariaInvalid", "ariaKeyShortcuts", "ariaLabel", "ariaLevel", "ariaLive",
        "ariaModal", "ariaMultiLine", "ariaMultiSelectable", "ariaOrientation", "ariaPlaceholder", "ariaPosInSet",
        "ariaPressed", "ariaReadOnly", "ariaRelevant", "ariaRequired", "ariaRoleDescription", "ariaRowCount", "ariaRowIndex",
        "ariaRowIndexText", "ariaRowSpan", "ariaSelected", "ariaSetSize", "ariaSort", "ariaValueMax", "ariaValueMin",
        "ariaValueNow", "ariaValueText",
    ];

    /// <summary>The ARIAMixin element reference attributes: kept as set, not read by the accessibility tree.</summary>
    public static readonly IReadOnlyList<string> AriaElementProperties =
    [
        "ariaActiveDescendantElement", "ariaControlsElements", "ariaDescribedByElements", "ariaDetailsElements",
        "ariaErrorMessageElements", "ariaFlowToElements", "ariaLabelledByElements", "ariaOwnsElements",
    ];

    /// <summary>The flags of ValidityState and ValidityStateFlags in their member order.</summary>
    public static readonly IReadOnlyList<(string Name, ValidityFlags Flag)> ValidityMembers =
    [
        ("valueMissing", ValidityFlags.ValueMissing), ("typeMismatch", ValidityFlags.TypeMismatch),
        ("patternMismatch", ValidityFlags.PatternMismatch), ("tooLong", ValidityFlags.TooLong), ("tooShort", ValidityFlags.TooShort),
        ("rangeUnderflow", ValidityFlags.RangeUnderflow), ("rangeOverflow", ValidityFlags.RangeOverflow),
        ("stepMismatch", ValidityFlags.StepMismatch), ("badInput", ValidityFlags.BadInput), ("customError", ValidityFlags.CustomError),
    ];

    /// <summary>The content attribute an ARIAMixin string property reflects (ariaLabel: aria-label).</summary>
    public static string AriaAttribute(string property) => "aria-" + property[4..].ToLowerInvariant();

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

    /// <summary>A candidate for constraint validation: not disabled, no readonly attribute, no datalist ancestor.</summary>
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

    /// <summary>The label elements of the element's tree whose labeled control is <paramref name="element"/>, in tree order (internals.labels).</summary>
    public static IEnumerable<Element> Labels(Element element) =>
        FormValidation.Descendants(element.GetRootNode(false)).Where(e => e.IsHtml && e.LocalName == "label" && FormValidation.LabeledControl(e) == element);
}
