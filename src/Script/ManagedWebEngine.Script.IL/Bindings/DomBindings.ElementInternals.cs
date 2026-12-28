using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>An element's ElementInternals (attachInternals): its CustomStateSet, and the ARIA element references as set.</summary>
internal sealed class ElementInternalsData(Element target)
{
    public Element Target { get; } = target;

    public CustomStateSetData States => field ??= new CustomStateSetData(Target);

    /// <summary>The element reference ARIA properties (ariaActiveDescendantElement, ariaLabelledByElements, ...) as set.</summary>
    public Dictionary<string, object> AriaElements { get; } = new(StringComparer.Ordinal);
}

/// <summary>An element's CustomStateSet (internals.states).</summary>
internal sealed class CustomStateSetData(Element target)
{
    public Element Target { get; } = target;
}

/// <summary>A form-associated custom element's ValidityState (internals.validity).</summary>
internal sealed class ValidityData(Element target)
{
    public Element Target { get; } = target;
}

/// <summary>
/// Form-associated custom elements and ElementInternals (HTML 4.13.7, #1307, #1579), as Jint's: attachInternals,
/// ElementInternals with its form members (form, labels, willValidate, validity, validationMessage, setValidity,
/// checkValidity, reportValidity), shadowRoot, states (CustomStateSet, matched by <c>:state()</c>) and the ARIA reflection
/// that gives the accessibility tree its default role and states; the four form callbacks as custom element reactions.
/// setFormValue's File and FormData values are read by the network bindings, which own those classes.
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
    private readonly ConditionalWeakTable<Element, ElementInternalsData> _internals = [];
    private readonly ConditionalWeakTable<Element, ValidityData> _validities = [];

    private IEnumerable<InterfaceDefinition> ElementInternalsInterfaces()
    {
        List<InterfaceMember> internals =
        [
            new AttributeMember("shadowRoot", self =>
                Wrap(ThisInternals(self).Target.ShadowRoot is { AvailableToElementInternals: true } root ? root : null)),
            new AttributeMember("form", self => Wrap(FormValidation.FormOwner(FormAssociatedTarget(self, "form")))),
            new AttributeMember("labels", self =>
            {
                var target = FormAssociatedTarget(self, "labels");
                return Wrap(new NodeListData(() => [.. Labels(target)]));
            }),
            new AttributeMember("willValidate", self => IsValidationCandidate(FormAssociatedTarget(self, "willValidate"))),
            new AttributeMember("validity", self =>
                Wrap(_validities.GetValue(FormAssociatedTarget(self, "validity"), element => new ValidityData(element)))),
            new AttributeMember("validationMessage", self =>
            {
                var target = FormAssociatedTarget(self, "validationMessage");
                return IsValidationCandidate(target) ? target.Internals!.ValidationMessage : string.Empty;
            }),
            new OperationMember("setValidity", 0, (self, args) => SetValidity(FormAssociatedTarget(self, "setValidity"), args)),
            new OperationMember("checkValidity", 0, (self, _) => CheckInternalsValidity(FormAssociatedTarget(self, "checkValidity"), report: false)),
            new OperationMember("reportValidity", 0, (self, _) => CheckInternalsValidity(FormAssociatedTarget(self, "reportValidity"), report: true)),
            new AttributeMember("states", self => Wrap(ThisInternals(self).States)),
            new AttributeMember("role", self => ThisInternals(self).Target.Internals!.Aria("role")!,
                (self, value) => ThisInternals(self).Target.Internals!.SetAria("role", value is null ? null : WebIdl.DomString(value))),
        ];
        foreach (var property in AriaProperties)
        {
            var attribute = "aria-" + property[4..].ToLowerInvariant();
            internals.Add(new AttributeMember(property, self => ThisInternals(self).Target.Internals!.Aria(attribute)!,
                (self, value) => ThisInternals(self).Target.Internals!.SetAria(attribute, value is null ? null : WebIdl.DomString(value))));
        }

        foreach (var property in AriaElementProperties)
        {
            internals.Add(new AttributeMember(property, self => ThisInternals(self).AriaElements.GetValueOrDefault(property, null!),
                (self, value) => ThisInternals(self).AriaElements[property] = value is Undefined ? null! : value));
        }

        yield return new InterfaceDefinition("ElementInternals", null, 0, null, internals);

        List<InterfaceMember> validity = [.. ValidityMembers.Select(member => (InterfaceMember)new AttributeMember(member.Name,
            self => (FormValidation.Validity(This<ValidityData>(self).Target) & member.Flag) != 0))];
        validity.Add(new AttributeMember("valid", self => FormValidation.Validity(This<ValidityData>(self).Target) == ValidityFlags.None));
        yield return new InterfaceDefinition("ValidityState", null, 0, null, validity);

        // values, keys and @@iterator are the same function (WebIDL setlike).
        var values = new NativeFunction(Realm, "values", 0, (self, _) => Guard(() => StatesIterator(ThisStates(self), entries: false)));
        yield return new InterfaceDefinition("CustomStateSet", null, 0, null,
        [
            new AttributeMember("size", self => (double)ThisStates(self).States.Count),
            new OperationMember("add", 1, (self, args) =>
            {
                ThisStates(self).AddState(StateArg(args, "add"));
                return self;
            }),
            new OperationMember("delete", 1, (self, args) => ThisStates(self).RemoveState(StateArg(args, "delete"))),
            new OperationMember("has", 1, (self, args) => ThisStates(self).HasState(StateArg(args, "has"))),
            new OperationMember("clear", 0, (self, _) =>
            {
                ThisStates(self).ClearStates();
                return Undefined.Value;
            }),
            new OperationMember("forEach", 1, (self, args) =>
            {
                var states = ThisStates(self);
                foreach (var state in states.States.ToList())
                {
                    Operations.Call(WebIdl.Arg(args, 0), WebIdl.Arg(args, 1), [state, state, self], "callback");
                }

                return Undefined.Value;
            }),
            new FunctionMember("values", values, Enumerable: true),
            new OperationMember("entries", 0, (self, _) => StatesIterator(ThisStates(self), entries: true)),
            new FunctionMember("keys", values, Enumerable: true),
            new FunctionMember("@@iterator", values, Enumerable: false),
        ]);
    }

    /// <summary>attachInternals on HTMLElement.prototype.</summary>
    private void SetUpElementInternals() =>
        DefineMembers(_prototypes["HTMLElement"], [new OperationMember("attachInternals", 0, (self, _) => AttachInternals(This<Element>(self)))], null);

    private static string StateArg(object[] args, string operation)
    {
        WebIdl.Require(args, 1, "CustomStateSet", operation);
        return WebIdl.DomString(args[0]);
    }

    private static object StatesIterator(ElementInternals internals, bool entries)
    {
        var array = Runtime.CreateArray([.. internals.States.Select(state => entries ? Runtime.CreateArray([state, state]) : state)]);
        return Operations.CallMember(array, "values", [], "values");
    }

    private ElementInternalsData ThisInternals(object self) => This<ElementInternalsData>(self);

    private ElementInternals ThisStates(object self) => This<CustomStateSetData>(self).Target.GetOrCreateInternals();

    /// <summary>The target of a form member of ElementInternals: a NotSupportedError unless it is a form-associated custom element.</summary>
    private Element FormAssociatedTarget(object self, string member)
    {
        var target = ThisInternals(self).Target;
        return FormValidation.IsFormAssociatedCustomElement(target)
            ? target
            : throw DomError("NotSupportedError", $"Failed to read '{member}' of 'ElementInternals': the target element is not a form-associated custom element.");
    }

    /// <summary>attachInternals() (HTML 4.13.7.1).</summary>
    private object AttachInternals(Element element)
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
        return Wrap(_internals.GetValue(element, target => new ElementInternalsData(target)));
    }

    /// <summary>setValidity(flags, message, anchor) (HTML 4.13.7.3).</summary>
    private object SetValidity(Element target, object[] args)
    {
        var flags = ValidityFlags.None;
        if (WebIdl.Arg(args, 0) is not (null or Undefined) and var argument)
        {
            if (argument is not JsObject dictionary)
            {
                throw Operations.TypeError("Failed to execute 'setValidity': parameter 1 is not of type 'ValidityStateFlags'.");
            }

            foreach (var (name, flag) in ValidityMembers)
            {
                if (Operations.ToBoolean(Operations.Get(dictionary, name)))
                {
                    flags |= flag;
                }
            }
        }

        var message = WebIdl.Arg(args, 1) is not Undefined and var text ? Operations.ToString(text) : string.Empty;
        if (flags != ValidityFlags.None && message.Length == 0)
        {
            throw Operations.TypeError("Failed to execute 'setValidity': the second argument should not be empty if one or more flags are true.");
        }

        Element? anchor = null;
        if (WebIdl.Arg(args, 2) is not Undefined and var anchorArgument)
        {
            anchor = anchorArgument is HostObject { Target: Element { IsHtml: true } element } wrapper && wrapper.Bindings == this
                ? element
                : throw Operations.TypeError("Failed to execute 'setValidity': parameter 3 is not of type 'HTMLElement'.");
            if (!IsShadowIncludingInclusiveDescendant(anchor, target))
            {
                throw DomError("NotFoundError", "Failed to execute 'setValidity': the anchor element is not a shadow-including inclusive descendant of the element.");
            }
        }

        // HTML: the message's newlines are normalized (CRLF and CR become LF).
        target.Internals!.SetValidity(flags, message.Replace("\r\n", "\n").Replace('\r', '\n'), anchor);
        return Undefined.Value;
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
    private static object CheckInternalsValidity(Element target, bool report)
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
    private static IEnumerable<Node> Labels(Element element) =>
        FormValidation.Descendants(element.GetRootNode(false)).Where(e => e.IsHtml && e.LocalName == "label" && FormValidation.LabeledControl(e) == element);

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
    internal void SetFormValue(object internals, FormValue? value, FormValue? state)
    {
        var target = FormAssociatedTarget(internals, "setFormValue");
        target.Internals!.SubmissionValue = value;
        target.Internals.State = state;
    }
}
