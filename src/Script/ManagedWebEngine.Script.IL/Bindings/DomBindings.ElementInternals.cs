using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The host object of an element's ElementInternals: the element and the ARIA element references set on it.</summary>
internal sealed class ElementInternalsData(Element target)
{
    public Element Target { get; } = target;

    public Dictionary<string, object> AriaElements { get; } = new(StringComparer.Ordinal);
}

/// <summary>The host object of internals.states (CustomStateSet).</summary>
internal sealed class CustomStateSetData(Element target)
{
    public Element Target { get; } = target;
}

/// <summary>The host object of internals.validity (ValidityState of a form-associated custom element).</summary>
internal sealed class InternalsValidityData(Element target)
{
    public Element Target { get; } = target;
}

/// <summary>
/// ElementInternals (HTML 4.13.7, #1572) on the own engine, as Jint's: attachInternals, the form-associated members (form,
/// labels, willValidate, validity, validationMessage, setValidity, checkValidity, reportValidity; setFormValue comes with the
/// network bindings, which own File and FormData), the custom states (CustomStateSet), the ARIA reflection (role and the
/// ARIAMixin attributes, kept on the element's <see cref="ElementInternals"/>), and the formAssociatedCallback,
/// formDisabledCallback and formResetCallback reactions.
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
    private readonly ConditionalWeakTable<Element, CustomStateSetData> _stateSets = [];
    private readonly ConditionalWeakTable<Element, InternalsValidityData> _validities = [];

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
                List<Node> labels = [.. Labels(target)];
                return Wrap(new NodeListData(() => labels));
            }),
            new AttributeMember("willValidate", self => IsValidationCandidate(FormAssociatedTarget(self, "willValidate"))),
            new AttributeMember("validity", self =>
                Wrap(_validities.GetValue(FormAssociatedTarget(self, "validity"), element => new InternalsValidityData(element)))),
            new AttributeMember("validationMessage", self =>
            {
                var target = FormAssociatedTarget(self, "validationMessage");
                return IsValidationCandidate(target) ? target.Internals!.ValidationMessage : string.Empty;
            }),
            new OperationMember("setValidity", 0, (self, args) => SetValidity(FormAssociatedTarget(self, "setValidity"), args)),
            new OperationMember("checkValidity", 0, (self, _) => CheckInternalsValidity(FormAssociatedTarget(self, "checkValidity"), report: false)),
            new OperationMember("reportValidity", 0, (self, _) => CheckInternalsValidity(FormAssociatedTarget(self, "reportValidity"), report: true)),
            new AttributeMember("states", self =>
            {
                var target = ThisInternals(self).Target;
                return Wrap(_stateSets.GetValue(target, element => new CustomStateSetData(element)));
            }),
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
            internals.Add(new AttributeMember(property, self => ThisInternals(self).AriaElements.GetValueOrDefault(property)!,
                (self, value) => ThisInternals(self).AriaElements[property] = value is Undefined ? null! : value));
        }

        yield return new InterfaceDefinition("ElementInternals", null, 0, null, internals);

        yield return new InterfaceDefinition("CustomStateSet", null, 0, null,
        [
            new AttributeMember("size", self => (double)ThisStates(self).States.Count),
            new OperationMember("add", 1, (self, args) =>
            {
                var states = ThisStates(self);
                WebIdl.Require(args, 1, "CustomStateSet", "add");
                states.AddState(WebIdl.DomString(args[0]));
                return self;
            }),
            new OperationMember("delete", 1, (self, args) =>
            {
                var states = ThisStates(self);
                WebIdl.Require(args, 1, "CustomStateSet", "delete");
                return states.RemoveState(WebIdl.DomString(args[0]));
            }),
            new OperationMember("has", 1, (self, args) =>
            {
                var states = ThisStates(self);
                WebIdl.Require(args, 1, "CustomStateSet", "has");
                return states.HasState(WebIdl.DomString(args[0]));
            }),
            new OperationMember("clear", 0, (self, _) =>
            {
                ThisStates(self).ClearStates();
                return Undefined.Value;
            }),
            new OperationMember("forEach", 1, (self, args) =>
            {
                var states = ThisStates(self);
                if (WebIdl.Arg(args, 0) is not JsFunction callback)
                {
                    throw Operations.TypeError("Failed to execute 'forEach' on 'CustomStateSet': The callback provided as parameter 1 is not a function.");
                }

                foreach (var state in states.States.ToList())
                {
                    callback.Call(WebIdl.Arg(args, 1), [state, state, self]);
                }

                return Undefined.Value;
            }),
            new OperationMember("values", 0, (self, _) => StatesIterator(ThisStates(self), entries: false)),
            new OperationMember("entries", 0, (self, _) => StatesIterator(ThisStates(self), entries: true)),
        ]);

        yield return new InterfaceDefinition("ValidityState", null, 0, null,
        [
            .. ValidityMembers.Select(member => new AttributeMember(member.Name, self => (ThisValidity(self) & member.Flag) != 0)),
            new AttributeMember("valid", self => ThisValidity(self) == ValidityFlags.None),
        ]);
    }

    /// <summary>
    /// attachInternals on HTMLElement.prototype, and keys and @@iterator of CustomStateSet as its values (setlike): after the
    /// interfaces are built.
    /// </summary>
    private void SetUpElementInternals()
    {
        _prototypes["HTMLElement"].DefineOwn("attachInternals", new PropertySlot(new NativeFunction(Realm, "attachInternals", 0,
            (self, _) => Guard(() => AttachInternals(This<Element>(self)))), PropertyFlags.All));
        var set = _prototypes["CustomStateSet"];
        var values = set.GetOwn("values")!.Value;
        set.DefineOwn("keys", new PropertySlot(values, PropertyFlags.All));
        set.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(values, PropertyFlags.Writable | PropertyFlags.Configurable));
    }

    private object StatesIterator(ElementInternals internals, bool entries)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        foreach (var state in internals.States)
        {
            if (entries)
            {
                var pair = new JsArray(Realm.ArrayPrototype);
                pair.Items.Add(state);
                pair.Items.Add(state);
                array.Items.Add(pair);
            }
            else
            {
                array.Items.Add(state);
            }
        }

        return Operations.CallMember(array, "values", [], "values");
    }

    private ElementInternalsData ThisInternals(object thisValue) => This<ElementInternalsData>(thisValue);

    private ElementInternals ThisStates(object thisValue) => This<CustomStateSetData>(thisValue).Target.GetOrCreateInternals();

    private ValidityFlags ThisValidity(object thisValue) => This<InternalsValidityData>(thisValue).Target.Internals?.Validity ?? ValidityFlags.None;

    private Element FormAssociatedTarget(object thisValue, string member)
    {
        var target = ThisInternals(thisValue).Target;
        return FormValidation.IsFormAssociatedCustomElement(target)
            ? target
            : throw DomError("NotSupportedError", $"Failed to read '{member}' of 'ElementInternals': the target element is not a form-associated custom element.");
    }

    private object AttachInternals(Element element)
    {
        if (element.IsValue is not null)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals' on 'HTMLElement': unable to attach ElementInternals to a customized built-in element.");
        }

        var definition = LookUp(element.NodeDocument, element.LocalName, null);
        if (definition is null || !element.IsHtml)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals' on 'HTMLElement': unable to attach ElementInternals to non-custom elements.");
        }

        if (definition.DisableInternals)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals' on 'HTMLElement': ElementInternals is disabled by disabledFeatures.");
        }

        var internals = element.GetOrCreateInternals();
        if (internals.Attached)
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals' on 'HTMLElement': ElementInternals for the specified element was already attached.");
        }

        if (element.CustomElementState is not (CustomElementState.Precustomized or CustomElementState.Custom))
        {
            throw DomError("NotSupportedError", "Failed to execute 'attachInternals' on 'HTMLElement': the element is not a custom element yet.");
        }

        internals.Attached = true;
        return Wrap(_internals.GetValue(element, target => new ElementInternalsData(target)));
    }

    private object SetValidity(Element target, object[] args)
    {
        var flags = ValidityFlags.None;
        var dictionary = WebIdl.Dictionary(WebIdl.Arg(args, 0), "ElementInternals", "setValidity", "ValidityStateFlags");
        foreach (var (name, flag) in ValidityMembers)
        {
            if (WebIdl.Boolean(WebIdl.Member(dictionary, name)))
            {
                flags |= flag;
            }
        }

        var message = WebIdl.Arg(args, 1) is var value and not Undefined ? WebIdl.DomString(value) : string.Empty;
        if (flags != ValidityFlags.None && message.Length == 0)
        {
            throw Operations.TypeError("Failed to execute 'setValidity' on 'ElementInternals': The second argument should not be empty if one or more flags are true.");
        }

        Element? anchor = null;
        if (WebIdl.Arg(args, 2) is not Undefined)
        {
            anchor = args[2] is HostObject { Target: Element { IsHtml: true } element } wrapper && wrapper.Bindings == this
                ? element
                : throw Operations.TypeError("Failed to execute 'setValidity' on 'ElementInternals': parameter 3 is not of type 'HTMLElement'.");
            if (!IsShadowIncludingInclusiveDescendant(anchor, target))
            {
                throw DomError("NotFoundError", "Failed to execute 'setValidity' on 'ElementInternals': The anchor element is not a shadow-including inclusive descendant of the element.");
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

    private static IEnumerable<Element> Labels(Element element) =>
        FormValidation.Descendants(element.GetRootNode(false)).Where(e => e.IsHtml && e.LocalName == "label" && FormValidation.LabeledControl(e) == element);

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
            EnqueueCallback(element, "formAssociatedCallback", Wrap(owner));
        }

        var disabled = FormValidation.IsDisabled(element);
        if (disabled != internals.NotifiedDisabled)
        {
            internals.NotifiedDisabled = disabled;
            EnqueueCallback(element, "formDisabledCallback", disabled);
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

    void ICustomElementReactions.FormReset(Element element) => EnqueueCallback(element, "formResetCallback");

    /// <summary>setFormValue of ElementInternals after the network bindings converted File and FormData values.</summary>
    internal void SetFormValue(object internals, FormValue? value, FormValue? state)
    {
        var target = FormAssociatedTarget(internals, "setFormValue");
        target.Internals!.SubmissionValue = value;
        target.Internals.State = state;
    }
}
