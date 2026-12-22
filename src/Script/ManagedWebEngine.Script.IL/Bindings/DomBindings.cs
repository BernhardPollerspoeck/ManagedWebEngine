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

    public DomBindings(Realm realm, Document document)
    {
        Realm = realm;
        Document = document;
        foreach (var definition in Interfaces())
        {
            Define(definition);
        }
    }

    public Realm Realm { get; }

    public Document Document { get; }

    /// <summary>The interface tables of this ticket's scope, each after the interface it inherits from.</summary>
    private IEnumerable<InterfaceDefinition> Interfaces() => [DomExceptionInterface(), EventTargetInterface(), EventInterface()];

    /// <summary>The prototype of an interface of this realm.</summary>
    public JsObject PrototypeOf(string interfaceName) => _prototypes[interfaceName];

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

    /// <summary>The wrapper of a host object in this realm (one per object and realm), with the prototype of its interface.</summary>
    public object Wrap(object? target) => target switch
    {
        null => null!,
        _ => _wrappers.GetOrCreate(target, key =>
        {
            var wrapper = new HostObject(_prototypes[InterfaceNameOf(key)], key, this);
            Initialize(wrapper);
            return wrapper;
        }),
    };

    /// <summary>The interface of a host object; the DOM core's interfaces come with its follow-up tickets.</summary>
    private static string InterfaceNameOf(object target) => target switch
    {
        DomExceptionData => "DOMException",
        Event => "Event",
        EventTarget => "EventTarget",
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
