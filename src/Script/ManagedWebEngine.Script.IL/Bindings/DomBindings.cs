using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The DOM bindings of one realm of the own engine (contracts.md 9.102): the interface objects and prototypes, built once
/// per realm from the interface tables, the wrapper cache, the conversion of the DOM's <see cref="DomException"/> to a
/// JavaScript DOMException, and the event listener callbacks. The interfaces live in partial files (DomBindings.*.cs), one
/// table per interface group; the logic behind them is the DOM's own (and the engine-neutral Script.Bindings), never a
/// copy of Jint's. Engine thread only.
/// </summary>
internal sealed partial class DomBindings
{
    private readonly Dictionary<string, JsObject> _prototypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsFunction> _interfaces = new(StringComparer.Ordinal);
    private readonly WrapperCache _wrappers;

    /// <summary>The network bindings, whose DataTransfer a ClipboardEvent's clipboardData is (#1494); set once they exist.</summary>
    public NetworkBindings? DataTransfers { get; set; }

    /// <summary>Whether this is a dedicated worker's global scope (no window; #1493).</summary>
    private readonly bool _worker;

    public DomBindings(Realm realm, Document document, bool worker = false)
    {
        _worker = worker;
        _wrappers = new WrapperCache(this);
        Realm = realm;
        Document = document;
        // The window is a plain event target of the DOM (Document.DefaultView); the global object stands for it in script.
        Window = document.DefaultView ??= new EventTarget();
        if (worker)
        {
            // A dedicated worker's global scope (#1493), as Jint's: the event interfaces over a document no script can reach,
            // the global object is the event target; no DOM, no window.
            foreach (var definition in WorkerInterfaces())
            {
                Define(definition);
            }

            SetUpWorkerScope();
            return;
        }

        foreach (var definition in Interfaces())
        {
            Define(definition);
        }

        DefineDocument();
        SetUpWindow();
        SetUpGeometry();
        SetUpEventHandlers();
        SetUpRanges();
        SetUpShadowDom();
        SetUpElementInternals();
        SetUpCustomElements();
        SetUpCssom();
        SetUpFrames();
    }

    public Realm Realm { get; }

    /// <summary>The realm's document.</summary>
    public Document Document { get; }

    /// <summary>The window of the realm's document: the global object is its wrapper.</summary>
    public EventTarget Window { get; }

    /// <summary>The interface tables, each after the interface it inherits from.</summary>
    private IEnumerable<InterfaceDefinition> Interfaces() =>
    [
        DomExceptionInterface(), EventTargetInterface(), EventInterface(), AbortSignalInterface(), AbortControllerInterface(), .. EventInterfaces(), WindowInterface(), LocationInterface(),
        HistoryInterface(), NavigatorInterface(), ScreenInterface(), MediaQueryListInterface(), MediaQueryListEventInterface(),
        PictureInPictureWindowInterface(), PictureInPictureEventInterface(), .. GeometryInterfaces(),
        .. PerformanceInterfaces(), .. ObserverInterfaces(), NodeInterface(), DocumentInterface(), DocumentFragmentInterface(),
        DocumentTypeInterface(), CharacterDataInterface(), TextInterface(), CommentInterface(), ProcessingInstructionInterface(), ElementInterface(),
        .. CollectionInterfaces(), .. HtmlInterfaceDefinitions(), .. RangeInterfaces(), .. ShadowDomInterfaces(), .. CssomInterfaces(),
        CustomElementRegistryInterface(), .. ElementInternalsInterfaces(),
    ];

    /// <summary>The interface tables of a dedicated worker's global scope, each after the interface it inherits from.</summary>
    private IEnumerable<InterfaceDefinition> WorkerInterfaces() =>
    [
        DomExceptionInterface(), EventTargetInterface(), EventInterface(), AbortSignalInterface(), AbortControllerInterface(), .. EventInterfaces(),
        WorkerGlobalScopeInterface(), DedicatedWorkerGlobalScopeInterface(), WorkerNavigatorInterface(), .. PerformanceInterfaces(),
    ];

