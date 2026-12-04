using System.Globalization;
using System.Numerics;

namespace ManagedWebEngine.Wasm.Text;

/// <summary>The number literals of the text format: integers with range checks, and floats rounded to nearest even.</summary>
public static class WatNumbers
{
    internal static bool TryParseHexNat(string digits, out ulong value)
    {
        value = 0;
        if (!TryParseNat(digits, true, out var big) || big > ulong.MaxValue)
        {
            return false;
        }

        value = (ulong)big;
        return true;
    }

    /// <summary>Digits with single underscores between them (no sign, no prefix).</summary>
    private static bool TryParseNat(string digits, bool hex, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (digits.Length == 0 || digits[0] == '_' || digits[^1] == '_')
        {
            return false;
        }

        var radix = hex ? 16 : 10;
        for (var i = 0; i < digits.Length; i++)
        {
            var c = digits[i];
            if (c == '_')
            {
                if (digits[i - 1] == '_')
                {
                    return false;
                }
                continue;
            }

            int d;
            if (c is >= '0' and <= '9')
            {
                d = c - '0';
            }
            else if (hex && c is >= 'a' and <= 'f')
            {
                d = c - 'a' + 10;
            }
            else if (hex && c is >= 'A' and <= 'F')
            {
                d = c - 'A' + 10;
            }
            else
            {
                return false;
            }

            value = value * radix + d;
        }

        return true;
    }

    /// <summary>An unsigned literal (uN): no sign, decimal or 0x hex.</summary>
    public static bool TryParseUnsigned(string text, int bits, out ulong value)
    {
        value = 0;
        if (text.Length == 0 || text[0] is '+' or '-')
        {
            return false;
        }

        if (!TryParseMagnitude(text, out var big) || big >= BigInteger.One << bits)
        {
            return false;
        }

        value = (ulong)big;
        return true;
    }

    private static bool TryParseMagnitude(string text, out BigInteger value) =>
        text.StartsWith("0x", StringComparison.Ordinal)
            ? TryParseNat(text[2..], true, out value)
            : TryParseNat(text, false, out value);

    /// <summary>An integer literal of an iN instruction: uN, or a signed sN; the result is its two's complement bits.</summary>
    public static bool TryParseInteger(string text, int bits, out ulong value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        var sign = text[0] is '+' or '-';
        var negative = text[0] == '-';
        if (!TryParseMagnitude(sign ? text[1..] : text, out var big))
        {
            return false;
        }

        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        if (!sign)
        {
            if (big >= BigInteger.One << bits)
            {
                return false;
            }

            value = (ulong)big;
            return true;
        }

        if (negative ? big > BigInteger.One << (bits - 1) : big >= BigInteger.One << (bits - 1))
        {
            return false;
        }

        var signed = negative ? -big : big;
        value = (ulong)(signed & mask);
        return true;
    }

    public static bool TryParseF32(string text, out uint bits)
    {
        bits = 0;
        if (!TryParseFloat(text, 8, 23, out var raw))
        {
            return false;
        }

        bits = (uint)raw;
        return true;
    }

    public static bool TryParseF64(string text, out ulong bits) => TryParseFloat(text, 11, 52, out bits);

    private static bool TryParseFloat(string text, int exponentBits, int mantissaBits, out ulong bits)
    {
        bits = 0;
        if (text.Length == 0)
        {
            return false;
        }

        var negative = text[0] == '-';
        var body = text[0] is '+' or '-' ? text[1..] : text;
        var signBit = negative ? 1UL << (exponentBits + mantissaBits) : 0;
        var exponentMask = (1UL << exponentBits) - 1;
        if (body == "inf")
        {
            bits = signBit | exponentMask << mantissaBits;
            return true;
        }

        if (body == "nan")
        {
            bits = signBit | exponentMask << mantissaBits | 1UL << (mantissaBits - 1);
            return true;
        }

        if (body.StartsWith("nan:0x", StringComparison.Ordinal))
        {
            if (!TryParseNat(body[6..], true, out var payload) || payload < 1 || payload >= BigInteger.One << mantissaBits)
            {
                return false;
            }

            bits = signBit | exponentMask << mantissaBits | (ulong)payload;
            return true;
        }

        BigInteger significand;
        int exponent2;
        if (body.StartsWith("0x", StringComparison.Ordinal))
        {
            if (!TryParseHexFloat(body[2..], out significand, out exponent2))
            {
                return false;
            }
        }
        else
        {
            if (!TryParseDecimalFloat(body, exponentBits, mantissaBits, out var magnitude))
            {
                return false;
            }

            bits = signBit | magnitude;
            return true;
        }

        if (!Round(significand, exponent2, exponentBits, mantissaBits, out var mag))
        {
            return false;
        }

        bits = signBit | mag;
        return true;
    }

