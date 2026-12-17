using System.Diagnostics;
using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Editing;

/// <summary>
/// The undo history of edits (#1422), as Chrome keeps it: one stack per document for its editing hosts (contenteditable,
/// designMode) and one per text control. An edit pushes a step; typing merges into the open step until a word ends (a
/// non-space after a space), the caret moved in between, another kind of edit came, or a pause of more than a second; an
/// IME composition is one step; every other edit (paste, Enter, a formatting command) is a step of its own. A new edit
/// drops the redo steps. At most <see cref="Limit"/> steps are kept, as in Chrome.
/// <para>
/// Script changes outside an edit: for a text control, a value a script set makes the control's older steps stale; the
/// first undo or redo that meets one clears the control's stack (as Chrome, where a script's value drops the history).
/// For a document, the stack stays (as in Chrome); a step replays the changes that still apply to the DOM and skips the
/// ones a script made impossible (a node moved elsewhere).
/// </para>
/// </summary>
internal sealed class UndoStack
{
    /// <summary>The number of steps kept (Chrome's limit); the oldest goes first.</summary>
    public const int Limit = 1000;

    private static readonly ConditionalWeakTable<Node, UndoStack> Stacks = new();

    private readonly List<UndoStep> _undo = [];
    private readonly List<UndoStep> _redo = [];

    /// <summary>The stack of <paramref name="owner"/> (a document or a text control), made on first use.</summary>
    public static UndoStack Of(Node owner) => Stacks.GetValue(owner, static _ => new UndoStack());

    /// <summary>The stack of <paramref name="owner"/> if one was made.</summary>
    public static UndoStack? IfCreated(Node owner) => Stacks.TryGetValue(owner, out var stack) ? stack : null;

    public UndoStep? NextUndo => _undo.Count > 0 ? _undo[^1] : null;

    public UndoStep? NextRedo => _redo.Count > 0 ? _redo[^1] : null;

    /// <summary>A new edit: it merges into the open step where it continues it, else it is a new step; the redo steps go.</summary>
    public void Push(UndoStep step)
    {
        _redo.Clear();
        if (_undo.Count > 0 && _undo[^1].TryMerge(step))
        {
            return;
        }

        _undo.Add(step);
        if (_undo.Count > Limit)
        {
            _undo.RemoveAt(0);
        }
    }

    /// <summary>The open step takes no more edits (an undo, the end of a composition).</summary>
    public void Close()
    {
        if (_undo.Count > 0)
        {
            _undo[^1].Open = false;
        }
    }

    /// <summary>Drops every step (the target of the next step is gone).</summary>
    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>Undoes the last step and moves it to the redo steps; false (and the stack cleared) if it was stale.</summary>
    public bool Undo() => Move(_undo, _redo, redo: false);

    /// <summary>Redoes the last undone step and moves it back; false (and the stack cleared) if it was stale.</summary>
    public bool Redo() => Move(_redo, _undo, redo: true);

    private bool Move(List<UndoStep> from, List<UndoStep> to, bool redo)
    {
        if (from.Count == 0)
        {
            return false;
        }

        var step = from[^1];
        from.RemoveAt(from.Count - 1);
        step.Open = false;
        if (!(redo ? step.Redo() : step.Undo()))
        {
            Clear();
            return false;
        }

        to.Add(step);
        return true;
    }
}

