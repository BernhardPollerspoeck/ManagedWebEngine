using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The function properties of the global object (ECMAScript 2025, 19.2) and Annex B's escape and unescape.</summary>
internal sealed partial class Realm
{
    private const string UriReserved = ";/?:@&=+$,";
    private const string UriUnescaped = "-_.!~*'()";

    private void SetUpGlobalFunctions()
    {
        var g = GlobalObject;
        Method(g, "isNaN", 1, (_, a) => double.IsNaN(ToNumber(A(a, 0))));
        Method(g, "isFinite", 1, (_, a) => double.IsFinite(ToNumber(A(a, 0))));
        Method(g, "parseFloat", 1, (_, a) => ParseFloat(Operations.ToString(A(a, 0))));
        Method(g, "parseInt", 2, (_, a) => ParseInt(Operations.ToString(A(a, 0)), A(a, 1)));
        Method(g, "encodeURI", 1, (_, a) => Encode(Operations.ToString(A(a, 0)), UriReserved + UriUnescaped + "#"));
        Method(g, "encodeURIComponent", 1, (_, a) => Encode(Operations.ToString(A(a, 0)), UriUnescaped));
        Method(g, "decodeURI", 1, (_, a) => Decode(Operations.ToString(A(a, 0)), UriReserved + "#"));
        Method(g, "decodeURIComponent", 1, (_, a) => Decode(Operations.ToString(A(a, 0)), string.Empty));
        Method(g, "escape", 1, (_, a) =>
        {
            var s = Operations.ToString(A(a, 0));
            var builder = new StringBuilder();
            foreach (var c in s)
            {
                if (char.IsAsciiLetterOrDigit(c) || "@*_+-./".Contains(c))
                {
                    builder.Append(c);
                }
                else if (c < 256)
                {
                    builder.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                }
                else
                {
                    builder.Append("%u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                }
            }

            return builder.ToString();
        });
        Method(g, "unescape", 1, (_, a) =>
        {
            var s = Operations.ToString(A(a, 0));
            var builder = new StringBuilder();
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '%')
                {
                    if (i + 6 <= s.Length && s[i + 1] == 'u' && IsHex(s, i + 2, 4))
                    {
                        builder.Append((char)int.Parse(s.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                        i += 5;
                        continue;
                    }

                    if (i + 3 <= s.Length && IsHex(s, i + 1, 2))
                    {
                        builder.Append((char)int.Parse(s.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                        i += 2;
                        continue;
                    }
                }

                builder.Append(s[i]);
            }

            return builder.ToString();
        });
    }

    private static bool IsHex(string s, int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            if (!char.IsAsciiHexDigit(s[i]))
            {
                return false;
            }
        }

        return true;
    }

    private JsThrow UriError() => new(MakeError("URIError", "URI malformed"));

    /// <summary>Encode (19.2.6.5): UTF-8 percent-encoding of everything outside the unescaped set; a lone surrogate throws.</summary>
    private string Encode(string s, string extraUnescaped)
    {
        var builder = new StringBuilder();
        Span<byte> bytes = stackalloc byte[4];
        for (var k = 0; k < s.Length; k++)
        {
            var c = s[k];
            if (char.IsAsciiLetterOrDigit(c) || extraUnescaped.Contains(c))
            {
                builder.Append(c);
                continue;
            }

            int codePoint;
            if (char.IsHighSurrogate(c) && k + 1 < s.Length && char.IsLowSurrogate(s[k + 1]))
            {
                codePoint = char.ConvertToUtf32(c, s[++k]);
            }
            else if (char.IsSurrogate(c))
            {
                throw UriError();
            }
            else
            {
                codePoint = c;
            }

            var length = new Rune(codePoint).EncodeToUtf8(bytes);
            for (var i = 0; i < length; i++)
            {
                builder.Append('%').Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>Decode (19.2.6.6): percent-encoded UTF-8; escapes of characters in the reserved set stay as they are.</summary>
    private string Decode(string s, string reserved)
    {
        var builder = new StringBuilder();
        for (var k = 0; k < s.Length; k++)
        {
            if (s[k] != '%')
            {
                builder.Append(s[k]);
                continue;
            }

            var start = k;
            var b = ReadEscapedByte(s, k);
            k += 2;
            if (b < 0x80)
            {
                var c = (char)b;
                if (reserved.Contains(c))
                {
                    builder.Append(s, start, 3);
                }
                else
                {
                    builder.Append(c);
                }

                continue;
            }

            var n = (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : (b & 0xF8) == 0xF0 ? 4 : 0;
            if (n == 0)
            {
                throw UriError();
            }

            var octets = new byte[n];
            octets[0] = (byte)b;
            for (var j = 1; j < n; j++)
            {
                k++;
                if (k >= s.Length || s[k] != '%')
                {
                    throw UriError();
                }

                var continuation = ReadEscapedByte(s, k);
                if ((continuation & 0xC0) != 0x80)
                {
                    throw UriError();
                }

                octets[j] = (byte)continuation;
                k += 2;
            }

            if (Rune.DecodeFromUtf8(octets, out var rune, out var consumed) != System.Buffers.OperationStatus.Done || consumed != n)
            {
                throw UriError();
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private int ReadEscapedByte(string s, int k)
    {
        if (k + 2 >= s.Length || !IsHex(s, k + 1, 2))
        {
            throw UriError();
        }

        return int.Parse(s.AsSpan(k + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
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