    private static bool SplitFloat(string body, bool hex, out string integer, out string fraction, out string? exponent)
    {
        integer = fraction = "";
        exponent = null;
        var expChars = hex ? "pP" : "eE";
        var expAt = body.IndexOfAny(expChars.ToCharArray());
        var mantissa = expAt >= 0 ? body[..expAt] : body;
        if (expAt >= 0)
        {
            exponent = body[(expAt + 1)..];
        }

        var dot = mantissa.IndexOf('.');
        integer = dot >= 0 ? mantissa[..dot] : mantissa;
        fraction = dot >= 0 ? mantissa[(dot + 1)..] : "";
        if (!TryParseNat(integer, hex, out _))
        {
            return false;
        }

        if (fraction.Length > 0 && !TryParseNat(fraction, hex, out _))
        {
            return false;
        }

        if (exponent != null)
        {
            var e = exponent.Length > 0 && exponent[0] is '+' or '-' ? exponent[1..] : exponent;
            if (!TryParseNat(e, false, out _))
            {
                return false;
            }
        }

        return true;
    }

    private static BigInteger ParseExponent(string? exponent)
    {
        if (exponent == null)
        {
            return 0;
        }

        var negative = exponent[0] == '-';
        TryParseNat(exponent[0] is '+' or '-' ? exponent[1..] : exponent, false, out var e);
        return negative ? -e : e;
    }

    private static bool TryParseHexFloat(string body, out BigInteger significand, out int exponent2)
    {
        significand = 0;
        exponent2 = 0;
        if (!SplitFloat(body, true, out var integer, out var fraction, out var exponent))
        {
            return false;
        }

        TryParseNat(integer + (fraction.Length > 0 ? "_" + fraction : ""), true, out significand);
        var fractionDigits = fraction.Replace("_", "", StringComparison.Ordinal).Length;
        var e = ParseExponent(exponent) - 4 * fractionDigits;
        exponent2 = (int)BigInteger.Clamp(e, -100000, 100000);
        return true;
    }

    private static bool TryParseDecimalFloat(string body, int exponentBits, int mantissaBits, out ulong magnitude)
    {
        magnitude = 0;
        if (!SplitFloat(body, false, out var integer, out var fraction, out var exponent))
        {
            return false;
        }

        TryParseNat(integer + (fraction.Length > 0 ? "_" + fraction : ""), false, out var digits);
        var fractionDigits = fraction.Replace("_", "", StringComparison.Ordinal).Length;
        var e10 = ParseExponent(exponent) - fractionDigits;
        if (digits.IsZero)
        {
            return true;
        }

        if (e10 > 400)
        {
            return false;
        }

        if (e10 < -400 - digits.ToString(CultureInfo.InvariantCulture).Length)
        {
            return true;
        }

        var e = (int)e10;
        if (e >= 0)
        {
            return Round(digits * BigInteger.Pow(10, e), 0, exponentBits, mantissaBits, out magnitude);
        }

        // value = digits / 10^-e: scale so the quotient has enough bits, keep the remainder as a sticky bit.
        var divisor = BigInteger.Pow(10, -e);
        var shift = (int)Math.Max(0, divisor.GetBitLength() - digits.GetBitLength() + mantissaBits + 3 + 1100);
        var quotient = BigInteger.DivRem(digits << shift, divisor, out var remainder);
        if (!remainder.IsZero)
        {
            quotient = (quotient << 1) | 1;
            shift++;
        }

        return Round(quotient, -shift, exponentBits, mantissaBits, out magnitude);
    }

    /// <summary>Rounds significand * 2^exponent2 to the format (round to nearest, ties to even); false on overflow.</summary>
    private static bool Round(BigInteger significand, int exponent2, int exponentBits, int mantissaBits, out ulong magnitude)
    {
        magnitude = 0;
        if (significand.IsZero)
        {
            return true;
        }

        var bias = (1 << (exponentBits - 1)) - 1;
        var length = (int)significand.GetBitLength();
        // The unbiased exponent of the leading bit.
        var top = length - 1 + exponent2;
        var minExponent = 1 - bias;
        // The number of fraction bits kept: mantissaBits below the leading bit, fewer for subnormals.
        var lowestKept = top >= minExponent ? top - mantissaBits : minExponent - mantissaBits;
        var drop = lowestKept - exponent2;
        BigInteger kept;
        if (drop > 0)
        {
            kept = significand >> drop;
            var rest = significand - (kept << drop);
            var half = BigInteger.One << (drop - 1);
            if (rest > half || (rest == half && !kept.IsEven))
            {
                kept += 1;
            }
        }
        else
        {
            kept = significand << -drop;
        }

        // kept * 2^lowestKept; normalise after a carry.
        if (kept.GetBitLength() > mantissaBits + 1)
        {
            kept >>= 1;
            lowestKept++;
        }

        var leading = (int)kept.GetBitLength() - 1 + lowestKept;
        if (kept.GetBitLength() <= mantissaBits)
        {
            // Subnormal (or zero).
            magnitude = (ulong)kept;
            return true;
        }

        var biased = leading + bias;
        if (biased >= (1 << exponentBits) - 1)
        {
            return false;
        }

        magnitude = (ulong)biased << mantissaBits | (ulong)(kept & ((BigInteger.One << mantissaBits) - 1));
        return true;
    }
}
