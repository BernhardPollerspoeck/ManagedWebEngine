using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Text selection, one per browsing context of the page: drag with the left button (the viewport scrolls when the pointer
/// leaves it at an edge), a double-click selects a word, a triple click the paragraph, Shift+click and Shift+Left/Right
/// (with Ctrl by word) extend the selection from its anchor, a click clears, Ctrl+A selects everything and Ctrl+C sends the
/// text to the host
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
    private int _pressCount;
    private Point _lastPress;

    // The context whose document holds the selection being made or made last; each context keeps its own selection.
    private BrowsingContext? _selectionContext;

    private void ResetSelection()
    {
        _selecting = false;
        _lastPressMs = null;
        _pressCount = 0;
        _selectionContext = null;
    }

    /// <summary>Selection by pointer in <paramref name="pressed"/>, the innermost context under the pointer.</summary>
    private void SelectionPointer(PointerInput pointer, BrowsingContext pressed)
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
                SelectIn(pressed);
                var position = TextPositionAt(pressed, pointer.X, pointer.Y);
                // A press into a text field selects inside the field (Page.Forms.cs), not on the page.
                if (FocusedTextControl is not null || position is not { } press || !TextSelection.IsSelectable(press.Node))
                {
                    SetSelection(pressed, null);
                }
                else if (pointer.Modifiers.HasFlag(Modifiers.Shift) && pressed.Selection.Anchor is { } anchorOfShift)
                {
                    // Shift+click extends from the anchor, and a drag after it goes on from the same anchor.
                    _pressCount = 1;
                    SetSelection(pressed, (anchorOfShift, press));
                    _selecting = true;
                }
                else if (!FireSelectStart(press.Node))
                {
                    // A canceled selectstart (#1383) keeps the user from starting a selection.
                    SetSelection(pressed, null);
                }
                else if (_pressCount == 2)
                {
                    var (start, end) = TextSelection.WordAt(press);
                    SetSelection(pressed, (start, end));
                }
                else if (_pressCount >= 3)
                {
                    SetSelection(pressed, TextSelection.ParagraphAt(press));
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
                    context.ForgetSnap(context.Document);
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

        // Ctrl+A and Ctrl+C act in the focused context (the one clicked last).
        var context = _focusedContext ?? _top;
        if (key.Key is "a" or "A")
        {
            if (context.Document is { } document
                && ((document.Body ?? document.DocumentElement) is not { } start || FireSelectStart(start)))
            {
                SelectIn(context);
                context.Selection.SelectAll(document);
                _needsFrame = true;
            }

            return true;
        }

        if (key.Key is "c" or "C")
        {
            // The copy event (#1423) first; the selection's text and HTML unless a listener canceled it.
            if ((FocusedEditingHost ?? ClipboardTarget(context)) is { } target)
            {
                CopyOrCut(target, isCut: false, () => context.Selection.Range is { } range && context.Fragments is { } fragments
                    && TextSelection.TextOf(fragments, range) is { Length: > 0 } text
                        ? (text, context.Document is { } document ? SelectionHtml(document) : string.Empty)
                        : null, null);
            }

            return true;
        }

        return false;
    }

    // Shift+Left/Right move the focus end of the selection by a character, with Ctrl by a word, in the context that holds
    // the selection. Only with a selection (or a click that placed its anchor) and not while a form field has the focus:
    // that is the field's own selection (#1179).
    private bool ExtendSelection(KeyInput key)
    {
        var context = _selectionContext ?? _top;
        if (context.Selection.Anchor is not { } anchor || context.Selection.Focus is not { } focus || context.Fragments is not { } fragments
            || (_focusedContext ?? _top).Input.Focused is { } focused && IsTextField(focused))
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
            SetSelection(context, (anchor, moved));
        }

        return true;
    }

    /// <summary>Fires selectstart (bubbling, cancelable) where a user selection starts; false if a listener canceled it.</summary>
    private static bool FireSelectStart(Node target) =>
        target.DispatchEvent(new Event("selectstart") { Bubbles = true, Cancelable = true, IsTrusted = true });

    private static bool IsTextField(Element element) => element.IsHtml && element.LocalName is "input" or "textarea" or "select";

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
    /// Inert text (#1236) cannot be selected.
    private TextPosition? TextPositionAt(BrowsingContext context, float deviceX, float deviceY) =>
        context.Fragments is { } fragments && ViewportOrigin(context) is { } origin
            && context.Pipeline.HitTestText(fragments,
                new Point(deviceX / DeviceScale - origin.X + context.Scroll.X, deviceY / DeviceScale - origin.Y + context.Scroll.Y)) is { } position
            && !Document.IsInert(position.Node)
            ? position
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
