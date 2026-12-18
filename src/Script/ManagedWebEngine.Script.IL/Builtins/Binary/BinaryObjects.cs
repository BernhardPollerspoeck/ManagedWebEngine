using System.Buffers.Binary;
using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>An ArrayBuffer: its bytes, fixed-length or resizable up to <see cref="MaxByteLength"/>, and detached after a transfer.</summary>
internal sealed class JsArrayBuffer(JsObject? prototype, int byteLength, double? maxByteLength) : JsObject(prototype)
{
    public byte[] Data = new byte[byteLength];

    public int ByteLength = byteLength;

    /// <summary>[[ArrayBufferMaxByteLength]] of a resizable buffer; null for a fixed-length one.</summary>
    public double? MaxByteLength { get; } = maxByteLength;

    public bool Detached;

    public void Detach()
    {
        Data = [];
        ByteLength = 0;
        Detached = true;
    }

    public void Resize(int newByteLength)
    {
        if (newByteLength > Data.Length)
        {
            Array.Resize(ref Data, newByteLength);
        }
        else
        {
            Data.AsSpan(newByteLength, ByteLength > newByteLength ? ByteLength - newByteLength : 0).Clear();
        }

        ByteLength = newByteLength;
    }
}

/// <summary>The element types of the typed arrays (ECMA-262 Table 71).</summary>
internal enum ElementKind
{
    Int8,
    Uint8,
    Uint8Clamped,
    Int16,
    Uint16,
    Int32,
    Uint32,
    Float16,
    Float32,
    Float64,
    BigInt64,
    BigUint64,
}

/// <summary>Reading and writing one element of a kind in a byte array, little-endian unless asked otherwise.</summary>
internal static class Elements
{
    public static int Size(ElementKind kind) => kind switch
    {
        ElementKind.Int8 or ElementKind.Uint8 or ElementKind.Uint8Clamped => 1,
        ElementKind.Int16 or ElementKind.Uint16 or ElementKind.Float16 => 2,
        ElementKind.Int32 or ElementKind.Uint32 or ElementKind.Float32 => 4,
        _ => 8,
    };

    public static bool IsBigInt(ElementKind kind) => kind is ElementKind.BigInt64 or ElementKind.BigUint64;

    /// <summary>The value conversion of a write: ToBigInt for the BigInt kinds, else ToNumber.</summary>
    public static object Convert(ElementKind kind, object value) => IsBigInt(kind) ? ToBigInt(value) : ToNumber(value);

    public static object Read(byte[] data, int offset, ElementKind kind, bool littleEndian = true)
    {
        var span = data.AsSpan(offset);
        return kind switch
        {
            ElementKind.Int8 => (double)(sbyte)span[0],
            ElementKind.Uint8 or ElementKind.Uint8Clamped => (double)span[0],
            ElementKind.Int16 => (double)(littleEndian ? BinaryPrimitives.ReadInt16LittleEndian(span) : BinaryPrimitives.ReadInt16BigEndian(span)),
            ElementKind.Uint16 => (double)(littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span)),
            ElementKind.Int32 => (double)(littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(span) : BinaryPrimitives.ReadInt32BigEndian(span)),
            ElementKind.Uint32 => (double)(littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span)),
            ElementKind.Float16 => (double)(littleEndian ? BinaryPrimitives.ReadHalfLittleEndian(span) : BinaryPrimitives.ReadHalfBigEndian(span)),
            ElementKind.Float32 => (double)(littleEndian ? BinaryPrimitives.ReadSingleLittleEndian(span) : BinaryPrimitives.ReadSingleBigEndian(span)),
            ElementKind.Float64 => littleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(span) : BinaryPrimitives.ReadDoubleBigEndian(span),
            ElementKind.BigInt64 => new BigInteger(littleEndian ? BinaryPrimitives.ReadInt64LittleEndian(span) : BinaryPrimitives.ReadInt64BigEndian(span)),
            _ => new BigInteger(littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(span) : BinaryPrimitives.ReadUInt64BigEndian(span)),
        };
    }

    /// <summary>Writes an already converted value (a double, or a BigInteger for the BigInt kinds).</summary>
    public static void Write(byte[] data, int offset, ElementKind kind, object value, bool littleEndian = true)
    {
        var span = data.AsSpan(offset);
        if (IsBigInt(kind))
        {
            var bits = (ulong)((BigInteger)value & ulong.MaxValue);
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(span, bits);
            }
            else
            {
                BinaryPrimitives.WriteUInt64BigEndian(span, bits);
            }

            return;
        }

        var d = (double)value;
        switch (kind)
        {
            case ElementKind.Int8 or ElementKind.Uint8:
                span[0] = unchecked((byte)ToInt32(d));
                break;
            case ElementKind.Uint8Clamped:
                span[0] = double.IsNaN(d) ? (byte)0 : (byte)Math.Round(Math.Clamp(d, 0, 255), MidpointRounding.ToEven);
                break;
            case ElementKind.Int16 or ElementKind.Uint16:
                var u16 = unchecked((ushort)ToInt32(d));
                if (littleEndian)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(span, u16);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16BigEndian(span, u16);
                }

                break;
            case ElementKind.Int32 or ElementKind.Uint32:
                var u32 = unchecked((uint)ToInt32(d));
                if (littleEndian)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(span, u32);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32BigEndian(span, u32);
                }

                break;
            case ElementKind.Float16:
                if (littleEndian)
                {
                    BinaryPrimitives.WriteHalfLittleEndian(span, (Half)d);
                }
                else
                {
                    BinaryPrimitives.WriteHalfBigEndian(span, (Half)d);
                }

                break;
            case ElementKind.Float32:
                if (littleEndian)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(span, (float)d);
                }
                else
                {
                    BinaryPrimitives.WriteSingleBigEndian(span, (float)d);
                }

                break;
            default:
                if (littleEndian)
                {
                    BinaryPrimitives.WriteDoubleLittleEndian(span, d);
                }
                else
                {
                    BinaryPrimitives.WriteDoubleBigEndian(span, d);
                }

                break;
        }
    }
}

