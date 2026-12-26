using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Uint8Array to and from Base64 and hex (the ArrayBuffer base64 proposal, stage 4): Uint8Array.fromBase64 and fromHex,
/// Uint8Array.prototype.toBase64, toHex, setFromBase64 and setFromHex.
/// </summary>
internal sealed partial class Realm
{
    private const string Base64Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    private void SetUpUint8ArrayBase64()
    {
        var (ctor, p) = _typedArrays[ElementKind.Uint8];
        Method(ctor, "fromBase64", 1, (_, a) =>
        {
            var text = A(a, 0) as string ?? throw TypeError($"{ToDisplay(A(a, 0))} is not a string");
            var options = Base64Options(A(a, 1));
            var alphabet = Alphabet(options);
            var lastChunkHandling = LastChunkHandling(options);
            var (_, bytes, error) = FromBase64(text, alphabet, lastChunkHandling, long.MaxValue);
            return error is not null ? throw new JsThrow(MakeError("SyntaxError", error)) : NewUint8Array(bytes);
        });
        Method(ctor, "fromHex", 1, (_, a) =>
        {
            var text = A(a, 0) as string ?? throw TypeError($"{ToDisplay(A(a, 0))} is not a string");
            var (_, bytes, error) = FromHex(text, long.MaxValue);
            return error is not null ? throw new JsThrow(MakeError("SyntaxError", error)) : NewUint8Array(bytes);
        });
        Method(p, "toBase64", 0, (t, a) =>
        {
            var typed = ThisUint8Array(t, "toBase64");
            var options = Base64Options(A(a, 0));
            var alphabet = Alphabet(options);
            var omitPadding = ToBoolean(options is null ? Undefined.Value : Get(options, "omitPadding"));
            var text = Convert.ToBase64String(EncodableBytes(InBounds(typed, "toBase64"), (typed.Length + 2L) / 3 * 4));
            if (omitPadding)
            {
                text = text.TrimEnd('=');
            }

            return alphabet == "base64url" ? text.Replace('+', '-').Replace('/', '_') : text;
        });
        Method(p, "toHex", 0, (t, _) =>
        {
            var typed = InBounds(ThisUint8Array(t, "toHex"), "toHex");
            return Convert.ToHexStringLower(EncodableBytes(typed, 2L * typed.Length));
        });
        Method(p, "setFromBase64", 1, (t, a) =>
        {
            var into = ThisUint8Array(t, "setFromBase64");
            var text = A(a, 0) as string ?? throw TypeError($"{ToDisplay(A(a, 0))} is not a string");
            var options = Base64Options(A(a, 1));
            var alphabet = Alphabet(options);
            var lastChunkHandling = LastChunkHandling(options);
            InBounds(into, "setFromBase64");
            var (read, bytes, error) = FromBase64(text, alphabet, lastChunkHandling, into.Length);
            return SetBytes(into, read, bytes, error);
        });
        Method(p, "setFromHex", 1, (t, a) =>
        {
            var into = ThisUint8Array(t, "setFromHex");
            var text = A(a, 0) as string ?? throw TypeError($"{ToDisplay(A(a, 0))} is not a string");
            InBounds(into, "setFromHex");
            var (read, bytes, error) = FromHex(text, into.Length);
            return SetBytes(into, read, bytes, error);
        });
    }

    private JsTypedArray NewUint8Array(List<byte> bytes)
    {
        var (_, prototype) = _typedArrays[ElementKind.Uint8];
        var typed = AllocateTypedArray(ElementKind.Uint8, prototype, bytes.Count);
        bytes.CopyTo(typed.Buffer.Data, typed.ByteOffset);
        return typed;
    }

    /// <summary>Writes the decoded bytes (also those before an error), then throws the error or answers { read, written }.</summary>
    private JsObject SetBytes(JsTypedArray into, int read, List<byte> bytes, string? error)
    {
        bytes.CopyTo(into.Buffer.Data, into.ByteOffset);
        if (error is not null)
        {
            throw new JsThrow(MakeError("SyntaxError", error));
        }

        var result = new JsObject(ObjectPrototype);
        CreateData(result, "read", (double)read);
        CreateData(result, "written", (double)bytes.Count);
        return result;
    }

