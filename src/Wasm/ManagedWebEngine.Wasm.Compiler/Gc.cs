using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// A struct or array of WebAssembly GC: a CLR object, so the .NET GC manages it (no own collector). It carries its
/// run-time type for casts. Numbers live in <see cref="Data"/> (little-endian, packed fields in 1 or 2 bytes), references
/// in <see cref="Refs"/>.
/// </summary>
internal abstract class GcObject(Rtt rtt, byte[] data, object?[] refs)
{
    internal readonly Rtt Rtt = rtt;
    internal readonly byte[] Data = data;
    internal readonly object?[] Refs = refs;
}

internal sealed class GcStruct(Rtt rtt) : GcObject(
    rtt, rtt.DataSize == 0 ? [] : new byte[rtt.DataSize], rtt.RefCount == 0 ? [] : new object?[rtt.RefCount])
{
    /// <summary>Writes a field from a number's bits (floats as their bit pattern, a v128 as low and high half) or a reference.</summary>
    internal void Set(int field, long bits, long high, object? reference) =>
        GcValues.Write(this, Rtt.Fields[field].Size, Rtt.Offsets[field], Rtt.Offsets[field], bits, high, reference);
}

internal sealed class GcArray : GcObject
{
    private GcArray(Rtt rtt, int length, byte[] data, object?[] refs) : base(rtt, data, refs) => Length = length;

    internal readonly int Length;

    /// <summary>A new array of default elements; a length beyond what the CLR can hold traps.</summary>
    internal static GcArray Create(Rtt rtt, int length)
    {
        var count = (uint)length;
        var size = rtt.ElementSize;
        if ((ulong)count * (ulong)Math.Max(size, 1) > (ulong)System.Array.MaxLength)
        {
            throw new WasmRuntimeError(WasmTrapKind.ArrayTooLarge);
        }

        return size == 0
            ? new GcArray(rtt, length, [], count == 0 ? [] : new object?[count])
            : new GcArray(rtt, length, count == 0 ? [] : new byte[count * size], []);
    }

    /// <summary>Writes an element from a number's bits (floats as their bit pattern, a v128 as low and high half) or a reference.</summary>
    internal void Set(int index, long bits, long high, object? reference) =>
        GcValues.Write(this, Rtt.ElementSize, index * Rtt.ElementSize, Rtt.ElementSize == 0 ? index : 0, bits, high, reference);
}

/// <summary>
/// An i31ref: a 31-bit integer as a reference. The values from -1024 to 1023 are preallocated, so the common small ones
/// need no allocation; ref.eq compares the values, not the objects.
/// </summary>
internal sealed class I31
{
    private const int CacheLow = -1024;
    private static readonly I31[] Cache = [.. Enumerable.Range(CacheLow, 2048).Select(v => new I31(v))];

    private I31(int value) => Value = value;

    /// <summary>The value, sign-extended from 31 bits.</summary>
    internal readonly int Value;

    internal static I31 Of(int value)
    {
        var wrapped = (value << 1) >> 1;
        var slot = wrapped - CacheLow;
        return (uint)slot < (uint)Cache.Length ? Cache[slot] : new I31(wrapped);
    }
}

/// <summary>Reads and writes the fields and elements of GC objects from bits and references.</summary>
internal static class GcValues
{
    internal static void Write(GcObject target, int size, int offset, int refIndex, long bits, long high, object? reference)
    {
        switch (size)
        {
            case 0:
                target.Refs[refIndex] = reference;
                break;
            case 1:
                target.Data[offset] = (byte)bits;
                break;
            case 2:
                Unsafe.WriteUnaligned(ref target.Data[offset], (short)bits);
                break;
            case 4:
                Unsafe.WriteUnaligned(ref target.Data[offset], (int)bits);
                break;
            case 8:
                Unsafe.WriteUnaligned(ref target.Data[offset], bits);
                break;
            default:
                Unsafe.WriteUnaligned(ref target.Data[offset], Vector128.Create(bits, high));
                break;
        }
    }
}

/// <summary>The GC instructions, casts and i31 of compiled code.</summary>
internal static partial class Ops
{
    // Structs. The field's offset (or reference index) comes last, as the compiler pushes it after the operands.

    public static GcStruct StructNew(Rtt rtt) => new(rtt);

