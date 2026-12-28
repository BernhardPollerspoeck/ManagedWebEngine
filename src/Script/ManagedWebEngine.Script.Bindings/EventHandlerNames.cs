namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The event handlers both engines bind (HTML 8.1.8, #1475): the <c>on*</c> attributes and content attributes of the
/// engine's events and the common ones of GlobalEventHandlers, which of them body and frameset reflect from the window, and
/// which only the window (and body) has.
/// </summary>
public static class EventHandlerNames
{
    /// <summary>The event types that have a handler, in the order the bindings define them.</summary>
    public static IReadOnlyList<string> Events { get; } =
    [
        "abort", "auxclick", "beforeinput", "beforetoggle", "beforeunload", "blur", "cancel", "change", "click", "close", "contextmenu", "copy", "cut", "dblclick", "drag", "dragend", "dragenter", "dragleave", "dragover", "dragstart", "drop",
        "error", "focus", "fullscreenchange", "fullscreenerror", "input", "invalid",
        "keydown", "keypress", "keyup", "load", "mousedown", "mouseenter", "mouseleave", "mousemove", "mouseout", "mouseover",
        "mouseup", "paste", "pointercancel", "pointerdown", "pointerenter", "pointerleave", "pointermove", "pointerout", "pointerover",
        "pointerup", "reset", "resize", "scroll", "scrollend", "selectionchange", "selectstart", "submit", "wheel",
    ];

    private static readonly HashSet<string> EventSet = new(Events, StringComparer.Ordinal);

    /// <summary>The handlers of body (and frameset) that are the window's (HTML "window-reflecting body element event handler set").</summary>
    public static IReadOnlySet<string> WindowReflecting { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "beforeunload", "blur", "error", "focus", "load", "resize", "scroll" };

    /// <summary>The handlers only the window (and body) has (HTML WindowEventHandlers), not every element and the document.</summary>
    public static IReadOnlySet<string> WindowOnly { get; } = new HashSet<string>(StringComparer.Ordinal) { "beforeunload" };

    /// <summary>The event type of a handler content attribute (onclick: click); null for any other attribute.</summary>
    public static string? EventOfAttribute(string name) =>
        name.StartsWith("on", StringComparison.Ordinal) && EventSet.Contains(name[2..]) ? name[2..] : null;
}
