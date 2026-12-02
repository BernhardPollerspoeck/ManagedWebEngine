using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// Editing in text controls (#1179): typed text (<see cref="TextInput"/>) and pasted text (<see cref="PasteText"/>) go into
/// the focused text field; while one has the focus, the keys edit it (caret and word movement, Shift for selection,
/// Backspace and Delete, Ctrl+A/C/X inside the field, Enter in a textarea) instead of scrolling the viewport. The caret
/// blinks by scheduled frames while a field has the focus. autofocus focuses its element once the document is shown. The
/// field is the one focused in the focused browsing context (the one clicked last), so fields inside iframes edit alike.
/// </summary>
internal sealed partial class Page
{
    private Element? _caretOwner;
    private CancellationTokenSource? _blink;

    /// <summary>The focused element of the focused context if it is a text control.</summary>
    private Element? FocusedTextControl =>
        (_focusedContext ?? _top).Input.Focused is { } focused && TextFields.IsTextControl(focused) ? focused : null;

    /// <summary>
    /// Typed text: inserted into the focused text field, ignored without one, and held back after a canceled keydown or
    /// when a beforeinput listener cancels it.
    /// </summary>
    public void TextInput(string text)
    {
        if (_suppressText)
        {
            _suppressText = false;
            return;
        }

        Insert(text, "insertText");
    }

    /// <summary>Pasted text from the host's clipboard: like typed text (beforeinput's inputType is insertFromPaste).</summary>
    public void Paste(string text) => Insert(text, "insertFromPaste");

    private void Insert(string text, string inputType)
    {
        if (FocusedTextControl is { } field && FireBeforeInput(field, text, inputType) && TextFields.Insert(field, text))
        {
            Edited();
        }
    }

