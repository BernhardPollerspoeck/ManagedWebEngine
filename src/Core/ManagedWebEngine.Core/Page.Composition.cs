using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// IME composition in text fields (#1384, UI Events 5.7 and Input Events 2): the host sends the composition text as the IME
/// shows it (<see cref="Host.CompositionUpdate"/>), then commits (<see cref="Host.CompositionCommit"/>) or cancels it
/// (<see cref="Host.CompositionCancel"/>). The composition text stands in the field's value, underlined by paint, with the
/// IME's caret inside it. The events follow Chrome: compositionstart once; per update beforeinput, compositionupdate and
/// input with inputType insertCompositionText and isComposing true (beforeinput is not cancelable); on commit the same with
/// the final text, then compositionend. Keys during a composition are the IME's: keydown has key "Process" and isComposing,
/// and they do not edit the field. After every frame the caret of the focused field goes to the host
/// (<see cref="TextInputCaret"/>) for the IME's candidate window.
/// </summary>
internal sealed partial class Page
{
    private Composition? _composition;
    private TextInputCaret? _publishedCaret;

    /// <summary>A composition in progress: its field, and the field's value and selection from before it (for cancel).</summary>
    private sealed record Composition(Element Field, string Value, int SelectionStart, int SelectionEnd, SelectionDirection Direction)
    {
        public string Data { get; set; } = string.Empty;
    }

    /// <summary>True while an IME composition is in progress in the focused text field.</summary>
    private bool Composing => _composition is { } composition && composition.Field == FocusedTextControl
        || _editingComposition is { } editing && editing.Host == FocusedEditingHost;

    /// <summary>The IME shows <paramref name="update"/>'s text: it replaces the composition (or starts one at the selection).</summary>
    public void CompositionUpdate(Host.CompositionUpdate update)
    {
        if (ToFocusedRemoteFrame(update))
        {
            return;
        }

        EndStaleComposition();
        if (FocusedTextControl is null && EditingCompositionUpdate(update))
        {
            // The composition of a focused editing host (#1385).
            return;
        }

        if (FocusedTextControl is not { } field || !TextFields.IsMutable(field))
        {
            return;
        }

        var state = TextFields.StateOf(field);
        if (_composition is null)
        {
            _composition = new Composition(field, state.Value, state.SelectionStart, state.SelectionEnd, state.SelectionDirection);
            state.SetComposition(state.SelectionStart, state.SelectionEnd);
            FireComposition(field, "compositionstart", state.Value[state.SelectionStart..state.SelectionEnd]);
            if (_composition is null || !state.IsComposing)
            {
                // A compositionstart listener moved the focus or changed the value.
                return;
            }
        }

        var text = TextFields.CompositionText(field, update.Text);
        ReplaceComposition(field, state, text, Math.Clamp(update.SelectionStart, 0, text.Length), Math.Clamp(update.SelectionEnd, 0, text.Length));
    }

    /// <summary>The IME committed <paramref name="text"/>: it replaces the composition, which ends; typed text without one.</summary>
    public void CompositionCommit(string text)
    {
        if (ToFocusedRemoteFrame(new Host.CompositionCommit(_id, text)))
        {
            return;
        }

        EndStaleComposition();
        if (EditingCompositionCommit(text))
        {
            return;
        }

        if (_composition is not { } composition)
        {
            if (text.Length > 0)
            {
                Insert(text, "insertText");
            }

            return;
        }

        var field = composition.Field;
        var state = TextFields.StateOf(field);
        var committed = TextFields.CommittedText(field, state, TextFields.CompositionText(field, text));
        ReplaceComposition(field, state, committed, committed.Length, committed.Length);
        EndComposition(composition.Data);
    }

    /// <summary>The IME canceled the composition: the field gets back its value and selection from before it.</summary>
    public void CompositionCancel()
    {
        if (ToFocusedRemoteFrame(new Host.CompositionCancel(_id)))
        {
            return;
        }

        EndStaleComposition();
        if (EditingCompositionCancel() || _composition is not { } composition)
        {
            return;
        }

        var field = composition.Field;
        var state = TextFields.StateOf(field);
        FireCompositionInput(field, "beforeinput", string.Empty);
        FireComposition(field, "compositionupdate", string.Empty);
        composition.Data = string.Empty;
        if (state.IsComposing)
        {
            state.SetValue(composition.Value, 0);
            state.Select(composition.Direction == SelectionDirection.Backward ? composition.SelectionEnd : composition.SelectionStart,
                composition.Direction == SelectionDirection.Backward ? composition.SelectionStart : composition.SelectionEnd);
        }

        FireCompositionInput(field, "input", null);
        CaretMoved();
        EndComposition(string.Empty);
    }

    // One step of the composition: beforeinput (not cancelable), compositionupdate, the new text in place of the composition
    // with the IME's caret or selection inside it, then input.
    private void ReplaceComposition(Element field, FormControlState state, string text, int selectionStart, int selectionEnd)
    {
        var composition = _composition!;
        FireCompositionInput(field, "beforeinput", text);
        if (text != composition.Data)
        {
            FireComposition(field, "compositionupdate", text);
        }

        composition.Data = text;
        if (_composition != composition || !state.IsComposing)
        {
            // A listener moved the focus, ended the composition or set the value: the composition is over.
            EndComposition(text);
            return;
        }

        var start = state.CompositionStart;
        var value = string.Concat(state.Value.AsSpan(0, start), text, state.Value.AsSpan(state.CompositionEnd));
        state.SetValue(value, start + selectionEnd);
        state.Select(start + selectionStart, start + selectionEnd);
        state.SetComposition(start, start + text.Length);
        UserChanged(field);
        (_focusedContext ?? _top).Input.EditedControl = field;
        FireCompositionInput(field, "input", text);
        HideValidationMessage();
        CaretMoved();
    }

