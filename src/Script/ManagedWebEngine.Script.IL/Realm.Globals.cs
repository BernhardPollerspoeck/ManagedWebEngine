using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The minimal standard library of the skeleton: enough of it to run the test262 harness.</summary>
internal sealed partial class Realm
{
    private NativeFunction Method(JsObject target, string name, int length, Func<object, object[], object> code)
    {
        var function = new NativeFunction(this, name, length, code);
        target.DefineOwn(name, new PropertySlot(function, PropertyFlags.Writable | PropertyFlags.Configurable));
        return function;
    }

    private NativeFunction Constructor(string name, int length, JsObject prototype, Func<object, object[], object> call, Func<object[], JsFunction, object> construct)
    {
        var constructor = new NativeFunction(this, name, length, call, construct);
        constructor.DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.None));
        prototype.DefineOwn("constructor", new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        GlobalObject.DefineOwn(name, new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        return constructor;
    }

    private JsObject PrototypeFrom(JsFunction newTarget, JsObject fallback) => Get(newTarget, "prototype") as JsObject ?? fallback;

    private static object A(object[] args, int i) => Arg(args, i);

    private static double Clamp(object value, double length, double fallback)
    {
        if (value is Undefined)
        {
            return fallback;
        }

        var relative = ToIntegerOrInfinity(value);
        return relative < 0 ? Math.Max(length + relative, 0) : Math.Min(relative, length);
    }

    private void SetUpGlobals()
    {
        var g = GlobalObject;
        g.DefineOwn("globalThis", new PropertySlot(g, PropertyFlags.Writable | PropertyFlags.Configurable));
        g.DefineOwn("NaN", new PropertySlot(double.NaN, PropertyFlags.None));
        g.DefineOwn("Infinity", new PropertySlot(double.PositiveInfinity, PropertyFlags.None));
        g.DefineOwn("undefined", new PropertySlot(Undefined.Value, PropertyFlags.None));
        Method(g, "isNaN", 1, (_, a) => double.IsNaN(ToNumber(A(a, 0))));
        Method(g, "isFinite", 1, (_, a) => double.IsFinite(ToNumber(A(a, 0))));
        Method(g, "parseFloat", 1, (_, a) => ParseFloat(Operations.ToString(A(a, 0))));
        Method(g, "parseInt", 2, (_, a) => ParseInt(Operations.ToString(A(a, 0)), A(a, 1)));
        Method(g, "eval", 1, (_, a) => IndirectEval(A(a, 0)));
        SetUpObject();
        SetUpFunction();
        SetUpArray();
        SetUpString();
        SetUpNumberAndBoolean();
        SetUpMath();
        SetUpErrors();
        SetUpSymbol();
        SetUpIterators();
        SetUpAggregateError();
        SetUpHost();
    }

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
        Method(o, "toString", 0, (t, _) =>
        {
            if (t is Undefined)
            {
                return "[object Undefined]";
            }

            if (t is null)
            {
                return "[object Null]";
            }

            var target = ToObject(t);
            var builtinTag = target switch
            {
                JsArray => "Array",
                JsFunction => "Function",
                { Internal: "Error" } => "Error",
                { Internal: "Arguments" } => "Arguments",
                { Internal: string } => "String",
                { Internal: double } => "Number",
                { Internal: bool } => "Boolean",
                _ => "Object",
            };
            return "[object " + (Get(target, JsSymbol.ToStringTag) is string tag ? tag : builtinTag) + "]";
        });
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
                Runtime.Freeze(target);
            }

            return A(a, 0);
        });
        Method(ctor, "is", 2, (_, a) => SameValue(A(a, 0), A(a, 1)));
    }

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

    private void SetUpFunction()
    {
        var f = FunctionPrototype;
        f.DefineOwn("length", new PropertySlot(0.0, PropertyFlags.Configurable));
        f.DefineOwn("name", new PropertySlot(string.Empty, PropertyFlags.Configurable));
        Constructor("Function", 1, f, (_, a) => CreateDynamicFunction(a, null), CreateDynamicFunction);
        Method(f, "call", 1, (t, a) => t is JsFunction fn ? fn.Call(A(a, 0), a.Length > 1 ? a[1..] : []) : throw TypeError("Function.prototype.call called on non-function"));
        Method(f, "apply", 2, (t, a) => t is JsFunction fn ? fn.Call(A(a, 0), ListFromArrayLike(A(a, 1))) : throw TypeError("Function.prototype.apply was called on non-function"));
        Method(f, "bind", 1, (t, a) => t is JsFunction fn ? new BoundFunction(fn, A(a, 0), a.Length > 1 ? a[1..] : []) : throw TypeError("Bind must be called on a function"));
        Method(f, "toString", 0, (t, _) => t is ScriptFunctionObject { SourceText: { } text }
            ? text
            : t is JsFunction fn
            ? $"function {(Get(fn, "name") as string) ?? string.Empty}() {{ [native code] }}"
            : throw TypeError("Function.prototype.toString requires that 'this' be a Function"));
    }

    private object[] ListFromArrayLike(object value)
    {
        if (value is null or Undefined)
        {
            return [];
        }

        if (value is not JsObject o)
        {
            throw TypeError("CreateListFromArrayLike called on non-object");
        }

        if (o is JsArray array && array.Items.All(i => i is not Hole))
        {
            return [.. array.Items];
        }

        var length = (int)Math.Min(ToIntegerOrInfinity(Get(o, "length")), 1_000_000);
        var list = new object[Math.Max(length, 0)];
        for (var i = 0; i < list.Length; i++)
        {
            Tick();
            list[i] = Get(o, i.ToString(CultureInfo.InvariantCulture));
        }

        return list;
    }

    private static string Index(double i) => NumberToString(i);

    private double LengthOf(JsObject o) => o is JsArray array ? array.Items.Count : Math.Max(0, Math.Min(ToIntegerOrInfinity(Get(o, "length")), 9007199254740991));

    private void SetUpArray()
    {
        var p = ArrayPrototype;
        var ctor = Constructor("Array", 1, p, (_, a) => NewArray(a, ArrayPrototype), (a, nt) => NewArray(a, PrototypeFrom(nt, ArrayPrototype)));
        Method(ctor, "isArray", 1, (_, a) => A(a, 0) is JsArray);
        Method(p, "push", 1, (t, a) =>
        {
            var o = ToObject(t);
            if (o is JsArray array && array.LengthWritable)
            {
                array.Items.AddRange(a);
                return (double)array.Items.Count;
            }

            var length = LengthOf(o);
            foreach (var item in a)
            {
                Set(o, Index(length++), item, true);
            }

            Set(o, "length", length, true);
            return length;
        });
        Method(p, "pop", 0, (t, _) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            if (length == 0)
            {
                Set(o, "length", 0.0, true);
                return Undefined.Value;
            }

            var key = Index(length - 1);
            var value = Get(o, key);
            Delete(o, key, true);
            Set(o, "length", length - 1, true);
            return value;
        });
        Method(p, "indexOf", 1, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            for (var i = Clamp(A(a, 1), length, 0); i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key) && StrictEquals(Get(o, key), A(a, 0)))
                {
                    return i;
                }
            }

            return -1.0;
        });
        Method(p, "join", 1, (t, a) =>
        {
            var o = ToObject(t);
            var separator = A(a, 0) is Undefined ? "," : Operations.ToString(A(a, 0));
            var length = LengthOf(o);
            var builder = new StringBuilder();
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                if (i > 0)
                {
                    builder.Append(separator);
                }

                var item = Get(o, Index(i));
                if (item is not (null or Undefined))
                {
                    builder.Append(Operations.ToString(item));
                }
            }

            return builder.ToString();
        });
        Method(p, "toString", 0, (t, _) => CallMember(ToObject(t), "join", [], "join"));
        Method(p, "slice", 2, (t, a) =>
        {
            var o = ToObject(t);
            var length = LengthOf(o);
            var start = Clamp(A(a, 0), length, 0);
            var end = Clamp(A(a, 1), length, length);
            var result = new JsArray(ArrayPrototype);
            for (var i = start; i < end; i++)
            {
                Tick();
                var key = Index(i);
                result.Items.Add(HasProperty(o, key) ? Get(o, key) : Hole.Value);
            }

            return result;
        });
        Method(p, "forEach", 1, (t, a) =>
        {
            var o = ToObject(t);
            var callback = A(a, 0) as JsFunction ?? throw TypeError($"{Operations.ToString(A(a, 0))} is not a function");
            var length = LengthOf(o);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                if (HasProperty(o, key))
                {
                    callback.Call(A(a, 1), [Get(o, key), i, o]);
                }
            }

            return Undefined.Value;
        });
        Method(p, "map", 1, (t, a) =>
        {
            var o = ToObject(t);
            var callback = A(a, 0) as JsFunction ?? throw TypeError($"{Operations.ToString(A(a, 0))} is not a function");
            var length = LengthOf(o);
            var result = new JsArray(ArrayPrototype);
            for (var i = 0.0; i < length; i++)
            {
                Tick();
                var key = Index(i);
                result.Items.Add(HasProperty(o, key) ? callback.Call(A(a, 1), [Get(o, key), i, o]) : Hole.Value);
            }

            return result;
        });
        Method(p, "concat", 1, (t, a) =>
        {
            var result = new JsArray(ArrayPrototype);
            foreach (var item in a.Prepend(ToObject(t)))
            {
                if (item is JsArray array)
                {
                    result.Items.AddRange(array.Items);
                }
                else
                {
                    result.Items.Add(item);
                }
            }

            return result;
        });
    }

    private JsArray NewArray(object[] args, JsObject prototype)
    {
        var array = new JsArray(prototype);
        if (args is [double length])
        {
            if (length != ToUint32(length))
            {
                throw new JsThrow(MakeError("RangeError", "Invalid array length"));
            }

            array.SetLength((uint)length);
        }
        else
        {
            array.Items.AddRange(args);
        }

        return array;
    }

    private string ThisString(object thisValue, string method) => thisValue switch
    {
        string s => s,
        null or Undefined => throw TypeError($"String.prototype.{method} called on null or undefined"),
        _ => Operations.ToString(thisValue),
    };

    private void SetUpString()
    {
        var p = StringPrototype;
        p.DefineOwn("length", new PropertySlot(0.0, PropertyFlags.None));
        var ctor = Constructor("String", 1, p,
            (_, a) => a.Length == 0 ? string.Empty : a[0] is JsSymbol symbol ? symbol.ToString() : Operations.ToString(a[0]),
            (a, nt) => new JsStringObject(PrototypeFrom(nt, StringPrototype), a.Length == 0 ? string.Empty : Operations.ToString(a[0])));
        Method(ctor, "fromCharCode", 1, (_, a) => new string(a.Select(c => (char)(ToUint32(ToNumber(c)) & 0xFFFF)).ToArray()));
        Method(ctor, "raw", 1, (_, a) =>
        {
            // String.raw (ECMA-262 22.1.2.4): the raw strings of the call site, with the substitutions between them.
            var raw = ToObject(Operations.Get(ToObject(A(a, 0)), "raw"));
            var length = LengthOf(raw);
            if (length == 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            for (var i = 0.0; ; i++)
            {
                // A huge raw length stops at the realm's limits, as every native loop does.
                Tick();
                builder.Append(Operations.ToString(Operations.Get(raw, NumberToString(i))));
                if (i + 1 >= length)
                {
                    return builder.ToString();
                }

                if (i + 1 < a.Length)
                {
                    builder.Append(Operations.ToString(a[(int)i + 1]));
                }
            }
        });
        object ThisStringValue(object t) => t switch
        {
            string s => s,
            JsObject { Internal: string s } => s,
            _ => throw TypeError("String.prototype.valueOf requires that 'this' be a String"),
        };
        Method(p, "toString", 0, (t, _) => ThisStringValue(t));
        Method(p, "valueOf", 0, (t, _) => ThisStringValue(t));
        Method(p, "charAt", 1, (t, a) =>
        {
            var s = ThisString(t, "charAt");
            var i = ToIntegerOrInfinity(A(a, 0));
            return i >= 0 && i < s.Length ? s[(int)i].ToString() : string.Empty;
        });
        Method(p, "charCodeAt", 1, (t, a) =>
        {
            var s = ThisString(t, "charCodeAt");
            var i = ToIntegerOrInfinity(A(a, 0));
            return i >= 0 && i < s.Length ? (double)s[(int)i] : double.NaN;
        });
        Method(p, "indexOf", 1, (t, a) =>
        {
            var s = ThisString(t, "indexOf");
            var search = Operations.ToString(A(a, 0));
            var start = (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            return (double)s.IndexOf(search, start, StringComparison.Ordinal);
        });
        Method(p, "slice", 2, (t, a) =>
        {
            var s = ThisString(t, "slice");
            var start = (int)Clamp(A(a, 0), s.Length, 0);
            var end = (int)Clamp(A(a, 1), s.Length, s.Length);
            return start < end ? s[start..end] : string.Empty;
        });
        Method(p, "substring", 2, (t, a) =>
        {
            var s = ThisString(t, "substring");
            var start = (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 0)), 0), s.Length);
            var end = A(a, 1) is Undefined ? s.Length : (int)Math.Min(Math.Max(ToIntegerOrInfinity(A(a, 1)), 0), s.Length);
            return s[Math.Min(start, end)..Math.Max(start, end)];
        });
        Method(p, "toUpperCase", 0, (t, _) => ThisString(t, "toUpperCase").ToUpperInvariant());
        Method(p, "toLowerCase", 0, (t, _) => ThisString(t, "toLowerCase").ToLowerInvariant());
        Method(p, "split", 2, (t, a) =>
        {
            var s = ThisString(t, "split");
            if (A(a, 0) is Undefined)
            {
                return MakeArray([s]);
            }

            var separator = Operations.ToString(A(a, 0));
            return separator.Length == 0
                ? MakeArray(s.Select(c => (object)c.ToString()))
                : MakeArray(s.Split(separator).Cast<object>());
        });
    }

    private void SetUpNumberAndBoolean()
    {
        var n = NumberPrototype;
        var ctor = Constructor("Number", 1, n,
            (_, a) => a.Length == 0 ? 0.0 : ToNumber(a[0]),
            (a, nt) => new JsObject(PrototypeFrom(nt, NumberPrototype)) { Internal = a.Length == 0 ? 0.0 : ToNumber(a[0]) });
        double ThisNumber(object t) => t switch
        {
            double d => d,
            JsObject { Internal: double d } => d,
            _ => throw TypeError("Number.prototype.valueOf requires that 'this' be a Number"),
        };
        Method(n, "valueOf", 0, (t, _) => ThisNumber(t));
        Method(n, "toString", 1, (t, a) =>
        {
            var value = ThisNumber(t);
            var radix = A(a, 0) is Undefined ? 10 : ToIntegerOrInfinity(A(a, 0));
            if (radix is < 2 or > 36)
            {
                throw new JsThrow(MakeError("RangeError", "toString() radix must be between 2 and 36"));
            }

            if (radix == 10 || !double.IsFinite(value) || value != Math.Floor(value))
            {
                return NumberToString(value);
            }

            const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
            var negative = value < 0;
            var rest = Math.Abs(value);
            var builder = new StringBuilder();
            do
            {
                builder.Insert(0, digits[(int)(rest % radix)]);
                rest = Math.Floor(rest / radix);
            }
            while (rest > 0);
            return (negative ? "-" : string.Empty) + builder;
        });
        ctor.DefineOwn("MAX_SAFE_INTEGER", new PropertySlot(9007199254740991.0, PropertyFlags.None));
        ctor.DefineOwn("MIN_SAFE_INTEGER", new PropertySlot(-9007199254740991.0, PropertyFlags.None));
        ctor.DefineOwn("MAX_VALUE", new PropertySlot(double.MaxValue, PropertyFlags.None));
        ctor.DefineOwn("MIN_VALUE", new PropertySlot(double.Epsilon, PropertyFlags.None));
        ctor.DefineOwn("EPSILON", new PropertySlot(Math.Pow(2, -52), PropertyFlags.None));
        ctor.DefineOwn("NaN", new PropertySlot(double.NaN, PropertyFlags.None));
        ctor.DefineOwn("POSITIVE_INFINITY", new PropertySlot(double.PositiveInfinity, PropertyFlags.None));
        ctor.DefineOwn("NEGATIVE_INFINITY", new PropertySlot(double.NegativeInfinity, PropertyFlags.None));
        Method(ctor, "isNaN", 1, (_, a) => A(a, 0) is double d && double.IsNaN(d));
        Method(ctor, "isInteger", 1, (_, a) => A(a, 0) is double d && double.IsFinite(d) && d == Math.Truncate(d));

        var b = BooleanPrototype;
        Constructor("Boolean", 1, b, (_, a) => ToBoolean(A(a, 0)),
            (a, nt) => new JsObject(PrototypeFrom(nt, BooleanPrototype)) { Internal = ToBoolean(A(a, 0)) });
        bool ThisBoolean(object t) => t switch
        {
            bool v => v,
            JsObject { Internal: bool v } => v,
            _ => throw TypeError("Boolean.prototype.valueOf requires that 'this' be a Boolean"),
        };
        Method(b, "valueOf", 0, (t, _) => ThisBoolean(t));
        Method(b, "toString", 0, (t, _) => ThisBoolean(t) ? "true" : "false");
    }

    private void SetUpMath()
    {
        var m = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("Math", new PropertySlot(m, PropertyFlags.Writable | PropertyFlags.Configurable));
        m.DefineOwn("PI", new PropertySlot(Math.PI, PropertyFlags.None));
        m.DefineOwn("E", new PropertySlot(Math.E, PropertyFlags.None));
        void Unary(string name, Func<double, double> f) => Method(m, name, 1, (_, a) => f(ToNumber(A(a, 0))));
        Unary("abs", Math.Abs);
        Unary("floor", Math.Floor);
        Unary("ceil", Math.Ceiling);
        Unary("sqrt", Math.Sqrt);
        Unary("trunc", Math.Truncate);
        Unary("sign", d => double.IsNaN(d) || d == 0 ? d : Math.Sign(d));
        Unary("round", d => !double.IsFinite(d) || d == 0 ? d : d > 0 && d < 0.5 ? 0.0 : d < 0 && d >= -0.5 ? -0.0 : Math.Floor(d + 0.5));
        Unary("log", Math.Log);
        Unary("exp", Math.Exp);
        Unary("sin", Math.Sin);
        Unary("cos", Math.Cos);
        Method(m, "pow", 2, (_, a) => Power(ToNumber(A(a, 0)), ToNumber(A(a, 1))));
        Method(m, "random", 0, (_, _) => Random.Shared.NextDouble());
        Method(m, "max", 2, (_, a) =>
        {
            var result = double.NegativeInfinity;
            foreach (var value in a.Select(v => ToNumber(v)).ToList())
            {
                result = double.IsNaN(value) || double.IsNaN(result) ? double.NaN : value > result || (value == 0 && result == 0 && !double.IsNegative(value)) ? value : result;
            }

            return result;
        });
        Method(m, "min", 2, (_, a) =>
        {
            var result = double.PositiveInfinity;
            foreach (var value in a.Select(v => ToNumber(v)).ToList())
            {
                result = double.IsNaN(value) || double.IsNaN(result) ? double.NaN : value < result || (value == 0 && result == 0 && double.IsNegative(value)) ? value : result;
            }

            return result;
        });
    }

    private void SetUpErrors()
    {
        var p = ErrorPrototype;
        JsObject MakeErrorObject(JsObject prototype, object message)
        {
            var error = new JsError(prototype);
            if (message is not Undefined)
            {
                error.SetHidden("message", Operations.ToString(message));
            }

            return error;
        }

        var errorCtor = Constructor("Error", 1, p, (_, a) => MakeErrorObject(ErrorPrototype, A(a, 0)), (a, nt) => MakeErrorObject(PrototypeFrom(nt, ErrorPrototype), A(a, 0)));
        p.SetHidden("name", "Error");
        p.SetHidden("message", string.Empty);
        Method(p, "toString", 0, (t, _) =>
        {
            if (t is not JsObject o)
            {
                throw TypeError("Error.prototype.toString called on non-object");
            }

            var name = Get(o, "name") is Undefined ? "Error" : Operations.ToString(Get(o, "name"));
            var message = Get(o, "message") is Undefined ? string.Empty : Operations.ToString(Get(o, "message"));
            return name.Length == 0 ? message : message.Length == 0 ? name : name + ": " + message;
        });
        ErrorPrototypes["Error"] = p;
        foreach (var name in new[] { "TypeError", "RangeError", "ReferenceError", "SyntaxError", "EvalError", "URIError" })
        {
            var prototype = new JsObject(p);
            ErrorPrototypes[name] = prototype;
            prototype.SetHidden("name", name);
            prototype.SetHidden("message", string.Empty);
            var ctor = Constructor(name, 1, prototype, (_, a) => MakeErrorObject(prototype, A(a, 0)), (a, nt) => MakeErrorObject(PrototypeFrom(nt, prototype), A(a, 0)));
            ctor.Prototype = errorCtor;
        }
    }

    private void SetUpHost()
    {
        var console = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("console", new PropertySlot(console, PropertyFlags.Writable | PropertyFlags.Configurable));
        foreach (var (name, level) in new[] { ("log", ScriptConsoleLevel.Log), ("info", ScriptConsoleLevel.Info), ("warn", ScriptConsoleLevel.Warn), ("error", ScriptConsoleLevel.Error), ("debug", ScriptConsoleLevel.Debug) })
        {
            Method(console, name, 0, (_, a) =>
            {
                Host.Console(level, string.Join(" ", a.Select(v => Operations.ToString(v))), _options.DocumentUrl, 0);
                return Undefined.Value;
            });
        }

        Method(GlobalObject, "queueMicrotask", 1, (_, a) =>
        {
            Host.QueueMicrotask(new Callback(A(a, 0) as JsFunction ?? throw TypeError("The callback provided as parameter 1 is not a function.")));
            return Undefined.Value;
        });
        Method(GlobalObject, "setTimeout", 2, (_, a) => (double)Host.SetTimer(new Callback(A(a, 0) as JsFunction ?? throw TypeError("The callback is not a function.")), ToNumber(A(a, 1)) is var d && double.IsNaN(d) ? 0 : d, false));
        Method(GlobalObject, "setInterval", 2, (_, a) => (double)Host.SetTimer(new Callback(A(a, 0) as JsFunction ?? throw TypeError("The callback is not a function.")), ToNumber(A(a, 1)) is var d && double.IsNaN(d) ? 0 : d, true));
        Method(GlobalObject, "clearTimeout", 1, (_, a) =>
        {
            Host.ClearTimer((int)ToNumber(A(a, 0)));
            return Undefined.Value;
        });
        Method(GlobalObject, "clearInterval", 1, (_, a) =>
        {
            Host.ClearTimer((int)ToNumber(A(a, 0)));
            return Undefined.Value;
        });
    }

    private static double ParseFloat(string text)
    {
        var s = text.TrimStart();
        var length = 0;
        while (length < s.Length && (char.IsAsciiDigit(s[length]) || s[length] is '.' or 'e' or 'E' or '+' or '-'))
        {
            length++;
        }

        for (var end = length; end > 0; end--)
        {
            if (double.TryParse(s[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }
        }

        return s.StartsWith("Infinity", StringComparison.Ordinal) || s.StartsWith("+Infinity", StringComparison.Ordinal) ? double.PositiveInfinity
            : s.StartsWith("-Infinity", StringComparison.Ordinal) ? double.NegativeInfinity : double.NaN;
    }

    private static double ParseInt(string text, object radixValue)
    {
        var s = text.Trim();
        var sign = 1;
        if (s.StartsWith('-') || s.StartsWith('+'))
        {
            sign = s[0] == '-' ? -1 : 1;
            s = s[1..];
        }

        var radix = ToInt32(radixValue);
        if ((radix == 0 || radix == 16) && s.Length > 1 && s[0] == '0' && (s[1] | 0x20) == 'x')
        {
            s = s[2..];
            radix = 16;
        }

        if (radix == 0)
        {
            radix = 10;
        }

        if (radix is < 2 or > 36)
        {
            return double.NaN;
        }

        double result = 0;
        var any = false;
        foreach (var c in s)
        {
            var digit = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? (c | 0x20) - 'a' + 10 : 99;
            if (digit >= radix)
            {
                break;
            }

            result = result * radix + digit;
            any = true;
        }

        return any ? sign * result : double.NaN;
    }
}
