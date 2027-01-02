using System.Globalization;
using System.Numerics;

namespace ManagedWebEngine.Script.IL;

/// <summary>The runtime operations the compiled code calls: conversions, operators, property access, calls.</summary>
internal static class Operations
{
    /// <summary>The realm whose code runs on this thread (set by the realm for every evaluation and callback).</summary>
    [ThreadStatic]
    public static Realm? CurrentRealm;

    private static Realm R => CurrentRealm!;

    public static JsThrow TypeError(string message) => new(R.MakeError("TypeError", message));

    public static JsThrow ReferenceError(string message) => new(R.MakeError("ReferenceError", message));

    public static JsThrow SyntaxError(string message) => new(R.MakeError("SyntaxError", message));

    // ----- Conversions -----

    public static bool ToBoolean(object value) => value switch
    {
        bool b => b,
        double d => !(d == 0 || double.IsNaN(d)),
        string s => s.Length > 0,
        BigInteger n => !n.IsZero,
        null => false,
        Undefined => false,
        _ => true,
    };

    public static double ToNumber(object value) => value switch
    {
        double d => d,
        bool b => b ? 1 : 0,
        null => 0,
        Undefined => double.NaN,
        string s => StringToNumber(s),
        JsObject o => ToNumber(ToPrimitive(o, "number")),
        JsSymbol => throw TypeError("Cannot convert a Symbol value to a number"),
        BigInteger => throw TypeError("Cannot convert a BigInt value to a number"),
        _ => double.NaN,
    };

    /// <summary>ToNumeric: a Number (<see cref="double"/>) or a BigInt (<see cref="BigInteger"/>).</summary>
    public static object ToNumeric(object value)
    {
        // A number is its own ToNumeric: no new box (#1419).
        if (value is double)
        {
            return value;
        }

        var primitive = ToPrimitive(value, "number");
        return primitive is BigInteger ? primitive : ToNumber(primitive);
    }

    private static readonly char[] WhiteSpace = "\t\n\v\f\r \u00A0\uFEFF\u2028\u2029\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u202F\u205F\u3000".ToCharArray();

