using System.Buffers.Binary;
using System.Text;

namespace ManagedWebEngine.Auth;

/// <summary>
/// The CBOR (RFC 8949) WebAuthn needs: unsigned and negative integers, byte and text strings, arrays, maps, false, true and
/// null, definite lengths only. Decoded values are <see cref="long"/>, <see cref="byte"/>[], <see cref="string"/>,
/// <see cref="bool"/>, null, <see cref="List{T}"/> of values and <see cref="CborMap"/>. The writer writes a map's entries
/// in the order given (the caller gives CTAP2's canonical order: shorter keys first).
/// </summary>
public static class Cbor
{
    /// <summary>Encodes a value of the types above (int is written as an integer, any IEnumerable of values as an array).</summary>
    public static byte[] Encode(object? value)
    {
        var output = new List<byte>();
        Write(output, value);
        return [.. output];
    }

    /// <summary>Decodes the first value of <paramref name="data"/>; <paramref name="length"/> is the number of bytes it took.</summary>
    public static object? Decode(ReadOnlySpan<byte> data, out int length)
    {
        var position = 0;
        var value = Read(data, ref position, 0);
        length = position;
        return value;
    }

    /// <summary>Decodes <paramref name="data"/>, which must hold exactly one value.</summary>
    public static object? Decode(ReadOnlySpan<byte> data)
    {
        var value = Decode(data, out var length);
        return length == data.Length ? value : throw new FormatException("Data after the CBOR value.");
    }

    private static void Write(List<byte> output, object? value)
    {
        switch (value)
        {
            case null:
                output.Add(0xf6);
                break;
            case bool flag:
                output.Add(flag ? (byte)0xf5 : (byte)0xf4);
                break;
            case int or long:
                var number = Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
                Head(output, number >= 0 ? 0 : 1, number >= 0 ? (ulong)number : (ulong)(-1 - number));
                break;
            case byte[] bytes:
                Head(output, 2, (ulong)bytes.Length);
                output.AddRange(bytes);
                break;
            case string text:
                var utf8 = Encoding.UTF8.GetBytes(text);
                Head(output, 3, (ulong)utf8.Length);
                output.AddRange(utf8);
                break;
            case CborMap map:
                Head(output, 5, (ulong)map.Count);
                foreach (var (key, item) in map)
                {
                    Write(output, key);
                    Write(output, item);
                }

                break;
            case System.Collections.IEnumerable list:
                var items = list.Cast<object?>().ToList();
                Head(output, 4, (ulong)items.Count);
                foreach (var item in items)
                {
                    Write(output, item);
                }

                break;
            default:
                throw new ArgumentException($"CBOR cannot encode a {value.GetType().Name}.", nameof(value));
        }
    }

    private static void Head(List<byte> output, int major, ulong argument)
    {
        var type = (byte)(major << 5);
        if (argument < 24)
        {
            output.Add((byte)(type | (byte)argument));
        }
        else if (argument <= byte.MaxValue)
        {
            output.Add((byte)(type | 24));
            output.Add((byte)argument);
        }
        else if (argument <= ushort.MaxValue)
        {
            output.Add((byte)(type | 25));
            output.Add((byte)(argument >> 8));
            output.Add((byte)argument);
        }
        else if (argument <= uint.MaxValue)
        {
            output.Add((byte)(type | 26));
            for (var shift = 24; shift >= 0; shift -= 8)
            {
                output.Add((byte)(argument >> shift));
            }
        }
        else
        {
            output.Add((byte)(type | 27));
            for (var shift = 56; shift >= 0; shift -= 8)
            {
                output.Add((byte)(argument >> shift));
            }
        }
    }

    private static object? Read(ReadOnlySpan<byte> data, ref int position, int depth)
    {
        if (depth > 16)
        {
            throw new FormatException("CBOR nested too deeply.");
        }

        var initial = Take(data, ref position, 1)[0];
        var major = initial >> 5;
        var info = initial & 0x1f;
        if (major == 7)
        {
            return info switch
            {
                20 => false,
                21 => true,
                22 => null,
                _ => throw new FormatException($"Unsupported CBOR simple value {info}."),
            };
        }

