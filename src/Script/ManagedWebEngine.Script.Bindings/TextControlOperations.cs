using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The selection API of text controls that both engines' bindings call (HTML 4.10.18.6): which controls it applies to, and
/// setRangeText() (#1607), which replaces a range of the form control state's value and moves the selection by the selection
/// mode.
/// </summary>
public static class TextControlOperations
{
    /// <summary>
    /// Whether the selection API applies to <paramref name="element"/>: textarea and the text-like inputs; the selection
    /// attributes, setSelectionRange and setRangeText (<paramref name="selectionAttributes"/>) not to the email and number
    /// types, select() does.
    /// </summary>
    public static bool SelectionApplies(Element element, bool selectionAttributes) =>
        FormValidation.IsTextControl(element)
        && !(selectionAttributes && element.LocalName == "input" && AttributeReflection.EnumeratedType(element, "text") is "email" or "number");

    /// <summary>
    /// The form control state of a text control the selection attributes apply to, created from its value (the text content of
    /// a textarea, <paramref name="inputValue"/> of an input); an InvalidStateError for any other element.
    /// </summary>
    public static FormControlState SelectableState(Element element, Func<string> inputValue) =>
        SelectionApplies(element, selectionAttributes: true)
            ? element.GetOrCreateFormState(element.LocalName == "textarea" ? element.TextContent ?? string.Empty : inputValue())
            : throw new DomException("InvalidStateError",
                $"The input element's type ('{AttributeReflection.EnumeratedType(element, "text")}') does not support selection.");

    /// <summary>
    /// setRangeText with its arguments converted (<paramref name="argumentCount"/> of them): replaces <paramref name="start"/>
    /// to <paramref name="end"/> (the selection when they are null) with <paramref name="replacement"/>;
    /// <paramref name="selectMode"/> is "select", "start", "end" or "preserve". As in WebIDL, a call that matches neither
    /// overload (no argument or two) and an unknown mode are a TypeError before the control is checked.
    /// </summary>
    public static void SetRangeText(Element element, Func<string> inputValue, int argumentCount, string replacement, uint? start,
        uint? end, string selectMode)
    {
        if (argumentCount is 0 or 2)
        {
            throw BindingError.Type($"Failed to execute 'setRangeText': {(argumentCount == 0 ? "1 argument required" : "3 arguments required")}, but only {argumentCount} present.");
        }

        if (selectMode is not ("select" or "start" or "end" or "preserve"))
        {
            throw BindingError.Type($"Failed to execute 'setRangeText': The provided value '{selectMode}' is not a valid enum value of type SelectionMode.");
        }

        var state = SelectableState(element, inputValue);
        // A password the host filled reads as empty to scripts (#1392): the script's replacement works on that empty value and
        // the result is the script's own, no longer hidden.
        var hidden = state.ValueHiddenFromScript;
        var value = hidden ? string.Empty : state.Value;
        var selectionStart = hidden ? 0 : state.SelectionStart;
        var selectionEnd = hidden ? 0 : state.SelectionEnd;
        if (start is { } s && end is { } e && s > e)
        {
            throw new DomException("IndexSizeError", $"Failed to execute 'setRangeText': The provided start value ({s}) is larger than the provided end value ({e}).");
        }

        var from = (int)Math.Min(start ?? (uint)selectionStart, (uint)value.Length);
        var to = (int)Math.Min(end ?? (uint)selectionEnd, (uint)value.Length);
        var newEnd = from + replacement.Length;
        switch (selectMode)
        {
            case "select":
                (selectionStart, selectionEnd) = (from, newEnd);
                break;
            case "start":
                selectionStart = selectionEnd = from;
                break;
            case "end":
                selectionStart = selectionEnd = newEnd;
                break;
            default:
                var delta = replacement.Length - (to - from);
                selectionStart = selectionStart > to ? selectionStart + delta : selectionStart > from ? from : selectionStart;
                selectionEnd = selectionEnd > to ? selectionEnd + delta : selectionEnd > from ? newEnd : selectionEnd;
                break;
        }

        state.ValueHiddenFromScript = false;
        state.SetValue(string.Concat(value.AsSpan(0, from), replacement, value.AsSpan(to)), selectionEnd);
        state.Select(selectionStart, selectionEnd);
    }
}
