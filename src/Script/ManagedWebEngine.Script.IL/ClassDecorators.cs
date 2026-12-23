namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Decorators and auto-accessors (#1470, the decorators proposal as test262 tests it): the builder keeps the decorators of
/// each element and applies them, last first, before the static elements run (static methods and accessors, instance
/// methods and accessors, static fields, instance fields), then the class's own decorators. A decorator is called with the
/// element's value and a context object (kind, name, static, private, access, addInitializer); what it returns replaces
/// the method or accessor, or for a field (and an auto-accessor's storage) is an initializer of the value. Not in it yet:
/// decorator metadata (<c>context.metadata</c>, Symbol.metadata).
/// </summary>
internal sealed partial class ClassBuilder
{
    private object[]? _pendingDecorators;
    private readonly List<Action> _staticMethodDecorations = [];
    private readonly List<Action> _instanceMethodDecorations = [];
    private readonly List<Action> _staticFieldDecorations = [];
    private readonly List<Action> _instanceFieldDecorations = [];
    private readonly List<JsFunction> _staticExtraInitializers = [];
    private readonly List<JsFunction> _classExtraInitializers = [];
    private object? _result;

    /// <summary>The class the definition evaluates to: the constructor, or what a class decorator returned.</summary>
    public object Result => _result ?? Constructor;

    /// <summary>The decorators of the element the next Define call defines, evaluated before its key.</summary>
    public void SetDecorators(object[] decorators) => _pendingDecorators = decorators;

    private object[]? TakeDecorators()
    {
        var decorators = _pendingDecorators;
        _pendingDecorators = null;
        return decorators;
    }

    /// <summary>An auto-accessor (<c>accessor x = 1</c>): a getter and a setter over a private storage field.</summary>
    public void DefineAutoAccessor(bool isStatic, object key, object initializer, bool namesAnonymousFunction)
    {
        var decorators = TakeDecorators();
        var realm = Operations.CurrentRealm!;
        var name = key is PrivateName ? key : Operations.ToPropertyKey(key);
        var description = name is PrivateName p ? p.Description : name is JsSymbol symbol ? $"[{symbol.Description as string}]" : (string)name;
        var storage = new PrivateName(description);
        JsFunction getter = new NativeFunction(realm, "get " + description, 0, (t, _) => ClassRuntime.PrivateGet(t, storage));
        JsFunction setter = new NativeFunction(realm, "set " + description, 1, (t, a) =>
        {
            ClassRuntime.PrivateSet(t, storage, a.Length > 0 ? a[0] : Undefined.Value);
            return Undefined.Value;
        });
        DefineField(isStatic, storage, initializer, namesAnonymousFunction);
        var field = isStatic ? (ClassField)_staticElements[^1] : Constructor.Fields![^1];
        DefineAccessorPair(isStatic, name, getter, setter);
        if (decorators is null)
        {
            return;
        }

        (isStatic ? _staticMethodDecorations : _instanceMethodDecorations).Add(() =>
        {
            var extra = isStatic ? _staticExtraInitializers : InstanceExtraInitializers();
            for (var i = decorators.Length - 1; i >= 0; i--)
            {
                var value = new JsObject(realm.ObjectPrototype);
                Runtime.DefineData(value, "get", getter);
                Runtime.DefineData(value, "set", setter);
                var result = CallDecorator(decorators[i], value, Context("accessor", name, isStatic, extra, getter: true, setter: true));
                if (result is Undefined)
                {
                    continue;
                }

                if (result is not JsObject replacement)
                {
                    throw Operations.TypeError("An accessor decorator must return an object or undefined");
                }

                getter = TakeFunction(replacement, "get") ?? getter;
                setter = TakeFunction(replacement, "set") ?? setter;
                if (TakeFunction(replacement, "init") is { } init)
                {
                    (field.Initializers ??= []).Add(init);
                }
            }

            DefineAccessorPair(isStatic, name, getter, setter);
        });
    }

    private void DefineAccessorPair(bool isStatic, object name, JsFunction getter, JsFunction setter)
    {
        if (name is PrivateName privateName)
        {
            var list = isStatic ? _staticPrivateMethods : Constructor.PrivateMethods ??= [];
            list.RemoveAll(e => e.Name == privateName);
            list.Add(new PrivateElement(privateName, PrivateElementKind.Accessor) { Getter = getter, Setter = setter });
            return;
        }

        var target = isStatic ? (JsObject)Constructor : Prototype;
        target.DefineOwnKey(name, new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = getter, Setter = setter });
    }

    /// <summary>The decorators of a method or accessor just defined (<paramref name="kind"/>: 0 method, 1 getter, 2 setter).</summary>
    private void DecorateMethod(object[] decorators, bool isStatic, object name, int kind)
    {
        (isStatic ? _staticMethodDecorations : _instanceMethodDecorations).Add(() =>
        {
            var extra = isStatic ? _staticExtraInitializers : InstanceExtraInitializers();
            var target = isStatic ? (JsObject)Constructor : Prototype;
            var privateList = isStatic ? _staticPrivateMethods : Constructor.PrivateMethods;
            var privateElement = name is PrivateName p ? privateList!.First(e => e.Name == p) : null;
            var slot = privateElement is null ? target.GetOwnKey(name)! : null;
            object value = kind switch
            {
                1 => privateElement?.Getter ?? slot!.Getter!,
                2 => privateElement?.Setter ?? slot!.Setter!,
                _ => privateElement?.Value ?? slot!.Value!,
            };
            var contextKind = kind switch { 1 => "getter", 2 => "setter", _ => "method" };
            for (var i = decorators.Length - 1; i >= 0; i--)
            {
                var result = CallDecorator(decorators[i], value, Context(contextKind, name, isStatic, extra, getter: kind != 2, setter: kind == 2));
                if (result is Undefined)
                {
                    continue;
                }

                value = result is JsFunction ? result : throw Operations.TypeError($"A {contextKind} decorator must return a function or undefined");
            }

            switch (kind)
            {
                case 1 when privateElement is not null:
                    privateElement.Getter = value;
                    break;
                case 2 when privateElement is not null:
                    privateElement.Setter = value;
                    break;
                case 0 when privateElement is not null:
                    privateElement.Value = value;
                    break;
                case 1:
                    slot!.Getter = (JsFunction)value;
                    break;
                case 2:
                    slot!.Setter = (JsFunction)value;
                    break;
                default:
                    slot!.Value = value;
                    break;
            }
        });
    }

    /// <summary>The decorators of a field just defined: what they return initializes its value, in turn.</summary>
    private void DecorateField(object[] decorators, bool isStatic, ClassField field)
    {
        (isStatic ? _staticFieldDecorations : _instanceFieldDecorations).Add(() =>
        {
            var extra = field.ExtraInitializers ??= [];
            for (var i = decorators.Length - 1; i >= 0; i--)
            {
                var result = CallDecorator(decorators[i], Undefined.Value, Context("field", field.Key, isStatic, extra, getter: true, setter: true));
                if (result is Undefined)
                {
                    continue;
                }

                (field.Initializers ??= []).Add(result as JsFunction ?? throw Operations.TypeError("A field decorator must return a function or undefined"));
            }
        });
    }

    private List<JsFunction> InstanceExtraInitializers() => Constructor.ExtraInitializers ??= [];

    /// <summary>
    /// Applies the element decorators, then the class decorators (<paramref name="classDecorators"/>, may be empty); the
    /// static elements and the class's extra initializers run in <see cref="Finish"/>.
    /// </summary>
    public void ApplyDecorators(object[] classDecorators, string name)
    {
        foreach (var decorations in new[] { _staticMethodDecorations, _instanceMethodDecorations, _staticFieldDecorations, _instanceFieldDecorations })
        {
            foreach (var decoration in decorations)
            {
                decoration();
            }
        }

        object result = Constructor;
        for (var i = classDecorators.Length - 1; i >= 0; i--)
        {
            var finished = false;
            var context = new JsObject(Operations.CurrentRealm!.ObjectPrototype);
            Runtime.DefineData(context, "kind", "class");
            Runtime.DefineData(context, "name", name.Length == 0 ? Undefined.Value : name);
            Runtime.DefineData(context, "addInitializer", AddInitializer(_classExtraInitializers, () => finished));
            var returned = Operations.Call(classDecorators[i], Undefined.Value, [result, context], "decorator");
            finished = true;
            if (returned is Undefined)
            {
                continue;
            }

            result = returned is JsFunction { IsConstructor: true } ? returned : throw Operations.TypeError("A class decorator must return a constructor or undefined");
        }

        _result = result;
    }

    private object CallDecorator(object decorator, object value, (JsObject Context, Action Finish) context)
    {
        var result = Operations.Call(decorator, Undefined.Value, [value, context.Context], "decorator");
        context.Finish();
        return result;
    }

    private (JsObject Context, Action Finish) Context(string kind, object name, bool isStatic, List<JsFunction> extraInitializers, bool getter, bool setter)
    {
        var realm = Operations.CurrentRealm!;
        var finished = false;
        var context = new JsObject(realm.ObjectPrototype);
        Runtime.DefineData(context, "kind", kind);
        Runtime.DefineData(context, "name", name is PrivateName p ? p.Description : name);
        Runtime.DefineData(context, "static", isStatic);
        Runtime.DefineData(context, "private", name is PrivateName);
        var access = new JsObject(realm.ObjectPrototype);
        if (getter)
        {
            Runtime.DefineData(access, "get", new NativeFunction(realm, "get", 1, (_, a) =>
            {
                var target = a.Length > 0 ? a[0] : Undefined.Value;
                return name is PrivateName privateName ? ClassRuntime.PrivateGet(target, privateName) : Operations.Get(target, name);
            }));
        }

        if (setter)
        {
            Runtime.DefineData(access, "set", new NativeFunction(realm, "set", 2, (_, a) =>
            {
                var target = a.Length > 0 ? a[0] : Undefined.Value;
                var value = a.Length > 1 ? a[1] : Undefined.Value;
                if (name is PrivateName privateName)
                {
                    ClassRuntime.PrivateSet(target, privateName, value);
                }
                else
                {
                    Operations.Set(target, name, value, true);
                }

                return Undefined.Value;
            }));
        }

        Runtime.DefineData(access, "has", new NativeFunction(realm, "has", 1, (_, a) =>
        {
            var target = a.Length > 0 ? a[0] : Undefined.Value;
            return name is PrivateName privateName ? ClassRuntime.PrivateIn(privateName, target)
                : target is JsObject o ? Operations.HasProperty(o, name) : throw Operations.TypeError("Cannot use 'in' operator on a non-object");
        }));
        Runtime.DefineData(context, "access", access);
        Runtime.DefineData(context, "addInitializer", AddInitializer(extraInitializers, () => finished));
        return (context, () => finished = true);
    }

    private static NativeFunction AddInitializer(List<JsFunction> list, Func<bool> finished) =>
        new(Operations.CurrentRealm!, "addInitializer", 1, (_, a) =>
        {
            if (finished())
            {
                throw Operations.TypeError("addInitializer can only be called while the decorator runs");
            }

            list.Add(a.Length > 0 && a[0] is JsFunction initializer ? initializer : throw Operations.TypeError("An initializer must be a function"));
            return Undefined.Value;
        });

    private static JsFunction? TakeFunction(JsObject source, string key) => Operations.Get(source, key) switch
    {
        Undefined => null,
        JsFunction function => function,
        _ => throw Operations.TypeError($"The {key} of an accessor decorator's result must be a function"),
    };
}