    /// <summary>A key while a text field has the focus; true if the field handled it (Tab never: it moves the focus).</summary>
    private bool FieldKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down || FocusedTextControl is not { } field)
        {
            return false;
        }

        var control = key.Modifiers.HasFlag(Modifiers.Control);
        var shift = key.Modifiers.HasFlag(Modifiers.Shift);
        if (key.Modifiers.HasFlag(Modifiers.Alt) || key.Modifiers.HasFlag(Modifiers.Meta) || key.Key == "Tab")
        {
            return false;
        }

        switch (key.Key)
        {
            case "a" or "A" when control:
                TextFields.SelectAll(field);
                CaretMoved();
                return true;

            case "c" or "C" when control:
                if (TextFields.SelectedText(field) is { Length: > 0 } copied)
                {
                    Publish(new CopyToClipboard(_id, copied));
                }

                return true;

            case "x" or "X" when control:
                if (TextFields.SelectedText(field) is { Length: > 0 } cut && TextFields.IsMutable(field))
                {
                    Publish(new CopyToClipboard(_id, cut));
                    if (TextFields.DeleteBackward(field, word: false))
                    {
                        Edited();
                    }
                }

                return true;

            case "v" or "V" when control:
                // The host reads its clipboard and sends PasteText; the key itself does nothing.
                return true;

            case "Backspace":
                if (TextFields.DeleteBackward(field, control))
                {
                    Edited();
                }

                return true;

            case "Delete":
                if (TextFields.DeleteForward(field, control))
                {
                    Edited();
                }

                return true;

            case "Enter":
                // Enter inserts a line break in a textarea; in an input it would submit the form (#1180).
                if (TextFields.IsMultiline(field) && !control && TextFields.Insert(field, "\n"))
                {
                    Edited();
                }

                return true;

            case "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Home" or "End":
                TextFields.Move(field, key.Key, control, shift);
                CaretMoved();
                return true;

            case "PageUp" or "PageDown":
                // The viewport scrolls only without a focused field.
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// The value of the focused field changed through the user. Hook for the JavaScript bindings (#1172): fire input
    /// here (and change when the field loses the focus), and honour preventDefault of keydown and beforeinput before the
    /// edit is applied.
    /// </summary>
    private void Edited() => CaretMoved();

    /// <summary>The caret or selection of the focused field moved: the caret shows at once and blinks again from there.</summary>
    private void CaretMoved()
    {
        _caretOwner = null;
        UpdateCaret();
    }

    /// <summary>
    /// Starts the caret blinking when a text field got the focus and stops it when the focus left; called after every input
    /// that can move the focus.
    /// </summary>
    private void UpdateCaret()
    {
        var field = FocusedTextControl;
        if (field == _caretOwner)
        {
            return;
        }

        _blink?.Cancel();
        _blink = null;
        _caretOwner = field;
        if (field is null)
        {
            return;
        }

        var state = TextFields.StateOf(field);
        state.CaretVisible = true;
        if (Services.CaretBlinkInterval is { } interval && interval > TimeSpan.Zero)
        {
            _blink = new CancellationTokenSource();
            _ = BlinkAsync(state, interval, _blink.Token);
        }
    }

    // Runs on the engine thread (its synchronization context): every toggle marks layout dirty, so the rendering update after
    // the task brings the next frame.
    private static async Task BlinkAsync(FormControlState state, TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);
                state.CaretVisible = !state.CaretVisible;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StopCaret()
    {
        _blink?.Cancel();
        _blink = null;
        _caretOwner = null;
    }

    /// <summary>
    /// HTML 6.6.5: the first rendered, focusable element with autofocus gets the focus when the document of
    /// <paramref name="context"/> is shown.
    /// </summary>
    internal void Autofocus(BrowsingContext context, Document document)
    {
        var candidate = document.DocumentElement is { } root ? FindAutofocus(root) : null;
        if (candidate is not null)
        {
            context.Input.Focus(candidate, visible: TextFields.IsTextControl(candidate));
            UpdateCaret();
        }
    }

    private static Element? FindAutofocus(Element element)
    {
        if (ElementStyle.Of(element)?.Style.Display == Display.None)
        {
            return null;
        }

        if (element.HasAttribute("autofocus") && InputState.IsFocusable(element))
        {
            return element;
        }

        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (FindAutofocus(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// A left press inside a text field puts its caret at the pressed character (Shift: extends the selection to it). The
    /// field's text is generated content, so its fragments are found by the field's box and its source offsets.
    /// </summary>
    private void FieldPointer(PointerInput pointer, BrowsingContext context)
    {
        if (pointer.Action != PointerAction.Down || pointer.Button != MouseButton.Left || FocusedTextControl is not { } field
            || context.Fragments is not { } fragments || ViewportOrigin(context) is not { } origin)
        {
            UpdateCaret();
            return;
        }

        // The state first: on the first press it does not exist yet, and the shown text is its initial value.
        var state = TextFields.StateOf(field);
        var point = new Primitives.Point(pointer.X / DeviceScale - origin.X + context.Scroll.X,
            pointer.Y / DeviceScale - origin.Y + context.Scroll.Y);
        if (FieldIndexAt(fragments.Root, field, point, 0, 0) is { } index)
        {
            state.Select(pointer.Modifiers.HasFlag(Modifiers.Shift) ? state.Anchor : index, index);
        }

        CaretMoved();
    }

    // The value index nearest to the point among the text fragments of the field's box: the nearest line first, then the
    // character boundary nearest to x. Null if the field has no box or shows no value (the placeholder, empty).
    private static int? FieldIndexAt(Fragment fragment, Element field, Primitives.Point point, float x, float y)
    {
        x += fragment.Offset.X;
        y += fragment.Offset.Y;
        if (fragment is BoxFragment box && box.Node == field)
        {
            if (TextFields.StateOf(field) is not { Value.Length: > 0 } state)
            {
                return 0;
            }

            int? best = null;
            var bestDy = float.PositiveInfinity;
            foreach (var (text, position) in TextsOf(box, x, y))
            {
                if (text.SourceOffsets.Count != text.Text.Length + 1)
                {
                    continue;
                }

                var dy = point.Y < position.Y ? position.Y - point.Y
                    : point.Y > position.Y + text.Size.Height ? point.Y - position.Y - text.Size.Height : 0;
                if (dy < bestDy)
                {
                    bestDy = dy;
                    best = Math.Min(state.Value.Length, text.SourceOffsets[BoundaryAt(text, point.X - position.X)]);
                }
            }

            return best;
        }

        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            if (FieldIndexAt(child, field, point, x, y) is { } index)
            {
                return index;
            }
        }

        return null;
    }

    private static IEnumerable<(TextFragment Text, Primitives.Point Position)> TextsOf(Fragment fragment, float x, float y)
    {
        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            var childX = x + child.Offset.X;
            var childY = y + child.Offset.Y;
            if (child is TextFragment text)
            {
                yield return (text, new Primitives.Point(childX, childY));
            }
            else
            {
                foreach (var nested in TextsOf(child, childX, childY))
                {
                    yield return nested;
                }
            }
        }
    }

    // The rendered character boundary nearest to x (from the fragment's left edge), as the layout's hit testing finds it.
    private static int BoundaryAt(TextFragment text, float x)
    {
        var run = text.Glyphs;
        var pen = 0f;
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            var advance = run.Advances[g];
            if (x < pen + advance / 2)
            {
                return run.Clusters[g];
            }

            pen += advance;
        }

        return run.TextStart + run.TextLength;
    }
}