/// <summary>One undoable edit: its inputType, and what merges into it (see <see cref="UndoStack"/>).</summary>
internal abstract class UndoStep(string inputType, string? data)
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    private string? _lastData = data;
    private long _lastTime = Stopwatch.GetTimestamp();

    public string InputType { get; } = inputType;

    /// <summary>True while further typing of the same kind may merge into the step.</summary>
    public bool Open { get; set; } = true;

    /// <summary>The element beforeinput and input of historyUndo and historyRedo go to: the editing host or the text control.</summary>
    public abstract Element Target { get; }

    public abstract bool Undo();

    public abstract bool Redo();

    /// <summary>True if <paramref name="next"/> starts where this step left the selection and value.</summary>
    protected abstract bool Continues(UndoStep next);

    /// <summary>Takes <paramref name="next"/>'s change into this step: its end state becomes this step's.</summary>
    protected abstract void Absorb(UndoStep next);

    public bool TryMerge(UndoStep next)
    {
        if (!Open || next.GetType() != GetType() || next.InputType != InputType || next.Target != Target)
        {
            return false;
        }

        var paused = Stopwatch.GetElapsedTime(_lastTime) > Pause;
        var merges = InputType switch
        {
            // A composition is one step from its start to its end.
            "insertCompositionText" => true,
            // Typing: a new word (a non-space after a space) starts a new step.
            "insertText" => !paused && Continues(next)
                && !(_lastData is { Length: > 0 } last && char.IsWhiteSpace(last[^1])
                     && next._lastData is { Length: > 0 } typed && !char.IsWhiteSpace(typed[0])),
            "deleteContentBackward" or "deleteContentForward" => !paused && Continues(next),
            _ => false,
        };
        if (!merges)
        {
            return false;
        }

        Absorb(next);
        _lastData = next._lastData;
        _lastTime = next._lastTime;
        return true;
    }
}

/// <summary>An edit of a text control: its value and selection before and after.</summary>
internal sealed class FieldUndoStep(Element control, string inputType, string? data, FieldUndoStep.Snapshot before, FieldUndoStep.Snapshot after)
    : UndoStep(inputType, data)
{
    /// <summary>A text control's value and selection (anchor and caret, so the direction comes back too).</summary>
    public readonly record struct Snapshot(string Value, int Anchor, int Caret)
    {
        public static Snapshot Of(FormControlState state) => new(state.Value, state.Anchor, state.Caret);
    }

    private Snapshot _after = after;

    public override Element Target => control;

    public Snapshot Before { get; } = before;

    public override bool Undo() => Restore(_after, Before);

    public override bool Redo() => Restore(Before, _after);

    protected override bool Continues(UndoStep next) => next is FieldUndoStep step && step.Before == _after;

    protected override void Absorb(UndoStep next) => _after = ((FieldUndoStep)next)._after;

    // Stale when the value is no longer the one the step left (a script set it).
    private bool Restore(Snapshot expected, Snapshot target)
    {
        if (control.FormState is not { } state || state.Value != expected.Value)
        {
            return false;
        }

        state.SetValue(target.Value, target.Caret);
        state.Select(target.Anchor, target.Caret);
        return true;
    }
}

/// <summary>
/// An edit in an editing host: the DOM changes it made, recorded as a transaction from the document's mutation
/// notifications while the edit ran (<see cref="Record{T}"/>), and the selection before and after. Undo replays the changes
/// backwards, redo forwards, on the same nodes, so the DOM and the selection come back exactly.
/// </summary>
internal sealed class DomUndoStep : UndoStep, IDomMutationListener
{
    private readonly Element _host;
    private readonly Document _document;
    private readonly List<Change> _changes = [];
    private readonly (DomPoint Anchor, DomPoint Focus)? _before;
    private (DomPoint Anchor, DomPoint Focus)? _after;
    private IDomMutationListener? _forward;

    /// <summary>Starts a step in <paramref name="host"/>: the selection now is the one undo brings back.</summary>
    public DomUndoStep(Element host, string inputType, string? data) : base(inputType, data)
    {
        _host = host;
        _document = host.OwnerDocument!;
        _before = SelectionOf(_document);
    }

    public override Element Target => _host;

    /// <summary>Runs <paramref name="change"/> and records the DOM changes it makes (the document's listener still hears them).</summary>
    public T Record<T>(Func<T> change)
    {
        _forward = _document.MutationListener;
        _document.MutationListener = this;
        try
        {
            return change();
        }
        finally
        {
            if (ReferenceEquals(_document.MutationListener, this))
            {
                _document.MutationListener = _forward;
            }

            _forward = null;
        }
    }