    public static double StringToNumber(string text)
    {
        var s = text.Trim(WhiteSpace);
        if (s.Length == 0)
        {
            return 0;
        }

        if (s.Length > 2 && s[0] == '0' && (s[1] | 0x20) is 'x' or 'o' or 'b')
        {
            var radix = (s[1] | 0x20) switch { 'x' => 16, 'o' => 8, _ => 2 };
            double result = 0;
            foreach (var c in s[2..])
            {
                var digit = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? (c | 0x20) - 'a' + 10 : 99;
                if (digit >= radix)
                {
                    return double.NaN;
                }

                result = result * radix + digit;
            }

            return result;
        }

        switch (s)
        {
            case "Infinity" or "+Infinity":
                return double.PositiveInfinity;
            case "-Infinity":
                return double.NegativeInfinity;
        }

        foreach (var c in s)
        {
            if (!(char.IsAsciiDigit(c) || c is '.' or 'e' or 'E' or '+' or '-'))
            {
                return double.NaN;
            }
        }

        return double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var number) ? number : double.NaN;
    }

    public static string ToString(object? value) => value switch
    {
        string s => s,
        double d => NumberToString(d),
        bool b => b ? "true" : "false",
        null => "null",
        Undefined => "undefined",
        BigInteger n => n.ToString(CultureInfo.InvariantCulture),
        JsObject o => ToString(ToPrimitive(o, "string")),
        JsSymbol => throw TypeError("Cannot convert a Symbol value to a string"),
        _ => value.ToString() ?? string.Empty,
    };

    public static string NumberToString(double d)
    {
        if (double.IsNaN(d))
        {
            return "NaN";
        }

        if (d == 0)
        {
            return "0";
        }

        if (double.IsInfinity(d))
        {
            return d > 0 ? "Infinity" : "-Infinity";
        }

        // An integer in int range is its decimal digits (#1419: the common case of a string built from numbers).
        if (d >= int.MinValue && d <= int.MaxValue && d == (int)d)
        {
            return ((int)d).ToString(CultureInfo.InvariantCulture);
        }

        if (d < 0)
        {
            return "-" + NumberToString(-d);
        }

        // The shortest round-trip digits and exponent, then ECMAScript's Number::toString layout.
        var shortest = d.ToString("R", CultureInfo.InvariantCulture);
        string digits;
        int exponent;
        var ePos = shortest.IndexOf('E');
        var mantissa = ePos >= 0 ? shortest[..ePos] : shortest;
        var exp = ePos >= 0 ? int.Parse(shortest[(ePos + 1)..], CultureInfo.InvariantCulture) : 0;
        var dot = mantissa.IndexOf('.');
        var intPart = dot >= 0 ? mantissa[..dot] : mantissa;
        var fracPart = dot >= 0 ? mantissa[(dot + 1)..] : string.Empty;
        digits = (intPart + fracPart).TrimStart('0');
        var leadingZeros = (intPart + fracPart).Length - (intPart + fracPart).TrimStart('0').Length;
        exponent = intPart.Length + exp - leadingZeros; // n: the position of the decimal point
        digits = digits.TrimEnd('0');
        var k = digits.Length;
        var n = exponent;
        if (k <= n && n <= 21)
        {
            return digits + new string('0', n - k);
        }

        if (0 < n && n <= 21)
        {
            return digits[..n] + "." + digits[n..];
        }

        if (-6 < n && n <= 0)
        {
            return "0." + new string('0', -n) + digits;
        }

        var e = n - 1;
        var sign = e < 0 ? "-" : "+";
        return k == 1
            ? digits + "e" + sign + Math.Abs(e).ToString(CultureInfo.InvariantCulture)
            : digits[..1] + "." + digits[1..] + "e" + sign + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
    }

    public static object ToPrimitive(object value, string hint = "default")
    {
        if (value is not JsObject o)
        {
            return value;
        }

        var exotic = Get(o, JsSymbol.ToPrimitive);
        if (exotic is not (null or Undefined))
        {
            if (exotic is not JsFunction toPrimitive)
            {
                throw TypeError("Symbol.toPrimitive is not a function");
            }

            var converted = toPrimitive.Call(o, [hint]);
            return converted is JsObject ? throw TypeError("Cannot convert object to primitive value") : converted;
        }

        // A Date's @@toPrimitive treats the default hint as string (ECMA-262 21.4.4.45).
        string[] order = hint == "string" || (hint == "default" && o is JsDate) ? ["toString", "valueOf"] : ["valueOf", "toString"];
        foreach (var name in order)
        {
            if (Get(o, name) is JsFunction method && method.Call(o, []) is var result && result is not JsObject)
            {
                return result;
            }
        }

        throw TypeError("Cannot convert object to primitive value");
    }

    public static JsObject ToObject(object value) => value switch
    {
        JsObject o => o,
        null or Undefined => throw TypeError($"Cannot convert {ToString(value)} to object"),
        string s => new JsStringObject(R.StringPrototype, s),
        _ => new JsObject(PrototypeOfPrimitive(value)) { Internal = value },
    };

    /// <summary>ToPropertyKey: a <see cref="string"/> or a <see cref="JsSymbol"/>.</summary>
    public static object ToPropertyKey(object value) => value switch
    {
        string s => s,
        JsSymbol symbol => symbol,
        _ => ToPrimitive(value, "string") is var primitive && primitive is JsSymbol symbol ? symbol : ToString(primitive),
    };

    /// <summary>GetMethod: undefined for undefined or null, a TypeError for anything else that is not callable.</summary>
    public static JsFunction? GetMethod(object value, object key) => Get(value, key) switch
    {
        null or Undefined => null,
        JsFunction function => function,
        _ => throw TypeError($"{ToDisplay(key)} is not a function"),
    };

    /// <summary>A value for an error message: never throws (a symbol is shown with its description).</summary>
    public static string ToDisplay(object? value) => value switch
    {
        JsSymbol symbol => symbol.ToString(),
        JsFunction => "function",
        JsObject => "object",
        _ => ToString(value),
    };

    public static object RequireObjectCoercible(object value) =>
        value is null or Undefined ? throw TypeError($"Cannot destructure '{ToString(value)}' as it is {ToString(value)}.") : value;

    public static int ToInt32(object value) => ToInt32(ToNumber(value));

    public static int ToInt32(double d) => double.IsFinite(d) ? unchecked((int)(long)Math.Truncate(d % 4294967296.0)) : 0;

    public static uint ToUint32(double d) => unchecked((uint)ToInt32(d));

    public static uint ToUint32Length(object value)
    {
        var number = ToNumber(value);
        var length = ToUint32(number);
        return length == number ? length : throw new JsThrow(R.MakeError("RangeError", "Invalid array length"));
    }

    public static double ToIntegerOrInfinity(object value)
    {
        var d = ToNumber(value);
        return double.IsNaN(d) ? 0 : Math.Truncate(d);
    }

    // ----- Property access -----

    public static JsObject? PrototypeOfPrimitive(object value) => value switch
    {
        string => R.StringPrototype,
        double => R.NumberPrototype,
        bool => R.BooleanPrototype,
        JsSymbol => R.SymbolPrototype,
        BigInteger => R.BigIntPrototype,
        _ => null,
    };

    /// <summary>The first own slot of the key along the prototype chain ([[GetOwnProperty]] and [[GetPrototypeOf]] at a proxy).</summary>
    public static PropertySlot? Find(JsObject? obj, object key)
    {
        for (var o = obj; o is not null; o = o.IsProxy ? o.GetPrototypeOf() : o.Prototype)
        {
            if (o.GetOwnKey(key) is { } slot)
            {
                return slot;
            }

            // A typed array's numeric keys never reach its prototypes (ECMA-262 10.4.5.4).
            if (o is JsTypedArray && key is string name && JsTypedArray.CanonicalNumeric(name) is not null)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>OrdinaryGet along the chain from <paramref name="start"/>; the first proxy on it answers with its own [[Get]].</summary>
    public static object GetFrom(JsObject? start, object key, object receiver)
    {
        for (var o = start; o is not null; o = o.Prototype)
        {
            if (o.IsProxy)
            {
                return o.Get(key, receiver);
            }

            if (o.OrdinaryGetOwnKey(key) is { } slot)
            {
                return slot.IsAccessor ? slot.Getter is JsFunction getter ? getter.CallGetter(receiver) : Undefined.Value : slot.Value;
            }
        }

        return Undefined.Value;
    }

    public static object Get(object target, object key)
    {
        JsObject? start;
        if (target is JsArray array && key is "length")
        {
            return Num(array.Items.Count);
        }
        else if (target is JsObject o)
        {
            start = o;
        }
        else if (target is string s)
        {
            if (key is "length")
            {
                return (double)s.Length;
            }

            if (key is string name && JsObject.IsIndex(name) && int.TryParse(name, CultureInfo.InvariantCulture, out var i) && i < s.Length)
            {
                return s[i].ToString();
            }

            start = R.StringPrototype;
        }
        else if (target is null or Undefined)
        {
            throw TypeError($"Cannot read properties of {ToString(target)} (reading '{ToDisplay(key)}')");
        }
        else
        {
            start = PrototypeOfPrimitive(target);
        }

        return GetFrom(start, key, target);
    }

    public static object GetIndexed(object target, object key)
    {
        if (target is JsTypedArray typed && key is double index)
        {
            return typed.GetElement(index == 0 ? 0 : index);
        }

        if (target is JsArray array && key is double d && d >= 0 && d < array.Items.Count && d == Math.Floor(d)
            && array.Items[(int)d] is var item && item is not Hole)
        {
            return item;
        }

        if (target is null or Undefined)
        {
            throw TypeError($"Cannot read properties of {ToString(target)} (reading '{ToDisplay(key)}')");
        }

        return Get(target, ToPropertyKey(key));
    }

    public static object SetIndexed(object target, object key, object value, bool strict)
    {
        if (target is JsTypedArray typed && key is double index && index == Math.Truncate(index) && !double.IsNegative(index))
        {
            typed.SetElement(index, value);
            return value;
        }

        if (target is JsArray array && key is double d && d >= 0 && d < array.Items.Count && d == Math.Floor(d)
            && array.Items[(int)d] is not Hole)
        {
            array.Items[(int)d] = value;
            return value;
        }

        if (target is null or Undefined)
        {
            throw TypeError($"Cannot set properties of {ToString(target)} (setting '{ToDisplay(key)}')");
        }

        var propertyKey = ToPropertyKey(key);

        // A new property by a computed key (o[k] = v): the object is used as a hash map, so it goes to dictionary mode
        // instead of making a shape per key (#1419).
        if (target is JsObject { Shape.Cacheable: true } map && propertyKey is string name && map.GetOwn(name) is null)
        {
            map.ToDictionary();
        }

        return Set(target, propertyKey, value, strict);
    }

    public static object Set(object target, object key, object value, bool strict)
    {
        if (target is not JsObject o)
        {
            if (target is null or Undefined)
            {
                throw TypeError($"Cannot set properties of {ToString(target)} (setting '{ToDisplay(key)}')");
            }

            if (!PrototypeOfPrimitive(target)!.Set(key, value, target) && strict)
            {
                throw TypeError($"Cannot create property '{ToDisplay(key)}' on {ToDisplay(target)}");
            }

            return value;
        }

        if (!TrySet(o, key, value) && strict)
        {
            throw TypeError($"Cannot assign to read only property '{ToDisplay(key)}' of object");
        }

        return value;
    }

    /// <summary>OrdinarySet with the receiver equal to the object.</summary>
    public static bool TrySet(JsObject o, object key, object value)
    {
        if (o.IsProxy)
        {
            return o.Set(key, value, o);
        }

        if (o is JsTypedArray typed && key is string name && JsTypedArray.CanonicalNumeric(name) is { } index)
        {
            // The key "-0" is no valid index: the value is still converted, nothing is written.
            typed.SetElement(index == 0 && double.IsNegative(index) ? double.NaN : index, value);
            return true;
        }

        var own = o.OrdinaryGetOwnKey(key);
        if (own is not null && !own.IsAccessor)
        {
            if ((own.Flags & PropertyFlags.Writable) == 0)
            {
                return false;
            }

            if ((o is JsArray or MappedArguments) && key is string arrayKey)
            {
                o.DefineOwn(arrayKey, new PropertySlot(value, own.Flags));
            }
            else
            {
                own.Value = value;
            }

            return true;
        }

        var slot = own;
        for (var p = slot is null ? o.Prototype : null; p is not null; p = p.Prototype)
        {
            if (p.IsProxy)
            {
                return p.Set(key, value, o);
            }

            if ((slot = p.OrdinaryGetOwnKey(key)) is not null)
            {
                break;
            }
        }

        if (slot is not null)
        {
            if (slot.IsAccessor)
            {
                if (slot.Setter is JsFunction setter)
                {
                    setter.CallSetter(o, value);
                    return true;
                }

                return false;
            }

            if ((slot.Flags & PropertyFlags.Writable) == 0)
            {
                return false;
            }
        }

        if (!o.Extensible)
        {
            return false;
        }

        o.DefineOwnKey(key, new PropertySlot(value, PropertyFlags.All));
        return true;
    }

    /// <summary>OrdinarySetWithOwnDescriptor from its step 2, for a receiver other than the object.</summary>
    public static bool SetWithOwnDescriptor(PropertySlot own, object key, object value, object receiver)
    {
        if (own.IsAccessor)
        {
            if (own.Setter is not JsFunction setter)
            {
                return false;
            }

            setter.CallSetter(receiver, value);
            return true;
        }

        if ((own.Flags & PropertyFlags.Writable) == 0 || receiver is not JsObject r)
        {
            return false;
        }

        if (r.GetOwnProperty(key) is { } existing)
        {
            return !existing.IsAccessor && (existing.Flags & PropertyFlags.Writable) != 0
                && r.DefineOwnProperty(key, new PropertyDescriptor { Value = value, HasValue = true });
        }

        return r.DefineOwnProperty(key, PropertyDescriptor.Data(value, PropertyFlags.All));
    }

    public static bool Delete(object target, object key, bool strict)
    {
        var obj = ToObject(target);
        var name = ToPropertyKey(key);
        if (obj.Delete(name))
        {
            return true;
        }

        return strict ? throw TypeError($"Cannot delete property '{ToDisplay(name)}' of object") : false;
    }

    /// <summary>IsArray (7.2.2): an array, or a proxy whose target is one.</summary>
    public static bool IsArray(object value) => value switch
    {
        JsArray => true,
        JsProxy proxy => IsArray(proxy.Core.Target ?? throw TypeError("Cannot perform 'IsArray' on a proxy that has been revoked")),
        _ => false,
    };

    /// <summary>[[HasProperty]] along the chain; the first proxy on it answers with its own [[HasProperty]].</summary>
    public static bool HasProperty(JsObject o, object key)
    {
        for (JsObject? p = o; p is not null; p = p.Prototype)
        {
            if (p.IsProxy)
            {
                return p.HasProperty(key);
            }

            if (p.OrdinaryGetOwnKey(key) is not null)
            {
                return true;
            }
        }

        return false;
    }

    // ----- Operators -----

    private static readonly object?[] SmallIntegers = new object?[32768];

    /// <summary>
    /// A number as a value (#1419): the integers 0 to 32767 (not -0) share one box each, made on first use, so loop counters,
    /// indices and lengths allocate nothing; any other number is boxed.
    /// </summary>
    public static object Num(double d)
    {
        var i = (int)d;
        if ((uint)i < (uint)SmallIntegers.Length && i == d && (i != 0 || !double.IsNegative(d)))
        {
            return SmallIntegers[i] ??= d;
        }

        return d;
    }

    public static readonly object True = true;
    public static readonly object False = false;

    public static object Add(object left, object right)
    {
        if (left is double a && right is double b)
        {
            return Num(a + b);
        }

        if (left is string ls)
        {
            if (right is string rs)
            {
                return string.Concat(ls, rs);
            }

            if (right is double rd)
            {
                return string.Concat(ls, NumberToString(rd));
            }
        }
        else if (left is double ld && right is string rs)
        {
            return string.Concat(NumberToString(ld), rs);
        }

        var lp = ToPrimitive(left);
        var rp = ToPrimitive(right);
        if (lp is string || rp is string)
        {
            return string.Concat(ToString(lp), ToString(rp));
        }

        var ln = lp is BigInteger ? lp : ToNumber(lp);
        var rn = rp is BigInteger ? rp : ToNumber(rp);
        return (ln, rn) switch
        {
            (BigInteger x, BigInteger y) => x + y,
            (double x, double y) => x + y,
            _ => throw MixError(),
        };
    }

    public static object Arithmetic(string op, object left, object right)
    {
        if (left is not double || right is not double)
        {
            var ln = ToNumeric(left);
            var rn = ToNumeric(right);
            if (ln is BigInteger || rn is BigInteger)
            {
                return ln is BigInteger x && rn is BigInteger y ? BigIntArithmetic(op, x, y) : throw MixError();
            }

            left = ln;
            right = rn;
        }

        var a = (double)left;
        var b = (double)right;
        return Num(op switch
        {
            "-" => a - b,
            "*" => a * b,
            "/" => a / b,
            "%" => Modulo(a, b),
            "**" => Power(a, b),
            "&" => ToInt32(a) & ToInt32(b),
            "|" => ToInt32(a) | ToInt32(b),
            "^" => ToInt32(a) ^ ToInt32(b),
            "<<" => ToInt32(a) << (int)(ToUint32(b) & 31),
            ">>" => ToInt32(a) >> (int)(ToUint32(b) & 31),
            ">>>" => ToUint32(a) >> (int)(ToUint32(b) & 31),
            _ => throw new InvalidOperationException(op),
        });
    }

    public static double Modulo(double a, double b) => a % b;

    public static double Power(double a, double b) =>
        double.IsNaN(b) || (Math.Abs(a) == 1 && double.IsInfinity(b)) ? double.NaN : Math.Pow(a, b);

    /// <summary>IsLessThan: true, false, or null for undefined (a NaN).</summary>
    public static bool? LessThan(object left, object right, bool leftFirst = true)
    {
        object lp, rp;
        if (leftFirst)
        {
            lp = ToPrimitive(left, "number");
            rp = ToPrimitive(right, "number");
        }
        else
        {
            rp = ToPrimitive(right, "number");
            lp = ToPrimitive(left, "number");
        }

        if (lp is string ls && rp is string rs)
        {
            return string.CompareOrdinal(ls, rs) < 0;
        }

        if (lp is BigInteger || rp is BigInteger)
        {
            return BigIntLessThan(lp, rp);
        }

        var a = ToNumber(lp);
        var b = ToNumber(rp);
        return double.IsNaN(a) || double.IsNaN(b) ? null : a < b;
    }

    public static bool Compare(string op, object left, object right)
    {
        if (left is double a && right is double b)
        {
            return op switch { "<" => a < b, ">" => a > b, "<=" => a <= b, _ => a >= b };
        }

        return op switch
        {
            "<" => LessThan(left, right) == true,
            ">" => LessThan(right, left, leftFirst: false) == true,
            "<=" => LessThan(right, left, leftFirst: false) == false,
            _ => LessThan(left, right) == false,
        };
    }

    public static bool StrictEquals(object a, object b) => (a, b) switch
    {
        (double x, double y) => x == y,
        (string x, string y) => x == y,
        (bool x, bool y) => x == y,
        (BigInteger x, BigInteger y) => x == y,
        (null, null) => true,
        (Undefined, Undefined) => true,
        _ => a is JsObject or JsSymbol && ReferenceEquals(a, b),
    };

    public static bool SameValue(object a, object b) => (a, b) switch
    {
        (double x, double y) => x.Equals(y) && (x != 0 || double.IsNegative(x) == double.IsNegative(y)),
        _ => StrictEquals(a, b),
    };

    public static bool LooseEquals(object a, object b)
    {
        while (true)
        {
            if (a is null or Undefined && b is null or Undefined)
            {
                return true;
            }

            if (a?.GetType() == b?.GetType() || (a is JsObject && b is JsObject))
            {
                return StrictEquals(a!, b!);
            }

            switch (a, b)
            {
                case (null or Undefined, _) or (_, null or Undefined):
                    return false;
                case (double x, string y):
                    return x == StringToNumber(y);
                case (string x, double y):
                    return StringToNumber(x) == y;
                case (BigInteger x, double y):
                    return CompareBigIntNumber(x, y) == 0;
                case (double x, BigInteger y):
                    return CompareBigIntNumber(y, x) == 0;
                case (BigInteger x, string y):
                    return StringToBigInt(y) is { } yb && x == yb;
                case (string x, BigInteger y):
                    return StringToBigInt(x) is { } xb && xb == y;
                case (bool x, _):
                    a = x ? 1.0 : 0.0;
                    continue;
                case (_, bool y):
                    b = y ? 1.0 : 0.0;
                    continue;
                case (JsObject, _):
                    a = ToPrimitive(a);
                    continue;
                case (_, JsObject):
                    b = ToPrimitive(b);
                    continue;
                default:
                    return false;
            }
        }
    }

    public static string TypeOf(object value) => value switch
    {
        double => "number",
        string => "string",
        bool => "boolean",
        Undefined => "undefined",
        null => "object",
        JsFunction => "function",
        JsSymbol => "symbol",
        BigInteger => "bigint",
        _ => "object",
    };

    public static bool In(object key, object target) =>
        target is JsObject o ? HasProperty(o, ToPropertyKey(key)) : throw TypeError("Cannot use 'in' operator to search for a key in a primitive");

    public static bool InstanceOf(object value, object constructor)
    {
        if (constructor is not JsObject)
        {
            throw TypeError("Right-hand side of 'instanceof' is not an object");
        }

        if (GetMethod(constructor, JsSymbol.HasInstance) is { } hasInstance)
        {
            return ToBoolean(hasInstance.Call(constructor, [value]));
        }

        if (constructor is not JsFunction)
        {
            throw TypeError("Right-hand side of 'instanceof' is not callable");
        }

        return OrdinaryHasInstance(constructor, value);
    }

    public static bool OrdinaryHasInstance(object constructor, object value)
    {
        if (constructor is not JsFunction function)
        {
            return false;
        }

        if (function is BoundFunction bound)
        {
            return InstanceOf(value, bound.Target);
        }

        if (value is not JsObject o)
        {
            return false;
        }

        if (Get(function, "prototype") is not JsObject prototype)
        {
            throw TypeError("Function has non-object prototype in instanceof check");
        }

        for (var p = o.GetPrototypeOf(); p is not null; p = p.GetPrototypeOf())
        {
            if (ReferenceEquals(p, prototype))
            {
                return true;
            }
        }

        return false;
    }

    public static object Negate(object value) => ToNumeric(value) switch
    {
        BigInteger n => -n,
        var n => -(double)n,
    };

    public static object BitNot(object value) => ToNumeric(value) switch
    {
        BigInteger n => -n - BigInteger.One,
        var n => (double)~ToInt32((double)n),
    };

    /// <summary>The <c>++</c> and <c>--</c> step on a numeric (ToNumeric of the old value): Number or BigInt.</summary>
    public static object Increment(object numeric, double delta) =>
        numeric is BigInteger n ? n + new BigInteger(delta) : Num((double)numeric + delta);

    // ----- BigInt -----

    public static JsThrow MixError() => TypeError("Cannot mix BigInt and other types, use explicit conversions");

    public static JsThrow RangeError(string message) => new(R.MakeError("RangeError", message));

    /// <summary>The largest BigInt the engine makes, in bits (as V8's kMaxLengthBits, 2^30).</summary>
    public const int MaxBigIntBits = 1 << 30;

    private static object BigIntArithmetic(string op, BigInteger a, BigInteger b)
    {
        switch (op)
        {
            case "-":
                return a - b;
            case "*":
                return a * b;
            case "/":
                return b.IsZero ? throw RangeError("Division by zero") : BigInteger.Divide(a, b);
            case "%":
                return b.IsZero ? throw RangeError("Division by zero") : BigInteger.Remainder(a, b);
            case "**":
                if (b.Sign < 0)
                {
                    throw RangeError("Exponent must be non-negative");
                }

                if (a.IsZero || a.IsOne || b.IsZero)
                {
                    return b.IsZero ? BigInteger.One : a;
                }

                if (a == BigInteger.MinusOne)
                {
                    return b.IsEven ? BigInteger.One : a;
                }

                if (b > MaxBigIntBits || (long)b * (long)a.GetBitLength() > MaxBigIntBits)
                {
                    throw RangeError("Maximum BigInt size exceeded");
                }

                return BigInteger.Pow(a, (int)b);
            case "&":
                return a & b;
            case "|":
                return a | b;
            case "^":
                return a ^ b;
            case "<<":
                return ShiftLeft(a, b);
            case ">>":
                return ShiftLeft(a, -b);
            case ">>>":
                throw TypeError("BigInts have no unsigned right shift, use >> instead");
            default:
                throw new InvalidOperationException(op);
        }
    }

    private static BigInteger ShiftLeft(BigInteger a, BigInteger b)
    {
        if (a.IsZero || b.IsZero)
        {
            return a;
        }

        if (b.Sign > 0)
        {
            return b + a.GetBitLength() > MaxBigIntBits ? throw RangeError("Maximum BigInt size exceeded") : a << (int)b;
        }

        // A right shift rounds toward negative infinity; far enough it leaves 0 or -1.
        return -b >= a.GetBitLength() ? (a.Sign < 0 ? BigInteger.MinusOne : BigInteger.Zero) : a >> (int)-b;
    }

    /// <summary>IsLessThan where one side is a BigInt (the other a primitive after ToPrimitive).</summary>
    private static bool? BigIntLessThan(object lp, object rp)
    {
        if (lp is BigInteger a && rp is BigInteger b)
        {
            return a < b;
        }

        if (lp is BigInteger x && rp is string ys)
        {
            return StringToBigInt(ys) is { } y ? x < y : null;
        }

        if (lp is string xs && rp is BigInteger yb)
        {
            return StringToBigInt(xs) is { } xv ? xv < yb : null;
        }

        if (lp is BigInteger left)
        {
            return CompareBigIntNumber(left, ToNumber(rp)) is { } c ? c < 0 : null;
        }

        return CompareBigIntNumber((BigInteger)rp, ToNumber(lp)) is { } d ? d > 0 : null;
    }

    /// <summary>Compares a BigInt with a Number exactly: the sign of n - d, or null for NaN.</summary>
    public static int? CompareBigIntNumber(BigInteger n, double d)
    {
        if (double.IsNaN(d))
        {
            return null;
        }

        if (double.IsInfinity(d))
        {
            return d > 0 ? -1 : 1;
        }

        var floor = Math.Floor(d);
        var c = n.CompareTo(new BigInteger(floor));
        return c != 0 ? c : floor == d ? 0 : -1;
    }

    /// <summary>StringToBigInt: null where the text is no StringIntegerLiteral.</summary>
    public static BigInteger? StringToBigInt(string text)
    {
        var s = text.Trim(WhiteSpace);
        if (s.Length == 0)
        {
            return BigInteger.Zero;
        }

        var radix = 10;
        var negative = false;
        if (s.Length > 2 && s[0] == '0' && (s[1] | 0x20) is 'x' or 'o' or 'b')
        {
            radix = (s[1] | 0x20) switch { 'x' => 16, 'o' => 8, _ => 2 };
            s = s[2..];
        }
        else if (s[0] is '+' or '-')
        {
            negative = s[0] == '-';
            s = s[1..];
        }

        if (s.Length == 0)
        {
            return null;
        }

        var result = BigInteger.Zero;
        foreach (var c in s)
        {
            var digit = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? (c | 0x20) - 'a' + 10 : 99;
            if (digit >= radix)
            {
                return null;
            }

            result = result * radix + digit;
        }

        return negative ? -result : result;
    }

    /// <summary>ToBigInt (ECMA-262 7.1.13).</summary>
    public static BigInteger ToBigInt(object value) => ToPrimitive(value, "number") switch
    {
        BigInteger n => n,
        bool b => b ? BigInteger.One : BigInteger.Zero,
        string s => StringToBigInt(s) ?? throw SyntaxError($"Cannot convert {s} to a BigInt"),
        double d => throw TypeError($"Cannot convert {NumberToString(d)} to a BigInt"),
        JsSymbol => throw TypeError("Cannot convert a Symbol value to a BigInt"),
        var other => throw TypeError($"Cannot convert {ToString(other)} to a BigInt"),
    };

    /// <summary>NumberToBigInt: a RangeError for a Number that is not an integer.</summary>
    public static BigInteger NumberToBigInt(double d) =>
        double.IsFinite(d) && Math.Truncate(d) == d ? new BigInteger(d)
            : throw RangeError($"The number {NumberToString(d)} cannot be converted to a BigInt because it is not an integer");

    /// <summary>The Number value of a BigInt, rounded to nearest, ties to even.</summary>
    public static double BigIntToNumber(BigInteger value)
    {
        if (value.IsZero)
        {
            return 0;
        }

        var negative = value.Sign < 0;
        var magnitude = BigInteger.Abs(value);
        var bits = (long)magnitude.GetBitLength();
        double result;
        if (bits <= 53)
        {
            result = (double)(ulong)magnitude;
        }
        else if (bits > 1100)
        {
            result = double.PositiveInfinity;
        }
        else
        {
            var shift = (int)(bits - 54);
            var top = (ulong)(magnitude >> shift);
            var sticky = !(magnitude & ((BigInteger.One << shift) - 1)).IsZero;
            var mantissa = top >> 1;
            if ((top & 1) != 0 && (sticky || (mantissa & 1) != 0))
            {
                mantissa++;
            }

            result = Math.ScaleB(mantissa, shift + 1);
        }

        return negative ? -result : result;
    }

    // ----- Calls -----

    public static object Call(object callee, object thisValue, object[] arguments, string description)
    {
        if (callee is not JsFunction function)
        {
            throw TypeError($"{description} is not a function");
        }

        return function.Call(thisValue, arguments);
    }

    public static object CallMember(object target, object key, object[] arguments, string description)
    {
        var callee = GetIndexed(target, key);
        if (callee is not JsFunction function)
        {
            throw TypeError($"{description} is not a function");
        }

        return function.Call(target, arguments);
    }

    public static object Construct(object callee, object[] arguments, string description)
    {
        if (callee is not JsFunction { IsConstructor: true } function)
        {
            throw TypeError($"{description} is not a constructor");
        }

        return function.Construct(arguments, function);
    }

    /// <summary>A regular expression literal's evaluation: a new RegExp object (#1412).</summary>
    public static object RegExpLiteral(string pattern, string flags) => R.RegExpLiteral(pattern, flags);

    // ----- Property descriptors -----

    /// <summary>ToPropertyDescriptor (6.2.6.5): reads the fields in the spec's order through [[HasProperty]] and [[Get]].</summary>
    public static PropertyDescriptor ToPropertyDescriptor(object value)
    {
        if (value is not JsObject d)
        {
            throw TypeError("Property description must be an object: " + ToDisplay(value));
        }

        var result = new PropertyDescriptor();
        if (HasProperty(d, "enumerable"))
        {
            result.Enumerable = ToBoolean(Get(d, "enumerable"));
        }

        if (HasProperty(d, "configurable"))
        {
            result.Configurable = ToBoolean(Get(d, "configurable"));
        }

        if (HasProperty(d, "value"))
        {
            result.Value = Get(d, "value");
            result.HasValue = true;
        }

        if (HasProperty(d, "writable"))
        {
            result.Writable = ToBoolean(Get(d, "writable"));
        }

        if (HasProperty(d, "get"))
        {
            result.Getter = Get(d, "get");
            result.HasGet = true;
            if (result.Getter is not (JsFunction or Undefined))
            {
                throw TypeError("Getter must be a function: " + ToDisplay(result.Getter));
            }
        }

        if (HasProperty(d, "set"))
        {
            result.Setter = Get(d, "set");
            result.HasSet = true;
            if (result.Setter is not (JsFunction or Undefined))
            {
                throw TypeError("Setter must be a function: " + ToDisplay(result.Setter));
            }
        }

        if (result.IsAccessor && result.IsData)
        {
            throw TypeError("Invalid property descriptor. Cannot both specify accessors and a value or writable attribute");
        }

        return result;
    }

    /// <summary>FromPropertyDescriptor (6.2.6.4): only the fields the descriptor has.</summary>
    public static JsObject FromPropertyDescriptor(PropertyDescriptor d)
    {
        var o = new JsObject(R.ObjectPrototype);
        if (d.HasValue)
        {
            Runtime.DefineData(o, "value", d.Value);
        }

        if (d.Writable is { } writable)
        {
            Runtime.DefineData(o, "writable", writable);
        }

        if (d.HasGet)
        {
            Runtime.DefineData(o, "get", d.Getter);
        }

        if (d.HasSet)
        {
            Runtime.DefineData(o, "set", d.Setter);
        }

        if (d.Enumerable is { } enumerable)
        {
            Runtime.DefineData(o, "enumerable", enumerable);
        }

        if (d.Configurable is { } configurable)
        {
            Runtime.DefineData(o, "configurable", configurable);
        }

        return o;
    }

    /// <summary>CreateListFromArrayLike (7.3.18), optionally only property keys (strings and symbols).</summary>
    public static object[] ListFromArrayLike(object value, bool keysOnly = false)
    {
        if (value is not JsObject o)
        {
            throw TypeError("CreateListFromArrayLike called on non-object");
        }

        // LengthOfArrayLike; a list longer than an array can be is a RangeError, as in V8.
        var length = Math.Max(ToIntegerOrInfinity(Get(o, "length")), 0);
        if (length > 10_000_000)
        {
            throw new JsThrow(R.MakeError("RangeError", "Invalid array length"));
        }

        var list = new object[(int)length];
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = Get(o, i.ToString(CultureInfo.InvariantCulture));
            if (keysOnly && list[i] is not (string or JsSymbol))
            {
                throw TypeError($"{ToDisplay(list[i])} is not a valid property name");
            }
        }

        return list;
    }

    public static object Arg(object[] arguments, int index) => index < arguments.Length ? arguments[index] : Undefined.Value;
}
