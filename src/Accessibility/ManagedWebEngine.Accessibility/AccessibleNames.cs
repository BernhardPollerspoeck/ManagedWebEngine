using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Accessibility;

/// <summary>
/// Accessible name and description (Accessible Name and Description Computation 1.2, with the HTML-AAM rules for the host
/// language) and the value of controls. Generated content (::before, ::after) is not part of names yet.
/// </summary>
public static class AccessibleNames
{
    // Roles whose name comes from their content (ARIA 1.2, "name from: contents").
    private static readonly HashSet<string> FromContent =
    [
        "button", "cell", "checkbox", "columnheader", "gridcell", "heading", "link", "menuitem", "menuitemcheckbox",
        "menuitemradio", "option", "radio", "row", "rowheader", "switch", "tab", "tooltip", "treeitem",
    ];

    // Roles that may not be named (ARIA 1.2, "name from: prohibited").
    private static readonly HashSet<string> Prohibited =
    [
        "caption", "code", "deletion", "emphasis", "generic", "insertion", "mark", "none", "paragraph", "presentation",
        "strong", "subscript", "superscript",
    ];

    // HTML elements that are never rendered: never part of the tree or of a name.
    private static readonly HashSet<string> NeverRendered =
    [
        "base", "datalist", "head", "link", "meta", "noscript", "param", "script", "source", "style", "template", "title", "track",
    ];

