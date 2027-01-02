namespace ManagedWebEngine.Script.IL;

/// <summary>A Private Name: one per <c>#x</c> a class body declares, made fresh each time the class is evaluated.</summary>
internal sealed class PrivateName(string description)
{
    /// <summary>The name with its <c>#</c>, e.g. <c>#x</c>.</summary>
    public string Description { get; } = description;

    public override string ToString() => Description;
}

internal enum PrivateElementKind
{
    Field,
    Method,
    Accessor,
}

/// <summary>A PrivateElement: a private field's value, a private method, or a private accessor's getter and setter.</summary>
internal sealed class PrivateElement(PrivateName name, PrivateElementKind kind)
{
    public PrivateName Name { get; } = name;

    public PrivateElementKind Kind { get; } = kind;

    public object Value = Undefined.Value;
    public object Getter = Undefined.Value;
    public object Setter = Undefined.Value;
}

/// <summary>A ClassFieldDefinition: the key (a property key or a <see cref="PrivateName"/>) and the initializer, if any.</summary>
internal sealed record ClassField(object Key, JsFunction? Initializer, bool NamesAnonymousFunction)
{
    /// <summary>The initializers field decorators returned (#1470), applied to the value in turn.</summary>
    public List<JsFunction>? Initializers { get; set; }

    /// <summary>The initializers a field decorator's addInitializer added, called once the field is defined.</summary>
    public List<JsFunction>? ExtraInitializers { get; set; }
}

/// <summary>
/// ClassDefinitionEvaluation at run time: the compiled class body calls it element by element, in source order (the
/// constructor first, then methods, accessors and fields with their computed keys, then the static elements).
/// </summary>
internal sealed partial class ClassBuilder
{
    private readonly List<object> _staticElements = [];
    private readonly List<PrivateElement> _staticPrivateMethods = [];
    private readonly JsObject? _constructorParent;

    public ClassBuilder(bool hasHeritage, object superclass)
    {
        var realm = Operations.CurrentRealm!;
        JsObject? protoParent = realm.ObjectPrototype;
        _constructorParent = realm.FunctionPrototype;
        if (hasHeritage)
        {
            if (superclass is null)
            {
                protoParent = null;
            }
            else if (superclass is not JsFunction { IsConstructor: true } superFunction)
            {
                throw Operations.TypeError($"Class extends value {Describe(superclass)} is not a constructor or null");
            }
            else
            {
                var parent = Operations.Get(superFunction, "prototype");
                if (parent is not (JsObject or null))
                {
                    throw Operations.TypeError($"Class extends value does not have valid prototype property {Describe(parent)}");
                }

                protoParent = parent as JsObject;
                _constructorParent = superFunction;
            }
        }

        Prototype = new JsObject(protoParent);
    }

    public JsObject Prototype { get; }

    public ScriptFunctionObject Constructor { get; private set; } = null!;

    private static string Describe(object value) => value switch
    {
        string s => s,
        JsFunction => "[object Function]",
        JsObject => "#<Object>",
        _ => Operations.ToString(value),
    };

    /// <summary>The class's constructor function F: its prototype, [[HomeObject]], name and source text.</summary>
    public void SetConstructor(object function, string name, string? source)
    {
        var constructor = (ScriptFunctionObject)function;
        Constructor = constructor;
        constructor.Prototype = _constructorParent;
        constructor.HomeObject = Prototype;
        constructor.SourceOverride = source;
        constructor.DefineOwn("name", new PropertySlot(name, PropertyFlags.Configurable));
        constructor.DefineOwn("prototype", new PropertySlot(Prototype, PropertyFlags.None));
        Prototype.DefineOwn("constructor", new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
    }

    /// <summary>A method, getter or setter with a property key (kind: 0 method, 1 getter, 2 setter).</summary>
    public void DefineMethod(bool isStatic, object key, object function, int kind)
    {
        var target = isStatic ? (JsObject)Constructor : Prototype;
        var name = Operations.ToPropertyKey(key);
        if (TakeDecorators() is { } decorators)
        {
            DecorateMethod(decorators, isStatic, name, kind);
        }

        var method = (ScriptFunctionObject)function;
        method.HomeObject = target;
        Runtime.SetFunctionName(method, name, kind switch { 1 => "get", 2 => "set", _ => string.Empty });
        if (target.GetOwnKey(name) is { } existing && (existing.Flags & PropertyFlags.Configurable) == 0)
        {
            throw Operations.TypeError($"Cannot redefine property: {name}");
        }

        if (kind == 0)
        {
            target.DefineOwnKey(name, new PropertySlot(method, PropertyFlags.Writable | PropertyFlags.Configurable));
            return;
        }

        var slot = target.GetOwnKey(name);
        if (slot is null || !slot.IsAccessor)
        {
            slot = new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor);
            target.DefineOwnKey(name, slot);
        }

        if (kind == 1)
        {
            slot.Getter = method;
        }
        else
        {
            slot.Setter = method;
        }
    }

