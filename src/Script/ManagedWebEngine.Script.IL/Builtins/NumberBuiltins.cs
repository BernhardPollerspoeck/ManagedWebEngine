using System.Globalization;
using System.Numerics;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Number and Boolean (ECMAScript 2025, 21.1 and 20.3), with exact toFixed, toExponential and toPrecision.</summary>
internal sealed partial class Realm
{
    private const string RadixDigits = "0123456789abcdefghijklmnopqrstuvwxyz";

    private void SetUpNumberAndBoolean()
    {
        var n = NumberPrototype;
        var ctor = Constructor("Number", 1, n,
            (_, a) => a.Length == 0 ? 0.0 : NumberOf(a[0]),
            (a, nt) => new JsObject(PrototypeFrom(nt, NumberPrototype)) { Internal = a.Length == 0 ? 0.0 : NumberOf(a[0]) });
        // Number(value): ToNumeric, a BigInt becomes its Number value (ECMA-262 21.1.1.1).
        static double NumberOf(object value) => ToNumeric(value) is var numeric && numeric is System.Numerics.BigInteger n ? BigIntToNumber(n) : (double)numeric;
        double ThisNumber(object t, string method) => t switch
        {
            double d => d,
            JsObject { Internal: double d } => d,
            _ => throw TypeError($"Number.prototype.{method} requires that 'this' be a Number"),
        };
        Method(n, "valueOf", 0, (t, _) => ThisNumber(t, "valueOf"));
        Method(n, "toLocaleString", 0, (t, _) => NumberToString(ThisNumber(t, "toLocaleString")));
        Method(n, "toString", 1, (t, a) =>
        {
            var value = ThisNumber(t, "toString");
            var radix = A(a, 0) is Undefined ? 10 : ToIntegerOrInfinity(A(a, 0));
            if (radix is < 2 or > 36)
            {
                throw new JsThrow(MakeError("RangeError", "toString() radix must be between 2 and 36"));
            }

            return radix == 10 || !double.IsFinite(value) || value == 0 ? NumberToString(value) : ToRadixString(value, (int)radix);
        });
        Method(n, "toFixed", 1, (t, a) =>
        {
            var value = ThisNumber(t, "toFixed");
            var digits = ToIntegerOrInfinity(A(a, 0));
            if (digits is < 0 or > 100 || double.IsInfinity(digits))
            {
                throw new JsThrow(MakeError("RangeError", "toFixed() digits argument must be between 0 and 100"));
            }

            return ToFixed(value, (int)digits);
        });
        Method(n, "toExponential", 1, (t, a) =>
        {
            var value = ThisNumber(t, "toExponential");
            var digits = ToIntegerOrInfinity(A(a, 0));
            if (!double.IsFinite(value))
            {
                return NumberToString(value);
            }

            if (digits is < 0 or > 100 || double.IsInfinity(digits))
            {
                throw new JsThrow(MakeError("RangeError", "toExponential() argument must be between 0 and 100"));
            }

            return ToExponential(value, A(a, 0) is Undefined ? null : (int)digits);
        });
        Method(n, "toPrecision", 1, (t, a) =>
        {
            var value = ThisNumber(t, "toPrecision");
            if (A(a, 0) is Undefined)
            {
                return NumberToString(value);
            }

            var precision = ToIntegerOrInfinity(A(a, 0));
            if (!double.IsFinite(value))
            {
                return NumberToString(value);
            }

            if (precision is < 1 or > 100 || double.IsInfinity(precision))
            {
                throw new JsThrow(MakeError("RangeError", "toPrecision() argument must be between 1 and 100"));
            }

            return ToPrecision(value, (int)precision);
        });
        ctor.DefineOwn("MAX_SAFE_INTEGER", new PropertySlot(MaxSafeInteger, PropertyFlags.None));
        ctor.DefineOwn("MIN_SAFE_INTEGER", new PropertySlot(-MaxSafeInteger, PropertyFlags.None));
        ctor.DefineOwn("MAX_VALUE", new PropertySlot(double.MaxValue, PropertyFlags.None));
        ctor.DefineOwn("MIN_VALUE", new PropertySlot(double.Epsilon, PropertyFlags.None));
        ctor.DefineOwn("EPSILON", new PropertySlot(Math.Pow(2, -52), PropertyFlags.None));
        ctor.DefineOwn("NaN", new PropertySlot(double.NaN, PropertyFlags.None));
        ctor.DefineOwn("POSITIVE_INFINITY", new PropertySlot(double.PositiveInfinity, PropertyFlags.None));
        ctor.DefineOwn("NEGATIVE_INFINITY", new PropertySlot(double.NegativeInfinity, PropertyFlags.None));
        Method(ctor, "isNaN", 1, (_, a) => A(a, 0) is double d && double.IsNaN(d));
        Method(ctor, "isFinite", 1, (_, a) => A(a, 0) is double d && double.IsFinite(d));
        Method(ctor, "isInteger", 1, (_, a) => A(a, 0) is double d && double.IsFinite(d) && d == Math.Truncate(d));
        Method(ctor, "isSafeInteger", 1, (_, a) => A(a, 0) is double d && double.IsFinite(d) && d == Math.Truncate(d) && Math.Abs(d) <= MaxSafeInteger);
        ctor.DefineOwn("parseFloat", new PropertySlot(GlobalObject.GetOwn("parseFloat")!.Value, PropertyFlags.Writable | PropertyFlags.Configurable));
        ctor.DefineOwn("parseInt", new PropertySlot(GlobalObject.GetOwn("parseInt")!.Value, PropertyFlags.Writable | PropertyFlags.Configurable));

        var b = BooleanPrototype;
        Constructor("Boolean", 1, b, (_, a) => ToBoolean(A(a, 0)),
            (a, nt) => new JsObject(PrototypeFrom(nt, BooleanPrototype)) { Internal = ToBoolean(A(a, 0)) });
        bool ThisBoolean(object t, string method) => t switch
        {
            bool v => v,
            JsObject { Internal: bool v } => v,
            _ => throw TypeError($"Boolean.prototype.{method} requires that 'this' be a Boolean"),
        };
        Method(b, "toString", 0, (t, _) => ThisBoolean(t, "toString") ? "true" : "false");
        Method(b, "valueOf", 0, (t, _) => ThisBoolean(t, "valueOf"));
    }

