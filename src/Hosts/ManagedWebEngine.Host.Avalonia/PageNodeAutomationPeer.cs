using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The automation peer of one node of the page's accessibility tree: its ARIA role as the control type, name, description,
/// heading level, landmark, states and bounds (in the coordinates of the view's window; Avalonia maps them to the screen).
/// Links, buttons, menu items and tabs offer Invoke, check boxes, switches and radio buttons Toggle (both send the node's
/// Click action), text fields and range controls Value (read only from here: the user types into the page). Focus and
/// BringIntoView send the Focus and ScrollIntoView actions.
/// </summary>
internal sealed class PageNodeAutomationPeer : ControlAutomationPeer, IInvokeProvider, IToggleProvider, IValueProvider
{
    private readonly WebViewAutomationPeer _view;

    /// <param name="anchor">An empty control on the page surface; only its window is used (to map bounds to the screen).</param>
    public PageNodeAutomationPeer(Control anchor, WebViewAutomationPeer view, int id) : base(anchor)
    {
        _view = view;
        Id = id;
    }

    /// <summary>The node's id in the engine's tree.</summary>
    public int Id { get; }

    private AccessibilityNode Node => _view.NodeOf(Id) ?? default;

    public ToggleState ToggleState => ToggleStateOf(Node.States);

    // Read-only unless the engine reports the node editable (a text field, an editing host; #1385) or its role edits.
    public bool IsReadOnly =>
        !(Node.States.HasFlag(AccessibilityStates.Editable) || IsEditable(Node.Role)) || Node.States.HasFlag(AccessibilityStates.Disabled);

    public string Value => Node.Value;

    public void Invoke() => Perform(AccessibilityAction.Click);

    public void Toggle() => Perform(AccessibilityAction.Click);

    public void SetValue(string? value) =>
        throw new InvalidOperationException("The value of a page's control is set by typing into the page.");

    /// <summary>The control type of an ARIA role (HTML-AAM and Core-AAM's UIA mappings, simplified).</summary>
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

    internal static AutomationLandmarkType? LandmarkOf(string role) => role switch
    {
        "banner" => AutomationLandmarkType.Banner,
        "complementary" => AutomationLandmarkType.Complementary,
        "contentinfo" => AutomationLandmarkType.ContentInfo,
        "region" => AutomationLandmarkType.Region,
        "form" => AutomationLandmarkType.Form,
        "main" => AutomationLandmarkType.Main,
        "navigation" => AutomationLandmarkType.Navigation,
        "search" => AutomationLandmarkType.Search,
        _ => null,
    };

    private static bool IsInvokable(string role) => role is "link" or "button" or "menuitem" or "tab";

    private static bool IsToggle(string role) => role is "checkbox" or "switch" or "radio" or "menuitemcheckbox" or "menuitemradio";

    private static bool HasValue(string role) =>
        IsEditable(role) || role is "slider" or "spinbutton" or "progressbar" or "meter";

    private static bool IsEditable(string role) => role is "textbox" or "searchbox" or "combobox";

    private static ToggleState ToggleStateOf(AccessibilityStates states) =>
        states.HasFlag(AccessibilityStates.Mixed) ? ToggleState.Indeterminate
        : states.HasFlag(AccessibilityStates.Checked) ? ToggleState.On
        : ToggleState.Off;

    /// <summary>The node's children changed: the next query reads them again.</summary>
    internal void OnChildrenChanged() => InvalidateChildren();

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

        if (old.Value != node.Value && HasValue(node.Role))
        {
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, old.Value, node.Value);
        }

        if (ToggleStateOf(old.States) != ToggleStateOf(node.States) && IsToggle(node.Role))
        {
            RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty, ToggleStateOf(old.States), ToggleStateOf(node.States));
        }

        if ((old.X, old.Y, old.Width, old.Height) != (node.X, node.Y, node.Width, node.Height))
        {
            RaisePropertyChangedEvent(AutomationElementIdentifiers.BoundingRectangleProperty, null, GetBoundingRectangle());
        }
    }

    protected override object? GetProviderCore(Type providerType)
    {
        var role = Node.Role ?? string.Empty;
        if (providerType == typeof(IInvokeProvider))
        {
            return IsInvokable(role) ? this : null;
        }

        if (providerType == typeof(IToggleProvider))
        {
            return IsToggle(role) ? this : null;
        }

        if (providerType == typeof(IValueProvider))
        {
            // An editing host with a role of its own (#1385) offers Value too, so its IsReadOnly reaches screen readers.
            return HasValue(role) || Node.States.HasFlag(AccessibilityStates.Editable) ? this : null;
        }

        return base.GetProviderCore(providerType);
    }

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
        _view.ChildIdsOf(Id).Select(_view.PeerOf).OfType<AutomationPeer>().ToList();

    protected override AutomationPeer? GetParentCore() => _view.NodeOf(Id) switch
    {
        null => null,
        { Parent: 0 } => _view,
        { Parent: var parent } => _view.PeerOf(parent),
    };

    protected override AutomationControlType GetAutomationControlTypeCore() => ControlTypeOf(Node.Role ?? string.Empty);

    protected override string GetClassNameCore() => Node.Role ?? string.Empty;

    protected override string? GetAutomationIdCore() => null;

    protected override string? GetNameCore() => Node.Name;

    protected override string? GetHelpTextCore() => Node.Description;

    protected override int GetHeadingLevelCore() => Node.Level;

    protected override AutomationLandmarkType? GetLandmarkTypeCore() => LandmarkOf(Node.Role ?? string.Empty);

    protected override Rect GetBoundingRectangleCore() => _view.Owner.PageToRoot(Node);

    protected override bool IsOffscreenCore()
    {
        var bounds = GetBoundingRectangle();
        return bounds.Width <= 0 || bounds.Height <= 0 || !bounds.Intersects(_view.Owner.SurfaceRect());
    }

    protected override bool HasKeyboardFocusCore() => Node.States.HasFlag(AccessibilityStates.Focused);

    protected override bool IsKeyboardFocusableCore() => Node.States.HasFlag(AccessibilityStates.Focusable);

    protected override bool IsEnabledCore() => !Node.States.HasFlag(AccessibilityStates.Disabled);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;

    protected override void SetFocusCore() => _view.Owner.Core.PerformAccessibilityAction(Id, AccessibilityAction.Focus);

    protected override void BringIntoViewCore() => _view.Owner.Core.PerformAccessibilityAction(Id, AccessibilityAction.ScrollIntoView);

    protected override bool ShowContextMenuCore() => false;

    private void Perform(AccessibilityAction action)
    {
        if (Node.States.HasFlag(AccessibilityStates.Disabled))
        {
            throw new ElementNotEnabledException();
        }

        _view.Owner.Core.PerformAccessibilityAction(Id, action);
    }
}
