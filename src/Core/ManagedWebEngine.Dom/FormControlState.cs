namespace ManagedWebEngine.Dom;

/// <summary>The direction of a text control's selection (HTML: selectionDirection).</summary>
public enum SelectionDirection : byte { None, Forward, Backward }

/// <summary>
/// The state of a form control that is not in its attributes (HTML 4.10.17.1, #1179): the current value of a text control
/// (the dirty value, initialised from the value attribute or a textarea's text), its selection, and the checkedness and
/// selectedness of #1180. Layout and paint read it from <see cref="Element.FormState"/>; Core writes it. Every change of
/// what is shown marks the document's layout dirty. Engine thread only.
/// </summary>
public sealed class FormControlState
{
    private readonly Element _owner;
    private string _value;
    private int _selectionStart;
    private int _selectionEnd;
    private bool _caretVisible = true;
    private bool _checked;
    private bool _selected;
    private bool _open;
    private int _activeOption;
    private string? _validationMessage;
    private IReadOnlyList<SelectedFile> _files = [];

    internal FormControlState(Element owner, string value)
    {
        _owner = owner;
        _value = value;
        _selectionStart = _selectionEnd = value.Length;
        // Checkedness and selectedness start from the attributes (default checkedness and selectedness).
        _checked = owner.HasAttribute("checked");
        _selected = owner.HasAttribute("selected");
    }

    /// <summary>The current value; layout shows it instead of the value attribute or the textarea's text.</summary>
    public string Value => _value;

    /// <summary>True once the value was changed by the user (or a script); then the attribute no longer feeds it.</summary>
    public bool Dirty { get; private set; }

    /// <summary>
    /// A password the host filled (#1392): scripts read an empty value until the person presses a key or clicks in the page,
    /// as in Chrome. Layout and form submission use <see cref="Value"/>.
    /// </summary>
    public bool ValueHiddenFromScript { get; set; }

    /// <summary>Start of the selection in UTF-16 code units of <see cref="Value"/>; equal to the end for a caret.</summary>
    public int SelectionStart => _selectionStart;

    /// <summary>End of the selection (exclusive).</summary>
    public int SelectionEnd => _selectionEnd;

    public SelectionDirection SelectionDirection { get; private set; }

    /// <summary>
    /// Start of the IME composition in <see cref="Value"/> (#1384): the composition text stands in the value from here to
    /// <see cref="CompositionEnd"/>, and paint underlines it. -1 while no composition is in progress.
    /// </summary>
    public int CompositionStart { get; private set; } = -1;

    /// <summary>End of the IME composition (exclusive); -1 while no composition is in progress.</summary>
    public int CompositionEnd { get; private set; } = -1;

    /// <summary>True while an IME composition is in progress in this control.</summary>
    public bool IsComposing => CompositionStart >= 0;

    /// <summary>The caret position: the end the selection was extended to (the start for a backward selection).</summary>
    public int Caret => SelectionDirection == SelectionDirection.Backward ? _selectionStart : _selectionEnd;

    /// <summary>The other end of the selection, where it was started.</summary>
    public int Anchor => SelectionDirection == SelectionDirection.Backward ? _selectionEnd : _selectionStart;

    /// <summary>The blink phase of the caret: Core toggles it while the control has the focus; paint draws the caret only when true.</summary>
    public bool CaretVisible
    {
        get => _caretVisible;
        set
        {
            if (_caretVisible != value)
            {
                _caretVisible = value;
                Changed();
            }
        }
    }

    /// <summary>
    /// How far a single-line control's text is scrolled to the left, in CSS px. A used value: layout writes it while it builds
    /// the control, so the caret stays visible; writing it marks nothing dirty.
    /// </summary>
    public float ScrollLeft { get; set; }