    /// <summary>ValidateUint8Array.</summary>
    private static JsTypedArray ThisUint8Array(object t, string method) =>
        t is JsTypedArray { Kind: ElementKind.Uint8 } typed
            ? typed
            : throw TypeError($"Method Uint8Array.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

    /// <summary>The array itself, after its options were read: a detached or out-of-bounds array is a TypeError.</summary>
    private static JsTypedArray InBounds(JsTypedArray typed, string method) =>
        typed.IsOutOfBounds
            ? throw TypeError($"Cannot perform Uint8Array.prototype.{method} on a detached or out-of-bounds TypedArray")
            : typed;

    /// <summary>
    /// GetUint8ArrayBytes for an encoding into a string of the given length: beyond the longest string a RangeError (as
    /// String.prototype.repeat), else the copy and the string are charged to the realm's memory budget before they exist.
    /// </summary>
    private byte[] EncodableBytes(JsTypedArray typed, long stringLength)
    {
        if (stringLength > (1 << 29) - 24)
        {
            throw new JsThrow(MakeError("RangeError", "Invalid string length"));
        }

        ChargeAllocation(typed.Length + 2 * stringLength);
        return typed.Buffer.Data.AsSpan(typed.ByteOffset, typed.Length).ToArray();
    }

    /// <summary>GetOptionsObject: undefined is no options (null here), an object is the options, anything else a TypeError.</summary>
    private static JsObject? Base64Options(object options) =>
        options is Undefined ? null : options as JsObject ?? throw TypeError($"{ToDisplay(options)} is not an object");

    private static string Alphabet(JsObject? options) => (options is null ? Undefined.Value : Get(options, "alphabet")) switch
    {
        Undefined => "base64",
        "base64" => "base64",
        "base64url" => "base64url",
        var other => throw TypeError($"{ToDisplay(other)} is not a valid alphabet"),
    };

    private static string LastChunkHandling(JsObject? options) => (options is null ? Undefined.Value : Get(options, "lastChunkHandling")) switch
    {
        Undefined => "loose",
        "loose" => "loose",
        "strict" => "strict",
        "stop-before-partial" => "stop-before-partial",
        var other => throw TypeError($"{ToDisplay(other)} is not a valid lastChunkHandling"),
    };

    private static int SkipAsciiWhitespace(string text, int index)
    {
        while (index < text.Length && text[index] is '\t' or '\n' or '\f' or '\r' or ' ')
        {
            index++;
        }

        return index;
    }

    /// <summary>FromBase64: the bytes decoded up to an error or to maxLength, the characters read, and the error, if any.</summary>
    private static (int Read, List<byte> Bytes, string? Error) FromBase64(string text, string alphabet, string lastChunkHandling, long maxLength)
    {
        var bytes = new List<byte>();
        if (maxLength == 0)
        {
            return (0, bytes, null);
        }

        var read = 0;
        var chunk = new int[4];
        var chunkLength = 0;
        var index = 0;
        const string invalid = "The string to be decoded is not correctly encoded.";
        while (true)
        {
            index = SkipAsciiWhitespace(text, index);
            if (index == text.Length)
            {
                if (chunkLength > 0)
                {
                    if (lastChunkHandling == "stop-before-partial")
                    {
                        return (read, bytes, null);
                    }

                    if (lastChunkHandling == "strict" || chunkLength == 1)
                    {
                        return (read, bytes, invalid);
                    }

                    DecodeFinalChunk(chunk, chunkLength, false, bytes);
                }

                return (text.Length, bytes, null);
            }

            var c = text[index++];
            if (c == '=')
            {
                if (chunkLength < 2)
                {
                    return (read, bytes, invalid);
                }

                index = SkipAsciiWhitespace(text, index);
                if (chunkLength == 2)
                {
                    if (index == text.Length)
                    {
                        return (read, bytes, lastChunkHandling == "stop-before-partial" ? null : invalid);
                    }

                    if (text[index] == '=')
                    {
                        index = SkipAsciiWhitespace(text, index + 1);
                    }
                }

                if (index < text.Length)
                {
                    return (read, bytes, invalid);
                }

                return DecodeFinalChunk(chunk, chunkLength, lastChunkHandling == "strict", bytes)
                    ? (text.Length, bytes, null)
                    : (read, bytes, invalid);
            }

            if (alphabet == "base64url")
            {
                if (c is '+' or '/')
                {
                    return (read, bytes, invalid);
                }

                c = c switch { '-' => '+', '_' => '/', _ => c };
            }

            var digit = Base64Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (digit < 0)
            {
                return (read, bytes, invalid);
            }

            var remaining = maxLength - bytes.Count;
            if ((remaining == 1 && chunkLength == 2) || (remaining == 2 && chunkLength == 3))
            {
                return (read, bytes, null);
            }

            chunk[chunkLength++] = digit;
            if (chunkLength == 4)
            {
                var bits = (chunk[0] << 18) | (chunk[1] << 12) | (chunk[2] << 6) | chunk[3];
                bytes.Add((byte)(bits >> 16));
                bytes.Add((byte)(bits >> 8));
                bytes.Add((byte)bits);
                chunkLength = 0;
                read = index;
                if (bytes.Count == maxLength)
                {
                    return (read, bytes, null);
                }
            }
        }
    }

    /// <summary>DecodeFinalBase64Chunk of 2 or 3 characters; false when the extra bits are not zero and that is an error.</summary>
    private static bool DecodeFinalChunk(int[] chunk, int chunkLength, bool throwOnExtraBits, List<byte> bytes)
    {
        var bits = (chunk[0] << 18) | (chunk[1] << 12) | (chunkLength == 3 ? chunk[2] << 6 : 0);
        if (throwOnExtraBits && (chunkLength == 2 ? (bits & 0xFFFF) : (bits & 0xFF)) != 0)
        {
            return false;
        }

        bytes.Add((byte)(bits >> 16));
        if (chunkLength == 3)
        {
            bytes.Add((byte)(bits >> 8));
        }

        return true;
    }

    /// <summary>FromHex: the bytes decoded up to an error or to maxLength, the characters read, and the error, if any.</summary>
    private static (int Read, List<byte> Bytes, string? Error) FromHex(string text, long maxLength)
    {
        var bytes = new List<byte>();
        if (text.Length % 2 != 0)
        {
            return (0, bytes, "Input string must contain hex characters in even length");
        }

        var read = 0;
        while (read < text.Length && bytes.Count < maxLength)
        {
            if (!char.IsAsciiHexDigit(text[read]) || !char.IsAsciiHexDigit(text[read + 1]))
            {
                return (read, bytes, "Input string must contain hex characters");
            }

            bytes.Add(byte.Parse(text.AsSpan(read, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
            read += 2;
        }

        return (read, bytes, null);
    }
}
