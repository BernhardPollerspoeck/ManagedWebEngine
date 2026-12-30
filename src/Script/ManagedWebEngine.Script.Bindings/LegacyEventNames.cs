namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The legacy names of document.createEvent (DOM standard 4.5, #1517, #1582), which both engines take: the interface a name
/// stands for, ASCII case-insensitive, of the interfaces the engines have.
/// </summary>
public static class LegacyEventNames
{
    /// <summary>The interface <paramref name="name"/> stands for; null for a name createEvent does not know (a NotSupportedError).</summary>
    public static string? InterfaceOf(string name) => new string([.. name.Select(c => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c)]) switch
    {
        "event" or "events" or "htmlevents" or "svgevents" => "Event",
        "customevent" => "CustomEvent",
        "uievent" or "uievents" => "UIEvent",
        "mouseevent" or "mouseevents" => "MouseEvent",
        "keyboardevent" => "KeyboardEvent",
        "focusevent" => "FocusEvent",
        "compositionevent" => "CompositionEvent",
        "dragevent" => "DragEvent",
        "hashchangeevent" => "HashChangeEvent",
        "beforeunloadevent" => "BeforeUnloadEvent",
        _ => null,
    };

    /// <summary>The message of the NotSupportedError for a name createEvent does not know.</summary>
    public static string Unknown(string name) => $"Failed to execute 'createEvent' on 'Document': The provided event type ('{name}') is invalid.";
}