    // compositionend with the final text; the underline goes, the text stays.
    private void EndComposition(string data)
    {
        if (_composition is not { } composition)
        {
            return;
        }

        _composition = null;
        composition.Field.FormState?.ClearComposition();
        var backward = composition.Direction == SelectionDirection.Backward;
        RecordFieldComposition(composition.Field, new FieldUndoStep.Snapshot(composition.Value,
            backward ? composition.SelectionEnd : composition.SelectionStart, backward ? composition.SelectionStart : composition.SelectionEnd), data);
        FireComposition(composition.Field, "compositionend", data);
    }

    /// <summary>The focus left the composing field (a click, a script): the composition ends with the text it has.</summary>
    private void EndStaleComposition()
    {
        if (_composition is { } composition && (composition.Field != FocusedTextControl || composition.Field.FormState is not { IsComposing: true }))
        {
            EndComposition(composition.Data);
        }

        if (_editingComposition is { } editing && editing.Host != FocusedEditingHost)
        {
            EndEditingComposition(editing.Data);
        }
    }

    private static void FireComposition(Element field, string type, string data) =>
        field.DispatchEvent(new CompositionEvent(type)
        {
            Bubbles = true, Cancelable = type == "compositionstart", Composed = true, IsTrusted = true,
            View = field.NodeDocument.DefaultView, Data = data,
        });

    // beforeinput or input of a composition step: insertCompositionText, isComposing, and never cancelable (Input Events 2).
    private static void FireCompositionInput(Element field, string type, string? data) =>
        field.DispatchEvent(new InputEvent(type)
        {
            Bubbles = true, Cancelable = false, Composed = true, IsTrusted = true, View = field.NodeDocument.DefaultView,
            Data = data, InputType = "insertCompositionText", IsComposing = true,
        });

    /// <summary>
    /// After a frame: the caret of the focused text field in device px of the view goes to the host when it moved, so the
    /// IME's candidate window follows it; an empty one when no text field has the focus any more.
    /// </summary>
    private void PublishTextInputCaret()
    {
        var context = _focusedContext ?? _top;
        var caret = new TextInputCaret(_id, false, 0, 0, 0, 0);
        if (FocusedTextControl is { } field && context.Fragments is { } fragments && ViewportOrigin(context) is { } origin
            && FieldCaret(fragments.Root, field, 0, 0) is { } rect)
        {
            caret = new TextInputCaret(_id, true, (origin.X + rect.X - context.Scroll.X) * DeviceScale,
                (origin.Y + rect.Y - context.Scroll.Y) * DeviceScale, rect.Width * DeviceScale, rect.Height * DeviceScale);
        }
        else if (FocusedEditingHost is { } host && context.Fragments is { } hostFragments && ViewportOrigin(context) is { } hostOrigin
                 && host.OwnerDocument?.Editing is { CaretNode: { } node } marks
                 && TextSelection.ToText(node, marks.CaretOffset, forward: true) is { } position
                 && CaretRect(hostFragments, position) is { } hostCaret)
        {
            // The caret of a focused editing host (#1385).
            caret = new TextInputCaret(_id, true, (hostOrigin.X + hostCaret.X - context.Scroll.X) * DeviceScale,
                (hostOrigin.Y + hostCaret.Y - context.Scroll.Y) * DeviceScale, hostCaret.Width * DeviceScale, hostCaret.Height * DeviceScale);
        }

        if (caret != _publishedCaret && (caret.Editable || _publishedCaret is { Editable: true }))
        {
            _publishedCaret = caret;
            Publish(caret);
        }
    }

    // The caret of the field in document coordinates of its context: in the text fragment that holds it, else at the start
    // of the field's content box, one line high.
    private static Primitives.Rect? FieldCaret(Fragment fragment, Element field, float x, float y)
    {
        x += fragment.Offset.X;
        y += fragment.Offset.Y;
        if (fragment is BoxFragment box && box.Node == field)
        {
            var caret = TextFields.StateOf(field).Caret;
            foreach (var (text, position) in TextsOf(box, x, y))
            {
                if (text.SourceOffsets.Count != text.Text.Length + 1 || text.Text.Length == 0)
                {
                    continue;
                }

                var first = Math.Clamp(text.Glyphs.TextStart, 0, text.Text.Length);
                var last = Math.Clamp(text.Glyphs.TextStart + text.Glyphs.TextLength, first, text.Text.Length);
                if (caret < text.SourceOffsets[first] || caret > text.SourceOffsets[last])
                {
                    continue;
                }

                var index = first;
                while (index < last && text.SourceOffsets[index] < caret)
                {
                    index++;
                }

                var pen = 0f;
                var run = text.Glyphs;
                for (var g = 0; g < run.GlyphIds.Length && run.Clusters[g] < index; g++)
                {
                    pen += run.Advances[g];
                }

                return new Primitives.Rect(position.X + pen, position.Y, CompositionCaretWidth, text.Size.Height);
            }

            return new Primitives.Rect(x + box.Border.Left + box.Padding.Left, y + box.Border.Top + box.Padding.Top,
                CompositionCaretWidth, box.Style.FontSize * 1.2f);
        }

        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            if (FieldCaret(child, field, x, y) is { } rect)
            {
                return rect;
            }
        }

        return null;
    }

    // The caret's width as paint draws it (BoxTreeBuilder.CaretWidth of the layout).
    private const float CompositionCaretWidth = 1;
}
