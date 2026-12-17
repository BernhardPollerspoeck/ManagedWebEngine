using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// Undo and redo (#1422): Ctrl+Z undoes, Ctrl+Y and Ctrl+Shift+Z redo, in the focused text control (its own history) or
/// editing host (its document's history), and document.execCommand('undo'/'redo') does the same. A cancelable beforeinput
/// with inputType historyUndo or historyRedo goes first to the step's editing host or text control (editors such as
/// ProseMirror cancel it and undo themselves), input follows. The steps are recorded by the edits (<see cref="UndoStack"/>).
/// </summary>
internal sealed partial class Page
{
    // The focused text control's value and selection before the edit that is running, for its undo step.
    private (Element Field, FieldUndoStep.Snapshot State)? _fieldBefore;

    /// <summary>Notes the text control's state before an edit; <see cref="RecordFieldEdit"/> makes the step of it.</summary>
    private void NoteFieldBefore(Element field) => _fieldBefore = (field, FieldUndoStep.Snapshot.Of(TextFields.StateOf(field)));

    /// <summary>The user's edit of <paramref name="field"/> is done: it goes onto the control's undo history if the value changed.</summary>
    private void RecordFieldEdit(Element field, string inputType, string? data)
    {
        if (_fieldBefore is ({ } owner, var before) && owner == field && field.FormState is { } state && state.Value != before.Value)
        {
            UndoStack.Of(field).Push(new FieldUndoStep(field, inputType, data, before, FieldUndoStep.Snapshot.Of(state)));
        }

        _fieldBefore = null;
    }

    /// <summary>An IME composition in <paramref name="field"/> ended: what it changed is one undo step.</summary>
    private static void RecordFieldComposition(Element field, FieldUndoStep.Snapshot before, string data)
    {
        if (field.FormState is not { } state || state.Value == before.Value)
        {
            return;
        }

        var stack = UndoStack.Of(field);
        stack.Push(new FieldUndoStep(field, "insertCompositionText", data, before, FieldUndoStep.Snapshot.Of(state)));
        stack.Close();
    }

    /// <summary>Ctrl+Z, Ctrl+Y or Ctrl+Shift+Z: true if <paramref name="key"/> is one of them (it ran on <paramref name="stack"/>).</summary>
    private bool HistoryKey(KeyInput key, UndoStack? stack)
    {
        var shift = key.Modifiers.HasFlag(Modifiers.Shift);
        bool redo;
        switch (key.Key)
        {
            case "z" or "Z":
                redo = shift;
                break;
            case "y" or "Y" when !shift:
                redo = true;
                break;
            default:
                return false;
        }

        if (stack is not null)
        {
            History(stack, redo);
        }

        return true;
    }

    /// <summary>execCommand('undo'/'redo'): the history of the focused text control in <paramref name="document"/>, else the document's.</summary>
    private bool History(Document document, bool redo) => HistoryStack(document) is { } stack && History(stack, redo);

    private UndoStack? HistoryStack(Document document) =>
        FocusedTextControl is { } field && field.OwnerDocument == document ? UndoStack.IfCreated(field) : UndoStack.IfCreated(document);

    /// <summary>Undoes (or redoes) the next step of <paramref name="stack"/> after its beforeinput; true if a step ran.</summary>
    private bool History(UndoStack stack, bool redo)
    {
        if ((redo ? stack.NextRedo : stack.NextUndo) is not { } step)
        {
            return false;
        }

        var target = step.Target;
        if (!target.IsConnected)
        {
            // The step's host or control left the document: its history goes with it.
            stack.Clear();
            return false;
        }

        var inputType = redo ? "historyRedo" : "historyUndo";
        var view = target.NodeDocument.DefaultView;
        if (!target.DispatchEvent(new InputEvent("beforeinput")
            {
                Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, View = view, InputType = inputType,
            })
            || (redo ? stack.NextRedo : stack.NextUndo) != step || !(redo ? stack.Redo() : stack.Undo()))
        {
            return false;
        }

        if (step is FieldUndoStep)
        {
            UserChanged(target);
            (_focusedContext ?? _top).Input.EditedControl = target;
            HideValidationMessage();
        }
        else
        {
            SelectIn(_focusedContext ?? _top);
        }

        _needsFrame = true;
        target.DispatchEvent(new InputEvent("input")
        {
            Bubbles = true, Composed = true, IsTrusted = true, View = view, InputType = inputType,
        });
        CaretMoved();
        return true;
    }
}