/// <summary>
/// A typed array: a view of a kind over an ArrayBuffer from a byte offset, of a fixed length or tracking a resizable
/// buffer's length. Its integer indices are its elements (the TypedArray exotic object of ECMA-262 10.4.5).
/// </summary>
internal sealed class JsTypedArray(JsObject? prototype, ElementKind kind, JsArrayBuffer buffer, int byteOffset, int? fixedLength) : JsObject(prototype)
{
    protected override bool IsExoticStorage => true;

    public ElementKind Kind { get; } = kind;

    public JsArrayBuffer Buffer { get; } = buffer;

    public int ByteOffset { get; } = byteOffset;

    /// <summary>[[ArrayLength]]; null for a length-tracking view of a resizable buffer.</summary>
    public int? FixedLength { get; } = fixedLength;

    public int ElementSize => Elements.Size(Kind);

    /// <summary>IsTypedArrayOutOfBounds (a detached buffer counts as out of bounds).</summary>
    public bool IsOutOfBounds
    {
        get
        {
            if (Buffer.Detached || ByteOffset > Buffer.ByteLength)
            {
                return true;
            }

            return FixedLength is { } length && ByteOffset + (long)length * ElementSize > Buffer.ByteLength;
        }
    }

    /// <summary>TypedArrayLength, 0 when out of bounds.</summary>
    public int Length => IsOutOfBounds ? 0 : FixedLength ?? (Buffer.ByteLength - ByteOffset) / ElementSize;

    public int ByteLength => Length * ElementSize;

    /// <summary>CanonicalNumericIndexString: the number a key stands for, or null for an ordinary key.</summary>
    public static double? CanonicalNumeric(string key)
    {
        if (key.Length == 0 || !(char.IsAsciiDigit(key[0]) || key[0] is '-' or 'I' or 'N'))
        {
            return null;
        }

        if (key == "-0")
        {
            return -0.0;
        }

        var n = StringToNumber(key);
        return NumberToString(n) == key ? n : null;
    }

    /// <summary>An integer index within the length (-0 counts as 0 here; as a property key "-0" is never valid, see <see cref="IsValidKey"/>).</summary>
    public bool IsValidIndex(double index) => !IsOutOfBounds && index == Math.Truncate(index) && index >= 0 && index < Length;

    /// <summary>IsValidIntegerIndex for a canonical numeric property key.</summary>
    public bool IsValidKey(double index) => !(index == 0 && double.IsNegative(index)) && IsValidIndex(index);

    /// <summary>TypedArrayGetElement: undefined for an invalid index.</summary>
    public object GetElement(double index) =>
        IsValidIndex(index) ? Elements.Read(Buffer.Data, ByteOffset + (int)index * ElementSize, Kind) : Undefined.Value;

    /// <summary>TypedArraySetElement: converts first, then writes if the index is still valid.</summary>
    public void SetElement(double index, object value)
    {
        var converted = Elements.Convert(Kind, value);
        if (IsValidIndex(index))
        {
            Elements.Write(Buffer.Data, ByteOffset + (int)index * ElementSize, Kind, converted);
        }
    }

    public override PropertySlot? GetOwn(string key)
    {
        if (CanonicalNumeric(key) is not { } index)
        {
            return base.GetOwn(key);
        }

        return IsValidKey(index) ? new PropertySlot(GetElement(index), PropertyFlags.All) : null;
    }

    public override IEnumerable<string> OwnKeys()
    {
        var length = Length;
        var indices = new List<string>(length);
        for (var i = 0; i < length; i++)
        {
            indices.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return indices.Concat(base.OwnKeys());
    }

    public override void DefineOwn(string key, PropertySlot slot)
    {
        if (CanonicalNumeric(key) is not { } index)
        {
            base.DefineOwn(key, slot);
            return;
        }

        if (!IsValidKey(index) || slot.IsAccessor || slot.Flags != PropertyFlags.All)
        {
            throw Operations.TypeError($"Cannot redefine property: {key}");
        }

        SetElement(index, slot.Value);
    }

    public override bool DeleteOwn(string key) => CanonicalNumeric(key) is not { } index ? base.DeleteOwn(key) : !IsValidKey(index);
}

/// <summary>A DataView: a byte offset into an ArrayBuffer, of a fixed length or tracking a resizable buffer's length.</summary>
internal sealed class JsDataView(JsObject? prototype, JsArrayBuffer buffer, int byteOffset, int? fixedLength) : JsObject(prototype)
{
    public JsArrayBuffer Buffer { get; } = buffer;

    public int ByteOffset { get; } = byteOffset;

    public int? FixedLength { get; } = fixedLength;

    public bool IsOutOfBounds => Buffer.Detached || ByteOffset > Buffer.ByteLength
        || (FixedLength is { } length && ByteOffset + (long)length > Buffer.ByteLength);

    public int ViewByteLength => FixedLength ?? Buffer.ByteLength - ByteOffset;
}
