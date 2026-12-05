using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>The script object of an element's ElementInternals (attachInternals); its CustomStateSet is created once.</summary>
internal sealed class InternalsWrapper : ObjectInstance
{
    public InternalsWrapper(DomBindings bindings, Element target, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Target = target;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public Element Target { get; }

    public ObjectInstance? States { get; set; }

    /// <summary>The element reference ARIA properties (ariaActiveDescendantElement, ariaLabelledByElements, ...) as set.</summary>
    public Dictionary<string, JsValue> AriaElements { get; } = new(StringComparer.Ordinal);
}

/// <summary>The script object of an element's CustomStateSet (internals.states).</summary>
internal sealed class StateSetWrapper : ObjectInstance
{
    public StateSetWrapper(DomBindings bindings, Element target, ObjectInstance prototype) : base(bindings.Engine)
    {
        Target = target;
        Prototype = prototype;
    }

    public Element Target { get; }
}

/// <summary>The script object of a form-associated custom element's ValidityState (internals.validity).</summary>
internal sealed class ValidityWrapper : ObjectInstance
{
    public ValidityWrapper(DomBindings bindings, Element target, ObjectInstance prototype) : base(bindings.Engine)
    {
        Target = target;
        Prototype = prototype;
    }

    public Element Target { get; }
}

/// <summary>
/// Form-associated custom elements and ElementInternals (HTML 4.13.7, #1307): attachInternals, ElementInternals with its form
/// members (setFormValue, form, labels, willValidate, validity, validationMessage, setValidity, checkValidity,
/// reportValidity), shadowRoot, states (CustomStateSet, matched by <c>:state()</c>) and the ARIA reflection that gives the
/// accessibility tree its default role and states; the four form callbacks (formAssociatedCallback, formResetCallback,
/// formDisabledCallback, formStateRestoreCallback) as custom element reactions; form.elements and fieldset.elements with
/// the listed elements. setFormValue's File and FormData values are read by the network bindings, which own those classes.
/// </summary>
internal sealed partial class DomBindings
{
    // The ARIAMixin string attributes (ARIA 1.2, 10.1) and their content attributes.
    private static readonly string[] AriaProperties =
    [
        "ariaAtomic", "ariaAutoComplete", "ariaBrailleLabel", "ariaBrailleRoleDescription", "ariaBusy", "ariaChecked",
        "ariaColCount", "ariaColIndex", "ariaColIndexText", "ariaColSpan", "ariaCurrent", "ariaDescription", "ariaDisabled",
        "ariaExpanded", "ariaHasPopup", "ariaHidden", "ariaInvalid", "ariaKeyShortcuts", "ariaLabel", "ariaLevel", "ariaLive",
        "ariaModal", "ariaMultiLine", "ariaMultiSelectable", "ariaOrientation", "ariaPlaceholder", "ariaPosInSet",
        "ariaPressed", "ariaReadOnly", "ariaRelevant", "ariaRequired", "ariaRoleDescription", "ariaRowCount", "ariaRowIndex",
        "ariaRowIndexText", "ariaRowSpan", "ariaSelected", "ariaSetSize", "ariaSort", "ariaValueMax", "ariaValueMin",
        "ariaValueNow", "ariaValueText",
    ];

    // The ARIAMixin element reference attributes: kept as set, not read by the accessibility tree.
    private static readonly string[] AriaElementProperties =
    [
        "ariaActiveDescendantElement", "ariaControlsElements", "ariaDescribedByElements", "ariaDetailsElements",
        "ariaErrorMessageElements", "ariaFlowToElements", "ariaLabelledByElements", "ariaOwnsElements",
    ];

