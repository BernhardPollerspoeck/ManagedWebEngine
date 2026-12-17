using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Accessibility;

/// <summary>
/// The role of an element: the first valid token of its role attribute (WAI-ARIA 1.2, abstract roles are not valid), else
/// the implicit role of HTML-AAM. none and presentation are ignored on focusable elements (ARIA 1.2, presentational roles
/// conflict resolution). Elements without a role of their own are "generic".
/// </summary>
public static class AccessibleRoles
{
    private static readonly HashSet<string> Known =
    [
        "alert", "alertdialog", "application", "article", "banner", "blockquote", "button", "caption", "cell", "checkbox",
        "code", "columnheader", "combobox", "complementary", "contentinfo", "definition", "deletion", "dialog", "directory",
        "document", "emphasis", "feed", "figure", "form", "generic", "grid", "gridcell", "group", "heading", "img", "image",
        "insertion", "link", "list", "listbox", "listitem", "log", "main", "mark", "marquee", "math", "menu", "menubar",
        "menuitem", "menuitemcheckbox", "menuitemradio", "meter", "navigation", "none", "note", "option", "paragraph",
        "presentation", "progressbar", "radio", "radiogroup", "region", "row", "rowgroup", "rowheader", "scrollbar", "search",
        "searchbox", "separator", "slider", "spinbutton", "status", "strong", "subscript", "superscript", "switch", "tab",
        "table", "tablist", "tabpanel", "term", "textbox", "time", "timer", "toolbar", "tooltip", "tree", "treegrid",
        "treeitem",
    ];

    /// <summary>The role of <paramref name="element"/>; "none" for presentational elements.</summary>
    public static string Of(Element element, bool focusable)
    {
        ArgumentNullException.ThrowIfNull(element);
        // The role attribute, else the default role of the custom element's internals (internals.role, #1307).
        if ((element.GetAttribute("role") ?? element.Internals?.Aria("role")) is { } attribute)
        {
            foreach (var token in attribute.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var role = token.ToLowerInvariant();
                if (!Known.Contains(role))
                {
                    continue;
                }

                if (role is "none" or "presentation")
                {
                    if (focusable)
                    {
                        break;
                    }

                    return "none";
                }

                return role == "image" ? "img" : role;
            }
        }

        // An editing host without a role is a text box (HTML-AAM, contenteditable; #1385).
        if (element.IsHtml && ContentEditable.IsEditingHost(element))
        {
            return "textbox";
        }

        return element.IsHtml ? Implicit(element) : element.IsOuterSvg ? "img" : "generic";
    }

    /// <summary>The heading level: aria-level, else the level of h1 to h6, else 2 for a heading role; 0 for other roles.</summary>
    public static int Level(Element element, string role)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (role != "heading")
        {
            return 0;
        }

        if (int.TryParse(AccessibilityTreeBuilder.Attribute(element, "aria-level"), out var level) && level > 0)
        {
            return level;
        }

        return element.IsHtml && element.LocalName is ['h', >= '1' and <= '6'] name ? name[1] - '0' : 2;
    }

    // HTML-AAM, element mappings (the elements with an ARIA role).
    private static string Implicit(Element element) => element.LocalName switch
    {
        "a" or "area" => element.HasAttribute("href") ? "link" : "generic",
        "article" => "article",
        "aside" => "complementary",
        "blockquote" => "blockquote",
        "button" => "button",
        "caption" => "caption",
        "code" => "code",
        "dd" => "definition",
        "del" or "s" => "deletion",
        "details" => "group",
        "dfn" or "dt" => "term",
        "dialog" => "dialog",
        "em" => "emphasis",
        "fieldset" or "optgroup" => "group",
        "figure" => "figure",
        "footer" => IsScoped(element) ? "generic" : "contentinfo",
        "form" => "form",
        "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => "heading",
        "header" => IsScoped(element) ? "generic" : "banner",
        "hr" => "separator",
        "img" => element.GetAttribute("alt") is "" ? "none" : "img",
        "input" => Input(element),
        "ins" => "insertion",
        "li" => "listitem",
        "main" => "main",
        "mark" => "mark",
        "math" => "math",
        "menu" or "ol" or "ul" => "list",
        "meter" => "meter",
        "nav" => "navigation",
        "option" => "option",
        "output" => "status",
        "p" => "paragraph",
        "progress" => "progressbar",
        "search" => "search",
        "section" => HasAuthorName(element) ? "region" : "generic",
        "select" => element.HasAttribute("multiple") || (int.TryParse(element.GetAttribute("size"), out var size) && size > 1)
            ? "listbox"
            : "combobox",
        "strong" => "strong",
        "sub" => "subscript",
        "sup" => "superscript",
        "table" => "table",
        "tbody" or "tfoot" or "thead" => "rowgroup",
        "td" => "cell",
        "textarea" => "textbox",
        "th" => AccessibilityTreeBuilder.Attribute(element, "scope") is "row" or "rowgroup" ? "rowheader" : "columnheader",
        "time" => "time",
        "tr" => "row",
        _ => "generic",
    };

    private static string Input(Element element) => AccessibilityTreeBuilder.InputType(element) switch
    {
        // A file input is a button that opens the file dialog, as Chrome exposes it (#1273).
        "button" or "image" or "reset" or "submit" or "file" => "button",
        "checkbox" => "checkbox",
        "radio" => "radio",
        "range" => "slider",
        "number" => "spinbutton",
        "search" => element.HasAttribute("list") ? "combobox" : "searchbox",
        "hidden" => "none",
        "color" or "date" or "datetime-local" or "month" or "time" or "week" => "generic",
        _ => element.HasAttribute("list") ? "combobox" : "textbox",
    };

    // header and footer are landmarks unless inside article, aside, main, nav or section (HTML-AAM).
    private static bool IsScoped(Element element)
    {
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.IsHtml && ancestor.LocalName is "article" or "aside" or "main" or "nav" or "section")
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAuthorName(Element element) =>
        !string.IsNullOrWhiteSpace(element.GetAttribute("aria-label"))
        || !string.IsNullOrWhiteSpace(element.GetAttribute("aria-labelledby"))
        || !string.IsNullOrWhiteSpace(element.GetAttribute("title"));
}