    public static int StructGetI32(object? s, int o) => Unsafe.ReadUnaligned<int>(ref StructOf(s).Data[o]);
    public static long StructGetI64(object? s, int o) => Unsafe.ReadUnaligned<long>(ref StructOf(s).Data[o]);
    public static float StructGetF32(object? s, int o) => Unsafe.ReadUnaligned<float>(ref StructOf(s).Data[o]);
    public static double StructGetF64(object? s, int o) => Unsafe.ReadUnaligned<double>(ref StructOf(s).Data[o]);
    public static object? StructGetRef(object? s, int o) => StructOf(s).Refs[o];
    public static int StructGetI8S(object? s, int o) => (sbyte)StructOf(s).Data[o];
    public static int StructGetI8U(object? s, int o) => StructOf(s).Data[o];
    public static int StructGetI16S(object? s, int o) => Unsafe.ReadUnaligned<short>(ref StructOf(s).Data[o]);
    public static int StructGetI16U(object? s, int o) => Unsafe.ReadUnaligned<ushort>(ref StructOf(s).Data[o]);
    public static void StructSetI32(object? s, int v, int o) => Unsafe.WriteUnaligned(ref StructOf(s).Data[o], v);
    public static void StructSetI64(object? s, long v, int o) => Unsafe.WriteUnaligned(ref StructOf(s).Data[o], v);
    public static void StructSetF32(object? s, float v, int o) => Unsafe.WriteUnaligned(ref StructOf(s).Data[o], v);
    public static void StructSetF64(object? s, double v, int o) => Unsafe.WriteUnaligned(ref StructOf(s).Data[o], v);
    public static void StructSetRef(object? s, object? v, int o) => StructOf(s).Refs[o] = v;
    public static void StructSetI8(object? s, int v, int o) => StructOf(s).Data[o] = (byte)v;
    public static void StructSetI16(object? s, int v, int o) => Unsafe.WriteUnaligned(ref StructOf(s).Data[o], (short)v);
    public static Vector128<byte> StructGetV128(object? s, int o) => Unsafe.ReadUnaligned<Vector128<byte>>(ref StructOf(s).Data[o]);
    public static void StructSetV128(object? s, Vector128<byte> v, int o) => Unsafe.WriteUnaligned(ref StructOf(s).Data[o], v);

    // Arrays.

    public static GcArray ArrayNewDefault(Rtt rtt, int n) => GcArray.Create(rtt, n);

    public static GcArray ArrayNewI32(Rtt rtt, int v, int n)
    {
        var a = GcArray.Create(rtt, n);
        MemoryMarshal.Cast<byte, int>(a.Data.AsSpan()).Fill(v);
        return a;
    }

    public static GcArray ArrayNewI64(Rtt rtt, long v, int n)
    {
        var a = GcArray.Create(rtt, n);
        MemoryMarshal.Cast<byte, long>(a.Data.AsSpan()).Fill(v);
        return a;
    }

    public static GcArray ArrayNewF32(Rtt rtt, float v, int n) => ArrayNewI32(rtt, BitConverter.SingleToInt32Bits(v), n);

    public static GcArray ArrayNewF64(Rtt rtt, double v, int n) => ArrayNewI64(rtt, BitConverter.DoubleToInt64Bits(v), n);

    public static GcArray ArrayNewI8(Rtt rtt, int v, int n)
    {
        var a = GcArray.Create(rtt, n);
        a.Data.AsSpan().Fill((byte)v);
        return a;
    }

    public static GcArray ArrayNewI16(Rtt rtt, int v, int n)
    {
        var a = GcArray.Create(rtt, n);
        MemoryMarshal.Cast<byte, short>(a.Data.AsSpan()).Fill((short)v);
        return a;
    }

    public static GcArray ArrayNewRef(Rtt rtt, object? v, int n)
    {
        var a = GcArray.Create(rtt, n);
        a.Refs.AsSpan().Fill(v);
        return a;
    }

    /// <summary>array.new_data: the elements from the data segment's bytes (little-endian); outside the segment traps.</summary>
    public static GcArray ArrayNewData(Instance instance, int segment, Rtt rtt, int s, int n)
    {
        var data = instance.Data[segment];
        var bytes = (ulong)(uint)n * (ulong)rtt.ElementSize;
        if ((uint)s + bytes > (ulong)data.Length)
        {
            Trap(WasmTrapKind.MemoryOutOfBounds);
        }

        var a = GcArray.Create(rtt, n);
        data.AsSpan((int)(uint)s, (int)bytes).CopyTo(a.Data);
        return a;
    }

    /// <summary>array.new_elem: the elements from the element segment's references; outside the segment traps.</summary>
    public static GcArray ArrayNewElem(Instance instance, int segment, Rtt rtt, int s, int n)
    {
        var elements = instance.Elements[segment];
        CheckRange((uint)s, (uint)n, (ulong)elements.Length, WasmTrapKind.TableOutOfBounds);
        var a = GcArray.Create(rtt, n);
        elements.AsSpan((int)(uint)s, (int)(uint)n).CopyTo(a.Refs);
        return a;
    }

