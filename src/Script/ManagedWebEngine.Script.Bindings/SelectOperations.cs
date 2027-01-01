using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>The list of options of a select element (HTML 4.10.7), which both engines' select.options shows (#1607).</summary>
public static class SelectOperations
{
    /// <summary>
    /// Whether <paramref name="element"/> is in the list of options of <paramref name="select"/>: an option child of the
    /// select, or an option child of an optgroup child of the select.
    /// </summary>
    public static bool IsListedOption(Element select, Element element) =>
        element is { IsHtml: true, LocalName: "option" }
        && (element.ParentNode == select
            || element.ParentNode is Element { IsHtml: true, LocalName: "optgroup" } group && group.ParentNode == select);
}
