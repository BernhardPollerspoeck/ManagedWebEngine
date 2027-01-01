using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// setRangeText() of input and textarea (HTML 4.10.18.6, #1607), which both engines' bindings call: replaces a range of the
/// form control state's value and moves the selection by the selection mode.
/// </summary>
public static class TextControlOperations
{
    /// <summary>
    /// Replaces <paramref name="start"/> to <paramref name="end"/> (the selection when they are null) with
    /// <paramref name="replacement"/>; <paramref name="selectMode"/> is "select", "start", "end" or "preserve".
    /// </summary>
    public static void SetRangeText(FormControlState state, string replacement, uint? start, uint? end, string selectMode)
    {
        if (selectMode is not ("select" or "start" or "end" or "preserve"))
        {
            throw BindingError.Type($"Failed to execute 'setRangeText': The provided value '{selectMode}' is not a valid enum value of type SelectionMode.");
        }

        var value = state.Value;
        var selectionStart = state.SelectionStart;
        var selectionEnd = state.SelectionEnd;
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

        state.SetValue(string.Concat(value.AsSpan(0, from), replacement, value.AsSpan(to)), selectionEnd);
        state.Select(selectionStart, selectionEnd);
    }
}
