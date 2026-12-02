using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Text selection, one per browsing context of the page: drag with the left button (the viewport scrolls when the pointer leaves it at an edge), a
/// double-click selects a word, a click clears, Ctrl+A selects everything and Ctrl+C sends the text to the host
/// (<see cref="CopyToClipboard"/>).
/// </summary>
internal sealed partial class Page
{
    /// <summary>The longest time between two presses of a double-click.</summary>
    internal const long DoubleClickMs = 500;

    /// <summary>The farthest two presses of a double-click may lie apart, in device px.</summary>
    internal const float DoubleClickDistance = 4;

    private bool _selecting;
    private long? _lastPressMs;
    private Point _lastPress;

    // The context whose document holds the selection being made or made last; each context keeps its own selection.
    private BrowsingContext? _selectionContext;

    private void ResetSelection()
    {
        _selecting = false;
        _lastPressMs = null;
        _selectionContext = null;
    }

    /// <summary>Selection by pointer in <paramref name="pressed"/>, the innermost context under the pointer.</summary>
    private void SelectionPointer(PointerInput pointer, BrowsingContext pressed)
    {
        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                var doubleClick = _lastPressMs is { } last && pointer.TimestampMs - last <= DoubleClickMs
                    && Math.Abs(pointer.X - _lastPress.X) <= DoubleClickDistance && Math.Abs(pointer.Y - _lastPress.Y) <= DoubleClickDistance;
                _lastPressMs = doubleClick ? null : pointer.TimestampMs;
                _lastPress = new Point(pointer.X, pointer.Y);
                _selecting = false;
                SelectIn(pressed);
                var position = TextPositionAt(pressed, pointer.X, pointer.Y);
                if (position is not { } press || !TextSelection.IsSelectable(press.Node))
                {
                    SetSelection(pressed, null);
                }
                else if (doubleClick)
                {
                    var (start, end) = TextSelection.WordAt(press);
                    SetSelection(pressed, (start, end));
                }
                else
                {
                    SetSelection(pressed, (press, press));
                    _selecting = true;
                }

                break;

            case PointerAction.Move when _selecting && pointer.Buttons.HasFlag(MouseButtons.Left) && _selectionContext is { } context
                && ViewportOrigin(context) is { } origin:
                // Outside the context's viewport it scrolls by the overshoot and the selection follows to the edge.
                var left = origin.X * DeviceScale;
                var top = origin.Y * DeviceScale;
                var right = left + context.Viewport.Width * DeviceScale;
                var bottom = top + context.Viewport.Height * DeviceScale;
                var overX = pointer.X < left ? pointer.X - left : pointer.X > right ? pointer.X - right : 0;
                var overY = pointer.Y < top ? pointer.Y - top : pointer.Y > bottom ? pointer.Y - bottom : 0;
                if (overX != 0 || overY != 0)
                {
                    context.ScrollTo(new Point(context.Scroll.X + overX / DeviceScale, context.Scroll.Y + overY / DeviceScale));
                }

                if (context.Selection.Anchor is { } anchor
                    && TextPositionAt(context, Math.Clamp(pointer.X, left, right), Math.Clamp(pointer.Y, top, bottom)) is { } focus)
                {
                    SetSelection(context, (anchor, focus));
                }

                break;

            case PointerAction.Up when pointer.Button == MouseButton.Left:
            case PointerAction.Move when _selecting:
                _selecting = false;
                break;
        }
    }

    /// <summary>Makes <paramref name="context"/> the one with the selection; the selection of the previous one goes away.</summary>
    private void SelectIn(BrowsingContext context)
    {
        if (_selectionContext is { } previous && previous != context)
        {
            SetSelection(previous, null);
        }

        _selectionContext = context;
    }

    /// <summary>Ctrl+A and Ctrl+C; true if the key was one of them.</summary>
    private bool SelectionKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down || key.Modifiers != Modifiers.Control)
        {
            return false;
        }

        // Ctrl+A and Ctrl+C act in the focused context (the one clicked last).
        var context = _focusedContext ?? _top;
        if (key.Key is "a" or "A")
        {
            if (context.Document is { } document)
            {
                SelectIn(context);
                context.Selection.SelectAll(document);
                _needsFrame = true;
            }

            return true;
        }

        if (key.Key is "c" or "C")
        {
            if (context.Selection.Range is { } range && context.Fragments is { } fragments
                && TextSelection.TextOf(fragments, range) is { Length: > 0 } text)
            {
                Publish(new CopyToClipboard(_id, text));
            }

            return true;
        }

        return false;
    }

    private void SetSelection(BrowsingContext context, (TextPosition Anchor, TextPosition Focus)? selection)
    {
        var before = context.Selection.Range;
        if (selection is { } ends)
        {
            context.Selection.Select(ends.Anchor, ends.Focus);
        }
        else
        {
            context.Selection.Clear();
        }

        if (before != context.Selection.Range)
        {
            _needsFrame = true;
        }
    }

    /// <summary>The text position under a point of the viewport in device px, in the document of <paramref name="context"/>.</summary>
    private TextPosition? TextPositionAt(BrowsingContext context, float deviceX, float deviceY) =>
        context.Fragments is { } fragments && ViewportOrigin(context) is { } origin
            ? context.Pipeline.HitTestText(fragments,
                new Point(deviceX / DeviceScale - origin.X + context.Scroll.X, deviceY / DeviceScale - origin.Y + context.Scroll.Y))
            : null;

    /// <summary>
    /// Where the viewport of <paramref name="context"/> lies in the page's viewport, CSS px: its iframe's content box moved by
    /// the scroll positions of the contexts around it; null if an iframe on the way is not laid out.
    /// </summary>
    private Point? ViewportOrigin(BrowsingContext context)
    {
        if (context.Parent is not { } parent)
        {
            return default(Point);
        }

        return ViewportOrigin(parent) is { } outer && parent.Fragments is { } fragments && context.Container is { } iframe
            && FrameRect(fragments, iframe) is { } rect
            ? new Point(outer.X + rect.X - parent.Scroll.X, outer.Y + rect.Y - parent.Scroll.Y)
            : null;
    }
}