    /// <summary>A finite double as an exact fraction numerator / denominator.</summary>
    private static (BigInteger Numerator, BigInteger Denominator) Exact(double value)
    {
        var bits = BitConverter.DoubleToInt64Bits(value);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0)
        {
            exponent = 1;
        }
        else
        {
            mantissa |= 1L << 52;
        }

        exponent -= 1075;
        return exponent >= 0 ? (new BigInteger(mantissa) << exponent, BigInteger.One) : (new BigInteger(mantissa), BigInteger.One << -exponent);
    }

    /// <summary>The integer n nearest to numerator / denominator, the larger one on a tie.</summary>
    private static BigInteger RoundHalfUp(BigInteger numerator, BigInteger denominator)
    {
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        return remainder * 2 >= denominator ? quotient + 1 : quotient;
    }

    /// <summary>Number.prototype.toFixed's string for 0 &lt;= digits &lt;= 100.</summary>
    internal static string ToFixed(double value, int digits)
    {
        if (!double.IsFinite(value))
        {
            return NumberToString(value);
        }

        if (Math.Abs(value) >= 1e21)
        {
            return NumberToString(value);
        }

        var negative = value < 0;
        var (numerator, denominator) = Exact(Math.Abs(value));
        var n = RoundHalfUp(numerator * BigInteger.Pow(10, digits), denominator);
        var text = n.IsZero ? "0" : n.ToString(CultureInfo.InvariantCulture);
        if (digits > 0)
        {
            text = text.PadLeft(digits + 1, '0');
            text = text[..^digits] + "." + text[^digits..];
        }

        return negative && !(n.IsZero && value == 0) ? "-" + text : text;
    }

    /// <summary>The p significant digits of a positive finite value and its decimal exponent e (value is about d.ddd times 10^e).</summary>
    private static (string Digits, int Exponent) Significant(double value, int precision)
    {
        var (numerator, denominator) = Exact(value);
        var e = (int)Math.Floor(Math.Log10(value));
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var k = e - precision + 1;
            BigInteger num = numerator, den = denominator;
            if (k >= 0)
            {
                den *= BigInteger.Pow(10, k);
            }
            else
            {
                num *= BigInteger.Pow(10, -k);
            }

            var n = RoundHalfUp(num, den);
            var text = n.ToString(CultureInfo.InvariantCulture);
            if (text.Length > precision)
            {
                e++;
                continue;
            }

            if (text.Length < precision)
            {
                e--;
                continue;
            }

            return (text, e);
        }

        throw new InvalidOperationException("No significant digits found for " + value.ToString("R", CultureInfo.InvariantCulture));
    }

    /// <summary>The shortest round-trip digits of a positive finite value and its decimal exponent.</summary>
    private static (string Digits, int Exponent) Shortest(double value)
    {
        var shortest = value.ToString("R", CultureInfo.InvariantCulture);
        var ePos = shortest.IndexOf('E');
        var mantissa = ePos >= 0 ? shortest[..ePos] : shortest;
        var exp = ePos >= 0 ? int.Parse(shortest[(ePos + 1)..], CultureInfo.InvariantCulture) : 0;
        var dot = mantissa.IndexOf('.');
        var intPart = dot >= 0 ? mantissa[..dot] : mantissa;
        var all = intPart + (dot >= 0 ? mantissa[(dot + 1)..] : string.Empty);
        var trimmed = all.TrimStart('0');
        var point = intPart.Length + exp - (all.Length - trimmed.Length);
        var digits = trimmed.TrimEnd('0');
        return (digits.Length == 0 ? "0" : digits, point - 1);
    }

    internal static string ToExponential(double value, int? fractionDigits)
    {
        var negative = value < 0;
        value = Math.Abs(value);
        string digits;
        int e;
        if (value == 0)
        {
            digits = new string('0', (fractionDigits ?? 0) + 1);
            e = 0;
        }
        else if (fractionDigits is { } f)
        {
            (digits, e) = Significant(value, f + 1);
        }
        else
        {
            (digits, e) = Shortest(value);
        }

        var text = digits.Length == 1 ? digits : digits[..1] + "." + digits[1..];
        text += "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        return negative ? "-" + text : text;
    }

    internal static string ToPrecision(double value, int precision)
    {
        var negative = value < 0;
        value = Math.Abs(value);
        string digits;
        int e;
        if (value == 0)
        {
            digits = new string('0', precision);
            e = 0;
        }
        else
        {
            (digits, e) = Significant(value, precision);
        }

        string text;
        if (e < -6 || e >= precision)
        {
            text = (digits.Length == 1 ? digits : digits[..1] + "." + digits[1..]) + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        }
        else if (e == precision - 1)
        {
            text = digits;
        }
        else if (e >= 0)
        {
            text = digits[..(e + 1)] + "." + digits[(e + 1)..];
        }
        else
        {
            text = "0." + new string('0', -(e + 1)) + digits;
        }

        return negative ? "-" + text : text;
    }

    /// <summary>A finite non-zero number in radix 2 to 36: the digits V8 gives (DoubleToRadixCString).</summary>
    internal static string ToRadixString(double value, int radix)
    {
        var negative = value < 0;
        value = Math.Abs(value);
        var integer = Math.Floor(value);
        var fraction = value - integer;
        var delta = Math.Max(0.5 * (Math.BitIncrement(value) - value), Math.BitIncrement(0.0));
        var fractionDigits = new StringBuilder();
        if (fraction >= delta)
        {
            do
            {
                fraction *= radix;
                delta *= radix;
                var digit = (int)fraction;
                fractionDigits.Append(RadixDigits[digit]);
                fraction -= digit;
                if ((fraction > 0.5 || (fraction == 0.5 && (digit & 1) == 1)) && fraction + delta > 1)
                {
                    // Round up: carry through the digits written so far, into the integer part past the first one.
                    while (true)
                    {
                        if (fractionDigits.Length == 0)
                        {
                            integer += 1;
                            break;
                        }

                        var last = RadixDigits.IndexOf(fractionDigits[^1], StringComparison.Ordinal);
                        fractionDigits.Length--;
                        if (last + 1 < radix)
                        {
                            fractionDigits.Append(RadixDigits[last + 1]);
                            break;
                        }
                    }

                    break;
                }
            }
            while (fraction >= delta);
        }

        var integerDigits = new StringBuilder();
        while (integer / radix >= 9007199254740992.0)
        {
            integer /= radix;
            integerDigits.Insert(0, '0');
        }

        do
        {
            var remainder = integer % radix;
            integerDigits.Insert(0, RadixDigits[(int)remainder]);
            integer = (integer - remainder) / radix;
        }
        while (integer > 0);

        var text = fractionDigits.Length > 0 ? integerDigits + "." + fractionDigits : integerDigits.ToString();
        return negative ? "-" + text : text;
    }
}
