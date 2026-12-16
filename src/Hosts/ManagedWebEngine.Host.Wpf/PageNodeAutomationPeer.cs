using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace ManagedWebEngine.Host.Wpf;

/// <summary>
/// The UI Automation peer of one node of the page's accessibility tree: its ARIA role as the control type, name, description,
/// heading level, states and bounds (in screen pixels). As the Avalonia peers: links, buttons, menu items and tabs offer
/// Invoke, check boxes, switches and radio buttons Toggle (both send the node's Click action), text fields and range controls
/// Value (read only from here: the user types into the page); nodes that can expand or collapse offer ExpandCollapse (the
/// Click action too). Focus and BringIntoView send the Focus and ScrollIntoView actions.
/// </summary>
internal sealed class PageNodeAutomationPeer(WebViewAutomationPeer view, int id)
    : AutomationPeer, IInvokeProvider, IToggleProvider, IValueProvider, IExpandCollapseProvider
{
    /// <summary>The node's id in the engine's tree.</summary>
    public int Id { get; } = id;

    private AccessibilityNode Node => view.NodeOf(Id) ?? default;

    private string Role => Node.Role ?? string.Empty;

    public ToggleState ToggleState => ToggleStateOf(Node.States);

    // Read-only unless the engine reports the node editable (a text field, an editing host; #1385) or its role edits.
    public bool IsReadOnly =>
        !(Node.States.HasFlag(AccessibilityStates.Editable) || IsEditable(Role)) || Node.States.HasFlag(AccessibilityStates.Disabled);

    public string Value => Node.Value ?? string.Empty;

    public ExpandCollapseState ExpandCollapseState =>
        Node.States.HasFlag(AccessibilityStates.Expanded) ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

    public void Invoke() => Perform(AccessibilityAction.Click);

    public void Toggle() => Perform(AccessibilityAction.Click);

    public void SetValue(string value) =>
        throw new InvalidOperationException("The value of a page's control is set by typing into the page.");

    public void Expand()
    {
        if (ExpandCollapseState != ExpandCollapseState.Expanded)
        {
            Perform(AccessibilityAction.Click);
        }
    }

    public void Collapse()
    {
        if (ExpandCollapseState == ExpandCollapseState.Expanded)
        {
            Perform(AccessibilityAction.Click);
        }
    }

    /// <summary>The control type of an ARIA role (HTML-AAM and Core-AAM's UIA mappings, simplified; as the Avalonia peers).</summary>
    internal static AutomationControlType ControlTypeOf(string role) => role switch
    {
        "document" => AutomationControlType.Document,
        "link" => AutomationControlType.Hyperlink,
        "button" => AutomationControlType.Button,
        "checkbox" or "switch" => AutomationControlType.CheckBox,
        "radio" => AutomationControlType.RadioButton,
        "textbox" or "searchbox" => AutomationControlType.Edit,
        "combobox" => AutomationControlType.ComboBox,
        "listbox" or "list" => AutomationControlType.List,
        "option" or "listitem" => AutomationControlType.ListItem,
        "heading" or "text" or "paragraph" => AutomationControlType.Text,
        "img" or "image" => AutomationControlType.Image,
        "table" => AutomationControlType.Table,
        "grid" or "treegrid" => AutomationControlType.DataGrid,
        "row" => AutomationControlType.DataItem,
        "columnheader" or "rowheader" => AutomationControlType.HeaderItem,
        "menu" => AutomationControlType.Menu,
        "menubar" => AutomationControlType.MenuBar,
        "menuitem" or "menuitemcheckbox" or "menuitemradio" => AutomationControlType.MenuItem,
        "tablist" => AutomationControlType.Tab,
        "tab" => AutomationControlType.TabItem,
        "tree" => AutomationControlType.Tree,
        "treeitem" => AutomationControlType.TreeItem,
        "progressbar" or "meter" => AutomationControlType.ProgressBar,
        "slider" => AutomationControlType.Slider,
        "spinbutton" => AutomationControlType.Spinner,
        "scrollbar" => AutomationControlType.ScrollBar,
        "separator" => AutomationControlType.Separator,
        "toolbar" => AutomationControlType.ToolBar,
        "tooltip" => AutomationControlType.ToolTip,
        "status" => AutomationControlType.StatusBar,
        "dialog" or "alertdialog" or "tabpanel" => AutomationControlType.Pane,
        _ => AutomationControlType.Group,
    };

    private static bool IsInvokable(string role) => role is "link" or "button" or "menuitem" or "tab";

    private static bool IsToggle(string role) => role is "checkbox" or "switch" or "radio" or "menuitemcheckbox" or "menuitemradio";

    private static bool HasValue(string role) =>
        IsEditable(role) || role is "slider" or "spinbutton" or "progressbar" or "meter";

    private static bool IsEditable(string role) => role is "textbox" or "searchbox" or "combobox";

    private static bool IsExpandable(AccessibilityStates states) =>
        (states & (AccessibilityStates.Expanded | AccessibilityStates.Collapsed)) != 0;

    private static ToggleState ToggleStateOf(AccessibilityStates states) =>
        states.HasFlag(AccessibilityStates.Mixed) ? ToggleState.Indeterminate
        : states.HasFlag(AccessibilityStates.Checked) ? ToggleState.On
        : ToggleState.Off;

    /// <summary>Raises the property events of what changed between two versions of the node.</summary>
    internal void OnNodeChanged(AccessibilityNode old, AccessibilityNode node)
    {
        if (old.Name != node.Name)
        {
            RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, old.Name, node.Name);
        }

        if (old.Description != node.Description)
        {
            RaisePropertyChangedEvent(AutomationElementIdentifiers.HelpTextProperty, old.Description, node.Description);
        }

        if (old.Value != node.Value && HasValue(node.Role ?? string.Empty))
        {
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, old.Value, node.Value);
        }

        if (ToggleStateOf(old.States) != ToggleStateOf(node.States) && IsToggle(node.Role ?? string.Empty))
        {
            RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty, ToggleStateOf(old.States), ToggleStateOf(node.States));
        }

        if (old.States.HasFlag(AccessibilityStates.Expanded) != node.States.HasFlag(AccessibilityStates.Expanded) && IsExpandable(node.States))
        {
            RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                old.States.HasFlag(AccessibilityStates.Expanded) ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed,
                ExpandCollapseState);
        }
    }

    public override object? GetPattern(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.Invoke when IsInvokable(Role) => this,
        PatternInterface.Toggle when IsToggle(Role) => this,
        // An editing host with a role of its own (#1385) offers Value too, so its IsReadOnly reaches screen readers.
        PatternInterface.Value when HasValue(Role) || Node.States.HasFlag(AccessibilityStates.Editable) => this,
        PatternInterface.ExpandCollapse when IsExpandable(Node.States) => this,
        _ => null,
    };

    protected override List<AutomationPeer> GetChildrenCore() =>
        view.ChildIdsOf(Id).Select(view.PeerOf).OfType<AutomationPeer>().ToList();

    protected override AutomationControlType GetAutomationControlTypeCore() => ControlTypeOf(Role);

    protected override string GetClassNameCore() => Role;

    protected override string GetAutomationIdCore() => string.Empty;

    protected override string GetNameCore() => Node.Name ?? string.Empty;

    protected override string GetHelpTextCore() => Node.Description ?? string.Empty;

    protected override AutomationHeadingLevel GetHeadingLevelCore() =>
        Node.Level is >= 1 and <= 9 && Role == "heading" ? AutomationHeadingLevel.Level1 + (Node.Level - 1) : AutomationHeadingLevel.None;

    protected override string GetAcceleratorKeyCore() => string.Empty;

    protected override string GetAccessKeyCore() => string.Empty;

    protected override string GetItemStatusCore() => string.Empty;

    protected override string GetItemTypeCore() => string.Empty;

    protected override AutomationPeer? GetLabeledByCore() => null;

    protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.None;

    protected override Rect GetBoundingRectangleCore() => view.Owner.PageToScreen(Node);

    protected override Point GetClickablePointCore()
    {
        var bounds = GetBoundingRectangle();
        return bounds.IsEmpty ? new Point(double.NaN, double.NaN) : new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
    }

    protected override bool IsOffscreenCore()
    {
        var bounds = GetBoundingRectangle();
        return bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 || !bounds.IntersectsWith(view.Owner.SurfaceOnScreen());
    }

    protected override bool HasKeyboardFocusCore() => Node.States.HasFlag(AccessibilityStates.Focused);

    protected override bool IsKeyboardFocusableCore() => Node.States.HasFlag(AccessibilityStates.Focusable);

    protected override bool IsEnabledCore() => !Node.States.HasFlag(AccessibilityStates.Disabled);

    protected override bool IsPasswordCore() => false;

    protected override bool IsRequiredForFormCore() => Node.States.HasFlag(AccessibilityStates.Required);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;

    protected override void SetFocusCore() => view.Owner.Core.PerformAccessibilityAction(Id, AccessibilityAction.Focus);

    private void Perform(AccessibilityAction action)
    {
        if (Node.States.HasFlag(AccessibilityStates.Disabled))
        {
            throw new ElementNotEnabledException();
        }

        view.Owner.Core.PerformAccessibilityAction(Id, action);
    }
}