    // The setValidity flags in ValidityStateFlags' member order.
    private static readonly (string Name, ValidityFlags Flag)[] ValidityMembers =
    [
        ("valueMissing", ValidityFlags.ValueMissing), ("typeMismatch", ValidityFlags.TypeMismatch),
        ("patternMismatch", ValidityFlags.PatternMismatch), ("tooLong", ValidityFlags.TooLong), ("tooShort", ValidityFlags.TooShort),
        ("rangeUnderflow", ValidityFlags.RangeUnderflow), ("rangeOverflow", ValidityFlags.RangeOverflow),
        ("stepMismatch", ValidityFlags.StepMismatch), ("badInput", ValidityFlags.BadInput), ("customError", ValidityFlags.CustomError),
    ];

    // The form-associated custom elements of this realm, weakly: their form owner and disabled state are compared after mutations.
    private readonly List<WeakReference<Element>> _formAssociated = [];
    private readonly ConditionalWeakTable<Element, InternalsWrapper> _internalsWrappers = [];
    private readonly ConditionalWeakTable<Element, ValidityWrapper> _validityWrappers = [];
    private readonly ConditionalWeakTable<Element, HtmlCollectionWrapper> _formElements = [];

    private void DefineElementInternals()
    {
        Method(_prototypes["HTMLElement"], "attachInternals", 0, (t, _) => AttachInternals(This<Element>(t)));

        var internals = Interface("ElementInternals", null);
        Accessor(internals, "shadowRoot", t =>
            Wrap(ThisInternals(t).Target.ShadowRoot is { AvailableToElementInternals: true } root ? root : null));
        Accessor(internals, "form", t => Wrap(FormValidation.FormOwner(FormAssociatedTarget(t, "form"))));
        Accessor(internals, "labels", t =>
        {
            var target = FormAssociatedTarget(t, "labels");
            return new NodeListWrapper(this, _prototypes["NodeList"], [.. Labels(target)]);
        });
        Accessor(internals, "willValidate", t => IsValidationCandidate(FormAssociatedTarget(t, "willValidate")));
        Accessor(internals, "validity", t =>
        {
            var target = FormAssociatedTarget(t, "validity");
            return _validityWrappers.GetValue(target, element => new ValidityWrapper(this, element, _prototypes["ValidityState"]));
        });
        Accessor(internals, "validationMessage", t =>
        {
            var target = FormAssociatedTarget(t, "validationMessage");
            return IsValidationCandidate(target) ? target.Internals!.ValidationMessage : string.Empty;
        });
        Method(internals, "setValidity", 0, (t, args) => SetValidity(FormAssociatedTarget(t, "setValidity"), args));
        Method(internals, "checkValidity", 0, (t, _) => CheckValidity(FormAssociatedTarget(t, "checkValidity"), report: false));
        Method(internals, "reportValidity", 0, (t, _) => CheckValidity(FormAssociatedTarget(t, "reportValidity"), report: true));
        Accessor(internals, "states", t =>
        {
            var wrapper = ThisInternals(t);
            if (wrapper.States is null)
            {
                wrapper.States = new StateSetWrapper(this, wrapper.Target, _prototypes["CustomStateSet"]);
            }

            return wrapper.States;
        });
        Accessor(internals, "role", t => Str(ThisInternals(t).Target.Internals!.Aria("role")),
            (t, value) => ThisInternals(t).Target.Internals!.SetAria("role", value.IsNull() ? null : TypeConverter.ToString(value)));
        foreach (var property in AriaProperties)
        {
            var attribute = "aria-" + property[4..].ToLowerInvariant();
            Accessor(internals, property, t => Str(ThisInternals(t).Target.Internals!.Aria(attribute)),
                (t, value) => ThisInternals(t).Target.Internals!.SetAria(attribute, value.IsNull() ? null : TypeConverter.ToString(value)));
        }

        foreach (var property in AriaElementProperties)
        {
            Accessor(internals, property, t => ThisInternals(t).AriaElements.GetValueOrDefault(property, JsValue.Null),
                (t, value) => ThisInternals(t).AriaElements[property] = value.IsUndefined() ? JsValue.Null : value);
        }

        var validity = Interface("ValidityState", null);
        foreach (var (name, flag) in ValidityMembers)
        {
            Accessor(validity, name, t => (ThisValidity(t).Internals!.Validity & flag) != 0);
        }

        Accessor(validity, "valid", t => ThisValidity(t).Internals!.Validity == ValidityFlags.None);

        DefineCustomStateSet();

        // form.elements and fieldset.elements (HTML 4.10.3, 4.10.15): the listed elements, form-associated custom elements included.
        Accessor(_prototypes["HTMLFormElement"], "elements", t => _formElements.GetValue(This<Element>(t), form =>
            new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], form.GetRootNode(false), childrenOnly: false,
                element => IsListedElement(element) && !(element.LocalName == "input" && FormValidation.InputType(element) == "image")
                    && FormValidation.FormOwner(element) == form)));
        Accessor(_prototypes["HTMLFieldSetElement"], "elements", t => _formElements.GetValue(This<Element>(t), fieldset =>
            new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], fieldset, childrenOnly: false, IsListedElement)));
    }

    private void DefineCustomStateSet()
    {
        var set = Interface("CustomStateSet", null);
        Accessor(set, "size", t => ThisStates(t).States.Count);
        Method(set, "add", 1, (t, args) =>
        {
            ThisStates(t).AddState(Text(args, 0, "add"));
            return t;
        });
        Method(set, "delete", 1, (t, args) => ThisStates(t).RemoveState(Text(args, 0, "delete")));
        Method(set, "has", 1, (t, args) => ThisStates(t).HasState(Text(args, 0, "has")));
        Method(set, "clear", 0, (t, _) =>
        {
            ThisStates(t).ClearStates();
            return JsValue.Undefined;
        });
        Method(set, "forEach", 1, (t, args) =>
        {
            var states = ThisStates(t);
            var callback = args.Length > 0 ? args[0] : JsValue.Undefined;
            var thisArg = args.Length > 1 ? args[1] : JsValue.Undefined;
            foreach (var state in states.States.ToList())
            {
                Engine.Call(callback, thisArg, [state, state, t]);
            }

            return JsValue.Undefined;
        });
        Method(set, "values", 0, (t, _) => StatesIterator(ThisStates(t), entries: false));
        Method(set, "entries", 0, (t, _) => StatesIterator(ThisStates(t), entries: true));
        set.DefineOwnProperty("keys", set.GetOwnProperty("values"));
        set.DefineOwnProperty(((ObjectInstance)Engine.GetValue("Symbol")).Get("iterator"), set.GetOwnProperty("values"));
    }

    private JsValue StatesIterator(ElementInternals internals, bool entries)
    {
        var items = internals.States.Select(state => entries ? new JsArray(Engine, [state, state]) : (JsValue)new JsString(state)).ToArray();
        var array = new JsArray(Engine, items);
        return Engine.Call(array.Get("values"), array, []);
    }

    private InternalsWrapper ThisInternals(JsValue thisObject) =>
        thisObject is InternalsWrapper wrapper ? wrapper : throw TypeError("Illegal invocation");

    private ElementInternals ThisStates(JsValue thisObject) =>
        thisObject is StateSetWrapper wrapper ? wrapper.Target.GetOrCreateInternals() : throw TypeError("Illegal invocation");

    private Element ThisValidity(JsValue thisObject) =>
        thisObject is ValidityWrapper wrapper ? wrapper.Target : throw TypeError("Illegal invocation");

    /// <summary>The target of a form member of ElementInternals: a NotSupportedError unless it is a form-associated custom element.</summary>
    private Element FormAssociatedTarget(JsValue thisObject, string member)
    {
        var target = ThisInternals(thisObject).Target;
        return FormValidation.IsFormAssociatedCustomElement(target)
            ? target
            : throw DomError("NotSupportedError", $"Failed to read '{member}' of 'ElementInternals': the target element is not a form-associated custom element.");
    }

    /// <summary>attachInternals() (HTML 4.13.7.1).</summary>
    private InternalsWrapper AttachInternals(Element element)
    {
        if (element.IsValue is not null)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals': unable to attach ElementInternals to a customized built-in element.");
        }

        var definition = LookUp(element.NodeDocument, element.LocalName, null);
        if (definition is null || !element.IsHtml)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals': unable to attach ElementInternals to non-custom elements.");
        }

        if (definition.DisableInternals)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals': ElementInternals is disabled by disabledFeatures.");
        }

        var internals = element.GetOrCreateInternals();
        if (internals.Attached)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals': ElementInternals for the specified element was already attached.");
        }

        if (element.CustomElementState is not (CustomElementState.Precustomized or CustomElementState.Custom))
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals': the element is not a custom element yet.");
        }

        internals.Attached = true;
        return _internalsWrappers.GetValue(element, target => new InternalsWrapper(this, target, _prototypes["ElementInternals"]));
    }

    /// <summary>setValidity(flags, message, anchor) (HTML 4.13.7.3).</summary>
    private JsValue SetValidity(Element target, JsValue[] args)
    {
        var flags = ValidityFlags.None;
        if (args.Length > 0 && !args[0].IsNull() && !args[0].IsUndefined())
        {
            if (args[0] is not ObjectInstance dictionary)
            {
                throw TypeError("Failed to execute 'setValidity': parameter 1 is not of type 'ValidityStateFlags'.");
            }

            foreach (var (name, flag) in ValidityMembers)
            {
                if (TypeConverter.ToBoolean(dictionary.Get(name)))
                {
                    flags |= flag;
                }
            }
        }

        var hasMessage = args.Length > 1 && !args[1].IsUndefined();
        var message = hasMessage ? TypeConverter.ToString(args[1]) : string.Empty;
        if (flags != ValidityFlags.None && message.Length == 0)
        {
            throw TypeError("Failed to execute 'setValidity': the second argument should not be empty if one or more flags are true.");
        }

        Element? anchor = null;
        if (args.Length > 2 && !args[2].IsUndefined())
        {
            anchor = args[2] is NodeWrapper { Node: Element element } && element.IsHtml
                ? element
                : throw TypeError("Failed to execute 'setValidity': parameter 3 is not of type 'HTMLElement'.");
            if (!IsShadowIncludingInclusiveDescendant(anchor, target))
            {
                throw DomError("NotFoundError", "Failed to execute 'setValidity': the anchor element is not a shadow-including inclusive descendant of the element.");
            }
        }

        // HTML: the message's newlines are normalized (CRLF and CR become LF).
        target.Internals!.SetValidity(flags, message.Replace("\r\n", "\n").Replace('\r', '\n'), anchor);
        return JsValue.Undefined;
    }

    private static bool IsShadowIncludingInclusiveDescendant(Node node, Element ancestor)
    {
        for (Node? current = node; current is not null; current = current is ShadowRoot shadow ? shadow.Host : current.ParentNode)
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// checkValidity() and reportValidity() (HTML 4.10.20.3): an invalid candidate fires a cancelable invalid event; an
    /// uncanceled one of reportValidity focuses the validation anchor (or the element).
    /// </summary>
    private JsValue CheckValidity(Element target, bool report)
    {
        if (!IsValidationCandidate(target) || target.Internals!.Validity == ValidityFlags.None)
        {
            return true;
        }

        var notCanceled = target.DispatchEvent(new Event("invalid") { Cancelable = true });
        if (report && notCanceled && target.IsConnected)
        {
            // The anchor (or the element) gets the focus; a shadow host with delegatesFocus hands it to its first focusable element.
            var focus = target.Internals.ValidationAnchor ?? target;
            var document = focus.NodeDocument;
            if (document.IsFocusable?.Invoke(focus) != true && focus.ShadowRoot is { DelegatesFocus: true } shadow)
            {
                focus = FormValidation.Descendants(shadow).FirstOrDefault(e => document.IsFocusable?.Invoke(e) == true) ?? focus;
            }

            if (document.IsFocusable?.Invoke(focus) == true)
            {
                document.FocusRequested?.Invoke(focus);
            }
        }

        return false;
    }

    /// <summary>A candidate for constraint validation: not disabled, no readonly attribute, no datalist ancestor.</summary>
    private static bool IsValidationCandidate(Element element)
    {
        if (FormValidation.IsDisabled(element) || element.HasAttribute("readonly"))
        {
            return false;
        }

        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.IsHtml && ancestor.LocalName == "datalist")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The label elements of the document whose labeled control is <paramref name="element"/>, in tree order.</summary>
    private static IEnumerable<Element> Labels(Element element) =>
        FormValidation.Descendants(element.GetRootNode(false)).Where(e => e.IsHtml && e.LocalName == "label" && FormValidation.LabeledControl(e) == element);

    // HTML 4.10.2: the listed elements; a form-associated custom element once its constructor ran.
    private static bool IsListedElement(Element element) =>
        element.IsHtml && element.LocalName is "button" or "fieldset" or "input" or "object" or "output" or "select" or "textarea"
        || FormValidation.IsFormAssociatedCustomElement(element) && element.CustomElementState == CustomElementState.Custom;

    /// <summary>A form-associated definition: the element gets its internals state and is followed after mutations.</summary>
    private void TrackFormAssociated(Element element, CustomElementDefinition definition)
    {
        if (!definition.FormAssociated)
        {
            return;
        }

        var internals = element.GetOrCreateInternals();
        if (!internals.FormAssociated)
        {
            internals.FormAssociated = true;
            _formAssociated.Add(new WeakReference<Element>(element));
        }
    }

    /// <summary>
    /// Resets the form owner of a form-associated custom element and compares its disabled state: a change enqueues
    /// formAssociatedCallback with the new form (or null), or formDisabledCallback with the new state (HTML 4.10.17.3, 4.13.7).
    /// </summary>
    private void SyncFormAssociated(Element element)
    {
        if (element.CustomElementState != CustomElementState.Custom || !FormValidation.IsFormAssociatedCustomElement(element))
        {
            return;
        }

        var internals = element.Internals!;
        var owner = FormValidation.FormOwner(element);
        if (owner != internals.NotifiedFormOwner)
        {
            internals.NotifiedFormOwner = owner;
            EnqueueCallback(element, definition => definition.FormAssociatedCallback, Wrap(owner));
        }

        var disabled = FormValidation.IsDisabled(element);
        if (disabled != internals.NotifiedDisabled)
        {
            internals.NotifiedDisabled = disabled;
            EnqueueCallback(element, definition => definition.FormDisabledCallback, disabled);
        }
    }

    void ICustomElementReactions.FormAssociationMayHaveChanged(Node node)
    {
        if (_formAssociated.Count == 0)
        {
            return;
        }

        // The node's own subtree first, in tree order (its elements' callbacks follow their connected or disconnected
        // callback), then every other form-associated element (an id or a form attribute elsewhere changed its form owner).
        foreach (var element in InclusiveDescendantElements(node))
        {
            SyncFormAssociated(element);
        }

        _formAssociated.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in _formAssociated.ToList())
        {
            if (reference.TryGetTarget(out var element))
            {
                SyncFormAssociated(element);
            }
        }
    }

    void ICustomElementReactions.FormReset(Element element) => EnqueueCallback(element, definition => definition.FormResetCallback);

    /// <summary>
    /// setFormValue(value, state) after the network bindings converted File and FormData values (#1307): sets the submission
    /// value and the state of a form-associated custom element.
    /// </summary>
    internal void SetFormValue(JsValue internals, FormValue? value, FormValue? state)
    {
        var target = FormAssociatedTarget(internals, "setFormValue");
        target.Internals!.SubmissionValue = value;
        target.Internals.State = state;
    }

    /// <summary>The entries a form-associated custom element adds to new FormData(form); null for other elements.</summary>
    internal static IReadOnlyList<FormEntry>? FormAssociatedEntries(Element element) =>
        FormValidation.IsFormAssociatedCustomElement(element)
            ? FormValidation.IsDisabled(element) ? [] : element.Internals!.Entries()
            : null;
}