    /// <summary>The edit is done and the selection set: the step goes onto the document's stack if it changed anything.</summary>
    public void Commit()
    {
        _after = SelectionOf(_document);
        if (_changes.Count > 0)
        {
            UndoStack.Of(_document).Push(this);
        }
    }

    public override bool Undo()
    {
        for (var i = _changes.Count - 1; i >= 0; i--)
        {
            _changes[i].Undo();
        }

        Select(_before);
        return true;
    }

    public override bool Redo()
    {
        foreach (var change in _changes)
        {
            change.Redo();
        }

        Select(_after);
        return true;
    }

    protected override bool Continues(UndoStep next) => next is DomUndoStep step && step._before == _after;

    protected override void Absorb(UndoStep next)
    {
        var step = (DomUndoStep)next;
        _changes.AddRange(step._changes);
        _after = step._after;
    }

    void IDomMutationListener.ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling)
    {
        if (addedOrNull is not null)
        {
            _changes.Add(new ChildChange(parent, addedOrNull, nextSibling, Inserted: true));
        }
        else if (removedOrNull is not null)
        {
            _changes.Add(new ChildChange(parent, removedOrNull, nextSibling, Inserted: false));
        }

        _forward?.ChildrenChanged(parent, addedOrNull, removedOrNull, previousSibling, nextSibling);
    }

    void IDomMutationListener.AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue)
    {
        // The editing commands set attributes without a namespace (style, href, color, …).
        if (namespaceUri is null)
        {
            _changes.Add(new AttributeChange(element, localName, oldValue, element.GetAttributeNS(null, localName)));
        }

        _forward?.AttributeChanged(element, namespaceUri, localName, oldValue);
    }

    void IDomMutationListener.CharacterDataChanged(CharacterData node, string oldValue)
    {
        _changes.Add(new TextChange(node, oldValue, node.Data));
        _forward?.CharacterDataChanged(node, oldValue);
    }

    private static (DomPoint Anchor, DomPoint Focus)? SelectionOf(Document document) =>
        document.SelectionIfCreated is { AnchorNode: { } anchor, FocusNode: { } focus } selection
            ? (new DomPoint(anchor, selection.AnchorOffset), new DomPoint(focus, selection.FocusOffset))
            : null;

    private void Select((DomPoint Anchor, DomPoint Focus)? points)
    {
        if (points is not var ((anchorNode, anchorOffset), (focusNode, focusOffset)) || !anchorNode.IsConnected || !focusNode.IsConnected)
        {
            return;
        }

        _document.Selection.SetBaseAndExtent(anchorNode, Math.Min(anchorOffset, LengthOf(anchorNode)),
            focusNode, Math.Min(focusOffset, LengthOf(focusNode)));
    }

    private static int LengthOf(Node node) => node is CharacterData data ? data.Length : RichTextEditing.ChildCount(node);

    private abstract record Change
    {
        public abstract void Undo();

        public abstract void Redo();
    }

    // A child inserted into or removed from parent before next; a change a script made impossible since is skipped.
    private sealed record ChildChange(Node Parent, Node Child, Node? Next, bool Inserted) : Change
    {
        public override void Undo() => Apply(insert: !Inserted);

        public override void Redo() => Apply(insert: Inserted);

        private void Apply(bool insert)
        {
            if (!insert)
            {
                if (Child.ParentNode == Parent)
                {
                    Parent.RemoveChild(Child);
                }
            }
            else if (Child.ParentNode is null && (Next is null || Next.ParentNode == Parent))
            {
                Parent.InsertBefore(Child, Next);
            }
        }
    }

    private sealed record TextChange(CharacterData Node, string OldData, string NewData) : Change
    {
        public override void Undo() => Node.Data = OldData;

        public override void Redo() => Node.Data = NewData;
    }

    private sealed record AttributeChange(Element Element, string Name, string? OldValue, string? NewValue) : Change
    {
        public override void Undo() => Set(OldValue);

        public override void Redo() => Set(NewValue);

        private void Set(string? value)
        {
            if (value is null)
            {
                Element.RemoveAttribute(Name);
            }
            else
            {
                Element.SetAttribute(Name, value);
            }
        }
    }
}