    /// <summary>A private method, getter or setter (kind: 0 method, 1 getter, 2 setter).</summary>
    public void DefinePrivateMethod(bool isStatic, object privateName, object function, int kind)
    {
        var name = (PrivateName)privateName;
        if (TakeDecorators() is { } decorators)
        {
            DecorateMethod(decorators, isStatic, name, kind);
        }

        var method = (ScriptFunctionObject)function;
        method.HomeObject = isStatic ? Constructor : Prototype;
        method.DefineOwn("name", new PropertySlot(kind switch { 1 => "get " + name.Description, 2 => "set " + name.Description, _ => name.Description },
            PropertyFlags.Configurable));
        var list = isStatic ? _staticPrivateMethods : Constructor.PrivateMethods ??= [];
        if (kind == 0)
        {
            list.Add(new PrivateElement(name, PrivateElementKind.Method) { Value = method });
            return;
        }

        var element = list.FirstOrDefault(e => e.Name == name);
        if (element is null)
        {
            element = new PrivateElement(name, PrivateElementKind.Accessor);
            list.Add(element);
        }

        if (kind == 1)
        {
            element.Getter = method;
        }
        else
        {
            element.Setter = method;
        }
    }

    /// <summary>A field: its key is evaluated now (ToPropertyKey for a computed key), its initializer runs per instance.</summary>
    public void DefineField(bool isStatic, object key, object initializer, bool namesAnonymousFunction)
    {
        var fieldKey = key is PrivateName ? key : Operations.ToPropertyKey(key);
        var function = initializer as ScriptFunctionObject;
        if (function is not null)
        {
            function.HomeObject = isStatic ? Constructor : Prototype;
        }

        var field = new ClassField(fieldKey, function, namesAnonymousFunction);
        if (TakeDecorators() is { } decorators)
        {
            DecorateField(decorators, isStatic, field);
        }

        if (isStatic)
        {
            _staticElements.Add(field);
        }
        else
        {
            (Constructor.Fields ??= []).Add(field);
        }
    }

    /// <summary>A static block: a method of the class, called with the class as this.</summary>
    public void DefineStaticBlock(object function)
    {
        var block = (ScriptFunctionObject)function;
        block.HomeObject = Constructor;
        _staticElements.Add(block);
    }

    /// <summary>The static private methods, then the static fields and blocks in order; returns F.</summary>
    public object Finish()
    {
        var constructor = Constructor;
        foreach (var method in _staticPrivateMethods)
        {
            ClassRuntime.AddPrivateMethod(constructor, method, constructor);
        }

        foreach (var initializer in _staticExtraInitializers)
        {
            initializer.Call(constructor, []);
        }

        foreach (var element in _staticElements)
        {
            if (element is ClassField field)
            {
                ClassRuntime.DefineField(constructor, field);
            }
            else
            {
                ((JsFunction)element).Call(constructor, []);
            }
        }

        foreach (var initializer in _classExtraInitializers)
        {
            initializer.Call(Result, []);
        }

        return Result;
    }
}

/// <summary>The helpers of classes, private names and <c>super</c> that the compiled code calls.</summary>
internal static class ClassRuntime
{
    public static ClassBuilder BeginClass(bool hasHeritage, object superclass) => new(hasHeritage, superclass);

    public static object NewPrivateName(string description) => new PrivateName(description);

    /// <summary>InitializeInstanceElements: the private methods, then the fields of the class F, on a new instance.</summary>
    public static void InitializeInstanceElements(JsObject instance, ScriptFunctionObject constructor)
    {
        foreach (var method in constructor.PrivateMethods ?? [])
        {
            AddPrivateMethod(instance, method, constructor);
        }

        foreach (var initializer in constructor.ExtraInitializers ?? [])
        {
            initializer.Call(instance, []);
        }

        foreach (var field in constructor.Fields ?? [])
        {
            DefineField(instance, field);
        }
    }

    public static void AddPrivateMethod(JsObject target, PrivateElement method, ScriptFunctionObject constructor)
    {
        if (!target.Extensible)
        {
            throw Operations.TypeError($"Cannot define private method {method.Name.Description} on a non-extensible object");
        }

        target.PrivateElements ??= [];
        if (target.PrivateElements.ContainsKey(method.Name))
        {
            var className = Operations.Get(constructor, "name") as string;
            throw Operations.TypeError($"Cannot initialize private methods of class {(string.IsNullOrEmpty(className) ? "anonymous" : className)} twice on the same object");
        }

        target.PrivateElements[method.Name] = method;
    }