    /// <summary>Checkedness of a checkbox or radio button (#1180).</summary>
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked != value)
            {
                _checked = value;
                Changed(style: true);
            }
        }
    }

    /// <summary>Selectedness of an option (#1180).</summary>
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected != value)
            {
                _selected = value;
                Changed(style: true);
                // The select's own :valid, :invalid and :user-* follow the selectedness of its options (#1234).
                SelectOf(_owner)?.NoteFormStateChanged();
            }
        }
    }

    /// <summary>
    /// Whether the drop-down list of a select is open (#1180): layout draws its options as an overlay below the control, with
    /// the option at <see cref="ActiveOption"/> highlighted.
    /// </summary>
    public bool Open
    {
        get => _open;
        set
        {
            if (_open != value)
            {
                _open = value;
                Changed();
            }
        }
    }

    /// <summary>The index (among the select's options in tree order) of the option highlighted in the open drop-down list.</summary>
    public int ActiveOption
    {
        get => _activeOption;
        set
        {
            if (_activeOption != value)
            {
                _activeOption = value;
                Changed();
            }
        }
    }

    /// <summary>
    /// The message of a failed constraint validation (#1180) while it is shown: layout draws it as a bubble below the control.
    /// Null when none is shown.
    /// </summary>
    public string? ValidationMessage
    {
        get => _validationMessage;
        set
        {
            if (_validationMessage != value)
            {
                _validationMessage = value;
                Changed();
            }
        }
    }

    /// <summary>The files chosen for an input of type file (#1273), in the order chosen; empty when none is chosen.</summary>
    public IReadOnlyList<SelectedFile> Files
    {
        get => _files;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(_files, value))
            {
                _files = value;
                Changed(style: true);
            }
        }
    }

    /// <summary>
    /// Checkedness of a checkbox or radio button: the state's once Core created it, else the checked attribute (the default
    /// checkedness, HTML 4.10.5.1.16).
    /// </summary>
    public static bool IsChecked(Element element) => element.FormState?.Checked ?? element.HasAttribute("checked");

    /// <summary>Selectedness of an option: the state's once Core created it, else the selected attribute.</summary>
    public static bool IsSelected(Element option) => option.FormState?.Selected ?? option.HasAttribute("selected");

    /// <summary>The reset algorithm of a text control: the value goes back to <paramref name="value"/> and is no longer dirty.</summary>
    public void Reset(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
        Dirty = false;
        CompositionStart = CompositionEnd = -1;
        _selectionStart = _selectionEnd = value.Length;
        SelectionDirection = SelectionDirection.None;
        Changed(style: true);
    }

    /// <summary>Replaces the value (the dirty flag goes on) and puts the caret at <paramref name="caret"/>.</summary>
    public void SetValue(string value, int caret)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
        Dirty = true;
        // A new value ends the composition's range; the IME's next update marks it again (#1384).
        CompositionStart = CompositionEnd = -1;
        caret = Math.Clamp(caret, 0, value.Length);
        _selectionStart = _selectionEnd = caret;
        SelectionDirection = SelectionDirection.None;
        Changed(style: true);
    }

    /// <summary>Selects from <paramref name="anchor"/> to <paramref name="caret"/> (clamped to the value); equal ends are a caret.</summary>
    public void Select(int anchor, int caret)
    {
        anchor = Math.Clamp(anchor, 0, _value.Length);
        caret = Math.Clamp(caret, 0, _value.Length);
        var start = Math.Min(anchor, caret);
        var end = Math.Max(anchor, caret);
        var direction = anchor == caret ? SelectionDirection.None
            : caret < anchor ? SelectionDirection.Backward : SelectionDirection.Forward;
        if (start == _selectionStart && end == _selectionEnd && direction == SelectionDirection)
        {
            return;
        }

        _selectionStart = start;
        _selectionEnd = end;
        SelectionDirection = direction;
        Changed();
    }

    /// <summary>Marks <paramref name="start"/> to <paramref name="end"/> of the value as the IME composition (#1384).</summary>
    public void SetComposition(int start, int end)
    {
        start = Math.Clamp(start, 0, _value.Length);
        end = Math.Clamp(end, start, _value.Length);
        if (start != CompositionStart || end != CompositionEnd)
        {
            CompositionStart = start;
            CompositionEnd = end;
            Changed();
        }
    }

    /// <summary>Ends the IME composition: the text stays, the underline goes.</summary>
    public void ClearComposition()
    {
        if (IsComposing)
        {
            CompositionStart = CompositionEnd = -1;
            Changed();
        }
    }

    // The select an option belongs to: its parent, or the parent of its optgroup.
    private static Element? SelectOf(Element option)
    {
        var parent = option.ParentElement is { LocalName: "optgroup" } group ? group.ParentElement : option.ParentElement;
        return parent is { LocalName: "select" } ? parent : null;
    }

    // A changed checkedness, selectedness or value can change what the form pseudo-classes match (#1234).
    private void Changed(bool style = false)
    {
        _owner.NodeDocument.VerifyAccess();
        _owner.NodeDocument.MarkLayoutDirty();
        if (style)
        {
            _owner.NoteFormStateChanged();
        }
    }
}
