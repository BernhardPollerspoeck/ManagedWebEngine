using System.Runtime.CompilerServices;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Accessibility;

/// <summary>
/// One computed accessibility tree: the nodes in tree order (the document node first) and the DOM node behind every id, for
/// the actions.
/// </summary>
public sealed class AccessibilitySnapshot(AccessibilityNode[] nodes, IReadOnlyDictionary<int, Node> targets)
{
    public AccessibilityNode[] Nodes { get; } = nodes;

    /// <summary>The DOM node (the document, an element or a text node) of every node id.</summary>
    public IReadOnlyDictionary<int, Node> Targets { get; } = targets;
}

/// <summary>
/// Computes the accessibility tree of a document from the DOM, the computed style and the fragments of the last layout.
/// Elements without a role of their own (generic, none, presentation) are left out and their children move up; content
/// hidden by display: none, visibility: hidden or aria-hidden="true" is pruned, and so is inert content (#1236). Node ids stay the same for a DOM node across
/// builds. One per page, engine thread.
/// </summary>
public sealed class AccessibilityTreeBuilder(Func<Element, bool> isFocusable)
{
    private readonly ConditionalWeakTable<Node, StrongBox<int>> _ids = [];
    private int _nextId;

    public AccessibilitySnapshot Build(Document document, FragmentTree? fragments)
    {
        ArgumentNullException.ThrowIfNull(document);
        var bounds = fragments is null ? [] : BoundsOf(fragments);
        var nodes = new List<AccessibilityNode>();
        var targets = new Dictionary<int, Node>();
        var rootId = IdOf(document);
        var size = fragments?.DocumentSize ?? default;
        nodes.Add(new AccessibilityNode(rootId, 0, 0, "document", Collapse(document.Title), string.Empty, string.Empty,
            AccessibilityStates.None, 0, 0, 0, size.Width, size.Height));
        targets[rootId] = document;
        var index = 0;
        AddChildren(document, rootId, ref index, nodes, targets, bounds);
        return new AccessibilitySnapshot([.. nodes], targets);
    }

    /// <summary>The role of an element as the tree exposes it, or null if the element is not a node of its own.</summary>
    public string? RoleOf(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var role = AccessibleRoles.Of(element, isFocusable(element));
        return role is "none" || (role is "generic" && !isFocusable(element)) ? null : role;
    }

    private void AddChildren(Node parent, int parentId, ref int index, List<AccessibilityNode> nodes, Dictionary<int, Node> targets,
        Dictionary<Node, Rect> bounds)
    {
        // A closed details element shows only its summary: the rest of its content is not rendered and stays out.
        var closedDetails = parent is Element { IsHtml: true, LocalName: "details" } details && !details.HasAttribute("open");
        var shown = closedDetails ? DetailsSummary((Element)parent) : null;
        foreach (var child in parent.FlatTreeChildren)
        {
            if (closedDetails && child != shown)
            {
                continue;
            }

            switch (child)
            {
                case Dom.Text text:
                    var data = Collapse(text.Data);
                    if (data.Length == 0 || (text.ParentElement is { } owner && !IsVisible(owner)) || Document.IsInert(text))
                    {
                        break;
                    }

                    Add(text, parentId, index++, "text", data, string.Empty, string.Empty, AccessibilityStates.None, 0, nodes,
                        targets, bounds);
                    break;

                case Element element when !AccessibleNames.IsExcluded(element):
                    // An inert element (#1236) is left out; its children are walked, since a modal dialog inside it is not inert.
                    var role = IsVisible(element) && !Document.IsInert(element) ? RoleOf(element) : null;
                    if (role is null)
                    {
                        AddChildren(element, parentId, ref index, nodes, targets, bounds);
                        break;
                    }

                    var name = AccessibleNames.Name(element, role);
                    var description = AccessibleNames.Description(element, name);
                    var id = Add(element, parentId, index++, role, name, description, AccessibleNames.Value(element, role),
                        States(element, role), AccessibleRoles.Level(element, role), nodes, targets, bounds);
                    // The children of an editable text box (an editing host) stay visible: its content is the document's.
                    if (role is not ("textbox" or "searchbox" or "img" or "slider" or "spinbutton" or "progressbar" or "meter"
                        or "separator") || ContentEditable.IsEditingHost(element))
                    {
                        var childIndex = 0;
                        AddChildren(element, id, ref childIndex, nodes, targets, bounds);
                    }

                    break;
            }
        }
    }