    public static void DefineField(JsObject receiver, ClassField field)
    {
        var value = field.Initializer is { } initializer ? initializer.Call(receiver, []) : Undefined.Value;
        foreach (var decorated in field.Initializers ?? [])
        {
            value = decorated.Call(receiver, [value]);
        }

        if (field.NamesAnonymousFunction && value is ScriptFunctionObject function && function.GetOwn("name") is { Value: "" })
        {
            function.DefineOwn("name", new PropertySlot(field.Key.ToString()!, PropertyFlags.Configurable));
        }

        if (field.Key is PrivateName name)
        {
            receiver.PrivateElements ??= [];
            if (receiver.PrivateElements.ContainsKey(name))
            {
                throw Operations.TypeError($"Cannot initialize {name.Description} twice on the same object");
            }

            if (!receiver.Extensible)
            {
                throw Operations.TypeError($"Cannot define private field {name.Description} on a non-extensible object");
            }

            receiver.PrivateElements[name] = new PrivateElement(name, PrivateElementKind.Field) { Value = value };
            RunExtraInitializers(receiver, field);
            return;
        }

        if (field.Key is not string key)
        {
            // A symbol key: CreateDataPropertyOrThrow through the internal method, so an exotic receiver (a module
            // namespace, a proxy) answers itself.
            if (!receiver.DefineOwnProperty(field.Key,
                    new PropertyDescriptor { Value = value, HasValue = true, Writable = true, Enumerable = true, Configurable = true }))
            {
                throw Operations.TypeError($"Cannot define property {field.Key}");
            }

            RunExtraInitializers(receiver, field);
            return;
        }

        if (receiver.GetOwn(key) is { } existing && (existing.Flags & PropertyFlags.Configurable) == 0)
        {
            throw Operations.TypeError($"Cannot redefine property: {key}");
        }

        if (receiver.GetOwn(key) is null && !receiver.Extensible)
        {
            throw Operations.TypeError($"Cannot define property {key}, object is not extensible");
        }

        receiver.DefineOwn(key, new PropertySlot(value, PropertyFlags.All));
        RunExtraInitializers(receiver, field);
    }

    private static void RunExtraInitializers(JsObject receiver, ClassField field)
    {
        foreach (var initializer in field.ExtraInitializers ?? [])
        {
            initializer.Call(receiver, []);
        }
    }

    private static PrivateElement? FindPrivate(object target, PrivateName name) =>
        target is JsObject { PrivateElements: { } elements } && elements.TryGetValue(name, out var element) ? element : null;

    public static object PrivateGet(object target, object privateName)
    {
        var name = (PrivateName)privateName;
        var element = FindPrivate(target, name)
            ?? throw Operations.TypeError($"Cannot read private member {name.Description} from an object whose class did not declare it");
        return element.Kind switch
        {
            PrivateElementKind.Field or PrivateElementKind.Method => element.Value,
            _ => element.Getter is JsFunction getter ? getter.CallGetter(target) : throw Operations.TypeError($"'{name.Description}' was defined without a getter"),
        };
    }

    public static object PrivateSet(object target, object privateName, object value)
    {
        var name = (PrivateName)privateName;
        var element = FindPrivate(target, name)
            ?? throw Operations.TypeError($"Cannot write private member {name.Description} to an object whose class did not declare it");
        switch (element.Kind)
        {
            case PrivateElementKind.Field:
                element.Value = value;
                break;
            case PrivateElementKind.Method:
                throw Operations.TypeError($"Private method '{name.Description}' is not writable");
            default:
                if (element.Setter is not JsFunction setter)
                {
                    throw Operations.TypeError($"'{name.Description}' was defined without a setter");
                }

                setter.CallSetter(target, value);
                break;
        }

        return value;
    }

    /// <summary><c>#x in obj</c>.</summary>
    public static object PrivateIn(object privateName, object target)
    {
        var name = (PrivateName)privateName;
        if (target is not JsObject)
        {
            throw Operations.TypeError($"Cannot use 'in' operator to search for '{name.Description}' in {Operations.ToString(target)}");
        }

        return FindPrivate(target, name) is not null;
    }

    // ----- this, super and new.target -----

    /// <summary>Reads the this binding of a derived constructor: before <c>super()</c> it is in its TDZ.</summary>
    public static object CheckThis(object value) =>
        value is Hole ? throw Operations.ReferenceError("Must call super constructor in derived class before accessing 'this' or returning from derived constructor") : value;

