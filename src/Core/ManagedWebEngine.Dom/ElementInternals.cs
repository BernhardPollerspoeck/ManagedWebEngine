namespace ManagedWebEngine.Dom;

/// <summary>
/// The validity states of a form control (HTML 4.10.20.3, ValidityState; none is valid), also the flags of a form-associated
/// custom element's ElementInternals.setValidity (HTML 4.10.20.1).
/// </summary>
[Flags]
public enum ValidityFlags : ushort
{
    None = 0,
    ValueMissing = 1 << 0,
    TypeMismatch = 1 << 1,
    PatternMismatch = 1 << 2,
    TooLong = 1 << 3,
    TooShort = 1 << 4,
    RangeUnderflow = 1 << 5,
    RangeOverflow = 1 << 6,
    StepMismatch = 1 << 7,
    BadInput = 1 << 8,
    CustomError = 1 << 9,
}

/// <summary>One entry of a form's entry list: a name and a string, or a name and a file (its value is the file's name).</summary>
public sealed record FormEntry(string Name, string Value, SelectedFile? File);

/// <summary>
/// The submission value or state a form-associated custom element set with setFormValue: a string, a file, or a list of
/// entries (a FormData).
/// </summary>
public sealed record FormValue(string? Text, SelectedFile? File, IReadOnlyList<FormEntry>? Entries);

/// <summary>
/// The engine side of a custom element's ElementInternals and of a form-associated custom element (HTML 4.13.7, #1307):
/// whether its definition is form-associated, its submission value and state, its validity flags, validation message and
/// anchor, its custom states (<c>:state()</c>) and the default ARIA role and properties that apply when the element has no
/// attribute of its own. The script bindings write it; Core's forms, the style engine's pseudo-classes and the
/// accessibility tree read it. Engine thread only.
/// </summary>
public sealed class ElementInternals
{
    private readonly Element _element;
    private readonly List<string> _states = [];
    private readonly Dictionary<string, string> _aria = new(StringComparer.Ordinal);

    internal ElementInternals(Element element) => _element = element;

    /// <summary>The element's custom element definition is form-associated (its class has <c>static formAssociated = true</c>).</summary>
    public bool FormAssociated { get; set; }

    /// <summary>attachInternals() returned the ElementInternals object (it may be called once).</summary>
    public bool Attached { get; set; }

    /// <summary>The form owner the bindings last told the element about (formAssociatedCallback).</summary>
    public Element? NotifiedFormOwner { get; set; }

    /// <summary>The disabled state the bindings last told the element about (formDisabledCallback).</summary>
    public bool NotifiedDisabled { get; set; }

    /// <summary>The submission value (null: nothing is submitted).</summary>
    public FormValue? SubmissionValue { get; set; }

    /// <summary>The state (formStateRestoreCallback's restore value).</summary>
    public FormValue? State { get; set; }

    public ValidityFlags Validity { get; private set; }

    /// <summary>The validation message; empty when every flag is false.</summary>
    public string ValidationMessage { get; private set; } = string.Empty;

    /// <summary>The element reportValidity and the form's validation focus instead of the element itself; null for the element.</summary>
    public Element? ValidationAnchor { get; private set; }

    /// <summary>The custom states of the CustomStateSet, in insertion order.</summary>
    public IReadOnlyList<string> States => _states;

    /// <summary>Sets the validity flags, the message and the anchor; :valid and :invalid follow.</summary>
    public void SetValidity(ValidityFlags flags, string message, Element? anchor)
    {
        Validity = flags;
        ValidationMessage = flags == ValidityFlags.None ? string.Empty : message;
        ValidationAnchor = flags == ValidityFlags.None ? null : anchor;
        _element.NoteFormStateChanged();
    }

    public bool HasState(string state) => _states.Contains(state);

    /// <summary>Adds a custom state; :state() follows. False if it was there.</summary>
    public bool AddState(string state)
    {
        if (_states.Contains(state))
        {
            return false;
        }

        _states.Add(state);
        _element.NoteFormStateChanged();
        return true;
    }

    /// <summary>Removes a custom state; :state() follows. False if it was not there.</summary>
    public bool RemoveState(string state)
    {
        if (!_states.Remove(state))
        {
            return false;
        }

        _element.NoteFormStateChanged();
        return true;
    }

    public void ClearStates()
    {
        if (_states.Count > 0)
        {
            _states.Clear();
            _element.NoteFormStateChanged();
        }
    }

    /// <summary>
    /// The default ARIA value of <paramref name="attribute"/> (<c>role</c> or an <c>aria-*</c> attribute name) the element's
    /// internals set (internals.role, internals.ariaChecked, ...); null if not set.
    /// </summary>
    public string? Aria(string attribute) => _aria.GetValueOrDefault(attribute);

    /// <summary>Sets or (with null) removes a default ARIA value.</summary>
    public void SetAria(string attribute, string? value)
    {
        if (value is null)
        {
            _aria.Remove(attribute);
        }
        else
        {
            _aria[attribute] = value;
        }

        _element.NodeDocument.MarkLayoutDirty();
    }

    /// <summary>
    /// The entries the element adds to its form's entry list (HTML 4.10.21.4, the entry construction algorithm for
    /// form-associated custom elements): the entries of a FormData value, else its string or file under the name attribute.
    /// </summary>
    public IReadOnlyList<FormEntry> Entries()
    {
        if (SubmissionValue?.Entries is { } entries)
        {
            return entries;
        }

        var name = _element.GetAttribute("name");
        if (string.IsNullOrEmpty(name) || SubmissionValue is null)
        {
            return [];
        }

        return SubmissionValue.File is { } file
            ? [new FormEntry(name, file.Name, file)]
            : [new FormEntry(name, SubmissionValue.Text ?? string.Empty, null)];
    }
}