    public static int ArrayGetI32(object? a, int i) => Unsafe.ReadUnaligned<int>(ref Element(a, i, 4));
    public static long ArrayGetI64(object? a, int i) => Unsafe.ReadUnaligned<long>(ref Element(a, i, 8));
    public static float ArrayGetF32(object? a, int i) => Unsafe.ReadUnaligned<float>(ref Element(a, i, 4));
    public static double ArrayGetF64(object? a, int i) => Unsafe.ReadUnaligned<double>(ref Element(a, i, 8));
    public static int ArrayGetI8S(object? a, int i) => (sbyte)Element(a, i, 1);
    public static int ArrayGetI8U(object? a, int i) => Element(a, i, 1);
    public static int ArrayGetI16S(object? a, int i) => Unsafe.ReadUnaligned<short>(ref Element(a, i, 2));
    public static int ArrayGetI16U(object? a, int i) => Unsafe.ReadUnaligned<ushort>(ref Element(a, i, 2));
    public static object? ArrayGetRef(object? a, int i) => ReferenceElement(a, i);
    public static void ArraySetI32(object? a, int i, int v) => Unsafe.WriteUnaligned(ref Element(a, i, 4), v);
    public static void ArraySetI64(object? a, int i, long v) => Unsafe.WriteUnaligned(ref Element(a, i, 8), v);
    public static void ArraySetF32(object? a, int i, float v) => Unsafe.WriteUnaligned(ref Element(a, i, 4), v);
    public static void ArraySetF64(object? a, int i, double v) => Unsafe.WriteUnaligned(ref Element(a, i, 8), v);
    public static void ArraySetI8(object? a, int i, int v) => Element(a, i, 1) = (byte)v;
    public static void ArraySetI16(object? a, int i, int v) => Unsafe.WriteUnaligned(ref Element(a, i, 2), (short)v);
    public static Vector128<byte> ArrayGetV128(object? a, int i) => Unsafe.ReadUnaligned<Vector128<byte>>(ref Element(a, i, 16));
    public static void ArraySetV128(object? a, int i, Vector128<byte> v) => Unsafe.WriteUnaligned(ref Element(a, i, 16), v);

    public static GcArray ArrayNewV128(Rtt rtt, Vector128<byte> v, int n)
    {
        var a = GcArray.Create(rtt, n);
        MemoryMarshal.Cast<byte, Vector128<byte>>(a.Data.AsSpan()).Fill(v);
        return a;
    }

    public static void ArrayFillV128(object? a, int d, Vector128<byte> v, int n) =>
        MemoryMarshal.Cast<byte, Vector128<byte>>(Range(a, d, n, 16)).Fill(v);
    public static void ArraySetRef(object? a, int i, object? v) => ReferenceElement(a, i) = v;

    public static int ArrayLen(object? a) => ArrayOf(a).Length;

    public static void ArrayFillI32(object? a, int d, int v, int n) => MemoryMarshal.Cast<byte, int>(Range(a, d, n, 4)).Fill(v);
    public static void ArrayFillI64(object? a, int d, long v, int n) => MemoryMarshal.Cast<byte, long>(Range(a, d, n, 8)).Fill(v);
    public static void ArrayFillF32(object? a, int d, float v, int n) => MemoryMarshal.Cast<byte, float>(Range(a, d, n, 4)).Fill(v);
    public static void ArrayFillF64(object? a, int d, double v, int n) => MemoryMarshal.Cast<byte, double>(Range(a, d, n, 8)).Fill(v);
    public static void ArrayFillI8(object? a, int d, int v, int n) => Range(a, d, n, 1).Fill((byte)v);
    public static void ArrayFillI16(object? a, int d, int v, int n) => MemoryMarshal.Cast<byte, short>(Range(a, d, n, 2)).Fill((short)v);

    public static void ArrayFillRef(object? a, int d, object? v, int n)
    {
        var array = ArrayOf(a);
        CheckRange((uint)d, (uint)n, (ulong)array.Length, WasmTrapKind.ArrayOutOfBounds);
        array.Refs.AsSpan((int)(uint)d, (int)(uint)n).Fill(v);
    }

    /// <summary>array.copy: overlapping ranges copy as if through a temporary buffer.</summary>
    public static void ArrayCopy(object? destination, int d, object? source, int s, int n)
    {
        var to = ArrayOf(destination);
        var from = ArrayOf(source);
        CheckRange((uint)d, (uint)n, (ulong)to.Length, WasmTrapKind.ArrayOutOfBounds);
        CheckRange((uint)s, (uint)n, (ulong)from.Length, WasmTrapKind.ArrayOutOfBounds);
        var size = to.Rtt.ElementSize;
        if (size == 0)
        {
            from.Refs.AsSpan((int)(uint)s, (int)(uint)n).CopyTo(to.Refs.AsSpan((int)(uint)d));
        }
        else
        {
            from.Data.AsSpan((int)(uint)s * size, (int)(uint)n * size).CopyTo(to.Data.AsSpan((int)(uint)d * size));
        }
    }