    private static JsObject? HomeOf(object callee) => (callee as ScriptFunctionObject)?.HomeObject;

    /// <summary><c>super[key]</c>: [[Get]] on the home object's [[GetPrototypeOf]] with <paramref name="thisValue"/> as the receiver.</summary>
    public static object SuperGet(object callee, object thisValue, object key)
    {
        var home = HomeOf(callee) ?? throw Operations.SyntaxError("'super' keyword unexpected here");
        var name = Operations.ToPropertyKey(key);
        var parent = home.GetPrototypeOf() ?? throw Operations.TypeError($"Cannot read properties of null (reading '{Operations.ToDisplay(name)}')");
        return parent.Get(name, thisValue);
    }

    /// <summary><c>super[key] = value</c>: [[Set]] on the home object's [[GetPrototypeOf]] with this as the receiver.</summary>
    public static object SuperSet(object callee, object thisValue, object key, object value, bool strict)
    {
        var home = HomeOf(callee) ?? throw Operations.SyntaxError("'super' keyword unexpected here");
        var name = Operations.ToPropertyKey(key);
        var parent = home.GetPrototypeOf() ?? throw Operations.TypeError($"Cannot set properties of null (setting '{Operations.ToDisplay(name)}')");
        var done = parent.Set(name, value, thisValue);
        if (!done && strict)
        {
            throw Operations.TypeError($"Cannot assign to read only property '{Operations.ToDisplay(name)}' of object");
        }

        return value;
    }

    /// <summary><c>super.m(...)</c>: the method of the home object's prototype, called with this.</summary>
    public static object SuperCallMember(object callee, object thisValue, object key, object[] arguments, string description)
    {
        var function = SuperGet(callee, thisValue, key);
        return function is JsFunction f ? f.Call(thisValue, arguments) : throw Operations.TypeError($"(intermediate value).{description} is not a function");
    }

    /// <summary><c>super(...)</c>: constructs the parent class with the new.target of the derived constructor.</summary>
    public static object SuperConstruct(object callee, object newTarget, object[] arguments)
    {
        var active = (ScriptFunctionObject)callee;
        if (active.Prototype is not JsFunction { IsConstructor: true } parent)
        {
            // extends null leaves Function.prototype as the class's [[Prototype]]: V8 names it null.
            var realm = Operations.CurrentRealm!;
            var parentName = active.Prototype is null || ReferenceEquals(active.Prototype, realm.FunctionPrototype)
                ? "null"
                : Operations.ToString(Operations.Get(active.Prototype, "name"));
            var className = Operations.Get(active, "name") as string;
            throw Operations.TypeError($"Super constructor {parentName} of {(string.IsNullOrEmpty(className) ? "anonymous class" : className)} is not a constructor");
        }

        return parent.Construct(arguments, (JsFunction)newTarget);
    }

    /// <summary>BindThisValue after <c>super(...)</c>: the this binding must still be in its TDZ.</summary>
    public static object BindThis(object current, object result) =>
        current is not Hole ? throw Operations.ReferenceError("Super constructor may only be called once") : result;

    /// <summary>After <c>super(...)</c> bound this: the fields of the derived class on the new object; returns it.</summary>
    public static object InitializeFields(object result, object callee)
    {
        InitializeInstanceElements((JsObject)result, (ScriptFunctionObject)callee);
        return result;
    }

    /// <summary>The end of a derived constructor: an object it returns, else its this binding (which must be bound).</summary>
    public static object DerivedResult(object returned, object thisValue)
    {
        if (returned is JsObject)
        {
            return returned;
        }

        if (returned is not Undefined)
        {
            throw Operations.TypeError("Derived constructors may only return object or undefined");
        }

        return CheckThis(thisValue);
    }

    /// <summary>The default constructor of a derived class: <c>constructor(...args) { super(...args); }</c>.</summary>
    public static object DefaultDerivedConstructor(ScriptFunctionObject? callee, object thisValue, object[] arguments, object newTarget)
    {
        return InitializeFields(SuperConstruct(callee!, newTarget, arguments), callee!);
    }

    public static object DefaultBaseConstructor(ScriptFunctionObject? callee, object thisValue, object[] arguments, object newTarget) => Undefined.Value;

    /// <summary>Sets [[HomeObject]] of an object literal's method; returns the method.</summary>
    public static object WithHome(object function, JsObject home)
    {
        ((ScriptFunctionObject)function).HomeObject = home;
        return function;
    }

    /// <summary>Sets the source text of a method (its definition with the key); returns the method.</summary>
    public static object WithSource(object function, string source)
    {
        ((ScriptFunctionObject)function).SourceOverride = source;
        return function;
    }
}
