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
    private readonly WrapperCache _wrappers = new();

    public DomBindings(Realm realm)
    {
        Realm = realm;
        foreach (var definition in Interfaces())
        {
            Define(definition);
        }

        DefineDocument();
    }

    public Realm Realm { get; }

    /// <summary>The interface tables of this ticket's scope, each after the interface it inherits from.</summary>
    private IEnumerable<InterfaceDefinition> Interfaces() =>
    [
        DomExceptionInterface(), EventTargetInterface(), EventInterface(), NodeInterface(), DocumentInterface(), DocumentFragmentInterface(),
        DocumentTypeInterface(), CharacterDataInterface(), TextInterface(), CommentInterface(), ElementInterface(),
        .. CollectionInterfaces(), .. HtmlInterfaceDefinitions(),
    ];

    /// <summary>Builds an interface object and its prototype from the table row and defines the interface object on the global.</summary>
    private void Define(InterfaceDefinition definition)
    {
        var parentPrototype = definition.Parent is { } parent ? _prototypes[parent]
            : definition.ErrorPrototype ? Realm.ErrorPrototype
            : Realm.ObjectPrototype;
        var prototype = new JsObject(parentPrototype);
        var name = definition.Name;
        var interfaceObject = new NativeFunction(Realm, name, definition.ConstructorLength,
            (_, _) => throw Operations.TypeError(
                $"Failed to construct '{name}': Please use the 'new' operator, this DOM object constructor cannot be called as a function."),
            (args, newTarget) =>
            {
                if (definition.Construct is not { } construct)
                {
                    throw Operations.TypeError("Illegal constructor");
                }

                var target = construct(args);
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
        foreach (var member in definition.Members)
        {
            switch (member)
            {
                case OperationMember operation:
                    prototype.DefineOwn(operation.Name, new PropertySlot(
                        new NativeFunction(Realm, operation.Name, operation.Length, operation.Call), PropertyFlags.All));
                    break;
                case AttributeMember attribute:
                    var getter = new NativeFunction(Realm, "get " + attribute.Name, 0, (self, _) => attribute.Get(self));
                    object setter = attribute.Set is { } set
                        ? new NativeFunction(Realm, "set " + attribute.Name, 1, (self, args) =>
                        {
                            set(self, WebIdl.Arg(args, 0));
                            return Undefined.Value;
                        })
                        : Undefined.Value;
                    prototype.DefineOwn(attribute.Name, new PropertySlot(Undefined.Value,
                        PropertyFlags.Accessor | PropertyFlags.Enumerable | PropertyFlags.Configurable) { Getter = getter, Setter = setter });
                    break;
                case FunctionMember function:
                    var flags = PropertyFlags.Writable | PropertyFlags.Configurable | (function.Enumerable ? PropertyFlags.Enumerable : PropertyFlags.None);
                    if (function.Name == "@@iterator")
                    {
                        prototype.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(function.Function, flags));
                    }
                    else
                    {
                        prototype.DefineOwn(function.Name, new PropertySlot(function.Function, flags));
                    }

                    break;
                case ConstantMember constant:
                    interfaceObject.DefineOwn(constant.Name, new PropertySlot(constant.Value, PropertyFlags.Enumerable));
                    prototype.DefineOwn(constant.Name, new PropertySlot(constant.Value, PropertyFlags.Enumerable));
                    break;
            }
        }

        _prototypes[name] = prototype;
        _interfaces[name] = interfaceObject;
        Realm.GlobalObject.DefineOwn(name, new PropertySlot(interfaceObject, PropertyFlags.Writable | PropertyFlags.Configurable));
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
                StyleData style => StyleObject(prototype, style),
                DatasetData dataset => DatasetObject(prototype, dataset),
                _ => new HostObject(prototype, key, this),
            };
            Initialize(wrapper);
            return wrapper;
        }),
    };

    /// <summary>The interface of a host object; an element's by its local name (the DOM has one element class).</summary>
    private string InterfaceNameOf(object target) => target switch
    {
        DomExceptionData => "DOMException",
        Event => "Event",
        Document => "Document",
        DocumentFragment => "DocumentFragment",
        DocumentType => "DocumentType",
        Comment => "Comment",
        Dom.Text => "Text",
        CharacterData => "CharacterData",
        Element { IsHtml: true } element => _htmlInterfaceByLocalName.GetValueOrDefault(element.LocalName, "HTMLElement"),
        Element => "Element",
        Node => "Node",
        EventTarget => "EventTarget",
        NodeListData => "NodeList",
        HtmlCollectionData => "HTMLCollection",
        TokenListData => "DOMTokenList",
        NamedNodeMapData => "NamedNodeMap",
        AttrData => "Attr",
        StyleData => "CSSStyleDeclaration",
        DatasetData => "DOMStringMap",
        _ => throw new InvalidOperationException($"No interface binds {target.GetType().Name}."),
    };

    /// <summary>What a new wrapper needs besides its prototype: a DOMException is an error object for the realm's reports.</summary>
    private static void Initialize(HostObject wrapper)
    {
        if (wrapper.Target is DomExceptionData)
        {
            wrapper.Internal = "Error";
        }
    }

    /// <summary>
    /// The brand check of an operation or attribute: <paramref name="thisValue"/> is a wrapper of this realm around a
    /// <typeparamref name="T"/>; anything else is the TypeError "Illegal invocation".
    /// </summary>
    public T This<T>(object thisValue)
        where T : class =>
        thisValue is HostObject { Target: T target } wrapper && wrapper.Bindings == this ? target : throw Operations.TypeError("Illegal invocation");

    /// <summary>
    /// Runs a binding body; a <see cref="DomException"/> of the DOM becomes a JavaScript DOMException with the same name and
    /// message (contracts.md 9.102 "exceptions").
    /// </summary>
    public object Guard(Func<object> body)
    {
        try
        {
            return body();
        }
        catch (DomException exception)
        {
            throw DomError(exception.Name, exception.Message);
        }
    }

    /// <summary>A JavaScript DOMException of this realm, ready to throw.</summary>
    public JsThrow DomError(string name, string message) => new(Wrap(new DomExceptionData(name, message)));
}
