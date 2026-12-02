using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Text selection on the page: drag with the left button (the viewport scrolls when the pointer leaves it at an edge), a
/// double-click selects a word, a click clears, Ctrl+A selects everything and Ctrl+C sends the text to the host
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
    private Point _lastPress;

    private void ResetSelection()
    {
        _selection.Clear();
        _selecting = false;
        _lastPressMs = null;
    }

    private void SelectionPointer(PointerInput pointer)
    {
        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                var doubleClick = _lastPressMs is { } last && pointer.TimestampMs - last <= DoubleClickMs
                    && Math.Abs(pointer.X - _lastPress.X) <= DoubleClickDistance && Math.Abs(pointer.Y - _lastPress.Y) <= DoubleClickDistance;
                _lastPressMs = doubleClick ? null : pointer.TimestampMs;
                _lastPress = new Point(pointer.X, pointer.Y);
                _selecting = false;
                var position = TextPositionAt(pointer.X, pointer.Y);
                // A press into a text field selects inside the field (Page.Forms.cs), not on the page.
                if (FocusedTextControl is not null || position is not { } press || !TextSelection.IsSelectable(press.Node))
                {
                    SetSelection(null);
                }
                else if (doubleClick)
                {
                    var (start, end) = TextSelection.WordAt(press);
                    SetSelection((start, end));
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

    /// <summary>Ctrl+A and Ctrl+C; true if the key was one of them.</summary>
    private bool SelectionKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down || key.Modifiers != Modifiers.Control)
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
