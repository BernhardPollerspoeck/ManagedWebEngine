using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using V = System.Runtime.Intrinsics.Vector128<byte>;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The fixed-width SIMD operations (v128) on <see cref="Vector128{T}"/>: compiled code keeps every v128 as a
/// <c>Vector128&lt;byte&gt;</c> and calls these helpers, which RyuJIT inlines. Where the platform lacks an instruction
/// (an x86 one without SSE4.1, arm64 for the x86-only paths) a portable or scalar path gives the same bits; float min/max
/// and the rounding operations make NaN results arithmetic (quiet), as the spec requires.
/// </summary>
internal static unsafe partial class Ops
{
    public static V V128Const(long low, long high) => Vector128.Create(low, high).AsByte();

    // Memory.

    public static V V128Load(Memory m, int a, long o) => Unsafe.ReadUnaligned<V>(Address(m, a, o, 16));
    public static void V128Store(Memory m, int a, V v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 16), v);
    public static V V128Load8x8S(Memory m, int a, long o) => Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(Address(m, a, o, 8))).AsSByte()).AsByte();
    public static V V128Load8x8U(Memory m, int a, long o) => Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(Address(m, a, o, 8))).AsByte()).AsByte();
    public static V V128Load16x4S(Memory m, int a, long o) => Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(Address(m, a, o, 8))).AsInt16()).AsByte();
    public static V V128Load16x4U(Memory m, int a, long o) => Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(Address(m, a, o, 8))).AsUInt16()).AsByte();
    public static V V128Load32x2S(Memory m, int a, long o) => Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(Address(m, a, o, 8))).AsInt32()).AsByte();
    public static V V128Load32x2U(Memory m, int a, long o) => Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(Address(m, a, o, 8))).AsUInt32()).AsByte();
    public static V V128Load8Splat(Memory m, int a, long o) => Vector128.Create(*Address(m, a, o, 1));
    public static V V128Load16Splat(Memory m, int a, long o) => Vector128.Create(Unsafe.ReadUnaligned<ushort>(Address(m, a, o, 2))).AsByte();
    public static V V128Load32Splat(Memory m, int a, long o) => Vector128.Create(Unsafe.ReadUnaligned<uint>(Address(m, a, o, 4))).AsByte();
    public static V V128Load64Splat(Memory m, int a, long o) => Vector128.Create(Unsafe.ReadUnaligned<ulong>(Address(m, a, o, 8))).AsByte();
    public static V V128Load32Zero(Memory m, int a, long o) => Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(Address(m, a, o, 4))).AsByte();
    public static V V128Load64Zero(Memory m, int a, long o) => Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(Address(m, a, o, 8))).AsByte();
    public static V V128Load8Lane(Memory m, int a, V v, long o, int lane) => v.WithElement(lane, *Address(m, a, o, 1));
    public static V V128Load16Lane(Memory m, int a, V v, long o, int lane) => v.AsUInt16().WithElement(lane, Unsafe.ReadUnaligned<ushort>(Address(m, a, o, 2))).AsByte();
    public static V V128Load32Lane(Memory m, int a, V v, long o, int lane) => v.AsUInt32().WithElement(lane, Unsafe.ReadUnaligned<uint>(Address(m, a, o, 4))).AsByte();
    public static V V128Load64Lane(Memory m, int a, V v, long o, int lane) => v.AsUInt64().WithElement(lane, Unsafe.ReadUnaligned<ulong>(Address(m, a, o, 8))).AsByte();
    public static void V128Store8Lane(Memory m, int a, V v, long o, int lane) => *Address(m, a, o, 1) = v.GetElement(lane);
    public static void V128Store16Lane(Memory m, int a, V v, long o, int lane) => Unsafe.WriteUnaligned(Address(m, a, o, 2), v.AsUInt16().GetElement(lane));
    public static void V128Store32Lane(Memory m, int a, V v, long o, int lane) => Unsafe.WriteUnaligned(Address(m, a, o, 4), v.AsUInt32().GetElement(lane));
    public static void V128Store64Lane(Memory m, int a, V v, long o, int lane) => Unsafe.WriteUnaligned(Address(m, a, o, 8), v.AsUInt64().GetElement(lane));

    public static V GlobalGetV128(Global g) => g.Vector;
    public static void GlobalSetV128(Global g, V v) => g.Vector = v;

    // Shuffle, swizzle, splat and lanes. The shuffle's two index vectors are constants: lanes of a (else 0xFF) and of b.

    public static V I8x16Shuffle(V a, V b, V fromA, V fromB) => Vector128.Shuffle(a, fromA) | Vector128.Shuffle(b, fromB);
    public static V I8x16Swizzle(V a, V indices) => Vector128.Shuffle(a, indices);
    public static V I8x16Splat(int x) => Vector128.Create((byte)x);
    public static V I16x8Splat(int x) => Vector128.Create((short)x).AsByte();
    public static V I32x4Splat(int x) => Vector128.Create(x).AsByte();
    public static V I64x2Splat(long x) => Vector128.Create(x).AsByte();
    public static V F32x4Splat(float x) => Vector128.Create(x).AsByte();
    public static V F64x2Splat(double x) => Vector128.Create(x).AsByte();
    public static int I8x16ExtractLaneS(V v, int lane) => v.AsSByte().GetElement(lane);
    public static int I8x16ExtractLaneU(V v, int lane) => v.GetElement(lane);
    public static V I8x16ReplaceLane(V v, int x, int lane) => v.WithElement(lane, (byte)x);
    public static int I16x8ExtractLaneS(V v, int lane) => v.AsInt16().GetElement(lane);
    public static int I16x8ExtractLaneU(V v, int lane) => v.AsUInt16().GetElement(lane);
    public static V I16x8ReplaceLane(V v, int x, int lane) => v.AsInt16().WithElement(lane, (short)x).AsByte();
    public static int I32x4ExtractLane(V v, int lane) => v.AsInt32().GetElement(lane);
    public static V I32x4ReplaceLane(V v, int x, int lane) => v.AsInt32().WithElement(lane, x).AsByte();
    public static long I64x2ExtractLane(V v, int lane) => v.AsInt64().GetElement(lane);
    public static V I64x2ReplaceLane(V v, long x, int lane) => v.AsInt64().WithElement(lane, x).AsByte();
    public static float F32x4ExtractLane(V v, int lane) => v.AsSingle().GetElement(lane);
    public static V F32x4ReplaceLane(V v, float x, int lane) => v.AsSingle().WithElement(lane, x).AsByte();
    public static double F64x2ExtractLane(V v, int lane) => v.AsDouble().GetElement(lane);
    public static V F64x2ReplaceLane(V v, double x, int lane) => v.AsDouble().WithElement(lane, x).AsByte();

    // Comparisons: all ones in a lane where true.

    public static V I8x16Eq(V a, V b) => Vector128.Equals(a, b);
    public static V I8x16Ne(V a, V b) => ~Vector128.Equals(a, b);
    public static V I8x16LtS(V a, V b) => Vector128.LessThan(a.AsSByte(), b.AsSByte()).AsByte();
    public static V I8x16LtU(V a, V b) => Vector128.LessThan(a, b);
    public static V I8x16GtS(V a, V b) => Vector128.GreaterThan(a.AsSByte(), b.AsSByte()).AsByte();
    public static V I8x16GtU(V a, V b) => Vector128.GreaterThan(a, b);
    public static V I8x16LeS(V a, V b) => Vector128.LessThanOrEqual(a.AsSByte(), b.AsSByte()).AsByte();
    public static V I8x16LeU(V a, V b) => Vector128.LessThanOrEqual(a, b);
    public static V I8x16GeS(V a, V b) => Vector128.GreaterThanOrEqual(a.AsSByte(), b.AsSByte()).AsByte();
    public static V I8x16GeU(V a, V b) => Vector128.GreaterThanOrEqual(a, b);
    public static V I16x8Eq(V a, V b) => Vector128.Equals(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8Ne(V a, V b) => (~Vector128.Equals(a.AsInt16(), b.AsInt16())).AsByte();
    public static V I16x8LtS(V a, V b) => Vector128.LessThan(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8LtU(V a, V b) => Vector128.LessThan(a.AsUInt16(), b.AsUInt16()).AsByte();
    public static V I16x8GtS(V a, V b) => Vector128.GreaterThan(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8GtU(V a, V b) => Vector128.GreaterThan(a.AsUInt16(), b.AsUInt16()).AsByte();
    public static V I16x8LeS(V a, V b) => Vector128.LessThanOrEqual(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8LeU(V a, V b) => Vector128.LessThanOrEqual(a.AsUInt16(), b.AsUInt16()).AsByte();
    public static V I16x8GeS(V a, V b) => Vector128.GreaterThanOrEqual(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8GeU(V a, V b) => Vector128.GreaterThanOrEqual(a.AsUInt16(), b.AsUInt16()).AsByte();
    public static V I32x4Eq(V a, V b) => Vector128.Equals(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4Ne(V a, V b) => (~Vector128.Equals(a.AsInt32(), b.AsInt32())).AsByte();
    public static V I32x4LtS(V a, V b) => Vector128.LessThan(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4LtU(V a, V b) => Vector128.LessThan(a.AsUInt32(), b.AsUInt32()).AsByte();
    public static V I32x4GtS(V a, V b) => Vector128.GreaterThan(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4GtU(V a, V b) => Vector128.GreaterThan(a.AsUInt32(), b.AsUInt32()).AsByte();
    public static V I32x4LeS(V a, V b) => Vector128.LessThanOrEqual(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4LeU(V a, V b) => Vector128.LessThanOrEqual(a.AsUInt32(), b.AsUInt32()).AsByte();
    public static V I32x4GeS(V a, V b) => Vector128.GreaterThanOrEqual(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4GeU(V a, V b) => Vector128.GreaterThanOrEqual(a.AsUInt32(), b.AsUInt32()).AsByte();
    public static V I64x2Eq(V a, V b) => Vector128.Equals(a.AsInt64(), b.AsInt64()).AsByte();
    public static V I64x2Ne(V a, V b) => (~Vector128.Equals(a.AsInt64(), b.AsInt64())).AsByte();
    public static V I64x2LtS(V a, V b) => Vector128.LessThan(a.AsInt64(), b.AsInt64()).AsByte();
    public static V I64x2GtS(V a, V b) => Vector128.GreaterThan(a.AsInt64(), b.AsInt64()).AsByte();
    public static V I64x2LeS(V a, V b) => Vector128.LessThanOrEqual(a.AsInt64(), b.AsInt64()).AsByte();
    public static V I64x2GeS(V a, V b) => Vector128.GreaterThanOrEqual(a.AsInt64(), b.AsInt64()).AsByte();
    public static V F32x4Eq(V a, V b) => Vector128.Equals(a.AsSingle(), b.AsSingle()).AsByte();
    public static V F32x4Ne(V a, V b) => (~Vector128.Equals(a.AsSingle(), b.AsSingle())).AsByte();
    public static V F32x4Lt(V a, V b) => Vector128.LessThan(a.AsSingle(), b.AsSingle()).AsByte();
    public static V F32x4Gt(V a, V b) => Vector128.GreaterThan(a.AsSingle(), b.AsSingle()).AsByte();
    public static V F32x4Le(V a, V b) => Vector128.LessThanOrEqual(a.AsSingle(), b.AsSingle()).AsByte();
    public static V F32x4Ge(V a, V b) => Vector128.GreaterThanOrEqual(a.AsSingle(), b.AsSingle()).AsByte();
    public static V F64x2Eq(V a, V b) => Vector128.Equals(a.AsDouble(), b.AsDouble()).AsByte();
    public static V F64x2Ne(V a, V b) => (~Vector128.Equals(a.AsDouble(), b.AsDouble())).AsByte();
    public static V F64x2Lt(V a, V b) => Vector128.LessThan(a.AsDouble(), b.AsDouble()).AsByte();
    public static V F64x2Gt(V a, V b) => Vector128.GreaterThan(a.AsDouble(), b.AsDouble()).AsByte();
    public static V F64x2Le(V a, V b) => Vector128.LessThanOrEqual(a.AsDouble(), b.AsDouble()).AsByte();
    public static V F64x2Ge(V a, V b) => Vector128.GreaterThanOrEqual(a.AsDouble(), b.AsDouble()).AsByte();

    // Bitwise.

    public static V V128Not(V a) => ~a;
    public static V V128And(V a, V b) => a & b;
    public static V V128AndNot(V a, V b) => a & ~b;
    public static V V128Or(V a, V b) => a | b;
    public static V V128Xor(V a, V b) => a ^ b;
    public static V V128Bitselect(V a, V b, V mask) => (a & mask) | (b & ~mask);
    public static int V128AnyTrue(V a) => a != V.Zero ? 1 : 0;

    // Integer lanes: tests, abs, neg, popcnt, shifts, arithmetic.

    public static int I8x16AllTrue(V a) => Vector128.EqualsAny(a, V.Zero) ? 0 : 1;
    public static int I16x8AllTrue(V a) => Vector128.EqualsAny(a.AsInt16(), Vector128<short>.Zero) ? 0 : 1;
    public static int I32x4AllTrue(V a) => Vector128.EqualsAny(a.AsInt32(), Vector128<int>.Zero) ? 0 : 1;
    public static int I64x2AllTrue(V a) => Vector128.EqualsAny(a.AsInt64(), Vector128<long>.Zero) ? 0 : 1;
    public static int I8x16Bitmask(V a) => (int)Vector128.ExtractMostSignificantBits(a);
    public static int I16x8Bitmask(V a) => (int)Vector128.ExtractMostSignificantBits(a.AsInt16());
    public static int I32x4Bitmask(V a) => (int)Vector128.ExtractMostSignificantBits(a.AsInt32());
    public static int I64x2Bitmask(V a) => (int)Vector128.ExtractMostSignificantBits(a.AsInt64());

    // Abs wraps (abs of the minimum is the minimum), so it is negation where the lane is negative.
    public static V I8x16Abs(V a) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsSByte(), Vector128<sbyte>.Zero), -a.AsSByte(), a.AsSByte()).AsByte();
    public static V I16x8Abs(V a) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsInt16(), Vector128<short>.Zero), -a.AsInt16(), a.AsInt16()).AsByte();
    public static V I32x4Abs(V a) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsInt32(), Vector128<int>.Zero), -a.AsInt32(), a.AsInt32()).AsByte();
    public static V I64x2Abs(V a) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsInt64(), Vector128<long>.Zero), -a.AsInt64(), a.AsInt64()).AsByte();
    public static V I8x16Neg(V a) => (-a.AsSByte()).AsByte();
    public static V I16x8Neg(V a) => (-a.AsInt16()).AsByte();
    public static V I32x4Neg(V a) => (-a.AsInt32()).AsByte();
    public static V I64x2Neg(V a) => (-a.AsInt64()).AsByte();

    public static V I8x16Popcnt(V a)
    {
        if (Ssse3.IsSupported)
        {
            // Nibble lookup table.
            var table = Vector128.Create((byte)0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4);
            var low = Ssse3.Shuffle(table, a & Vector128.Create((byte)0x0F));
            var high = Ssse3.Shuffle(table, Vector128.ShiftRightLogical(a.AsUInt16(), 4).AsByte() & Vector128.Create((byte)0x0F));
            return low + high;
        }

        Span<byte> lanes = stackalloc byte[16];
        for (var i = 0; i < 16; i++)
        {
            lanes[i] = (byte)BitOperations.PopCount(a.GetElement(i));
        }

        return Vector128.Create<byte>(lanes);
    }

    public static V I8x16Shl(V a, int n) => Vector128.ShiftLeft(a, n & 7);
    public static V I8x16ShrS(V a, int n) => Vector128.ShiftRightArithmetic(a.AsSByte(), n & 7).AsByte();
    public static V I8x16ShrU(V a, int n) => Vector128.ShiftRightLogical(a, n & 7);
    public static V I16x8Shl(V a, int n) => Vector128.ShiftLeft(a.AsInt16(), n & 15).AsByte();
    public static V I16x8ShrS(V a, int n) => Vector128.ShiftRightArithmetic(a.AsInt16(), n & 15).AsByte();
    public static V I16x8ShrU(V a, int n) => Vector128.ShiftRightLogical(a.AsUInt16(), n & 15).AsByte();
    public static V I32x4Shl(V a, int n) => Vector128.ShiftLeft(a.AsInt32(), n & 31).AsByte();
    public static V I32x4ShrS(V a, int n) => Vector128.ShiftRightArithmetic(a.AsInt32(), n & 31).AsByte();
    public static V I32x4ShrU(V a, int n) => Vector128.ShiftRightLogical(a.AsUInt32(), n & 31).AsByte();
    public static V I64x2Shl(V a, int n) => Vector128.ShiftLeft(a.AsInt64(), n & 63).AsByte();
    public static V I64x2ShrS(V a, int n) => Vector128.ShiftRightArithmetic(a.AsInt64(), n & 63).AsByte();
    public static V I64x2ShrU(V a, int n) => Vector128.ShiftRightLogical(a.AsUInt64(), n & 63).AsByte();

    public static V I8x16Add(V a, V b) => a + b;
    public static V I8x16Sub(V a, V b) => a - b;
    public static V I16x8Add(V a, V b) => (a.AsInt16() + b.AsInt16()).AsByte();
    public static V I16x8Sub(V a, V b) => (a.AsInt16() - b.AsInt16()).AsByte();
    public static V I16x8Mul(V a, V b) => (a.AsInt16() * b.AsInt16()).AsByte();
    public static V I32x4Add(V a, V b) => (a.AsInt32() + b.AsInt32()).AsByte();
    public static V I32x4Sub(V a, V b) => (a.AsInt32() - b.AsInt32()).AsByte();
    public static V I32x4Mul(V a, V b) => (a.AsInt32() * b.AsInt32()).AsByte();
    public static V I64x2Add(V a, V b) => (a.AsInt64() + b.AsInt64()).AsByte();
    public static V I64x2Sub(V a, V b) => (a.AsInt64() - b.AsInt64()).AsByte();
    public static V I64x2Mul(V a, V b) => (a.AsInt64() * b.AsInt64()).AsByte();

    public static V I8x16MinS(V a, V b) => Vector128.Min(a.AsSByte(), b.AsSByte()).AsByte();
    public static V I8x16MinU(V a, V b) => Vector128.Min(a, b);
    public static V I8x16MaxS(V a, V b) => Vector128.Max(a.AsSByte(), b.AsSByte()).AsByte();
    public static V I8x16MaxU(V a, V b) => Vector128.Max(a, b);
    public static V I16x8MinS(V a, V b) => Vector128.Min(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8MinU(V a, V b) => Vector128.Min(a.AsUInt16(), b.AsUInt16()).AsByte();
    public static V I16x8MaxS(V a, V b) => Vector128.Max(a.AsInt16(), b.AsInt16()).AsByte();
    public static V I16x8MaxU(V a, V b) => Vector128.Max(a.AsUInt16(), b.AsUInt16()).AsByte();
    public static V I32x4MinS(V a, V b) => Vector128.Min(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4MinU(V a, V b) => Vector128.Min(a.AsUInt32(), b.AsUInt32()).AsByte();
    public static V I32x4MaxS(V a, V b) => Vector128.Max(a.AsInt32(), b.AsInt32()).AsByte();
    public static V I32x4MaxU(V a, V b) => Vector128.Max(a.AsUInt32(), b.AsUInt32()).AsByte();

    // The rounding average without overflow: (a | b) - ((a ^ b) >> 1) is (a + b + 1) >> 1.
    public static V I8x16AvgrU(V a, V b) => (a | b) - Vector128.ShiftRightLogical(a ^ b, 1);
    public static V I16x8AvgrU(V a, V b) => ((a.AsUInt16() | b.AsUInt16()) - Vector128.ShiftRightLogical(a.AsUInt16() ^ b.AsUInt16(), 1)).AsByte();

    // Saturating arithmetic: SSE2 where it is there, otherwise widened, clamped and narrowed.

    public static V I8x16AddSatS(V a, V b) => Sse2.IsSupported ? Sse2.AddSaturate(a.AsSByte(), b.AsSByte()).AsByte() : SatS8(a, b, add: true);
    public static V I8x16AddSatU(V a, V b) => Sse2.IsSupported ? Sse2.AddSaturate(a, b) : SatU8(a, b, add: true);
    public static V I8x16SubSatS(V a, V b) => Sse2.IsSupported ? Sse2.SubtractSaturate(a.AsSByte(), b.AsSByte()).AsByte() : SatS8(a, b, add: false);
    public static V I8x16SubSatU(V a, V b) => Sse2.IsSupported ? Sse2.SubtractSaturate(a, b) : SatU8(a, b, add: false);
    public static V I16x8AddSatS(V a, V b) => Sse2.IsSupported ? Sse2.AddSaturate(a.AsInt16(), b.AsInt16()).AsByte() : SatS16(a, b, add: true);
    public static V I16x8AddSatU(V a, V b) => Sse2.IsSupported ? Sse2.AddSaturate(a.AsUInt16(), b.AsUInt16()).AsByte() : SatU16(a, b, add: true);
    public static V I16x8SubSatS(V a, V b) => Sse2.IsSupported ? Sse2.SubtractSaturate(a.AsInt16(), b.AsInt16()).AsByte() : SatS16(a, b, add: false);
    public static V I16x8SubSatU(V a, V b) => Sse2.IsSupported ? Sse2.SubtractSaturate(a.AsUInt16(), b.AsUInt16()).AsByte() : SatU16(a, b, add: false);

    private static V SatS8(V a, V b, bool add)
    {
        var (al, ah) = Vector128.Widen(a.AsSByte());
        var (bl, bh) = Vector128.Widen(b.AsSByte());
        return NarrowS16(add ? al + bl : al - bl, add ? ah + bh : ah - bh);
    }

    private static V SatU8(V a, V b, bool add)
    {
        var (al, ah) = Vector128.Widen(a);
        var (bl, bh) = Vector128.Widen(b);
        return NarrowU16(add ? (al + bl).AsInt16() : (al.AsInt16() - bl.AsInt16()), add ? (ah + bh).AsInt16() : (ah.AsInt16() - bh.AsInt16()));
    }

    private static V SatS16(V a, V b, bool add)
    {
        var (al, ah) = Vector128.Widen(a.AsInt16());
        var (bl, bh) = Vector128.Widen(b.AsInt16());
        return NarrowS32(add ? al + bl : al - bl, add ? ah + bh : ah - bh);
    }

    private static V SatU16(V a, V b, bool add)
    {
        var (al, ah) = Vector128.Widen(a.AsUInt16());
        var (bl, bh) = Vector128.Widen(b.AsUInt16());
        return NarrowU32(add ? (al + bl).AsInt32() : (al.AsInt32() - bl.AsInt32()), add ? (ah + bh).AsInt32() : (ah.AsInt32() - bh.AsInt32()));
    }

    // Narrowing with signed or unsigned saturation of signed lanes.

    private static V NarrowS16(Vector128<short> low, Vector128<short> high)
    {
        Vector128<short> min = Vector128.Create((short)sbyte.MinValue), max = Vector128.Create((short)sbyte.MaxValue);
        return Vector128.Narrow(Vector128.Min(Vector128.Max(low, min), max), Vector128.Min(Vector128.Max(high, min), max)).AsByte();
    }

    private static V NarrowU16(Vector128<short> low, Vector128<short> high)
    {
        Vector128<short> min = Vector128<short>.Zero, max = Vector128.Create((short)byte.MaxValue);
        return Vector128.Narrow(Vector128.Min(Vector128.Max(low, min), max).AsUInt16(), Vector128.Min(Vector128.Max(high, min), max).AsUInt16());
    }

    private static V NarrowS32(Vector128<int> low, Vector128<int> high)
    {
        Vector128<int> min = Vector128.Create((int)short.MinValue), max = Vector128.Create((int)short.MaxValue);
        return Vector128.Narrow(Vector128.Min(Vector128.Max(low, min), max), Vector128.Min(Vector128.Max(high, min), max)).AsByte();
    }

    private static V NarrowU32(Vector128<int> low, Vector128<int> high)
    {
        Vector128<int> min = Vector128<int>.Zero, max = Vector128.Create((int)ushort.MaxValue);
        return Vector128.Narrow(Vector128.Min(Vector128.Max(low, min), max).AsUInt32(), Vector128.Min(Vector128.Max(high, min), max).AsUInt32()).AsByte();
    }

    public static V I8x16NarrowI16x8S(V a, V b) => Sse2.IsSupported ? Sse2.PackSignedSaturate(a.AsInt16(), b.AsInt16()).AsByte() : NarrowS16(a.AsInt16(), b.AsInt16());
    public static V I8x16NarrowI16x8U(V a, V b) => Sse2.IsSupported ? Sse2.PackUnsignedSaturate(a.AsInt16(), b.AsInt16()) : NarrowU16(a.AsInt16(), b.AsInt16());
    public static V I16x8NarrowI32x4S(V a, V b) => Sse2.IsSupported ? Sse2.PackSignedSaturate(a.AsInt32(), b.AsInt32()).AsByte() : NarrowS32(a.AsInt32(), b.AsInt32());
    public static V I16x8NarrowI32x4U(V a, V b) => Sse41.IsSupported ? Sse41.PackUnsignedSaturate(a.AsInt32(), b.AsInt32()).AsByte() : NarrowU32(a.AsInt32(), b.AsInt32());

    // Extending, extending multiplication and pairwise addition.

    public static V I16x8ExtendLowI8x16S(V a) => Vector128.WidenLower(a.AsSByte()).AsByte();
    public static V I16x8ExtendHighI8x16S(V a) => Vector128.WidenUpper(a.AsSByte()).AsByte();
    public static V I16x8ExtendLowI8x16U(V a) => Vector128.WidenLower(a).AsByte();
    public static V I16x8ExtendHighI8x16U(V a) => Vector128.WidenUpper(a).AsByte();
    public static V I32x4ExtendLowI16x8S(V a) => Vector128.WidenLower(a.AsInt16()).AsByte();
    public static V I32x4ExtendHighI16x8S(V a) => Vector128.WidenUpper(a.AsInt16()).AsByte();
    public static V I32x4ExtendLowI16x8U(V a) => Vector128.WidenLower(a.AsUInt16()).AsByte();
    public static V I32x4ExtendHighI16x8U(V a) => Vector128.WidenUpper(a.AsUInt16()).AsByte();
    public static V I64x2ExtendLowI32x4S(V a) => Vector128.WidenLower(a.AsInt32()).AsByte();
    public static V I64x2ExtendHighI32x4S(V a) => Vector128.WidenUpper(a.AsInt32()).AsByte();
    public static V I64x2ExtendLowI32x4U(V a) => Vector128.WidenLower(a.AsUInt32()).AsByte();
    public static V I64x2ExtendHighI32x4U(V a) => Vector128.WidenUpper(a.AsUInt32()).AsByte();

    public static V I16x8ExtmulLowI8x16S(V a, V b) => (Vector128.WidenLower(a.AsSByte()) * Vector128.WidenLower(b.AsSByte())).AsByte();
    public static V I16x8ExtmulHighI8x16S(V a, V b) => (Vector128.WidenUpper(a.AsSByte()) * Vector128.WidenUpper(b.AsSByte())).AsByte();
    public static V I16x8ExtmulLowI8x16U(V a, V b) => (Vector128.WidenLower(a) * Vector128.WidenLower(b)).AsByte();
    public static V I16x8ExtmulHighI8x16U(V a, V b) => (Vector128.WidenUpper(a) * Vector128.WidenUpper(b)).AsByte();
    public static V I32x4ExtmulLowI16x8S(V a, V b) => (Vector128.WidenLower(a.AsInt16()) * Vector128.WidenLower(b.AsInt16())).AsByte();
    public static V I32x4ExtmulHighI16x8S(V a, V b) => (Vector128.WidenUpper(a.AsInt16()) * Vector128.WidenUpper(b.AsInt16())).AsByte();
    public static V I32x4ExtmulLowI16x8U(V a, V b) => (Vector128.WidenLower(a.AsUInt16()) * Vector128.WidenLower(b.AsUInt16())).AsByte();
    public static V I32x4ExtmulHighI16x8U(V a, V b) => (Vector128.WidenUpper(a.AsUInt16()) * Vector128.WidenUpper(b.AsUInt16())).AsByte();
    public static V I64x2ExtmulLowI32x4S(V a, V b) => (Vector128.WidenLower(a.AsInt32()) * Vector128.WidenLower(b.AsInt32())).AsByte();
    public static V I64x2ExtmulHighI32x4S(V a, V b) => (Vector128.WidenUpper(a.AsInt32()) * Vector128.WidenUpper(b.AsInt32())).AsByte();
    public static V I64x2ExtmulLowI32x4U(V a, V b) => (Vector128.WidenLower(a.AsUInt32()) * Vector128.WidenLower(b.AsUInt32())).AsByte();
    public static V I64x2ExtmulHighI32x4U(V a, V b) => (Vector128.WidenUpper(a.AsUInt32()) * Vector128.WidenUpper(b.AsUInt32())).AsByte();

    // Pairwise: the even lane is the low half of the wider lane, the odd lane its high half.
    public static V I16x8ExtaddPairwiseI8x16S(V a) =>
        (Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(a.AsInt16(), 8), 8) + Vector128.ShiftRightArithmetic(a.AsInt16(), 8)).AsByte();
    public static V I16x8ExtaddPairwiseI8x16U(V a) =>
        ((a.AsUInt16() & Vector128.Create((ushort)0xFF)) + Vector128.ShiftRightLogical(a.AsUInt16(), 8)).AsByte();
    public static V I32x4ExtaddPairwiseI16x8S(V a) =>
        (Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(a.AsInt32(), 16), 16) + Vector128.ShiftRightArithmetic(a.AsInt32(), 16)).AsByte();
    public static V I32x4ExtaddPairwiseI16x8U(V a) =>
        ((a.AsUInt32() & Vector128.Create(0xFFFFu)) + Vector128.ShiftRightLogical(a.AsUInt32(), 16)).AsByte();

    public static V I32x4DotI16x8S(V a, V b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyAddAdjacent(a.AsInt16(), b.AsInt16()).AsByte();
        }

        var even = Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(a.AsInt32(), 16), 16) * Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(b.AsInt32(), 16), 16);
        var odd = Vector128.ShiftRightArithmetic(a.AsInt32(), 16) * Vector128.ShiftRightArithmetic(b.AsInt32(), 16);
        return (even + odd).AsByte();
    }

    public static V I16x8Q15mulrSatS(V a, V b)
    {
        if (Ssse3.IsSupported)
        {
            // pmulhrsw gives 0x8000 for 0x8000 * 0x8000 where the saturated result is 0x7FFF.
            var product = Ssse3.MultiplyHighRoundScale(a.AsInt16(), b.AsInt16());
            return (product ^ Vector128.Equals(product, Vector128.Create(short.MinValue))).AsByte();
        }

        var (al, ah) = Vector128.Widen(a.AsInt16());
        var (bl, bh) = Vector128.Widen(b.AsInt16());
        var round = Vector128.Create(0x4000);
        return NarrowS32(Vector128.ShiftRightArithmetic((al * bl) + round, 15), Vector128.ShiftRightArithmetic((ah * bh) + round, 15));
    }

    // Float lanes. Abs and neg change only the sign bit, also of a NaN.

    public static V F32x4Abs(V a) => (a.AsUInt32() & Vector128.Create(0x7FFFFFFFu)).AsByte();
    public static V F32x4Neg(V a) => (a.AsUInt32() ^ Vector128.Create(0x80000000u)).AsByte();
    public static V F64x2Abs(V a) => (a.AsUInt64() & Vector128.Create(0x7FFFFFFFFFFFFFFFul)).AsByte();
    public static V F64x2Neg(V a) => (a.AsUInt64() ^ Vector128.Create(0x8000000000000000ul)).AsByte();
    public static V F32x4Sqrt(V a) => Vector128.Sqrt(a.AsSingle()).AsByte();
    public static V F64x2Sqrt(V a) => Vector128.Sqrt(a.AsDouble()).AsByte();
    public static V F32x4Add(V a, V b) => (a.AsSingle() + b.AsSingle()).AsByte();
    public static V F32x4Sub(V a, V b) => (a.AsSingle() - b.AsSingle()).AsByte();
    public static V F32x4Mul(V a, V b) => (a.AsSingle() * b.AsSingle()).AsByte();
    public static V F32x4Div(V a, V b) => (a.AsSingle() / b.AsSingle()).AsByte();
    public static V F64x2Add(V a, V b) => (a.AsDouble() + b.AsDouble()).AsByte();
    public static V F64x2Sub(V a, V b) => (a.AsDouble() - b.AsDouble()).AsByte();
    public static V F64x2Mul(V a, V b) => (a.AsDouble() * b.AsDouble()).AsByte();
    public static V F64x2Div(V a, V b) => (a.AsDouble() / b.AsDouble()).AsByte();

    // min/max: a NaN operand gives a NaN (a + b quiets it), and -0 is less than +0 (equal lanes combine their sign bits).
    public static V F32x4Min(V a, V b)
    {
        Vector128<float> x = a.AsSingle(), y = b.AsSingle();
        var result = Vector128.ConditionalSelect(Vector128.LessThan(x, y), x, y);
        result = Vector128.ConditionalSelect(Vector128.Equals(x, y), x | y, result);
        return Vector128.ConditionalSelect(~(Vector128.Equals(x, x) & Vector128.Equals(y, y)), x + y, result).AsByte();
    }

    public static V F32x4Max(V a, V b)
    {
        Vector128<float> x = a.AsSingle(), y = b.AsSingle();
        var result = Vector128.ConditionalSelect(Vector128.GreaterThan(x, y), x, y);
        result = Vector128.ConditionalSelect(Vector128.Equals(x, y), x & y, result);
        return Vector128.ConditionalSelect(~(Vector128.Equals(x, x) & Vector128.Equals(y, y)), x + y, result).AsByte();
    }

    public static V F64x2Min(V a, V b)
    {
        Vector128<double> x = a.AsDouble(), y = b.AsDouble();
        var result = Vector128.ConditionalSelect(Vector128.LessThan(x, y), x, y);
        result = Vector128.ConditionalSelect(Vector128.Equals(x, y), x | y, result);
        return Vector128.ConditionalSelect(~(Vector128.Equals(x, x) & Vector128.Equals(y, y)), x + y, result).AsByte();
    }

    public static V F64x2Max(V a, V b)
    {
        Vector128<double> x = a.AsDouble(), y = b.AsDouble();
        var result = Vector128.ConditionalSelect(Vector128.GreaterThan(x, y), x, y);
        result = Vector128.ConditionalSelect(Vector128.Equals(x, y), x & y, result);
        return Vector128.ConditionalSelect(~(Vector128.Equals(x, x) & Vector128.Equals(y, y)), x + y, result).AsByte();
    }

    // pmin/pmax are the plain comparisons: b < a ? b : a and a < b ? b : a, a NaN passes through unchanged.
    public static V F32x4Pmin(V a, V b) => Vector128.ConditionalSelect(Vector128.LessThan(b.AsSingle(), a.AsSingle()), b.AsSingle(), a.AsSingle()).AsByte();
    public static V F32x4Pmax(V a, V b) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsSingle(), b.AsSingle()), b.AsSingle(), a.AsSingle()).AsByte();
    public static V F64x2Pmin(V a, V b) => Vector128.ConditionalSelect(Vector128.LessThan(b.AsDouble(), a.AsDouble()), b.AsDouble(), a.AsDouble()).AsByte();
    public static V F64x2Pmax(V a, V b) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsDouble(), b.AsDouble()), b.AsDouble(), a.AsDouble()).AsByte();

    // Rounding: SSE4.1's roundps/roundpd, otherwise per lane; a NaN lane becomes a quiet NaN.

    public static V F32x4Ceil(V a) => QuietNaN(a.AsSingle(), Sse41.IsSupported ? Sse41.Ceiling(a.AsSingle()) : Lanes(a.AsSingle(), MathF.Ceiling));
    public static V F32x4Floor(V a) => QuietNaN(a.AsSingle(), Sse41.IsSupported ? Sse41.Floor(a.AsSingle()) : Lanes(a.AsSingle(), MathF.Floor));
    public static V F32x4Trunc(V a) => QuietNaN(a.AsSingle(), Sse41.IsSupported ? Sse41.RoundToZero(a.AsSingle()) : Lanes(a.AsSingle(), MathF.Truncate));
    public static V F32x4Nearest(V a) => QuietNaN(a.AsSingle(), Sse41.IsSupported ? Sse41.RoundToNearestInteger(a.AsSingle()) : Lanes(a.AsSingle(), x => MathF.Round(x, MidpointRounding.ToEven)));
    public static V F64x2Ceil(V a) => QuietNaN(a.AsDouble(), Sse41.IsSupported ? Sse41.Ceiling(a.AsDouble()) : Lanes(a.AsDouble(), Math.Ceiling));
    public static V F64x2Floor(V a) => QuietNaN(a.AsDouble(), Sse41.IsSupported ? Sse41.Floor(a.AsDouble()) : Lanes(a.AsDouble(), Math.Floor));
    public static V F64x2Trunc(V a) => QuietNaN(a.AsDouble(), Sse41.IsSupported ? Sse41.RoundToZero(a.AsDouble()) : Lanes(a.AsDouble(), Math.Truncate));
    public static V F64x2Nearest(V a) => QuietNaN(a.AsDouble(), Sse41.IsSupported ? Sse41.RoundToNearestInteger(a.AsDouble()) : Lanes(a.AsDouble(), x => Math.Round(x, MidpointRounding.ToEven)));

    private static V QuietNaN(Vector128<float> input, Vector128<float> result) =>
        Vector128.ConditionalSelect(Vector128.Equals(input, input), result, input + input).AsByte();

    private static V QuietNaN(Vector128<double> input, Vector128<double> result) =>
        Vector128.ConditionalSelect(Vector128.Equals(input, input), result, input + input).AsByte();

    private static Vector128<float> Lanes(Vector128<float> a, Func<float, float> f) =>
        Vector128.Create(f(a.GetElement(0)), f(a.GetElement(1)), f(a.GetElement(2)), f(a.GetElement(3)));

    private static Vector128<double> Lanes(Vector128<double> a, Func<double, double> f) =>
        Vector128.Create(f(a.GetElement(0)), f(a.GetElement(1)));

    // Conversions.

    public static V F32x4ConvertI32x4S(V a) => Vector128.ConvertToSingle(a.AsInt32()).AsByte();

    // Exact halves, so the one addition rounds once: hi * 65536 + lo.
    public static V F32x4ConvertI32x4U(V a) =>
        ((Vector128.ConvertToSingle(Vector128.ShiftRightLogical(a.AsUInt32(), 16).AsInt32()) * Vector128.Create(65536f))
         + Vector128.ConvertToSingle((a.AsUInt32() & Vector128.Create(0xFFFFu)).AsInt32())).AsByte();

    public static V I32x4TruncSatF32x4S(V a)
    {
        var x = a.AsSingle();
        return Vector128.Create(I32TruncSatF32S(x.GetElement(0)), I32TruncSatF32S(x.GetElement(1)), I32TruncSatF32S(x.GetElement(2)), I32TruncSatF32S(x.GetElement(3))).AsByte();
    }

    public static V I32x4TruncSatF32x4U(V a)
    {
        var x = a.AsSingle();
        return Vector128.Create(I32TruncSatF32U(x.GetElement(0)), I32TruncSatF32U(x.GetElement(1)), I32TruncSatF32U(x.GetElement(2)), I32TruncSatF32U(x.GetElement(3))).AsByte();
    }

    public static V I32x4TruncSatF64x2SZero(V a)
    {
        var x = a.AsDouble();
        return Vector128.Create(I32TruncSatF64S(x.GetElement(0)), I32TruncSatF64S(x.GetElement(1)), 0, 0).AsByte();
    }

    public static V I32x4TruncSatF64x2UZero(V a)
    {
        var x = a.AsDouble();
        return Vector128.Create(I32TruncSatF64U(x.GetElement(0)), I32TruncSatF64U(x.GetElement(1)), 0, 0).AsByte();
    }

    public static V F64x2ConvertLowI32x4S(V a) => Vector128.Create((double)a.AsInt32().GetElement(0), a.AsInt32().GetElement(1)).AsByte();
    public static V F64x2ConvertLowI32x4U(V a) => Vector128.Create((double)a.AsUInt32().GetElement(0), a.AsUInt32().GetElement(1)).AsByte();
    public static V F32x4DemoteF64x2Zero(V a) => Vector128.Create((float)a.AsDouble().GetElement(0), (float)a.AsDouble().GetElement(1), 0f, 0f).AsByte();
    public static V F64x2PromoteLowF32x4(V a) => Vector128.Create((double)a.AsSingle().GetElement(0), a.AsSingle().GetElement(1)).AsByte();
}