    private int Add(Node node, int parentId, int index, string role, string name, string description, string value,
        AccessibilityStates states, int level, List<AccessibilityNode> nodes, Dictionary<int, Node> targets,
        Dictionary<Node, Rect> bounds)
    {
        var id = IdOf(node);
        var rect = bounds.GetValueOrDefault(node);
        nodes.Add(new AccessibilityNode(id, parentId, index, role, name, description, value, states, level, rect.X, rect.Y,
            rect.Width, rect.Height));
        targets[id] = node;
        return id;
    }

    private AccessibilityStates States(Element element, string role)
    {
        var states = AccessibilityStates.None;
        if (isFocusable(element))
        {
            states |= AccessibilityStates.Focusable;
        }

        if ((element.State & ElementState.Focus) != 0)
        {
            states |= AccessibilityStates.Focused;
        }

        var isHtml = element.IsHtml;
        var input = isHtml && element.LocalName == "input" ? InputType(element) : null;
        switch (Attribute(element, "aria-checked"))
        {
            case "true":
                states |= AccessibilityStates.Checked;
                break;
            case "mixed":
                states |= AccessibilityStates.Checked | AccessibilityStates.Mixed;
                break;
            case null when input is "checkbox" or "radio" && element.HasAttribute("checked"):
                states |= AccessibilityStates.Checked;
                break;
        }

        if (Attribute(element, "aria-selected") == "true" || (role == "option" && isHtml && element.LocalName == "option"
            && IsSelectedOption(element)))
        {
            states |= AccessibilityStates.Selected;
        }

        switch (Attribute(element, "aria-expanded"))
        {
            case "true":
                states |= AccessibilityStates.Expanded;
                break;
            case "false":
                states |= AccessibilityStates.Collapsed;
                break;
            // The summary of a details element is expanded while its details element is open (HTML-AAM).
            case null when IsDetailsSummary(element):
                states |= element.ParentElement!.HasAttribute("open") ? AccessibilityStates.Expanded : AccessibilityStates.Collapsed;
                break;
        }

        if (Attribute(element, "aria-disabled") == "true" || IsDisabledControl(element))
        {
            states |= AccessibilityStates.Disabled;
        }

        if (Attribute(element, "aria-required") == "true"
            || (isHtml && element.LocalName is "input" or "select" or "textarea" && element.HasAttribute("required")))
        {
            states |= AccessibilityStates.Required;
        }

        if (Attribute(element, "aria-invalid") is { Length: > 0 } invalid && invalid != "false")
        {
            states |= AccessibilityStates.Invalid;
        }

        // Editable and multiline (#1385): an editing host, and a text field that is neither read-only nor disabled.
        var editingHost = isHtml && ContentEditable.IsEditingHost(element) && !Document.IsInert(element);
        if (editingHost || role is "textbox" or "searchbox" && isHtml && FormValidation.IsTextControl(element)
            && !element.HasAttribute("readonly") && !states.HasFlag(AccessibilityStates.Disabled))
        {
            states |= AccessibilityStates.Editable;
        }

        if (Attribute(element, "aria-multiline") is { } multiline ? multiline == "true"
            : editingHost || isHtml && element.LocalName == "textarea")
        {
            states |= AccessibilityStates.Multiline;
        }

        return states;
    }

    // The selectedness of an option of a select (also the implicit one of a drop-down's first option); any other option
    // is selected by its attribute.
    private static bool IsSelectedOption(Element option)
    {
        var parent = option.ParentElement is { IsHtml: true, LocalName: "optgroup" } group ? group.ParentElement : option.ParentElement;
        return parent is { IsHtml: true, LocalName: "select" } select
            ? AccessibleNames.SelectedOptions(select).Contains(option)
            : FormControlState.IsSelected(option);
    }

