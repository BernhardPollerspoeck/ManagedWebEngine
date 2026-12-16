using System.Globalization;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core;

/// <summary>
/// Text controls (#1179): which elements are edited as text (input of the types text, search, email, url, tel, password and
/// number, the latter as plain text, and textarea), their value with maxlength, readonly and disabled, and the editing
/// operations on their <see cref="FormControlState"/>. Engine thread.
/// </summary>
internal static class TextFields
{
    /// <summary>An input edited as one line of text, or a textarea.</summary>
    public static bool IsTextControl(Element element) => FormValidation.IsTextControl(element);

    public static bool IsMultiline(Element element) => element.LocalName == "textarea";

    public static bool IsPassword(Element element) => element.LocalName == "input" && InputType(element) == "password";

    /// <summary>Neither disabled nor readonly: the user may change the value.</summary>
    public static bool IsMutable(Element element) => !element.HasAttribute("disabled") && !element.HasAttribute("readonly");

    /// <summary>The maxlength attribute (a valid non-negative integer), null without a limit.</summary>
    public static int? MaxLength(Element element) =>
        int.TryParse(element.GetAttribute("maxlength")?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>The control's state, created on first use from the value attribute (line breaks stripped) or the textarea's text.</summary>
    public static FormControlState StateOf(Element element) => element.GetOrCreateFormState(IsMultiline(element)
        ? Normalize(element.TextContent ?? string.Empty)
        : StripLineBreaks(element.GetAttribute("value") ?? string.Empty));

    /// <summary>
    /// Typed or pasted text replaces the selection; line breaks are dropped in a single-line control, other control characters
    /// everywhere; maxlength cuts what does not fit. False if nothing changed (readonly, disabled, nothing fits).
    /// </summary>
    public static bool Insert(Element element, string text)
    {
        if (!IsMutable(element))
        {
            return false;
        }

        var state = StateOf(element);
        text = Normalize(text);
        text = IsMultiline(element) ? text : StripLineBreaks(text);
        text = new string([.. text.Where(c => c is '\n' or '\t' || !char.IsControl(c))]);
        if (MaxLength(element) is { } max)
        {
            var room = Math.Max(0, max - (state.Value.Length - (state.SelectionEnd - state.SelectionStart)));
            if (text.Length > room)
            {
                // Never split a surrogate pair.
                var cut = room > 0 && char.IsHighSurrogate(text[room - 1]) ? room - 1 : room;
                text = text[..cut];
            }
        }

        if (text.Length == 0 && state.SelectionStart == state.SelectionEnd)
        {
            return false;
        }

        Replace(state, state.SelectionStart, state.SelectionEnd, text);
        return true;
    }

    /// <summary>
    /// The text an IME composes into the field (#1384), cleaned as typed text is: line breaks dropped in a single-line control,
    /// other control characters everywhere. maxlength applies only when it is committed (<see cref="CommittedText"/>).
    /// </summary>
    public static string CompositionText(Element element, string text)
    {
        text = Normalize(text);
        text = IsMultiline(element) ? text : StripLineBreaks(text);
        return new string([.. text.Where(c => c is '\n' or '\t' || !char.IsControl(c))]);
    }

    /// <summary>The committed composition text, cut to what maxlength leaves beside the rest of the value.</summary>
    public static string CommittedText(Element element, FormControlState state, string text)
    {
        if (MaxLength(element) is { } max && state.IsComposing)
        {
            var room = Math.Max(0, max - (state.Value.Length - (state.CompositionEnd - state.CompositionStart)));
            if (text.Length > room)
            {
                text = text[..(room > 0 && char.IsHighSurrogate(text[room - 1]) ? room - 1 : room)];
            }
        }

        return text;
    }

    /// <summary>Backspace (Ctrl: the word before the caret): deletes the selection, else what lies before the caret.</summary>
    public static bool DeleteBackward(Element element, bool word)
    {
        if (!IsMutable(element))
        {
            return false;
        }

        var state = StateOf(element);
        if (state.SelectionStart != state.SelectionEnd)
        {
            Replace(state, state.SelectionStart, state.SelectionEnd, string.Empty);
            return true;
        }

        var caret = state.Caret;
        if (caret == 0)
        {
            return false;
        }

        Replace(state, word ? PreviousWord(element, state.Value, caret) : PreviousCharacter(state.Value, caret), caret, string.Empty);
        return true;
    }

    /// <summary>Delete (Ctrl: the word after the caret): deletes the selection, else what follows the caret.</summary>
    public static bool DeleteForward(Element element, bool word)
    {
        if (!IsMutable(element))
        {
            return false;
        }

        var state = StateOf(element);
        if (state.SelectionStart != state.SelectionEnd)
        {
            Replace(state, state.SelectionStart, state.SelectionEnd, string.Empty);
            return true;
        }

        var caret = state.Caret;
        if (caret == state.Value.Length)
        {
            return false;
        }

        Replace(state, caret, word ? NextWord(element, state.Value, caret) : NextCharacter(state.Value, caret), string.Empty);
        return true;
    }

    /// <summary>
    /// A caret movement key (ArrowLeft/Right/Up/Down, Home, End); Ctrl moves by word (Home/End: to the start or end of the
    /// whole value), Shift extends the selection. False for other keys.
    /// </summary>
    public static bool Move(Element element, string key, bool control, bool shift)
    {
        var state = StateOf(element);
        var value = state.Value;
        var caret = state.Caret;
        var collapsed = state.SelectionStart == state.SelectionEnd;
        int? target = key switch
        {
            // Without Shift a selection collapses to its start (left) or end (right).
            "ArrowLeft" when !shift && !collapsed && !control => state.SelectionStart,
            "ArrowRight" when !shift && !collapsed && !control => state.SelectionEnd,
            "ArrowLeft" => control ? PreviousWord(element, value, caret) : PreviousCharacter(value, caret),
            "ArrowRight" => control ? NextWord(element, value, caret) : NextCharacter(value, caret),
            "Home" => control || !IsMultiline(element) ? 0 : LineStart(value, caret),
            "End" => control || !IsMultiline(element) ? value.Length : LineEnd(value, caret),
            "ArrowUp" => IsMultiline(element) ? VerticalLine(value, caret, up: true) : 0,
            "ArrowDown" => IsMultiline(element) ? VerticalLine(value, caret, up: false) : value.Length,
            _ => null,
        };
        if (target is not { } position)
        {
            return false;
        }

        state.Select(shift ? state.Anchor : position, position);
        return true;
    }

    public static void SelectAll(Element element)
    {
        var state = StateOf(element);
        state.Select(0, state.Value.Length);
    }

    /// <summary>The selected text; empty for a password field, whose value is never copied.</summary>
    public static string SelectedText(Element element)
    {
        var state = StateOf(element);
        return IsPassword(element) ? string.Empty : state.Value[state.SelectionStart..state.SelectionEnd];
    }

    private static void Replace(FormControlState state, int start, int end, string text) =>
        state.SetValue(string.Concat(state.Value.AsSpan(0, start), text, state.Value.AsSpan(end)), start + text.Length);

    private static string InputType(Element element) => (element.GetAttribute("type") ?? "text").Trim().ToLowerInvariant();

    // The API value of a textarea: CR LF and CR become LF.
    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string StripLineBreaks(string text) => text.Replace("\r", string.Empty, StringComparison.Ordinal)
        .Replace("\n", string.Empty, StringComparison.Ordinal);

    private static int PreviousCharacter(string value, int caret) =>
        caret >= 2 && char.IsLowSurrogate(value[caret - 1]) && char.IsHighSurrogate(value[caret - 2]) ? caret - 2 : Math.Max(0, caret - 1);

    private static int NextCharacter(string value, int caret) =>
        caret + 1 < value.Length && char.IsHighSurrogate(value[caret]) && char.IsLowSurrogate(value[caret + 1])
            ? caret + 2
            : Math.Min(value.Length, caret + 1);

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c);