    /// <summary>The accessible name of <paramref name="element"/> with role <paramref name="role"/>.</summary>
    public static string Name(Element element, string role)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(role);
        return Prohibited.Contains(role)
            ? string.Empty
            : AccessibilityTreeBuilder.Collapse(TextAlternative(element, element, labelledBy: false, recursion: false));
    }

    /// <summary>
    /// The accessible description: aria-describedby, else aria-description, else the title attribute when it is not the name.
    /// </summary>
    public static string Description(Element element, string name)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (Referenced(element, "aria-describedby", element) is { Length: > 0 } described)
        {
            return described;
        }

        if (element.GetAttribute("aria-description") is { } description && !string.IsNullOrWhiteSpace(description))
        {
            return AccessibilityTreeBuilder.Collapse(description);
        }

        return element.GetAttribute("title") is { } title && AccessibilityTreeBuilder.Collapse(title) is { Length: > 0 } text
            && text != name
            ? text
            : string.Empty;
    }

    /// <summary>The current value of a control (text fields, select, range widgets); empty for other roles.</summary>
    public static string Value(Element element, string role)
    {
        ArgumentNullException.ThrowIfNull(element);
        switch (role)
        {
            // The current value of a text control (typed text, #1179) once it has one, else the value attribute or the text.
            case "textbox" or "searchbox" or "combobox" when element.IsHtml && element.LocalName == "input":
                var value = element.FormState?.Value ?? element.GetAttribute("value") ?? string.Empty;
                return AccessibilityTreeBuilder.InputType(element) == "password" ? new string('•', value.Length) : value;
            case "textbox" when element.IsHtml && element.LocalName == "textarea" && element.FormState is { } state:
                return state.Value;
            case "textbox":
                return element.TextContent ?? string.Empty;
            case "combobox" or "listbox" when element.IsHtml && element.LocalName == "select":
                return role == "combobox"
                    ? AccessibilityTreeBuilder.Collapse(SelectedOptions(element).FirstOrDefault()?.TextContent ?? "")
                    : "";
            case "slider" or "spinbutton" or "progressbar" or "meter" or "scrollbar":
                return (element.GetAttribute("aria-valuetext") ?? element.Internals?.Aria("aria-valuetext"))
                    ?? (element.GetAttribute("aria-valuenow") ?? element.Internals?.Aria("aria-valuenow"))
                    ?? element.GetAttribute("value") ?? string.Empty;
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Whether the element and its subtree are left out of the tree: never-rendered elements, aria-hidden="true",
    /// display: none (the hidden attribute without computed style), and hidden inputs.
    /// </summary>
    public static bool IsExcluded(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsHtml && (NeverRendered.Contains(element.LocalName)
            || (element.LocalName == "input" && AccessibilityTreeBuilder.InputType(element) == "hidden")))
        {
            return true;
        }

        if (AccessibilityTreeBuilder.Attribute(element, "aria-hidden") == "true")
        {
            return true;
        }

        return ElementStyle.Of(element) is { } style ? style.Style.Display == Display.None : element.HasAttribute("hidden");
    }

    private static bool IsHidden(Element element) =>
        IsExcluded(element) || ElementStyle.Of(element) is { Style.Visibility: not Visibility.Visible };

    // accname 1.2, section 4.3.2: the text alternative of the current node. root is the node whose name is computed;
    // labelledBy marks an aria-labelledby (or aria-describedby) traversal, recursion a descent into content or labels.
    private static string TextAlternative(Node node, Element root, bool labelledBy, bool recursion)
    {
        if (node is Dom.Text text)
        {
            // 2G: a text node's text.
            return text.ParentElement is { } parent && IsHidden(parent) && !labelledBy ? string.Empty : text.Data;
        }

        if (node is not Element element)
        {
            return string.Empty;
        }

        // 2A: hidden and not part of an aria-labelledby traversal.
        if (!labelledBy && IsHidden(element))
        {
            return string.Empty;
        }

        // A control embedded in its own label (a checkbox inside its label) adds nothing.
        if (recursion && element == root)
        {
            return string.Empty;
        }

        // 2B: aria-labelledby, not followed again inside a traversal.
        if (!labelledBy && Referenced(element, "aria-labelledby", root) is { Length: > 0 } labelled)
        {
            return labelled;
        }

        var role = AccessibleRoles.Of(element, focusable: false);

        // 2C: a control embedded in the label of another widget adds its value.
        if (element != root && (recursion || labelledBy) && EmbeddedValue(element, role) is { } embedded)
        {
            return embedded;
        }

        // 2D: aria-label.
        if ((element.GetAttribute("aria-label") ?? element.Internals?.Aria("aria-label")) is { } label && !string.IsNullOrWhiteSpace(label))
        {
            return label;
        }

        // 2E: the host language's label (HTML-AAM), unless the element is presentational.
        if (role != "none" && Native(element, root, recursion) is { Length: > 0 } native)
        {
            return native;
        }

        // 2F: name from content, for roles that allow it, inside a traversal or a recursion.
        if (FromContent.Contains(role) || labelledBy || recursion || IsLabelContent(element))
        {
            var content = new StringBuilder();
            foreach (var child in element.FlatTreeChildren)
            {
                var part = TextAlternative(child, root, labelledBy, recursion: true);
                if (child is Element block && IsBlock(block))
                {
                    content.Append(' ').Append(part).Append(' ');
                }
                else
                {
                    content.Append(part);
                }
            }

            if (!string.IsNullOrWhiteSpace(content.ToString()))
            {
                return content.ToString();
            }
        }

        // 2I: the tooltip attribute.
        return element.GetAttribute("title") is { } title && !string.IsNullOrWhiteSpace(title) ? title : string.Empty;
    }

    // HTML-AAM, accessible name computations of the HTML elements.
    private static string? Native(Element element, Element root, bool recursion)
    {
        if (element.IsOuterSvg)
        {
            // SVG-AAM: an svg's name is its first <title> child's text (after aria-labelledby and aria-label).
            for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                if (child.NamespaceUri == Namespaces.Svg && child.LocalName == "title")
                {
                    return NonEmpty(AccessibilityTreeBuilder.Collapse(child.TextContent ?? string.Empty));
                }
            }

            return null;
        }

        if (!element.IsHtml)
        {
            return null;
        }

        // A form-associated custom element is labelable: its label elements name it (#1307).
        if (FormValidation.IsFormAssociatedCustomElement(element))
        {
            return recursion ? null : NonEmpty(Labels(element, root));
        }

        switch (element.LocalName)
        {
            case "input":
                var type = AccessibilityTreeBuilder.InputType(element);
                if (type is "button" or "submit" or "reset")
                {
                    return element.GetAttribute("value") ?? type switch { "submit" => "Submit", "reset" => "Reset", _ => null };
                }

                if (type == "image")
                {
                    return NonEmpty(element.GetAttribute("alt")) ?? NonEmpty(element.GetAttribute("value"))
                        ?? NonEmpty(element.GetAttribute("title")) ?? "Submit";
                }

                return recursion ? null : NonEmpty(Labels(element, root)) ?? NonEmpty(element.GetAttribute("title"))
                    ?? NonEmpty(element.GetAttribute("placeholder"));
            case "textarea":
                return recursion ? null : NonEmpty(Labels(element, root)) ?? NonEmpty(element.GetAttribute("title"))
                    ?? NonEmpty(element.GetAttribute("placeholder"));
            case "select" or "button" or "meter" or "progress" or "output":
                return recursion ? null : NonEmpty(Labels(element, root));
            case "img" or "area":
                return NonEmpty(element.GetAttribute("alt"));
            case "fieldset":
                return ChildContent(element, "legend", root);
            case "figure":
                return ChildContent(element, "figcaption", root);
            case "table":
                return ChildContent(element, "caption", root);
            case "optgroup":
                return NonEmpty(element.GetAttribute("label"));
            default:
                return null;
        }
    }

    // The label elements of a labelable element: label[for=id] in tree order and an ancestor label, joined by spaces.
    private static string Labels(Element element, Element root)
    {
        var labels = new List<Element>();
        if (element.Id is { Length: > 0 } id)
        {
            CollectLabelsFor(element.NodeDocument, id, labels);
        }

        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.IsHtml && ancestor.LocalName == "label")
            {
                if (!labels.Contains(ancestor) && ancestor.GetAttribute("for") is null)
                {
                    labels.Add(ancestor);
                }

                break;
            }
        }

        return string.Join(" ", labels.Select(label =>
            AccessibilityTreeBuilder.Collapse(TextAlternative(label, root, labelledBy: false, recursion: true)))
            .Where(text => text.Length > 0));
    }

    private static void CollectLabelsFor(Node parent, string id, List<Element> labels)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.IsHtml && element.LocalName == "label" && element.GetAttribute("for") == id)
                {
                    labels.Add(element);
                }

                CollectLabelsFor(element, id, labels);
            }
        }
    }

    // Label and its descendants name from content (accname 1.2, 2F: native text alternative elements).
    private static bool IsLabelContent(Element element) =>
        element.IsHtml && element.LocalName is "label" or "legend" or "figcaption" or "caption";

    private static string? ChildContent(Element element, string childName, Element root)
    {
        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && child.LocalName == childName)
            {
                return NonEmpty(AccessibilityTreeBuilder.Collapse(TextAlternative(child, root, labelledBy: false, recursion: true)));
            }
        }

        return null;
    }

    // accname 1.2, 2C: textbox: its value; combobox or listbox: the selected option(s); range: aria-valuetext, aria-valuenow.
    private static string? EmbeddedValue(Element element, string role) => role switch
    {
        "textbox" or "searchbox" => Value(element, "textbox"),
        "combobox" or "listbox" when element.IsHtml && element.LocalName == "select" => AccessibilityTreeBuilder.Collapse(
            string.Join(" ", SelectedOptions(element).Select(option => option.TextContent))),
        "combobox" or "listbox" => AccessibilityTreeBuilder.Collapse(string.Join(" ", Descendants(element)
            .Where(e => AccessibilityTreeBuilder.Attribute(e, "aria-selected") == "true").Select(e => e.TextContent))),
        "slider" or "spinbutton" or "progressbar" or "meter" or "scrollbar" => Value(element, role),
        _ => null,
    };

    /// <summary>
    /// The selected options of a select: their selectedness once Core created the form states (a user's choice), else the
    /// selected attributes. A drop-down has exactly one: the last selected, else the first enabled option.
    /// </summary>
    internal static List<Element> SelectedOptions(Element select)
    {
        var options = FormValidation.Options(select);
        var selected = options.Where(FormControlState.IsSelected).ToList();
        if (!FormValidation.IsDropDown(select))
        {
            return selected;
        }

        if (selected.Count > 0)
        {
            return [selected[^1]];
        }

        return options.FirstOrDefault(o => !FormValidation.IsDisabled(o)) is { } first ? [first] : [];
    }

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    // The text alternatives of the elements an ID reference list names, joined by spaces (accname 1.2, 2B).
    private static string Referenced(Element element, string attribute, Element root)
    {
        if (element.GetAttribute(attribute) is not { } ids)
        {
            return string.Empty;
        }

        var parts = ids.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(id => element.NodeDocument.GetElementById(id))
            .OfType<Element>()
            .Select(target => AccessibilityTreeBuilder.Collapse(TextAlternative(target, root, labelledBy: true, recursion: false)))
            .Where(text => text.Length > 0);
        return string.Join(" ", parts);
    }

    private static bool IsBlock(Element element) =>
        ElementStyle.Of(element) is { } style && style.Style.Display.Outside is not (DisplayOutside.Inline or DisplayOutside.Contents);

    private static string? NonEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
