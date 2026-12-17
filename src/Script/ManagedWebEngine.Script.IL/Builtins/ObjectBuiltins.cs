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
            for (var p = v.Prototype; p is not null; p = p.Prototype)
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
        Method(ctor, "getPrototypeOf", 1, (_, a) => (object?)ToObject(A(a, 0)).Prototype!);
        Method(ctor, "setPrototypeOf", 2, (_, a) =>
        {
            if (A(a, 0) is JsObject target && A(a, 1) is JsObject or null)
            {
                var prototype = A(a, 1) as JsObject;
                if (ReferenceEquals(prototype, target.Prototype))
                {
                    return target;
                }

                // A prototype chain never has a cycle (OrdinarySetPrototypeOf): every lookup walks the chain.
                for (var p = prototype; p is not null; p = p.Prototype)
                {
                    if (ReferenceEquals(p, target))
                    {
                        throw TypeError("Cyclic __proto__ value");
                    }
                }

                if (!target.Extensible)
                {
                    throw TypeError("#<Object> is not extensible");
                }

                target.Prototype = prototype;
            }
            else if (A(a, 1) is not (JsObject or null))
            {
                throw TypeError("Object prototype may only be an Object or null");
            }

            return A(a, 0);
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
            return target.GetOwnKey(ToPropertyKey(A(a, 1))) is { } slot ? FromSlot(slot) : Undefined.Value;
        });
        Method(ctor, "getOwnPropertyNames", 1, (_, a) => MakeArray(ToObject(A(a, 0)).OwnKeys().Cast<object>()));
        Method(ctor, "keys", 1, (_, a) =>
        {
            var target = ToObject(A(a, 0));
            return MakeArray(target.OwnKeys().Where(k => target.GetOwn(k) is { } s && (s.Flags & PropertyFlags.Enumerable) != 0).Cast<object>());
        });
        Method(ctor, "preventExtensions", 1, (_, a) =>
        {
            if (A(a, 0) is JsObject target)
            {
                target.Extensible = false;
            }

            return A(a, 0);
        });
        Method(ctor, "isExtensible", 1, (_, a) => A(a, 0) is JsObject { Extensible: true });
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
        var protoGetter = new NativeFunction(this, "get __proto__", 0, (t, _) => (object?)ToObject(t).Prototype!);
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
        for (var o = ToObject(thisValue); o is not null; o = o.Prototype)
        {
            if (o.GetOwnKey(key) is { } slot)
            {
                return slot.IsAccessor ? getter ? slot.Getter : slot.Setter : Undefined.Value;
            }
        }

        return Undefined.Value;
    }

    private void SetPrototype(JsObject target, JsObject? prototype)
    {
        if (ReferenceEquals(prototype, target.Prototype))
        {
            return;
        }

        // A prototype chain never has a cycle (OrdinarySetPrototypeOf): every lookup walks the chain.
        for (var p = prototype; p is not null; p = p.Prototype)
        {
            if (ReferenceEquals(p, target))
            {
                throw TypeError("Cyclic __proto__ value");
            }
        }

        if (!target.Extensible || ReferenceEquals(target, ObjectPrototype))
        {
            throw TypeError("#<Object> is not extensible");
        }

        target.Prototype = prototype;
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

    private static void SetIntegrity(JsObject target, bool frozen)
    {
        target.Extensible = false;
        foreach (var key in target.OwnPropertyKeys().ToList())
        {
            var slot = target.GetOwnKey(key)!;
            var flags = slot.Flags & ~PropertyFlags.Configurable;
            if (frozen && !slot.IsAccessor)
            {
                flags &= ~PropertyFlags.Writable;
            }

            target.DefineOwnKey(key, new PropertySlot(slot.Value, flags) { Getter = slot.Getter, Setter = slot.Setter });
        }
    }

    private static bool TestIntegrity(JsObject target, bool frozen) =>
        !target.Extensible && target.OwnPropertyKeys().All(key => target.GetOwnKey(key) is not { } slot
            || ((slot.Flags & PropertyFlags.Configurable) == 0 && !(frozen && !slot.IsAccessor && (slot.Flags & PropertyFlags.Writable) != 0)));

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
            JsArray => "Array",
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

    private JsObject FromSlot(PropertySlot slot)
    {
        var descriptor = new JsObject(ObjectPrototype);
        if (slot.IsAccessor)
        {
            Runtime.DefineData(descriptor, "get", slot.Getter);
            Runtime.DefineData(descriptor, "set", slot.Setter);
        }
        else
        {
            Runtime.DefineData(descriptor, "value", slot.Value);
            Runtime.DefineData(descriptor, "writable", (slot.Flags & PropertyFlags.Writable) != 0);
        }

        Runtime.DefineData(descriptor, "enumerable", (slot.Flags & PropertyFlags.Enumerable) != 0);
        Runtime.DefineData(descriptor, "configurable", (slot.Flags & PropertyFlags.Configurable) != 0);
        return descriptor;
    }

    private void DefineProperties(JsObject target, object properties)
    {
        var source = ToObject(properties);
        var descriptors = source.OwnPropertyKeys().Where(k => source.GetOwnKey(k) is { } s && (s.Flags & PropertyFlags.Enumerable) != 0)
            .Select(k => (k, Get(source, k))).ToList();
        foreach (var (key, descriptor) in descriptors)
        {
            DefineProperty(target, key, descriptor, throwOnFailure: true);
        }
    }

    /// <summary>ValidateAndApplyPropertyDescriptor for an ordinary object (and an array's length and indices).</summary>
    public bool DefineProperty(JsObject target, object key, object descriptorValue, bool throwOnFailure)
    {
        if (descriptorValue is not JsObject d)
        {
            throw TypeError("Property description must be an object: " + Operations.ToString(descriptorValue));
        }

        bool Has(string name) => HasProperty(d, name);
        bool? Flag(string name) => Has(name) ? ToBoolean(Get(d, name)) : null;
        var enumerable = Flag("enumerable");
        var configurable = Flag("configurable");
        var hasValue = Has("value");
        var value = hasValue ? Get(d, "value") : Undefined.Value;
        var writable = Flag("writable");
        var hasGet = Has("get");
        var getter = hasGet ? Get(d, "get") : Undefined.Value;
        var hasSet = Has("set");
        var setter = hasSet ? Get(d, "set") : Undefined.Value;
        if (hasGet && getter is not (JsFunction or Undefined))
        {
            throw TypeError("Getter must be a function: " + Operations.ToString(getter));
        }

        if (hasSet && setter is not (JsFunction or Undefined))
        {
            throw TypeError("Setter must be a function: " + Operations.ToString(setter));
        }

        var accessor = hasGet || hasSet;
        if (accessor && (hasValue || writable is not null))
        {
            throw TypeError("Invalid property descriptor. Cannot both specify accessors and a value or writable attribute");
        }

        var current = target.GetOwnKey(key);
        bool Fail() => throwOnFailure ? throw TypeError($"Cannot redefine property: {ToDisplay(key)}") : false;
        if (current is null)
        {
            if (!target.Extensible)
            {
                return throwOnFailure ? throw TypeError($"Cannot define property {ToDisplay(key)}, object is not extensible") : false;
            }

            var flags = (enumerable == true ? PropertyFlags.Enumerable : 0) | (configurable == true ? PropertyFlags.Configurable : 0);
            target.DefineOwnKey(key, accessor
                ? new PropertySlot(Undefined.Value, flags | PropertyFlags.Accessor) { Getter = getter, Setter = setter }
                : new PropertySlot(value, flags | (writable == true ? PropertyFlags.Writable : 0)));
            return true;
        }

        var currentConfigurable = (current.Flags & PropertyFlags.Configurable) != 0;
        if (!currentConfigurable)
        {
            if (configurable == true || (enumerable is { } e && e != ((current.Flags & PropertyFlags.Enumerable) != 0)))
            {
                return Fail();
            }

            if (accessor != current.IsAccessor && (accessor || hasValue || writable is not null))
            {
                return Fail();
            }

            if (current.IsAccessor)
            {
                if ((hasGet && !SameValue(getter, current.Getter)) || (hasSet && !SameValue(setter, current.Setter)))
                {
                    return Fail();
                }
            }
            else if ((current.Flags & PropertyFlags.Writable) == 0)
            {
                if (writable == true || (hasValue && !SameValue(value, current.Value)))
                {
                    return Fail();
                }
            }
        }

        var newFlags = current.Flags;
        void SetFlag(PropertyFlags flag, bool? on)
        {
            if (on is { } v)
            {
                newFlags = v ? newFlags | flag : newFlags & ~flag;
            }
        }

        SetFlag(PropertyFlags.Enumerable, enumerable);
        SetFlag(PropertyFlags.Configurable, configurable);
        PropertySlot updated;
        if (accessor)
        {
            updated = current.IsAccessor
                ? new PropertySlot(Undefined.Value, newFlags) { Getter = hasGet ? getter : current.Getter, Setter = hasSet ? setter : current.Setter }
                : new PropertySlot(Undefined.Value, (newFlags & ~PropertyFlags.Writable) | PropertyFlags.Accessor) { Getter = getter, Setter = setter };
        }
        else if (current.IsAccessor && (hasValue || writable is not null))
        {
            updated = new PropertySlot(value, (newFlags & ~PropertyFlags.Accessor) | (writable == true ? PropertyFlags.Writable : 0));
        }
        else
        {
            SetFlag(PropertyFlags.Writable, writable);
            updated = new PropertySlot(hasValue ? value : current.Value, newFlags) { Getter = current.Getter, Setter = current.Setter };
        }

        target.DefineOwnKey(key, updated);
        return true;
    }
}