        ulong argument = info switch
        {
            < 24 => (ulong)info,
            24 => Take(data, ref position, 1)[0],
            25 => BinaryPrimitives.ReadUInt16BigEndian(Take(data, ref position, 2)),
            26 => BinaryPrimitives.ReadUInt32BigEndian(Take(data, ref position, 4)),
            27 => BinaryPrimitives.ReadUInt64BigEndian(Take(data, ref position, 8)),
            _ => throw new FormatException("Indefinite lengths are not supported."),
        };
        switch (major)
        {
            case 0:
                return argument <= long.MaxValue ? (long)argument : throw new FormatException("CBOR integer too large.");
            case 1:
                return argument <= long.MaxValue ? -1 - (long)argument : throw new FormatException("CBOR integer too small.");
            case 2:
                return Take(data, ref position, Length(argument)).ToArray();
            case 3:
                return Encoding.UTF8.GetString(Take(data, ref position, Length(argument)));
            case 4:
                var list = new List<object?>();
                for (var count = Length(argument); count > 0; count--)
                {
                    list.Add(Read(data, ref position, depth + 1));
                }

                return list;
            case 5:
                var map = new CborMap();
                for (var count = Length(argument); count > 0; count--)
                {
                    var key = Read(data, ref position, depth + 1) ?? throw new FormatException("A CBOR map key cannot be null.");
                    map.Add(key, Read(data, ref position, depth + 1));
                }

                return map;
            default:
                throw new FormatException("CBOR tags are not supported.");
        }
    }

    private static int Length(ulong argument) => argument <= int.MaxValue ? (int)argument : throw new FormatException("CBOR length too large.");

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int position, int count)
    {
        if (count > data.Length - position)
        {
            throw new FormatException("CBOR data ends early.");
        }

        var slice = data.Slice(position, count);
        position += count;
        return slice;
    }
}

/// <summary>A CBOR map with its entries in order; integer keys are <see cref="long"/>.</summary>
public sealed class CborMap : List<KeyValuePair<object, object?>>
{
    /// <summary>Adds an entry (an int key is stored as long).</summary>
    public void Add(object key, object? value) => Add(new KeyValuePair<object, object?>(key is int number ? (long)number : key, value));

    /// <summary>The value of <paramref name="key"/> (an int is looked up as long); null if absent.</summary>
    public object? Get(object key)
    {
        var wanted = key is int number ? (long)number : key;
        foreach (var (k, v) in this)
        {
            if (k.Equals(wanted))
            {
                return v;
            }
        }

        return null;
    }
}

/// <summary>
/// Authenticator data (WebAuthn 6.1): the RP ID hash, the flags, the signature counter and, with the AT flag, the attested
/// credential data (AAGUID, credential ID, COSE public key); extensions with the ED flag are kept as their raw bytes.
/// </summary>
public sealed record AuthenticatorData(byte[] RpIdHash, byte Flags, uint SignCount, byte[]? Aaguid, byte[]? CredentialId,
    CborMap? CredentialPublicKey, byte[]? CredentialPublicKeyBytes)
{
    public const byte UserPresent = 0x01;
    public const byte UserVerified = 0x04;
    public const byte BackupEligible = 0x08;
    public const byte BackedUp = 0x10;
    public const byte AttestedCredentialData = 0x40;
    public const byte ExtensionData = 0x80;

    /// <summary>Reads authenticator data; throws <see cref="FormatException"/> for malformed data.</summary>
    public static AuthenticatorData Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 37)
        {
            throw new FormatException("Authenticator data is shorter than 37 bytes.");
        }

        var flags = data[32];
        var count = BinaryPrimitives.ReadUInt32BigEndian(data[33..37]);
        if ((flags & AttestedCredentialData) == 0)
        {
            return new AuthenticatorData(data[..32].ToArray(), flags, count, null, null, null, null);
        }

        if (data.Length < 55)
        {
            throw new FormatException("Attested credential data ends early.");
        }

        var idLength = BinaryPrimitives.ReadUInt16BigEndian(data[53..55]);
        if (data.Length < 55 + idLength)
        {
            throw new FormatException("The credential ID ends early.");
        }

        var keyStart = 55 + idLength;
        var key = Cbor.Decode(data[keyStart..], out var keyLength) as CborMap ?? throw new FormatException("The credential public key is no CBOR map.");
        return new AuthenticatorData(data[..32].ToArray(), flags, count, data[37..53].ToArray(), data[55..keyStart].ToArray(), key,
            data.Slice(keyStart, keyLength).ToArray());
    }
}