    /// <summary>Builds an interface object and its prototype from the table row and defines the interface object on the global.</summary>
    private void Define(InterfaceDefinition definition)
    {
        var parentPrototype = definition.Parent is { } parent ? _prototypes[parent]
            : definition.ErrorPrototype ? Realm.ErrorPrototype
            : Realm.ObjectPrototype;
        var prototype = new JsObject(parentPrototype);
        var name = definition.Name;
        // The local names an [HTMLConstructor] interface constructs (the interface's own, as the element wrappers choose it);
        // none for HTMLElement, whose constructor makes autonomous custom elements.
        string[]? htmlLocalNames = definition.HtmlConstructor && name != "HTMLElement"
            ? [.. _htmlInterfaceByLocalName.Where(pair => pair.Value == name).Select(pair => pair.Key)]
            : null;
        var interfaceObject = new NativeFunction(Realm, name, definition.ConstructorLength,
            (_, _) => throw Operations.TypeError(
                $"Failed to construct '{name}': Please use the 'new' operator, this DOM object constructor cannot be called as a function."),
            (args, newTarget) =>
            {
                if (definition.HtmlConstructor)
                {
                    // [HTMLConstructor] (HTML 3.2.3): only a defined custom element's class reaches it, through super().
                    return Guard(() => ConstructHtmlElement(newTarget, htmlLocalNames));
                }

                if (definition.Construct is not { } construct)
                {
                    throw Operations.TypeError("Illegal constructor");
                }

                var target = Guard(() => construct(args));
                // A subclass (class X extends EventTarget) gets its own prototype: the one of new.target.
                var wrapper = new HostObject(Operations.Get(newTarget, "prototype") as JsObject ?? prototype, target, this);
                Initialize(wrapper);
                _wrappers.Add(target, wrapper);
                return wrapper;
            });
        if (definition.Parent is { } parentName)
        {
            interfaceObject.Prototype = _interfaces[parentName];
        }

        interfaceObject.DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.None));
        prototype.DefineOwn("constructor", new PropertySlot(interfaceObject, PropertyFlags.Writable | PropertyFlags.Configurable));
        prototype.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot(name, PropertyFlags.Configurable));
        DefineMembers(prototype, definition.Members, interfaceObject);
        _prototypes[name] = prototype;
        _interfaces[name] = interfaceObject;
        Realm.GlobalObject.DefineOwn(name, new PropertySlot(interfaceObject, PropertyFlags.Writable | PropertyFlags.Configurable));
    }

    /// <summary>
    /// Defines the members of a table on <paramref name="target"/> (an interface's prototype, or the global object for the
    /// window's, WebIDL [Global]): operations as native functions, attributes as accessors, constants also on the interface object.
    /// Every member is a <see cref="MemberFunction"/>, which runs it once through its own error handling (the same as
    /// <see cref="Guard"/>'s, <see cref="ToJsThrow"/>), so a DOMException or a rule's error of the engine-neutral code reaches
    /// script; its body does not guard itself again.
    /// </summary>
    private void DefineMembers(JsObject target, IEnumerable<InterfaceMember> members, JsObject? interfaceObject)
    {
        // The window's members on the global object read and drive the host, which after the realm's end serves the browsing
        // context's next document (maybe of another origin): a member kept from a frame's window no longer acts then (#1582).
        var window = ReferenceEquals(target, Realm.GlobalObject);
        foreach (var member in members)
        {
            switch (member)
            {
                case OperationMember operation:
                    target.DefineOwn(operation.Name, new PropertySlot(
                        MemberFunction.Operation(this, operation.Name, operation.Length, window, operation.Call), PropertyFlags.All));
                    break;
                case AttributeMember attribute:
                    var getter = MemberFunction.Getter(this, "get " + attribute.Name, window, attribute.Get);
                    object setter = attribute.Set is { } set
                        ? MemberFunction.Setter(this, "set " + attribute.Name, window, set)
                        : Undefined.Value;
                    target.DefineOwn(attribute.Name, new PropertySlot(Undefined.Value,
                        PropertyFlags.Accessor | PropertyFlags.Enumerable | PropertyFlags.Configurable) { Getter = getter, Setter = setter });
                    break;
                case FunctionMember function:
                    var flags = PropertyFlags.Writable | PropertyFlags.Configurable | (function.Enumerable ? PropertyFlags.Enumerable : PropertyFlags.None);
                    if (function.Name == "@@iterator")
                    {
                        target.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(function.Function, flags));
                    }
                    else
                    {
                        target.DefineOwn(function.Name, new PropertySlot(function.Function, flags));
                    }

                    break;
                case ConstantMember constant:
                    interfaceObject?.DefineOwn(constant.Name, new PropertySlot(constant.Value, PropertyFlags.Enumerable));
                    target.DefineOwn(constant.Name, new PropertySlot(constant.Value, PropertyFlags.Enumerable));
                    break;
            }
        }
    }

    /// <summary>Defines <c>document</c> on the global object (a getter, as the Window's [LegacyUnforgeable] attribute).</summary>
    private void DefineDocument()
    {
        var getter = new NativeFunction(Realm, "get document", 0, (_, _) => Wrap(RealmDocument));
        Realm.GlobalObject.DefineOwn("document", new PropertySlot(Undefined.Value, PropertyFlags.Accessor | PropertyFlags.Enumerable)
        {
            Getter = getter,
            Setter = Undefined.Value,
        });
    }

    /// <summary>The wrapper of a host object in this realm (one per object and realm), with the prototype of its interface.</summary>
    public object Wrap(object? target) => target switch
    {
        null => null!,
        _ when ReferenceEquals(target, Window) => Realm.GlobalObject,
        _ => _wrappers.GetOrCreate(target, key =>
        {
            var prototype = _prototypes[InterfaceNameOf(key)];
            HostObject wrapper = key switch
            {
                NodeListData list => new ListObject(prototype, key, this, () => list.Items.Count, i => Wrap(list.Items[i])),
                HtmlCollectionData collection => new ListObject(prototype, key, this, () => collection.Items.Count, i => Wrap(collection.Items[i])),
                TokenListData tokens => new ListObject(prototype, key, this, () => tokens.Tokens.Count, i => tokens.Tokens[i]),
                NamedNodeMapData map => new ListObject(prototype, key, this, () => map.Owner.Attributes.Count,
                    i => Wrap(AttrOf(map.Owner, map.Owner.Attributes[i]))),
                RuleListData rules => new ListObject(prototype, key, this, () => rules.Items.Count, i => Wrap(rules.Items[i])),
                SheetListData sheets => new ListObject(prototype, key, this, () => sheets.Items.Count, i => Wrap(sheets.Items[i])),
                MediaListData media => new ListObject(prototype, key, this, () => media.Media.Count, i => media.Media[i]),
                StyleData style => StyleObject(prototype, style),
                DatasetData dataset => DatasetObject(prototype, dataset),
                _ => new HostObject(prototype, key, this),
            };
            Initialize(wrapper);
            return wrapper;
        }),
    };

    /// <summary>
    /// The interface of a host object, the most derived first; an element's by its local name (the DOM has one element class).
    /// </summary>
    private string InterfaceNameOf(object target) => target switch
    {
        DomExceptionData => "DOMException",
        Event @event => EventInterfaceNameOf(@event),
        Dom.Document => "Document",
        ShadowRoot => "ShadowRoot",
        DocumentFragment => "DocumentFragment",
        DocumentType => "DocumentType",
        Comment => "Comment",
        ProcessingInstruction => "ProcessingInstruction",
        Dom.Text => "Text",
        CharacterData => "CharacterData",
        Element { IsHtml: true } element => _htmlInterfaceByLocalName.GetValueOrDefault(element.LocalName, "HTMLElement"),
        Element { NamespaceUri: Namespaces.Svg } element => element.LocalName switch
        {
            "svg" => "SVGSVGElement",
            "a" => "SVGAElement",
            _ => "SVGElement",
        },
        Element => "Element",
        Node => "Node",
        LocationData => "Location",
        HistoryData => "History",
        NavigatorData => "Navigator",
        WorkerNavigatorData => "WorkerNavigator",
        ScreenData => "Screen",
        MediaQueryListData => "MediaQueryList",
        PictureInPictureWindow => "PictureInPictureWindow",
        RectData data => data.ReadOnly ? "DOMRectReadOnly" : "DOMRect",
        RectListData => "DOMRectList",
        ComputedStyleData => "CSSStyleDeclaration",
        PerformanceData => "Performance",
        PerformanceEntryData entry => entry.EntryType switch { "mark" => "PerformanceMark", "measure" => "PerformanceMeasure", _ => "PerformanceEntry" },
        PerformanceObserverData => "PerformanceObserver",
        PerformanceObserverEntryListData => "PerformanceObserverEntryList",
        MutationObserverData => "MutationObserver",
        MutationRecord => "MutationRecord",
        IntersectionObserverData => "IntersectionObserver",
        IntersectionEntryData => "IntersectionObserverEntry",
        ResizeObserverData => "ResizeObserver",
        ResizeEntryData => "ResizeObserverEntry",
        ResizeSizeData => "ResizeObserverSize",
        AbortSignal => "AbortSignal",
        EventTarget => "EventTarget",
        NodeListData => "NodeList",
        HtmlCollectionData => "HTMLCollection",
        TokenListData => "DOMTokenList",
        NamedNodeMapData => "NamedNodeMap",
        AttrData => "Attr",
        StyleData => "CSSStyleDeclaration",
        DatasetData => "DOMStringMap",
        AbortControllerData => "AbortController",
        CustomElementRegistryData => "CustomElementRegistry",
        ElementInternalsData => "ElementInternals",
        CustomStateSetData => "CustomStateSet",
        InternalsValidityData => "ValidityState",
        StaticRange => "StaticRange",
        Dom.Range => "Range",
        Selection => "Selection",
        CssStyleSheet => "CSSStyleSheet",
        CssRuleModel rule => Script.Bindings.CssomRules.InterfaceName(rule.Kind),
        RuleListData => "CSSRuleList",
        SheetListData => "StyleSheetList",
        MediaListData => "MediaList",
        DomImplementationData => "DOMImplementation",
        DomParserData => "DOMParser",
        _ => throw new InvalidOperationException($"No interface binds {target.GetType().Name}."),
    };

    /// <summary>
    /// What a new wrapper needs besides its prototype: a DOMException is an error object for the realm's reports, a computed
    /// style gets its named properties.
    /// </summary>
    private void Initialize(HostObject wrapper)
    {
        if (wrapper.Target is DomExceptionData)
        {
            wrapper.Internal = "Error";
        }
        else if (wrapper.Target is ComputedStyleData style)
        {
            DefineStyleProperties(wrapper, style);
        }
    }

    /// <summary>
    /// The brand check of an operation or attribute: <paramref name="thisValue"/> is a wrapper around a <typeparamref name="T"/>
    /// that this realm reaches (<see cref="Reaches"/>); anything else is the TypeError "Illegal invocation".
    /// </summary>
    public T This<T>(object thisValue)
        where T : class =>
        thisValue switch
        {
            HostObject { Target: T target } wrapper when Reaches(wrapper) => target,
            // The global object is the window's wrapper; undefined is the global object for its operations (WebIDL [Global]).
            _ when (ReferenceEquals(thisValue, Realm.GlobalObject) || thisValue is Undefined) && !Realm.Disposed && Window is T window => window,
            _ => throw Operations.TypeError("Illegal invocation"),
        };

    /// <summary>Throws for a member of the window (<paramref name="window"/>) once the realm is disposed (#1582).</summary>
    private void EnsureLiveWindow(bool window)
    {
        if (window && Realm.Disposed)
        {
            throw new DomException("InvalidStateError", "The window's document is no longer active.");
        }
    }

    /// <summary>
    /// Whether this realm takes <paramref name="wrapper"/> as the DOM object it wraps (#1582): a wrapper of this realm, or of
    /// another realm of this engine that is not disposed. WebIDL's brand check is by interface, not by realm, and the realms
    /// share one heap; only a frame of the same origin reaches another realm's wrappers (through the window forwarder of
    /// <see cref="MessagingBindings"/>, which asks on every access). Another realm's wrappers are dead once it is disposed (a
    /// frame that navigated away or was removed). A realm's own wrappers keep working on their DOM objects (DOM standard: an
    /// event target of a document that is no longer fully active stays usable, only its listeners are skipped); what reads the
    /// host, the window's members and the messaging natives, stops with the realm instead.
    /// </summary>
    internal bool Reaches(HostObject wrapper) => wrapper.Bindings == this || !wrapper.Bindings.Realm.Disposed;

    /// <summary>A member whose value does not depend on its object: the brand check, then the value.</summary>
    public object Branded<T>(object thisValue, object value)
        where T : class
    {
        This<T>(thisValue);
        return value;
    }

    /// <summary>A member computed after the brand check.</summary>
    public object Branded<T>(object thisValue, Func<object> value)
        where T : class
    {
        This<T>(thisValue);
        return value();
    }

    /// <summary>
    /// Runs a binding body as a [CEReactions] member once a custom element is defined (the reactions it enqueues run when it
    /// returns); a <see cref="DomException"/> of the DOM becomes a JavaScript DOMException with the same name and
    /// message (contracts.md 9.102 "exceptions"); a <see cref="Script.Bindings.BindingError"/> of the engine-neutral rules becomes
    /// the TypeError or RangeError it names.
    /// </summary>
    public object Guard(Func<object> body)
    {
        var reactions = _definitionsByName.Count > 0;
        if (reactions)
        {
            EnterReactions();
        }

        try
        {
            return body();
        }
        catch (Exception exception) when (exception is DomException or Script.Bindings.BindingError)
        {
            throw ToJsThrow(exception);
        }
        finally
        {
            if (reactions)
            {
                LeaveReactions();
            }
        }
    }

    /// <summary>
    /// The JavaScript error of a <see cref="DomException"/> (a DOMException of this realm with its name and message) or of a
    /// <see cref="Script.Bindings.BindingError"/> (the TypeError or RangeError it names), ready to throw: the one mapping of
    /// <see cref="Guard"/>, <see cref="MemberFunction"/> and the promise members that reject with it.
    /// </summary>
    public JsThrow ToJsThrow(Exception exception) => exception switch
    {
        DomException dom => DomError(dom.Name, dom.Message),
        Script.Bindings.BindingError error => new JsThrow(Realm.MakeError(error.ErrorName, error.Message)),
        _ => throw new ArgumentException("Neither a DomException nor a BindingError.", nameof(exception)),
    };

    /// <summary>A JavaScript DOMException of this realm, ready to throw.</summary>
    public JsThrow DomError(string name, string message) => new(Wrap(new DomExceptionData(name, message)));

    /// <summary>
    /// An operation, getter or setter of an interface table (#1622): what <see cref="Guard"/> does, without a closure per call.
    /// The reactions of the custom elements are entered only once one is defined, a window member checks that its realm is
    /// live (<see cref="EnsureLiveWindow"/>), a <see cref="DomException"/> or a <see cref="Script.Bindings.BindingError"/>
    /// becomes the JavaScript error it names. A getter and a setter also answer an accessor's access directly
    /// (<see cref="CallGetter"/>, <see cref="CallSetter"/>), without an argument array.
    /// </summary>
    private sealed class MemberFunction : NativeFunction
    {
        private readonly DomBindings _bindings;
        private readonly bool _window;
        private readonly Func<object, object[], object>? _operation;
        private readonly Func<object, object>? _get;
        private readonly Action<object, object>? _set;

        private MemberFunction(DomBindings bindings, string name, int length, bool window,
            Func<object, object[], object>? operation, Func<object, object>? get, Action<object, object>? set)
            : base(bindings.Realm, name, length)
        {
            _bindings = bindings;
            _window = window;
            _operation = operation;
            _get = get;
            _set = set;
        }

        /// <summary>An operation: it takes its arguments, also when it is some accessor's getter or setter.</summary>
        public static MemberFunction Operation(DomBindings bindings, string name, int length, bool window, Func<object, object[], object> call) =>
            new(bindings, name, length, window, call, null, null);

        /// <summary>An attribute's getter: it takes no argument.</summary>
        public static MemberFunction Getter(DomBindings bindings, string name, bool window, Func<object, object> get) =>
            new(bindings, name, 0, window, null, get, null);

        /// <summary>An attribute's setter: it takes the value, its first argument.</summary>
        public static MemberFunction Setter(DomBindings bindings, string name, bool window, Action<object, object> set) =>
            new(bindings, name, 1, window, null, null, set);

        public override object Call(object thisValue, object[] arguments) =>
            Invoke(thisValue, arguments, arguments.Length > 0 ? arguments[0] : Undefined.Value);

        public override object CallGetter(object thisValue) => Invoke(thisValue, [], Undefined.Value);

        // An operation used as an accessor's setter gets the value as its argument, as through Call (#1622 review).
        public override void CallSetter(object thisValue, object value) =>
            Invoke(thisValue, _operation is null ? [] : [value], value);

        /// <summary>The member's body; <paramref name="value"/> is a setter's value (its first argument).</summary>
        private object Invoke(object thisValue, object[] arguments, object value)
        {
            var bindings = _bindings;
            var reactions = bindings._definitionsByName.Count > 0;
            if (reactions)
            {
                bindings.EnterReactions();
            }

            try
            {
                bindings.EnsureLiveWindow(_window);
                if (_get is { } get)
                {
                    return get(thisValue);
                }

                if (_set is { } set)
                {
                    set(thisValue, value);
                    return Undefined.Value;
                }

                return _operation!(thisValue, arguments);
            }
            catch (Exception exception) when (exception is DomException or Script.Bindings.BindingError)
            {
                throw bindings.ToJsThrow(exception);
            }
            finally
            {
                if (reactions)
                {
                    bindings.LeaveReactions();
                }
            }
        }
    }
}