    // Ctrl+Left: skips the non-word characters before the caret, then the word. A password is one word.
    private static int PreviousWord(Element element, string value, int caret)
    {
        if (IsPassword(element))
        {
            return 0;
        }

        var index = caret;
        while (index > 0 && !IsWordCharacter(value[index - 1]))
        {
            index--;
        }

        while (index > 0 && IsWordCharacter(value[index - 1]))
        {
            index--;
        }

        return index;
    }

    // Ctrl+Right: skips the rest of the word, then the non-word characters after it (to the start of the next word).
    private static int NextWord(Element element, string value, int caret)
    {
        if (IsPassword(element))
        {
            return value.Length;
        }

        var index = caret;
        while (index < value.Length && IsWordCharacter(value[index]))
        {
            index++;
        }

        while (index < value.Length && !IsWordCharacter(value[index]))
        {
            index++;
        }

        return index;
    }

    private static int LineStart(string value, int caret) => caret == 0 ? 0 : value.LastIndexOf('\n', caret - 1) + 1;

    private static int LineEnd(string value, int caret) => value.IndexOf('\n', caret) is var end and >= 0 ? end : value.Length;

    // Up and Down in a textarea move to the same column of the previous or next line of the value (its line feeds); before
    // the first line Up goes to the start, after the last Down to the end.
    private static int VerticalLine(string value, int caret, bool up)
    {
        var start = LineStart(value, caret);
        var column = caret - start;
        if (up)
        {
            if (start == 0)
            {
                return 0;
            }

            var previousStart = LineStart(value, start - 1);
            return Math.Min(previousStart + column, start - 1);
        }

        var end = LineEnd(value, caret);
        if (end == value.Length)
        {
            return value.Length;
        }

        var nextStart = end + 1;
        return Math.Min(nextStart + column, LineEnd(value, nextStart));
    }
}
