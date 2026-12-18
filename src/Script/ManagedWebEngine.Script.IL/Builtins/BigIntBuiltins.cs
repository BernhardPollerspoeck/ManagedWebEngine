using System.Numerics;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>BigInt (ECMAScript 2025, 21.2): the constructor, asIntN and asUintN, and its prototype; values are <see cref="BigInteger"/>.</summary>
internal sealed partial class Realm
{
    public JsObject BigIntPrototype { get; private set; } = null!;

    private void SetUpBigInt()
    {
        var p = BigIntPrototype = new JsObject(ObjectPrototype);
        var ctor = Constructor("BigInt", 1, p, (_, a) =>
        {
            var primitive = ToPrimitive(A(a, 0), "number");
            return primitive is double d ? NumberToBigInt(d) : ToBigInt(primitive);
        }, (_, _) => throw TypeError("BigInt is not a constructor"));
        Method(ctor, "asIntN", 2, (_, a) =>
        {
            var bits = ToIndex(A(a, 0));
            var value = ToBigInt(A(a, 1));
            if (bits == 0)
            {
                return BigInteger.Zero;
            }

            // A value that fits in bits - 1 bits (plus sign) stays as it is.
            if (value.GetBitLength() < bits)
            {
                return value;
            }

            var modulus = BigInteger.One << (int)bits;
            var result = BigInteger.Remainder(value, modulus);
            if (result.Sign < 0)
            {
                result += modulus;
            }

            return result >= modulus >> 1 ? result - modulus : result;
        });
        Method(ctor, "asUintN", 2, (_, a) =>
        {
            var bits = ToIndex(A(a, 0));
            var value = ToBigInt(A(a, 1));
            if (bits == 0)
            {
                return BigInteger.Zero;
            }

            if (value.Sign >= 0 && value.GetBitLength() <= bits)
            {
                return value;
            }

            if (bits > MaxBigIntBits)
            {
                throw RangeError("Maximum BigInt size exceeded");
            }

            var modulus = BigInteger.One << (int)bits;
            var result = BigInteger.Remainder(value, modulus);
            return result.Sign < 0 ? result + modulus : result;
        });

        BigInteger ThisBigInt(object t, string method) => t switch
        {
            BigInteger n => n,
            JsObject { Internal: BigInteger n } => n,
            _ => throw TypeError($"BigInt.prototype.{method} requires that 'this' be a BigInt"),
        };

        Method(p, "toString", 0, (t, a) =>
        {
            var value = ThisBigInt(t, "toString");
            var radix = A(a, 0) is Undefined ? 10 : ToIntegerOrInfinity(A(a, 0));
            if (radix is < 2 or > 36)
            {
                throw RangeError("toString() radix must be between 2 and 36");
            }

            return BigIntToRadix(value, (int)radix);
        });
        Method(p, "toLocaleString", 0, (t, _) => Operations.ToString(ThisBigInt(t, "toLocaleString")));
        Method(p, "valueOf", 0, (t, _) => ThisBigInt(t, "valueOf"));
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("BigInt", PropertyFlags.Configurable));
    }

    /// <summary>ToIndex (ECMA-262 7.1.22): an integer from 0 to 2^53 - 1, else a RangeError.</summary>
    private static double ToIndex(object value)
    {
        var integer = ToIntegerOrInfinity(value);
        return integer is < 0 or > 9007199254740991 ? throw RangeError("Invalid index") : integer;
    }

    private static string BigIntToRadix(BigInteger value, int radix)
    {
        if (radix == 10 || value.IsZero)
        {
            return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var negative = value.Sign < 0;
        var magnitude = BigInteger.Abs(value);
        var digits = new StringBuilder();
        while (!magnitude.IsZero)
        {
            magnitude = BigInteger.DivRem(magnitude, radix, out var remainder);
            digits.Insert(0, RadixDigits[(int)remainder]);
        }

        return negative ? "-" + digits : digits.ToString();
    }
}
