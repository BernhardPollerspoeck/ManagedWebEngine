using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The state and the internal methods of a Proxy exotic object (ECMA-262 10.5): [[ProxyTarget]] and [[ProxyHandler]] (both null
/// once revoked), each internal method calls its trap and checks the invariants against the target. <see cref="JsProxy"/> and
/// <see cref="JsCallableProxy"/> (a callable target) both forward to it.
/// </summary>
internal sealed class ProxyCore(JsObject target, JsObject handler)
{
    public JsObject? Target = target;
    public JsObject? Handler = handler;

    public void Revoke()
    {
        Target = null;
        Handler = null;
    }

    private (JsObject Target, JsObject Handler, JsFunction? Trap) Trap(string name)
    {
        if (Handler is not { } handler || Target is not { } target)
        {
            throw TypeError($"Cannot perform '{name}' on a proxy that has been revoked");
        }

        return (target, handler, GetMethod(handler, name));
    }

    private static JsThrow Invariant(string trap, string message) => TypeError($"'{trap}' on proxy: {message}");

    public JsObject? GetPrototypeOf()
    {
        var (target, handler, trap) = Trap("getPrototypeOf");
        if (trap is null)
        {
            return target.GetPrototypeOf();
        }

        var result = trap.Call(handler, [target]);
        if (result is not (JsObject or null))
        {
            throw Invariant("getPrototypeOf", "trap returned neither object nor null");
        }

        if (!target.IsExtensible() && !ReferenceEquals(result, target.GetPrototypeOf()))
        {
            throw Invariant("getPrototypeOf", "proxy target is non-extensible but the trap did not return its actual prototype");
        }

        return (JsObject?)result;
    }

    public bool SetPrototypeOf(JsObject? prototype)
    {
        var (target, handler, trap) = Trap("setPrototypeOf");
        if (trap is null)
        {
            return target.SetPrototypeOf(prototype);
        }

        if (!ToBoolean(trap.Call(handler, [target, prototype!])))
        {
            return false;
        }

        if (!target.IsExtensible() && !ReferenceEquals(prototype, target.GetPrototypeOf()))
        {
            throw Invariant("setPrototypeOf", "trap returned truish for setting a new prototype on the non-extensible proxy target");
        }

        return true;
    }

    public bool IsExtensible()
    {
        var (target, handler, trap) = Trap("isExtensible");
        if (trap is null)
        {
            return target.IsExtensible();
        }

        var result = ToBoolean(trap.Call(handler, [target]));
        return result == target.IsExtensible() ? result : throw Invariant("isExtensible", $"trap result does not reflect extensibility of proxy target (which is '{(result ? "false" : "true")}')");
    }

    public bool PreventExtensions()
    {
        var (target, handler, trap) = Trap("preventExtensions");
        if (trap is null)
        {
            return target.PreventExtensions();
        }

        var result = ToBoolean(trap.Call(handler, [target]));
        return result && target.IsExtensible() ? throw Invariant("preventExtensions", "trap returned truish but the proxy target is extensible") : result;
    }

    public PropertySlot? GetOwnProperty(object key)
    {
        var (target, handler, trap) = Trap("getOwnPropertyDescriptor");
        if (trap is null)
        {
            return target.GetOwnProperty(key);
        }

        var result = trap.Call(handler, [target, key]);
        if (result is not (JsObject or Undefined))
        {
            throw Invariant("getOwnPropertyDescriptor", $"trap returned neither object nor undefined for property '{ToDisplay(key)}'");
        }

        var targetSlot = target.GetOwnProperty(key);
        if (result is Undefined)
        {
            if (targetSlot is null)
            {
                return null;
            }

            if ((targetSlot.Flags & PropertyFlags.Configurable) == 0)
            {
                throw Invariant("getOwnPropertyDescriptor", $"trap returned undefined for property '{ToDisplay(key)}' which is non-configurable in the proxy target");
            }

            return target.IsExtensible() ? null : throw Invariant("getOwnPropertyDescriptor", $"trap returned undefined for property '{ToDisplay(key)}' which exists in the non-extensible proxy target");
        }

        var extensible = target.IsExtensible();
        var descriptor = ToPropertyDescriptor(result);
        var slot = descriptor.ToSlot();
        var complete = PropertyDescriptor.FromSlot(slot);
        if (!PropertyDescriptor.ValidateAndApply(null, key, extensible, complete, targetSlot))
        {
            throw Invariant("getOwnPropertyDescriptor", $"trap returned descriptor for property '{ToDisplay(key)}' that is incompatible with the existing property in the proxy target");
        }

        if (complete.Configurable == false)
        {
            if (targetSlot is null || (targetSlot.Flags & PropertyFlags.Configurable) != 0)
            {
                throw Invariant("getOwnPropertyDescriptor", $"trap reported non-configurability for property '{ToDisplay(key)}' which is either non-existent or configurable in the proxy target");
            }

            if (descriptor.Writable == false && (targetSlot.Flags & PropertyFlags.Writable) != 0)
            {
                throw Invariant("getOwnPropertyDescriptor", $"trap reported non-configurable and writable for property '{ToDisplay(key)}' which is non-configurable, non-writable in the proxy target");
            }
        }

        return slot;
    }

    public bool DefineOwnProperty(object key, PropertyDescriptor descriptor)
    {
        var (target, handler, trap) = Trap("defineProperty");
        if (trap is null)
        {
            return target.DefineOwnProperty(key, descriptor);
        }

        if (!ToBoolean(trap.Call(handler, [target, key, FromPropertyDescriptor(descriptor)])))
        {
            return false;
        }

        var targetSlot = target.GetOwnProperty(key);
        var extensible = target.IsExtensible();
        var settingConfigFalse = descriptor.Configurable == false;
        if (targetSlot is null)
        {
            if (!extensible)
            {
                throw Invariant("defineProperty", $"trap returned truish for adding property '{ToDisplay(key)}' to the non-extensible proxy target");
            }

            if (settingConfigFalse)
            {
                throw Invariant("defineProperty", $"trap returned truish for defining non-configurable property '{ToDisplay(key)}' which is either non-existent or configurable in the proxy target");
            }

            return true;
        }

        if (!PropertyDescriptor.ValidateAndApply(null, key, extensible, descriptor, targetSlot))
        {
            throw Invariant("defineProperty", $"trap returned truish for adding property '{ToDisplay(key)}' that is incompatible with the existing property in the proxy target");
        }

        var targetConfigurable = (targetSlot.Flags & PropertyFlags.Configurable) != 0;
        if (settingConfigFalse && targetConfigurable)
        {
            throw Invariant("defineProperty", $"trap returned truish for defining non-configurable property '{ToDisplay(key)}' which is either non-existent or configurable in the proxy target");
        }

        if (!targetSlot.IsAccessor && !targetConfigurable && (targetSlot.Flags & PropertyFlags.Writable) != 0 && descriptor.Writable == false)
        {
            throw Invariant("defineProperty", $"trap returned truish for defining non-configurable property '{ToDisplay(key)}' which cannot be non-writable, unless there exists a corresponding non-configurable, non-writable own property of the target object.");
        }

        return true;
    }

    public bool HasProperty(object key)
    {
        var (target, handler, trap) = Trap("has");
        if (trap is null)
        {
            return target.HasProperty(key);
        }

        var result = ToBoolean(trap.Call(handler, [target, key]));
        if (!result && target.GetOwnProperty(key) is { } targetSlot)
        {
            if ((targetSlot.Flags & PropertyFlags.Configurable) == 0)
            {
                throw Invariant("has", $"trap returned falsish for property '{ToDisplay(key)}' which exists in the proxy target as non-configurable");
            }

            if (!target.IsExtensible())
            {
                throw Invariant("has", $"trap returned falsish for property '{ToDisplay(key)}' but the proxy target is not extensible");
            }
        }

        return result;
    }

    public object Get(object key, object receiver)
    {
        var (target, handler, trap) = Trap("get");
        if (trap is null)
        {
            return target.Get(key, receiver);
        }

        var result = trap.Call(handler, [target, key, receiver]);
        if (target.GetOwnProperty(key) is { } targetSlot && (targetSlot.Flags & PropertyFlags.Configurable) == 0)
        {
            if (!targetSlot.IsAccessor && (targetSlot.Flags & PropertyFlags.Writable) == 0 && !SameValue(result, targetSlot.Value))
            {
                throw Invariant("get", $"property '{ToDisplay(key)}' is a read-only and non-configurable data property on the proxy target but the proxy did not return its actual value");
            }

            if (targetSlot.IsAccessor && targetSlot.Getter is Undefined && result is not Undefined)
            {
                throw Invariant("get", $"property '{ToDisplay(key)}' is a non-configurable accessor property on the proxy target and does not have a getter function, but the trap did not return 'undefined'");
            }
        }

        return result;
    }

    public bool Set(object key, object value, object receiver)
    {
        var (target, handler, trap) = Trap("set");
        if (trap is null)
        {
            return target.Set(key, value, receiver);
        }

        if (!ToBoolean(trap.Call(handler, [target, key, value, receiver])))
        {
            return false;
        }

        if (target.GetOwnProperty(key) is { } targetSlot && (targetSlot.Flags & PropertyFlags.Configurable) == 0)
        {
            if (!targetSlot.IsAccessor && (targetSlot.Flags & PropertyFlags.Writable) == 0 && !SameValue(value, targetSlot.Value))
            {
                throw Invariant("set", $"trap returned truish for property '{ToDisplay(key)}' which exists in the proxy target as a non-configurable and non-writable data property with a different value");
            }

            if (targetSlot.IsAccessor && targetSlot.Setter is Undefined)
            {
                throw Invariant("set", $"trap returned truish for property '{ToDisplay(key)}' which exists in the proxy target as a non-configurable and non-writable accessor property without a setter");
            }
        }

        return true;
    }

    public bool Delete(object key)
    {
        var (target, handler, trap) = Trap("deleteProperty");
        if (trap is null)
        {
            return target.Delete(key);
        }

        if (!ToBoolean(trap.Call(handler, [target, key])))
        {
            return false;
        }

        if (target.GetOwnProperty(key) is not { } targetSlot)
        {
            return true;
        }

        if ((targetSlot.Flags & PropertyFlags.Configurable) == 0)
        {
            throw Invariant("deleteProperty", $"trap returned truish for property '{ToDisplay(key)}' which is non-configurable in the proxy target");
        }

        return target.IsExtensible() ? true : throw Invariant("deleteProperty", $"trap returned truish for property '{ToDisplay(key)}' but the proxy target is non-extensible");
    }

    public List<object> OwnPropertyKeys()
    {
        var (target, handler, trap) = Trap("ownKeys");
        if (trap is null)
        {
            return target.OwnPropertyKeys();
        }

        var trapResult = ListFromArrayLike(trap.Call(handler, [target]), keysOnly: true).ToList();
        var uncheckedKeys = new List<object>(trapResult.Count);
        foreach (var key in trapResult)
        {
            if (uncheckedKeys.Contains(key))
            {
                throw Invariant("ownKeys", $"trap returned duplicate entries");
            }

            uncheckedKeys.Add(key);
        }

        var extensible = target.IsExtensible();
        var configurableKeys = new List<object>();
        var nonconfigurableKeys = new List<object>();
        foreach (var key in target.OwnPropertyKeys())
        {
            if (target.GetOwnProperty(key) is { } slot && (slot.Flags & PropertyFlags.Configurable) == 0)
            {
                nonconfigurableKeys.Add(key);
            }
            else
            {
                configurableKeys.Add(key);
            }
        }

        if (extensible && nonconfigurableKeys.Count == 0)
        {
            return trapResult;
        }

        foreach (var key in nonconfigurableKeys)
        {
            if (!uncheckedKeys.Remove(key))
            {
                throw Invariant("ownKeys", $"trap result did not include '{ToDisplay(key)}'");
            }
        }

        if (extensible)
        {
            return trapResult;
        }

        foreach (var key in configurableKeys)
        {
            if (!uncheckedKeys.Remove(key))
            {
                throw Invariant("ownKeys", $"trap result did not include '{ToDisplay(key)}'");
            }
        }

        return uncheckedKeys.Count == 0 ? trapResult : throw Invariant("ownKeys", "trap returned extra keys but proxy target is non-extensible");
    }

    public object Call(object thisValue, object[] arguments)
    {
        var (target, handler, trap) = Trap("apply");
        if (trap is null)
        {
            return ((JsFunction)target).Call(thisValue, arguments);
        }

        return trap.Call(handler, [target, thisValue, CurrentRealm!.MakeArray(arguments)]);
    }

    public object Construct(object[] arguments, JsFunction newTarget)
    {
        var (target, handler, trap) = Trap("construct");
        if (trap is null)
        {
            return ((JsFunction)target).Construct(arguments, newTarget);
        }

        var result = trap.Call(handler, [target, CurrentRealm!.MakeArray(arguments), newTarget]);
        return result is JsObject ? result : throw Invariant("construct", "trap returned non-object ('" + ToDisplay(result) + "')");
    }
}

/// <summary>A proxy whose target is not callable.</summary>
internal sealed class JsProxy : JsObject
{
    protected override bool IsExoticStorage => true;

    public JsProxy(ProxyCore core) : base(null)
    {
        Core = core;
        IsProxy = true;
    }

    public ProxyCore Core { get; }

    public override PropertySlot? GetOwn(string key) => Core.GetOwnProperty(key);

    public override PropertySlot? GetOwnKey(object key) => Core.GetOwnProperty(key);

    public override IEnumerable<string> OwnKeys() => Core.OwnPropertyKeys().OfType<string>();

    public override List<object> OwnPropertyKeys() => Core.OwnPropertyKeys();

    public override void DefineOwn(string key, PropertySlot slot) => Core.DefineOwnProperty(key, PropertyDescriptor.FromSlot(slot));

    public override void DefineOwnKey(object key, PropertySlot slot) => Core.DefineOwnProperty(key, PropertyDescriptor.FromSlot(slot));

    public override bool DeleteOwn(string key) => Core.Delete(key);

    public override bool DeleteOwnKey(object key) => Core.Delete(key);

    public override JsObject? GetPrototypeOf() => Core.GetPrototypeOf();

    public override bool SetPrototypeOf(JsObject? prototype) => Core.SetPrototypeOf(prototype);

    public override bool IsExtensible() => Core.IsExtensible();

    public override bool PreventExtensions() => Core.PreventExtensions();

    public override bool DefineOwnProperty(object key, PropertyDescriptor descriptor) => Core.DefineOwnProperty(key, descriptor);

    public override bool HasProperty(object key) => Core.HasProperty(key);

    public override object Get(object key, object receiver) => Core.Get(key, receiver);

    public override bool Set(object key, object value, object receiver) => Core.Set(key, value, receiver);

    public override bool Delete(object key) => Core.Delete(key);
}

/// <summary>A proxy whose target is callable: it has [[Call]], and [[Construct]] when the target has it.</summary>
internal sealed class JsCallableProxy : JsFunction
{
    protected override bool IsExoticStorage => true;

    private readonly bool _isConstructor;

    public JsCallableProxy(ProxyCore core, JsFunction target) : base(null)
    {
        Core = core;
        IsProxy = true;
        _isConstructor = target.IsConstructor;
    }

    public ProxyCore Core { get; }

    public override bool IsConstructor => _isConstructor;

    public override object Call(object thisValue, object[] arguments) => Core.Call(thisValue, arguments);

    public override object Construct(object[] arguments, JsFunction newTarget) =>
        _isConstructor ? Core.Construct(arguments, newTarget) : throw TypeError("not a constructor");

    public override PropertySlot? GetOwn(string key) => Core.GetOwnProperty(key);

    public override PropertySlot? GetOwnKey(object key) => Core.GetOwnProperty(key);

    public override IEnumerable<string> OwnKeys() => Core.OwnPropertyKeys().OfType<string>();

    public override List<object> OwnPropertyKeys() => Core.OwnPropertyKeys();

    public override void DefineOwn(string key, PropertySlot slot) => Core.DefineOwnProperty(key, PropertyDescriptor.FromSlot(slot));

    public override void DefineOwnKey(object key, PropertySlot slot) => Core.DefineOwnProperty(key, PropertyDescriptor.FromSlot(slot));

    public override bool DeleteOwn(string key) => Core.Delete(key);

    public override bool DeleteOwnKey(object key) => Core.Delete(key);

    public override JsObject? GetPrototypeOf() => Core.GetPrototypeOf();

    public override bool SetPrototypeOf(JsObject? prototype) => Core.SetPrototypeOf(prototype);

    public override bool IsExtensible() => Core.IsExtensible();

    public override bool PreventExtensions() => Core.PreventExtensions();

    public override bool DefineOwnProperty(object key, PropertyDescriptor descriptor) => Core.DefineOwnProperty(key, descriptor);

    public override bool HasProperty(object key) => Core.HasProperty(key);

    public override object Get(object key, object receiver) => Core.Get(key, receiver);

    public override bool Set(object key, object value, object receiver) => Core.Set(key, value, receiver);

    public override bool Delete(object key) => Core.Delete(key);
}
