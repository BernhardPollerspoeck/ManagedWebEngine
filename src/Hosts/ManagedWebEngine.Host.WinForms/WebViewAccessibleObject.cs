using System.Drawing;
using System.Windows.Forms;

namespace ManagedWebEngine.Host.WinForms;

/// <summary>
/// The accessible object of a <see cref="WebView"/> (MSAA, and UI Automation through WinForms' providers): its child is the
/// page's document node, and below it the page's accessibility tree as <see cref="PageNodeAccessibleObject"/>s. It maps the
/// core's <see cref="AccessibilityMirror"/> (the engine's tree with every change applied, the focused node included) onto
/// WinForms' accessible objects. The WinEvents of the page (focus, reorder, name, state and value changes) name the node by
/// its id as an application-defined object id, which the view resolves on WM_GETOBJECT, so a screen reader that follows the
/// event reaches the node itself (the focused link or field), not the view; <see cref="GetFocused"/> names it as well.
/// </summary>
internal sealed class WebViewAccessibleObject : Control.ControlAccessibleObject
{
    private readonly WebView _view;
    private readonly Dictionary<int, PageNodeAccessibleObject> _nodes = [];

    public WebViewAccessibleObject(WebView view) : base(view)
    {
        _view = view;
        Mirror.Changed += OnMirrorChanged;
    }

    internal WebView View => _view;

    /// <summary>The core's mirror of the page's accessibility tree.</summary>
    internal AccessibilityMirror Mirror => _view.Core.Accessibility;

    public override AccessibleRole Role => AccessibleRole.Pane;

    public override string? Name
    {
        get => base.Name is { Length: > 0 } name ? name : _view.Title;
        set => base.Name = value;
    }

    /// <summary>The accessible object of a node of the mirrored tree, created on first use; null for an unknown id.</summary>
    internal PageNodeAccessibleObject? NodeObjectOf(int id)
    {
        if (_nodes.TryGetValue(id, out var node))
        {
            return node;
        }

        if (!Mirror.Contains(id))
        {
            return null;
        }

        node = new PageNodeAccessibleObject(this, id);
        _nodes[id] = node;
        return node;
    }

    public override int GetChildCount() => Mirror.RootId != 0 ? 1 : 0;

    public override AccessibleObject? GetChild(int index) => index == 0 ? NodeObjectOf(Mirror.RootId) : null;

    /// <summary>The page's focused node while the keyboard focus is in the view; otherwise the view or nothing.</summary>
    public override AccessibleObject? GetFocused() =>
        _view.ContainsFocus && Mirror.FocusedId != 0 && NodeObjectOf(Mirror.FocusedId) is { } focused ? focused : base.GetFocused();

    /// <summary>The deepest node of the page under a screen point.</summary>
    public override AccessibleObject? HitTest(int x, int y)
    {
        var hit = Hit(Mirror.RootId, new Point(x, y));
        return hit is not null ? hit : base.HitTest(x, y);
    }

    private PageNodeAccessibleObject? Hit(int id, Point point)
    {
        if (NodeObjectOf(id) is not { } node || !node.Bounds.Contains(point))
        {
            return null;
        }

        foreach (var child in Mirror.ChildIdsOf(id).Reverse())
        {
            if (Hit(child, point) is { } deeper)
            {
                return deeper;
            }
        }

        return node;
    }

    /// <summary>The core applied the engine's nodes: drops the objects of removed nodes and raises the WinEvents of what changed.</summary>
    private void OnMirrorChanged(object? sender, AccessibilityMirrorChangedEventArgs e)
    {
        foreach (var id in _nodes.Keys.Where(id => !Mirror.Contains(id)).ToList())
        {
            _nodes.Remove(id);
        }

        if (e.DocumentReplaced)
        {
            _nodes.Clear();
        }

        if (e.DocumentReplaced)
        {
            _view.NotifyAccessibilityClients(AccessibleEvents.Reorder, 0);
        }

        foreach (var parent in e.ChildrenChanged)
        {
            _view.NotifyAccessibilityClients(AccessibleEvents.Reorder, parent);
        }

        foreach (var (old, node) in e.Updated)
        {
            if (old.Name != node.Name)
            {
                _view.NotifyAccessibilityClients(AccessibleEvents.NameChange, node.Id);
            }

            if (old.Value != node.Value)
            {
                _view.NotifyAccessibilityClients(AccessibleEvents.ValueChange, node.Id);
            }

            if (old.States != node.States)
            {
                _view.NotifyAccessibilityClients(AccessibleEvents.StateChange, node.Id);
            }
        }

        if (e.FocusChanged && _view.ContainsFocus)
        {
            _view.NotifyAccessibilityClients(AccessibleEvents.Focus, Mirror.FocusedId);
        }
    }
}

/// <summary>
/// The accessible object of one node of the page's accessibility tree: its ARIA role as the accessible role, name,
/// description, value, states and bounds (in screen pixels). The default action (links, buttons, check boxes and the other
/// controls) sends the node's Click action; selecting it with TakeFocus sends Focus. The value is read only from here: the
/// user types into the page.
/// </summary>
internal sealed class PageNodeAccessibleObject(WebViewAccessibleObject view, int id) : AccessibleObject
{
    /// <summary>The node's id in the engine's tree.</summary>
    public int Id { get; } = id;

    internal AccessibilityNode Node => view.Mirror.NodeOf(Id) ?? default;

    /// <summary>The heading level (1 to 6) of a heading, 0 otherwise.</summary>
    public int Level => Node.Level;

    /// <summary>The node's ARIA role as the engine named it.</summary>
    public string AriaRole => Node.Role;

