using System.Buffers.Binary;
using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// An ArrayBuffer: its bytes, fixed-length or resizable up to <see cref="MaxByteLength"/>, and detached after a transfer. A
/// SharedArrayBuffer (#1469) is one over a <see cref="SharedBlock"/>: its bytes and length live in the block, which the
/// SharedArrayBuffers of other realms and threads over the same memory share.
/// </summary>
internal sealed class JsArrayBuffer(JsObject? prototype, int byteLength, double? maxByteLength) : JsObject(prototype)
{
    /// <summary>A SharedArrayBuffer of this realm over <paramref name="block"/>.</summary>
    public JsArrayBuffer(JsObject? prototype, SharedBlock block) : this(prototype, 0, block.MaxByteLength)
    {
        Data = block.Data;
        Shared = block;
    }

    public byte[] Data = new byte[byteLength];

    /// <summary>The shared memory of a SharedArrayBuffer; null for an ArrayBuffer.</summary>
    public SharedBlock? Shared { get; }

    private int _byteLength = byteLength;

    /// <summary>
    /// The length in bytes; a SharedArrayBuffer's is its block's, which a grow in another realm changes too, so only the
    /// length of an ArrayBuffer is set here.
    /// </summary>
    public int ByteLength
    {
        get => Shared is { } shared ? Volatile.Read(ref shared.ByteLength) : _byteLength;
        set => _byteLength = Shared is null ? value : throw new InvalidOperationException("A SharedArrayBuffer's length changes only through its block.");
    }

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

/// <summary>
/// The memory of a SharedArrayBuffer (#1469), shared by every SharedArrayBuffer over it in any realm or thread: the bytes
/// (a growable one's allocated up to its maximum at once, so the array never moves while other threads use it), the length,
/// the lock of the Atomics operations and the waiter list of Atomics.wait, waitAsync and notify (ECMA-262 25.4.1).
/// </summary>
internal sealed class SharedBlock(byte[] data, int byteLength, double? maxByteLength)
{
    /// <summary>
    /// A block over the same bytes as <paramref name="sameMemory"/> with a length of its own, sharing its lock and waiter list:
    /// the SharedArrayBuffer a shared WebAssembly memory gives after it grew (#1496).
    /// </summary>
    public SharedBlock(SharedBlock sameMemory, int byteLength) : this(sameMemory.Data, byteLength, null)
    {
        Gate = sameMemory.Gate;
        Waiters = sameMemory.Waiters;
    }

    public byte[] Data { get; } = data;

    public int ByteLength = byteLength;

    /// <summary>The maximum of a growable buffer; null for a fixed-length one.</summary>
    public double? MaxByteLength { get; } = maxByteLength;

    /// <summary>The lock of the atomic operations, the length's growth and the waiter list; sync waiters wait on it.</summary>
    public object Gate { get; } = new();

    /// <summary>The waiters in the order they started to wait (the WaiterList of every byte index).</summary>
    public List<AtomicsWaiter> Waiters { get; } = [];
}

/// <summary>
/// A waiter of Atomics.wait (<see cref="Resolve"/> null: a blocked thread, woken through the block's lock) or
/// Atomics.waitAsync (<see cref="Resolve"/> settles its promise in its own realm).
/// </summary>
internal sealed class AtomicsWaiter(int byteIndex, Action<string>? resolve)
{
    public int ByteIndex { get; } = byteIndex;

    public Action<string>? Resolve { get; } = resolve;

    public bool Notified;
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