    public static void ArrayInitData(Instance instance, int segment, object? a, int d, int s, int n)
    {
        var array = ArrayOf(a);
        var data = instance.Data[segment];
        var size = array.Rtt.ElementSize;
        CheckRange((uint)d, (uint)n, (ulong)array.Length, WasmTrapKind.ArrayOutOfBounds);
        var bytes = (ulong)(uint)n * (ulong)size;
        if ((uint)s + bytes > (ulong)data.Length)
        {
            Trap(WasmTrapKind.MemoryOutOfBounds);
        }

        data.AsSpan((int)(uint)s, (int)bytes).CopyTo(array.Data.AsSpan((int)(uint)d * size));
    }

    public static void ArrayInitElem(Instance instance, int segment, object? a, int d, int s, int n)
    {
        var array = ArrayOf(a);
        var elements = instance.Elements[segment];
        CheckRange((uint)d, (uint)n, (ulong)array.Length, WasmTrapKind.ArrayOutOfBounds);
        CheckRange((uint)s, (uint)n, (ulong)elements.Length, WasmTrapKind.TableOutOfBounds);
        elements.AsSpan((int)(uint)s, (int)(uint)n).CopyTo(array.Refs.AsSpan((int)(uint)d));
    }

    // i31, ref.eq and casts.

    public static object RefI31(int v) => I31.Of(v);

    public static int I31GetS(object? r) => (r as I31 ?? NullI31()).Value;

    public static int I31GetU(object? r) => (r as I31 ?? NullI31()).Value & 0x7FFFFFFF;

    public static int RefEq(object? a, object? b) => ReferenceEquals(a, b) || (a is I31 x && b is I31 y && x.Value == y.Value) ? 1 : 0;

    /// <summary>Whether a reference has the reference type: a heap kind (<see cref="WasmHeapKind"/>), for a concrete type its run-time type.</summary>
    public static bool Test(object? value, int heap, Rtt? type, bool nullable)
    {
        if (value is null)
        {
            return nullable;
        }

        return (WasmHeapKind)heap switch
        {
            WasmHeapKind.Any or WasmHeapKind.Extern or WasmHeapKind.Func => true,
            WasmHeapKind.Eq => value is I31 or GcObject,
            WasmHeapKind.I31 => value is I31,
            WasmHeapKind.Struct => value is GcStruct,
            WasmHeapKind.Array => value is GcArray,
            WasmHeapKind.Exn => value is WasmTagException,
            WasmHeapKind.Concrete => (value is GcObject o ? o.Rtt : (value as WasmFunction)?.Rtt) is { } actual && actual.IsSubtypeOf(type!),
            _ => false,
        };
    }

    public static int RefTest(object? value, int heap, Rtt? type, int nullable) => Test(value, heap, type, nullable != 0) ? 1 : 0;

    public static object? RefCast(object? value, int heap, Rtt? type, int nullable)
    {
        if (!Test(value, heap, type, nullable != 0))
        {
            Trap(WasmTrapKind.CastFailure);
        }

        return value;
    }

    private static GcStruct StructOf(object? s) => s as GcStruct ?? NullStruct();

    private static GcArray ArrayOf(object? a) => a as GcArray ?? NullArray();

    private static ref byte Element(object? a, int i, int size)
    {
        var array = ArrayOf(a);
        if ((uint)i >= (uint)array.Length)
        {
            Trap(WasmTrapKind.ArrayOutOfBounds);
        }

        return ref array.Data[i * size];
    }

    private static ref object? ReferenceElement(object? a, int i)
    {
        var array = ArrayOf(a);
        if ((uint)i >= (uint)array.Length)
        {
            Trap(WasmTrapKind.ArrayOutOfBounds);
        }

        return ref array.Refs[i];
    }

    private static Span<byte> Range(object? a, int d, int n, int size)
    {
        var array = ArrayOf(a);
        CheckRange((uint)d, (uint)n, (ulong)array.Length, WasmTrapKind.ArrayOutOfBounds);
        return array.Data.AsSpan((int)(uint)d * size, (int)(uint)n * size);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GcStruct NullStruct() => throw new WasmRuntimeError(WasmTrapKind.NullReference, "null structure reference");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GcArray NullArray() => throw new WasmRuntimeError(WasmTrapKind.NullReference, "null array reference");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static I31 NullI31() => throw new WasmRuntimeError(WasmTrapKind.NullReference, "null i31 reference");
}
