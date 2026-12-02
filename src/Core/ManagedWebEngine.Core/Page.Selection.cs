using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Text selection on the page: drag with the left button (the viewport scrolls when the pointer leaves it at an edge), a
/// double-click selects a word, a triple click the paragraph, Shift+click and Shift+Left/Right (with Ctrl by word) extend the
/// selection from its anchor, a click clears, Ctrl+A selects everything and Ctrl+C sends the text to the host
/// (<see cref="CopyToClipboard"/>).
/// </summary>
internal sealed partial class Page
{
    /// <summary>The longest time between two presses of a double-click.</summary>
    internal const long DoubleClickMs = 500;

    /// <summary>The farthest two presses of a double-click may lie apart, in device px.</summary>
    internal const float DoubleClickDistance = 4;

    private readonly TextSelection _selection = new();
    private bool _selecting;
    private long? _lastPressMs;
    private int _pressCount;
    private Point _lastPress;

    private void ResetSelection()
    {
        _selection.Clear();
        _selecting = false;
        _lastPressMs = null;
        _pressCount = 0;
    }

    private void SelectionPointer(PointerInput pointer)
    {
        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                var repeated = _lastPressMs is { } last && pointer.TimestampMs - last <= DoubleClickMs
                    && Math.Abs(pointer.X - _lastPress.X) <= DoubleClickDistance && Math.Abs(pointer.Y - _lastPress.Y) <= DoubleClickDistance;
                _pressCount = repeated ? _pressCount + 1 : 1;
                _lastPressMs = pointer.TimestampMs;
                _lastPress = new Point(pointer.X, pointer.Y);
                _selecting = false;
                var position = TextPositionAt(pointer.X, pointer.Y);
                // A press into a text field selects inside the field (Page.Forms.cs), not on the page.
                if (FocusedTextControl is not null || position is not { } press || !TextSelection.IsSelectable(press.Node))
                {
                    SetSelection(null);
                }
                else if (pointer.Modifiers.HasFlag(Modifiers.Shift) && _selection.Anchor is { } anchorOfShift)
                {
                    // Shift+click extends from the anchor, and a drag after it goes on from the same anchor.
                    _pressCount = 1;
                    SetSelection((anchorOfShift, press));
                    _selecting = true;
                }
                else if (_pressCount == 2)
                {
                    var (start, end) = TextSelection.WordAt(press);
                    SetSelection((start, end));
                }
                else if (_pressCount >= 3)
                {
                    SetSelection(TextSelection.ParagraphAt(press));
                }
                else
                {
                    SetSelection((press, press));
                    _selecting = true;
                }

                break;

            case PointerAction.Move when _selecting && pointer.Buttons.HasFlag(MouseButtons.Left):
                // Outside the viewport the page scrolls by the overshoot and the selection follows to the edge.
                var overX = pointer.X < 0 ? pointer.X : pointer.X > Width ? pointer.X - Width : 0;
                var overY = pointer.Y < 0 ? pointer.Y : pointer.Y > Height ? pointer.Y - Height : 0;
                if (overX != 0 || overY != 0)
                {
                    ScrollTo(new Point(_scroll.X + overX / DeviceScale, _scroll.Y + overY / DeviceScale));
                }

                if (_selection.Anchor is { } anchor
                    && TextPositionAt(Math.Clamp(pointer.X, 0, Width), Math.Clamp(pointer.Y, 0, Height)) is { } focus)
                {
                    SetSelection((anchor, focus));
                }

                break;

            case PointerAction.Up when pointer.Button == MouseButton.Left:
            case PointerAction.Move when _selecting:
                _selecting = false;
                break;
        }
    }

    /// <summary>Ctrl+A, Ctrl+C and Shift (+Ctrl) with Left or Right; true if the key was one of them and was used.</summary>
    private bool SelectionKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down)
        {
            return false;
        }

        if (key.Modifiers.HasFlag(Modifiers.Shift) && !key.Modifiers.HasFlag(Modifiers.Alt) && !key.Modifiers.HasFlag(Modifiers.Meta)
            && key.Key is "ArrowLeft" or "ArrowRight")
        {
            return ExtendSelection(key);
        }

        if (key.Modifiers != Modifiers.Control)
        {
            return false;
        }

        if (key.Key is "a" or "A")
        {
            if (_document is { } document)
            {
                _selection.SelectAll(document);
                _needsFrame = true;
            }

            return true;
        }

        if (key.Key is "c" or "C")
        {
            if (_selection.Range is { } range && _fragments is { } fragments && TextSelection.TextOf(fragments, range) is { Length: > 0 } text)
            {
                Publish(new CopyToClipboard(_id, text));
            }

            return true;
        }

        return false;
    }

    // Shift+Left/Right move the focus end of the selection by a character, with Ctrl by a word. Only with a selection (or a
    // click that placed its anchor) and not while a form field has the focus: that is the field's own selection (#1179).
    private bool ExtendSelection(KeyInput key)
    {
        if (_selection.Anchor is not { } anchor || _selection.Focus is not { } focus || _fragments is not { } fragments
            || _input.Focused is { } focused && IsTextField(focused))
        {
            return false;
        }

        var caret = new CaretMap(fragments);
        if (caret.IsEmpty)
        {
            return false;
        }

        // Left and Right are visual: in right-to-left text Right moves back in the text.
        var forward = (key.Key == "ArrowRight") != caret.IsRtl(caret.IndexOf(focus));
        if (caret.Move(focus, forward, key.Modifiers.HasFlag(Modifiers.Control)) is { } moved)
        {
            SetSelection((anchor, moved));
        }

        return true;
    }

    private static bool IsTextField(Element element) => element.IsHtml && element.LocalName is "input" or "textarea" or "select";

    private void SetSelection((TextPosition Anchor, TextPosition Focus)? selection)
    {
        var before = _selection.Range;
        if (selection is { } ends)
        {
            _selection.Select(ends.Anchor, ends.Focus);
        }
        else
        {
            _selection.Clear();
        }

        if (before != _selection.Range)
        {
            _needsFrame = true;
        }
    }

    private TextPosition? TextPositionAt(float deviceX, float deviceY) =>
        _fragments is { } fragments
            ? _pipeline.HitTestText(fragments, new Point(deviceX / DeviceScale + _scroll.X, deviceY / DeviceScale + _scroll.Y))
            : null;
}