    // HTML 4.10.18.2: a form control with disabled, or inside a disabled fieldset (not inside its first legend).
    private static bool IsDisabledControl(Element element)
    {
        // A form-associated custom element is disabled as a form control is (#1307).
        if (FormValidation.IsFormAssociatedCustomElement(element))
        {
            return FormValidation.IsDisabled(element);
        }

        if (!element.IsHtml || element.LocalName is not ("button" or "input" or "select" or "textarea" or "option" or "optgroup"
            or "fieldset"))
        {
            return false;
        }

        if (element.HasAttribute("disabled"))
        {
            return true;
        }

        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.IsHtml && ancestor.LocalName is "fieldset" or "optgroup" or "select" && ancestor.HasAttribute("disabled"))
            {
                return true;
            }
        }

        return false;
    }

    private int IdOf(Node node) => _ids.GetValue(node, _ => new StrongBox<int>(++_nextId)).Value;

    internal static string InputType(Element element) => (element.GetAttribute("type") ?? "text").Trim().ToLowerInvariant();

    /// <summary>
    /// An ARIA attribute, trimmed and in lower case; without the attribute the default of the custom element's internals
    /// (internals.ariaChecked, ..., #1307), which the element's own attribute overrides.
    /// </summary>
    internal static string? Attribute(Element element, string name) =>
        (element.GetAttribute(name) ?? element.Internals?.Aria(name))?.Trim().ToLowerInvariant();

    private static bool IsVisible(Element element) =>
        ElementStyle.Of(element) is not { } style || style.Style.Visibility == Visibility.Visible;

    /// <summary>True for the first summary child of a details element, the one that opens and closes it.</summary>
    private static bool IsDetailsSummary(Element element) =>
        element.IsHtml && element.LocalName == "summary" && element.ParentElement is { IsHtml: true, LocalName: "details" } details
        && DetailsSummary(details) == element;

    /// <summary>The first summary child of a details element; null if it has none.</summary>
    private static Element? DetailsSummary(Element details)
    {
        for (var child = details.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && child.LocalName == "summary")
            {
                return child;
            }
        }

        return null;
    }

    /// <summary>White space collapsed to single spaces and trimmed.</summary>
    internal static string Collapse(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Trim();
    }

    // In document CSS px: an element with box fragments has their union (its border boxes); a node without (text, inline
    // elements) the union of its own fragments and those of its descendants.
    private static Dictionary<Node, Rect> BoundsOf(FragmentTree fragments)
    {
        var direct = new Dictionary<Node, Rect>();
        var boxed = new HashSet<Node>();
        Walk(fragments.Root, 0, 0);
        var bounds = new Dictionary<Node, Rect>(direct);
        foreach (var (node, rect) in direct)
        {
            for (var ancestor = node.FlatTreeParent; ancestor is not null and not Document && !boxed.Contains(ancestor);
                 ancestor = ancestor.FlatTreeParent)
            {
                bounds[ancestor] = bounds.TryGetValue(ancestor, out var old) ? Union(old, rect) : rect;
            }
        }

        return bounds;

        void Walk(Fragment fragment, float originX, float originY)
        {
            var x = originX + fragment.Offset.X;
            var y = originY + fragment.Offset.Y;
            if (fragment.Node is { } node and not Document && fragment.Size.Width + fragment.Size.Height > 0)
            {
                var rect = new Rect(x, y, fragment.Size.Width, fragment.Size.Height);
                direct[node] = direct.TryGetValue(node, out var old) ? Union(old, rect) : rect;
                if (fragment is BoxFragment)
                {
                    boxed.Add(node);
                }
            }

            var children = fragment switch
            {
                BoxFragment box => box.Children,
                LineFragment line => line.Children,
                _ => [],
            };
            foreach (var child in children)
            {
                Walk(child, x, y);
            }
        }
    }

    private static Rect Union(Rect a, Rect b)
    {
        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        return new Rect(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left, Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
    }
}
