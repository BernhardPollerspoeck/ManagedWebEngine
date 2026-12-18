using System.Globalization;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Object and Object.prototype (ECMAScript 2025, 20.1), without the symbol and iterator-based members.</summary>
internal sealed partial class Realm
{
    private void SetUpObject()
    {
        var o = ObjectPrototype;
        var ctor = Constructor("Object", 1, o,
            (_, a) => A(a, 0) is null or Undefined ? new JsObject(ObjectPrototype) : ToObject(A(a, 0)),
            (a, nt) => A(a, 0) is null or Undefined ? new JsObject(PrototypeFrom(nt, ObjectPrototype)) : ToObject(A(a, 0)));
        Method(o, "hasOwnProperty", 1, (t, a) =>
        {
            var key = ToPropertyKey(A(a, 0));
            return ToObject(t).GetOwnKey(key) is not null;
        });
        Method(o, "propertyIsEnumerable", 1, (t, a) =>
        {
            var key = ToPropertyKey(A(a, 0));
            return ToObject(t).GetOwnKey(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0;
        });
        Method(o, "isPrototypeOf", 1, (t, a) =>
        {
            if (A(a, 0) is not JsObject v)
            {
                return false;
            }

            var self = ToObject(t);
            for (var p = v.GetPrototypeOf(); p is not null; p = p.GetPrototypeOf())
            {
                if (ReferenceEquals(p, self))
                {
                    return true;
                }
            }

            return false;
        });
        Method(o, "toString", 0, (t, _) => ObjectToString(t));
        Method(o, "toLocaleString", 0, (t, _) => CallMember(t, "toString", [], "toString"));
        Method(o, "valueOf", 0, (t, _) => ToObject(t));
        Method(ctor, "getPrototypeOf", 1, (_, a) => (object?)ToObject(A(a, 0)).GetPrototypeOf()!);
        Method(ctor, "setPrototypeOf", 2, (_, a) =>
        {
            var target = RequireObjectCoercible(A(a, 0));
            if (A(a, 1) is not (JsObject or null))
            {
                throw TypeError("Object prototype may only be an Object or null: " + ToDisplay(A(a, 1)));
            }

            if (target is JsObject o)
            {
                SetPrototype(o, A(a, 1) as JsObject);
            }

            return target;
        });
        Method(ctor, "create", 2, (_, a) =>
        {
            if (A(a, 0) is not (JsObject or null))
            {
                throw TypeError("Object prototype may only be an Object or null: " + Operations.ToString(A(a, 0)));
            }

            var created = new JsObject(A(a, 0) as JsObject);
            if (A(a, 1) is not Undefined)
            {
                DefineProperties(created, A(a, 1));
            }

            return created;
        });
        Method(ctor, "defineProperty", 3, (_, a) =>
        {
            if (A(a, 0) is not JsObject target)
            {
                throw TypeError("Object.defineProperty called on non-object");
            }

            DefineProperty(target, ToPropertyKey(A(a, 1)), A(a, 2), throwOnFailure: true);
            return target;
        });
        Method(ctor, "defineProperties", 2, (_, a) =>
        {
            if (A(a, 0) is not JsObject target)
            {
                throw TypeError("Object.defineProperties called on non-object");
            }

            DefineProperties(target, A(a, 1));
            return target;
        });
        Method(ctor, "getOwnPropertyDescriptor", 2, (_, a) =>
        {
            var target = ToObject(A(a, 0));
            return target.GetOwnProperty(ToPropertyKey(A(a, 1))) is { } slot ? FromSlot(slot) : Undefined.Value;
        });
        Method(ctor, "getOwnPropertyNames", 1, (_, a) => MakeArray(ToObject(A(a, 0)).OwnKeys().Cast<object>()));
        Method(ctor, "keys", 1, (_, a) =>
        {
            var target = ToObject(A(a, 0));
            return MakeArray(target.OwnKeys().Where(k => target.GetOwn(k) is { } s && (s.Flags & PropertyFlags.Enumerable) != 0).Cast<object>());
        });
        Method(ctor, "preventExtensions", 1, (_, a) =>
        {
            if (A(a, 0) is JsObject target && !target.PreventExtensions())
            {
                throw TypeError("Cannot prevent extensions");
            }

            return A(a, 0);
        });
        Method(ctor, "isExtensible", 1, (_, a) => A(a, 0) is JsObject target && target.IsExtensible());
        Method(ctor, "freeze", 1, (_, a) =>
        {
            if (A(a, 0) is JsObject target)
            {
                SetIntegrity(target, frozen: true);
            }

            return A(a, 0);
        });
        Method(ctor, "is", 2, (_, a) => SameValue(A(a, 0), A(a, 1)));
        Method(ctor, "assign", 2, (_, a) =>
        {
            var target = ToObject(A(a, 0));
            foreach (var source in a.Skip(1))
            {
                if (source is null or Undefined)
                {
                    continue;
                }

                var from = ToObject(source);
                foreach (var key in from.OwnPropertyKeys().ToList())
                {
                    if (from.GetOwnKey(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0)
                    {
                        Set(target, key, Get(from, key), true);
                    }
                }
            }

            return target;
        });
        Method(ctor, "entries", 1, (_, a) => EnumerableOwn(ToObject(A(a, 0)), (k, v) => MakeArray([k, v])));
        Method(ctor, "values", 1, (_, a) => EnumerableOwn(ToObject(A(a, 0)), (_, v) => v));
        Method(ctor, "hasOwn", 2, (_, a) =>
        {
            var target = ToObject(A(a, 0));
            return target.GetOwnKey(ToPropertyKey(A(a, 1))) is not null;
        });
        Method(ctor, "getOwnPropertyDescriptors", 1, (_, a) =>
        {
            var target = ToObject(A(a, 0));
            var result = new JsObject(ObjectPrototype);
            foreach (var key in target.OwnPropertyKeys().ToList())
            {
                if (target.GetOwnKey(key) is { } slot)
                {
                    result.DefineOwnKey(key, new PropertySlot(FromSlot(slot), PropertyFlags.All));
                }
            }

            return result;
        });
        Method(ctor, "seal", 1, (_, a) =>
        {
            if (A(a, 0) is JsObject target)
            {
                SetIntegrity(target, frozen: false);
            }

            return A(a, 0);
        });
        Method(ctor, "isSealed", 1, (_, a) => A(a, 0) is not JsObject target || TestIntegrity(target, frozen: false));
        Method(ctor, "isFrozen", 1, (_, a) => A(a, 0) is not JsObject target || TestIntegrity(target, frozen: true));

        // Annex B: __proto__ and the legacy accessor methods.
        var protoGetter = new NativeFunction(this, "get __proto__", 0, (t, _) => (object?)ToObject(t).GetPrototypeOf()!);
        var protoSetter = new NativeFunction(this, "set __proto__", 1, (t, a) =>
        {
            if (t is null or Undefined)
            {
                throw TypeError("Object.prototype.__proto__ called on null or undefined");
            }

            if (t is JsObject target && A(a, 0) is JsObject or null)
            {
                SetPrototype(target, A(a, 0) as JsObject);
            }

            return Undefined.Value;
        });
        o.DefineOwn("__proto__", new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = protoGetter, Setter = protoSetter });
        Method(o, "__defineGetter__", 2, (t, a) => DefineLegacyAccessor(t, a, "get"));
        Method(o, "__defineSetter__", 2, (t, a) => DefineLegacyAccessor(t, a, "set"));
        Method(o, "__lookupGetter__", 1, (t, a) => LookupLegacyAccessor(t, a, getter: true));
        Method(o, "__lookupSetter__", 1, (t, a) => LookupLegacyAccessor(t, a, getter: false));
    }

    private object DefineLegacyAccessor(object thisValue, object[] args, string kind)
    {
        var target = ToObject(thisValue);
        var function = A(args, 1) as JsFunction ?? throw TypeError($"Object.prototype.__define{(kind == "get" ? "Getter" : "Setter")}__: Expecting function");
        var descriptor = new JsObject(ObjectPrototype);
        Runtime.DefineData(descriptor, kind, function);
        Runtime.DefineData(descriptor, "enumerable", true);
        Runtime.DefineData(descriptor, "configurable", true);
        DefineProperty(target, ToPropertyKey(A(args, 0)), descriptor, throwOnFailure: true);
        return Undefined.Value;
    }

    private object LookupLegacyAccessor(object thisValue, object[] args, bool getter)
    {
        var key = ToPropertyKey(A(args, 0));
        for (var o = ToObject(thisValue); o is not null; o = o.GetPrototypeOf())
        {
            if (o.GetOwnProperty(key) is { } slot)
            {
                return slot.IsAccessor ? getter ? slot.Getter : slot.Setter : Undefined.Value;
            }
        }

        return Undefined.Value;
    }

    private static void SetPrototype(JsObject target, JsObject? prototype)
    {
        if (!target.SetPrototypeOf(prototype))
        {
            throw TypeError(target.IsProxy ? "'setPrototypeOf' on proxy: trap returned falsish" : target.ImmutablePrototype || target.IsExtensible() ? "Cyclic __proto__ value" : "#<Object> is not extensible");
        }
    }

    private JsArray EnumerableOwn(JsObject target, Func<string, object, object> select)
    {
        var result = new List<object>();
        foreach (var key in target.OwnKeys().ToList())
        {
            if (target.GetOwn(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0)
            {
                result.Add(select(key, Get(target, key)));
            }
        }

        return MakeArray(result);
    }

    /// <summary>SetIntegrityLevel (7.3.15) through the internal methods.</summary>
    private static void SetIntegrity(JsObject target, bool frozen)
    {
        if (!target.PreventExtensions())
        {
            throw TypeError("Cannot prevent extensions");
        }

        foreach (var key in target.OwnPropertyKeys())
        {
            PropertyDescriptor descriptor;
            if (frozen)
            {
                if (target.GetOwnProperty(key) is not { } slot)
                {
                    continue;
                }

                descriptor = slot.IsAccessor ? new() { Configurable = false } : new() { Configurable = false, Writable = false };
            }
            else
            {
                descriptor = new() { Configurable = false };
            }

            if (!target.DefineOwnProperty(key, descriptor))
            {
                throw TypeError($"Cannot redefine property: {ToDisplay(key)}");
            }
        }
    }

    /// <summary>TestIntegrityLevel (7.3.16) through the internal methods.</summary>
    private static bool TestIntegrity(JsObject target, bool frozen)
    {
        if (target.IsExtensible())
        {
            return false;
        }

        foreach (var key in target.OwnPropertyKeys())
        {
            if (target.GetOwnProperty(key) is { } slot
                && ((slot.Flags & PropertyFlags.Configurable) != 0 || (frozen && !slot.IsAccessor && (slot.Flags & PropertyFlags.Writable) != 0)))
            {
                return false;
            }
        }

        return true;
    }

    private string ObjectToString(object t) => t switch
    {
        Undefined => "[object Undefined]",
        null => "[object Null]",
        _ => ObjectToString(ToObject(t)),
    };

    /// <summary>Object.prototype.toString of an object: its Symbol.toStringTag when that is a string, else the built-in tag.</summary>
    private string ObjectToString(JsObject target)
    {
        var builtinTag = target switch
        {
            _ when IsArray(target) => "Array",
            JsFunction => "Function",
            JsStringObject => "String",
            JsDate => "Date",
            { Internal: "Error" } => "Error",
            { Internal: "Arguments" } => "Arguments",
            { Internal: "Date" } => "Date",
            { Internal: "RegExp" } => "RegExp",
            { Internal: double } => "Number",
            { Internal: bool } => "Boolean",
            _ => "Object",
        };
        return "[object " + (Get(target, JsSymbol.ToStringTag) is string tag ? tag : builtinTag) + "]";
    }

    private static bool SameValueZero(object a, object b) =>
        a is double x && b is double y ? x == y || (double.IsNaN(x) && double.IsNaN(y)) : SameValue(a, b);

    public JsArray MakeArray(IEnumerable<object> items)
    {
        var array = new JsArray(ArrayPrototype);
        array.Items.AddRange(items);
        return array;
    }

    private static JsObject FromSlot(PropertySlot slot) => FromPropertyDescriptor(PropertyDescriptor.FromSlot(slot));

    private void DefineProperties(JsObject target, object properties)
    {
        var source = ToObject(properties);
        var descriptors = new List<(object Key, PropertyDescriptor Descriptor)>();
        foreach (var key in source.OwnPropertyKeys())
        {
            if (source.GetOwnProperty(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0)
            {
                descriptors.Add((key, ToPropertyDescriptor(Get(source, key))));
            }
        }

        foreach (var (key, descriptor) in descriptors)
        {
            DefinePropertyOrThrow(target, key, descriptor);
        }
    }

    /// <summary>DefinePropertyOrThrow with a descriptor object (Object.defineProperty).</summary>
    public static bool DefineProperty(JsObject target, object key, object descriptorValue, bool throwOnFailure)
    {
        var descriptor = ToPropertyDescriptor(descriptorValue);
        return throwOnFailure ? DefinePropertyOrThrow(target, key, descriptor) : target.DefineOwnProperty(key, descriptor);
    }

    private static bool DefinePropertyOrThrow(JsObject target, object key, PropertyDescriptor descriptor)
    {
        if (target.DefineOwnProperty(key, descriptor))
        {
            return true;
        }

        if (target.IsProxy)
        {
            throw TypeError($"'defineProperty' on proxy: trap returned falsish for property '{ToDisplay(key)}'");
        }

        throw target.GetOwnProperty(key) is null
            ? TypeError($"Cannot define property {ToDisplay(key)}, object is not extensible")
            : TypeError($"Cannot redefine property: {ToDisplay(key)}");
    }
}