    public override string? Name
    {
        get => Node.Name;
        set { }
    }

    public override string? Description => Node.Description is { Length: > 0 } description ? description : null;

    public override string? Value
    {
        get => Node.Value is { Length: > 0 } value ? value : null;
        set { }
    }

    public override AccessibleRole Role => RoleOf(Node.Role);

    public override AccessibleStates State => StatesOf(Node);

    public override Rectangle Bounds => view.View.NodeToScreen(Node);

    public override AccessibleObject? Parent => Node.Parent == 0 || Node.Parent == Id ? view : view.NodeObjectOf(Node.Parent) ?? (AccessibleObject)view;

    public override string? DefaultAction => DefaultActionOf(Node);

    public override int GetChildCount() => view.Mirror.ChildIdsOf(Id).Count;

    public override AccessibleObject? GetChild(int index)
    {
        var children = view.Mirror.ChildIdsOf(Id);
        return index >= 0 && index < children.Count ? view.NodeObjectOf(children[index]) : null;
    }

    public override void DoDefaultAction() => view.View.Core.PerformAccessibilityAction(Id, AccessibilityAction.Click);

    public override void Select(AccessibleSelection flags)
    {
        if (flags.HasFlag(AccessibleSelection.TakeFocus))
        {
            view.View.Core.PerformAccessibilityAction(Id, AccessibilityAction.Focus);
        }
    }

    /// <summary>The accessible role of an ARIA role (HTML-AAM and Core-AAM's MSAA mappings, simplified).</summary>
    internal static AccessibleRole RoleOf(string role) => role switch
    {
        "document" => AccessibleRole.Document,
        "link" => AccessibleRole.Link,
        "button" => AccessibleRole.PushButton,
        "checkbox" or "switch" => AccessibleRole.CheckButton,
        "radio" => AccessibleRole.RadioButton,
        "textbox" or "searchbox" => AccessibleRole.Text,
        "combobox" => AccessibleRole.ComboBox,
        "listbox" or "list" => AccessibleRole.List,
        "option" or "listitem" => AccessibleRole.ListItem,
        "heading" or "text" or "paragraph" => AccessibleRole.StaticText,
        "img" or "image" => AccessibleRole.Graphic,
        "table" or "grid" or "treegrid" => AccessibleRole.Table,
        "row" => AccessibleRole.Row,
        "cell" or "gridcell" => AccessibleRole.Cell,
        "columnheader" => AccessibleRole.ColumnHeader,
        "rowheader" => AccessibleRole.RowHeader,
        "menu" => AccessibleRole.MenuPopup,
        "menubar" => AccessibleRole.MenuBar,
        "menuitem" or "menuitemcheckbox" or "menuitemradio" => AccessibleRole.MenuItem,
        "tablist" => AccessibleRole.PageTabList,
        "tab" => AccessibleRole.PageTab,
        "tabpanel" => AccessibleRole.PropertyPage,
        "tree" => AccessibleRole.Outline,
        "treeitem" => AccessibleRole.OutlineItem,
        "progressbar" or "meter" => AccessibleRole.ProgressBar,
        "slider" => AccessibleRole.Slider,
        "spinbutton" => AccessibleRole.SpinButton,
        "scrollbar" => AccessibleRole.ScrollBar,
        "separator" => AccessibleRole.Separator,
        "toolbar" => AccessibleRole.ToolBar,
        "tooltip" => AccessibleRole.ToolTip,
        "status" => AccessibleRole.StatusBar,
        "dialog" or "alertdialog" => AccessibleRole.Dialog,
        "alert" => AccessibleRole.Alert,
        _ => AccessibleRole.Grouping,
    };

    /// <summary>The accessible states of a node (Required and Invalid have no MSAA state).</summary>
    internal static AccessibleStates StatesOf(AccessibilityNode node)
    {
        var states = node.States;
        var result = AccessibleStates.None;
        if (states.HasFlag(AccessibilityStates.Focusable)) result |= AccessibleStates.Focusable;
        if (states.HasFlag(AccessibilityStates.Focused)) result |= AccessibleStates.Focused;
        if (states.HasFlag(AccessibilityStates.Mixed)) result |= AccessibleStates.Mixed;
        else if (states.HasFlag(AccessibilityStates.Checked)) result |= AccessibleStates.Checked;
        if (states.HasFlag(AccessibilityStates.Selected)) result |= AccessibleStates.Selected;
        if (states.HasFlag(AccessibilityStates.Expanded)) result |= AccessibleStates.Expanded;
        if (states.HasFlag(AccessibilityStates.Collapsed)) result |= AccessibleStates.Collapsed;
        if (states.HasFlag(AccessibilityStates.Disabled)) result |= AccessibleStates.Unavailable;
        if (node.Role == "link") result |= AccessibleStates.Linked;
        // Static content is read-only, unless the engine reports it editable (an editing host with such a role, #1385).
        if (node.Role is "heading" or "text" or "paragraph" or "img" or "image" && !states.HasFlag(AccessibilityStates.Editable))
        {
            result |= AccessibleStates.ReadOnly;
        }
        return result;
    }

    /// <summary>The name of the default action (MSAA's usual verbs), null for a node without one.</summary>
    internal static string? DefaultActionOf(AccessibilityNode node) => node.Role switch
    {
        "link" => "Jump",
        "button" or "menuitem" or "tab" => "Press",
        "checkbox" or "switch" or "menuitemcheckbox" => node.States.HasFlag(AccessibilityStates.Checked) ? "Uncheck" : "Check",
        "radio" or "menuitemradio" or "option" or "treeitem" => "Select",
        "textbox" or "searchbox" or "combobox" => "Focus",
        _ => null,
    };
}
