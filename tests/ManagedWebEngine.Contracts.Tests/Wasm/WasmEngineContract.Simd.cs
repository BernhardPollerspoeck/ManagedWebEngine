using System.Runtime.InteropServices;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Contracts.Tests.Wasm;

/// <summary>The fixed-width SIMD instructions (v128): a sample of every instruction group, and v128 across host calls.</summary>
public abstract partial class WasmEngineContract
{
    private static readonly WasmValueType V128 = WasmValueType.V128;

    /// <summary>A 0xFD-prefixed instruction and its immediate bytes.</summary>
    private static WasmCode Simd(WasmCode code, uint sub, params byte[] immediates) => code.Op(0xFD).U32(sub).Op(immediates);

    private static WasmValue V<T>(params T[] lanes) where T : struct
    {
        var bytes = MemoryMarshal.AsBytes(lanes.AsSpan());
        return WasmValue.V128(BitConverter.ToInt64(bytes), BitConverter.ToInt64(bytes[8..]));
    }

    private static T[] Lanes<T>(WasmValue value) where T : struct
    {
        var (low, high) = value.AsV128();
        return MemoryMarshal.Cast<byte, T>([.. BitConverter.GetBytes(low), .. BitConverter.GetBytes(high)]).ToArray();
    }

    /// <summary>Runs one SIMD instruction (with its immediates) over the arguments, which are pushed in order.</summary>
    private WasmValue RunSimd(WasmValueType result, uint sub, byte[] immediates, params WasmValue[] arguments)
    {
        var code = new WasmCode();
        for (var i = 0u; i < arguments.Length; i++)
        {
            code.LocalGet(i);
        }

        return Run(Fn([.. arguments.Select(a => a.Type)], result), Simd(code, sub, immediates), arguments);
    }

    private WasmValue RunSimd(uint sub, params WasmValue[] arguments) => RunSimd(V128, sub, [], arguments);

    [Fact]
    public void Simd_loads_and_stores_with_extend_splat_zero_and_lane_forms()
    {
        var data = Enumerable.Range(0, 32).Select(i => (byte)((i * 37) + 0x80)).ToArray();
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddActiveData(0, data);
        void Load(string name, uint sub, params byte[] memarg) =>
            builder.AddExportedFunction(name, Fn([I32], V128), Simd(new WasmCode().LocalGet(0), sub, memarg));
        Load("load", 0, 4, 0);
        Load("load8x8_s", 1, 3, 0);
        Load("load16x4_u", 4, 3, 0);
        Load("load32x2_s", 5, 3, 4);
        Load("load8_splat", 7, 0, 3);
        Load("load64_splat", 10, 3, 8);
        Load("load32_zero", 92, 2, 0);
        Load("load64_zero", 93, 3, 0);
        builder.AddExportedFunction("load16_lane", Fn([I32, V128], V128), Simd(new WasmCode().LocalGet(0).LocalGet(1), 85, 1, 2, 3));
        builder.AddExportedFunction("store", Fn([I32, V128]), Simd(new WasmCode().LocalGet(0).LocalGet(1), 11, 4, 0));
        builder.AddExportedFunction("store32_lane", Fn([I32, V128]), Simd(new WasmCode().LocalGet(0).LocalGet(1), 90, 2, 0, 2));
        var instance = Instantiate(builder);
        var memory = (IWasmMemory)instance.Exports["memory"];
        WasmValue At(string name, int address) => Call(instance, name, WasmValue.I32(address)).Single();

        Assert.Equal(data[..16], Lanes<byte>(At("load", 0)));
        Assert.Equal(data[1..17], Lanes<byte>(At("load", 1)));
        Assert.Equal(data[..8].Select(b => (short)(sbyte)b), Lanes<short>(At("load8x8_s", 0)));
        Assert.Equal(MemoryMarshal.Cast<byte, ushort>(data.AsSpan(0, 8)).ToArray().Select(u => (int)u), Lanes<int>(At("load16x4_u", 0)));
        Assert.Equal(MemoryMarshal.Cast<byte, int>(data.AsSpan(4, 8)).ToArray().Select(i => (long)i), Lanes<long>(At("load32x2_s", 0)));
        Assert.Equal(Enumerable.Repeat(data[3], 16), Lanes<byte>(At("load8_splat", 0)));
        Assert.Equal(Enumerable.Repeat(BitConverter.ToUInt64(data, 8), 2), Lanes<ulong>(At("load64_splat", 0)));
        Assert.Equal([BitConverter.ToUInt32(data, 0), 0u, 0u, 0u], Lanes<uint>(At("load32_zero", 0)));
        Assert.Equal([BitConverter.ToUInt64(data, 0), 0ul], Lanes<ulong>(At("load64_zero", 0)));
        Assert.Equal([0, 0, 0, BitConverter.ToUInt16(data, 2), 0, 0, 0, 0],
            Lanes<ushort>(Call(instance, "load16_lane", WasmValue.I32(0), V<ushort>(0, 0, 0, 0, 0, 0, 0, 0)).Single()));

        Call(instance, "store", WasmValue.I32(100), V(1, 2, 3, 4));
        Assert.Equal(MemoryMarshal.AsBytes<int>([1, 2, 3, 4]).ToArray(), memory.GetSpan(100, 16).ToArray());
        Call(instance, "store32_lane", WasmValue.I32(200), V(5, 6, 7, 8));
        Assert.Equal(7, BitConverter.ToInt32(memory.GetSpan(200, 4)));

        var outOfBounds = Assert.Throws<WasmRuntimeError>(() => At("load", 65536 - 8));
        Assert.Equal(WasmTrapKind.MemoryOutOfBounds, outOfBounds.Trap);
    }

    [Fact]
    public void Simd_const_shuffle_swizzle_and_splat()
    {
        var a = V(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        var b = V(Enumerable.Range(16, 16).Select(i => (byte)i).ToArray());
        byte[] shuffle = [31, 0, 30, 1, 29, 2, 28, 3, 16, 15, 17, 14, 18, 13, 19, 12];
        byte[] constant = [.. Enumerable.Range(0, 16).Select(i => (byte)(0xF0 + i))];

        Assert.Equal(shuffle, Lanes<byte>(RunSimd(V128, 13, shuffle, a, b)));
        byte[] indices = [15, 14, 13, 12, 16, 0xFF, 0x80, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        Assert.Equal(indices.Select(i => i < 16 ? i : (byte)0), Lanes<byte>(RunSimd(14, a, V(indices))));
        Assert.Equal(constant, Lanes<byte>(Run(Fn([], V128), Simd(new WasmCode(), 12, constant))));
        Assert.Equal(Enumerable.Repeat((byte)0x34, 16), Lanes<byte>(RunSimd(15, WasmValue.I32(0x1234))));
        Assert.Equal([-7, -7, -7, -7], Lanes<int>(RunSimd(17, WasmValue.I32(-7))));
        Assert.Equal([2.5, 2.5], Lanes<double>(RunSimd(20, WasmValue.F64(2.5))));
    }

    [Fact]
    public void Simd_lane_extract_and_replace()
    {
        var bytes = V<sbyte>(0, -1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        Assert.Equal(-1, RunSimd(I32, 21, [1], bytes).AsI32());
        Assert.Equal(255, RunSimd(I32, 22, [1], bytes).AsI32());
        Assert.Equal(3.5f, RunSimd(F32, 31, [2], V(1f, 2f, 3.5f, 4f)).AsF32());
        Assert.Equal([10L, -9L], Lanes<long>(RunSimd(V128, 30, [1], V(10L, 20L), WasmValue.I64(-9))));
        Assert.Throws<WasmCompileError>(() => RunSimd(I32, 21, [16], bytes));
    }

    [Fact]
    public void Simd_integer_arithmetic_shifts_and_lane_operations()
    {
        Assert.Equal([int.MinValue, 0, 7, -2], Lanes<int>(RunSimd(174, V(int.MaxValue, -1, 3, -1), V(1, 1, 4, -1))));
        Assert.Equal([unchecked((short)(300 * 300)), -6, 0, 1, 2, 3, 4, 5],
            Lanes<short>(RunSimd(149, V<short>(300, 2, 0, 1, 1, 1, 1, 1), V<short>(300, -3, 5, 1, 2, 3, 4, 5))));
        Assert.Equal([unchecked(long.MaxValue * 3), -8L], Lanes<long>(RunSimd(213, V(long.MaxValue, 2L), V(3L, -4L))));
        Assert.Equal([int.MinValue, 5, 5, 0], Lanes<int>(RunSimd(160, V(int.MinValue, -5, 5, 0))));
        Assert.Equal(Enumerable.Repeat((sbyte)-128, 16), Lanes<sbyte>(RunSimd(97, V(Enumerable.Repeat((sbyte)-128, 16).ToArray()))));
        // The shift count is taken modulo the lane width.
        Assert.Equal(Enumerable.Repeat((byte)0x02, 16), Lanes<byte>(RunSimd(107, V(Enumerable.Repeat((byte)0x81, 16).ToArray()), WasmValue.I32(9))));
        Assert.Equal([-4, 4, -1, 0], Lanes<int>(RunSimd(172, V(-8, 8, -1, 1), WasmValue.I32(33))));
        Assert.Equal([0, 1, 8, 4, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 7],
            Lanes<byte>(RunSimd(98, V<byte>(0, 1, 0xFF, 0x0F, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0x7F))));
        Assert.Equal([2, 65535, 1, 0, 0, 0, 0, 0], Lanes<ushort>(RunSimd(155, V<ushort>(1, 65535, 1, 0, 0, 0, 0, 0), V<ushort>(2, 65535, 0, 0, 0, 0, 0, 0))));
        Assert.Equal(Enumerable.Repeat((sbyte)-3, 16), Lanes<sbyte>(RunSimd(118, V(Enumerable.Repeat((sbyte)-3, 16).ToArray()), V(Enumerable.Repeat((sbyte)4, 16).ToArray()))));
    }

    [Fact]
    public void Simd_float_arithmetic_with_nan_and_signed_zero_in_min_and_max()
    {
        var nan = float.NaN;
        Assert.Equal([1.5f, -1f, float.PositiveInfinity, 0f], Lanes<float>(RunSimd(228, V(1f, -2f, 3e38f, -0f), V(0.5f, 1f, 3e38f, 0f))));
        Assert.Equal([0.5, double.PositiveInfinity], Lanes<double>(RunSimd(243, V(1.0, 1.0), V(2.0, 0.0))));
        Assert.Equal([2f, 3f, 0f, nan], Lanes<float>(RunSimd(227, V(4f, 9f, 0f, -1f))));

        var min = Lanes<float>(RunSimd(232, V(-0f, 0f, nan, 1f), V(0f, -0f, 1f, nan)));
        Assert.True(float.IsNegative(min[0]) && min[0] == 0);
        Assert.True(float.IsNegative(min[1]) && min[1] == 0);
        Assert.True(float.IsNaN(min[2]) && float.IsNaN(min[3]));
        var max = Lanes<float>(RunSimd(233, V(-0f, 0f, nan, 1f), V(0f, -0f, 2f, nan)));
        Assert.True(float.IsPositive(max[0]) && float.IsPositive(max[1]));
        Assert.True(float.IsNaN(max[2]) && float.IsNaN(max[3]));
        // pmin is b < a ? b : a, so a NaN in a passes through and a NaN in b does not.
        var pmin = Lanes<float>(RunSimd(234, V(nan, 1f, 3f, 2f), V(1f, nan, 2f, 3f)));
        Assert.True(float.IsNaN(pmin[0]));
        Assert.Equal([1f, 2f, 2f], pmin[1..]);
        Assert.Equal([2f, -0f, 4f, -2f], Lanes<float>(RunSimd(106, V(2.5f, -0.5f, 3.5f, -2.5f))));
    }

    [Fact]
    public void Simd_comparisons_give_lane_masks()
    {
        Assert.Equal([-1, 0, 0, 0], Lanes<int>(RunSimd(57, V(-1, 1, 2, 3), V(1, 1, 1, 1))));
        Assert.Equal([0, 0, 0, 0], Lanes<int>(RunSimd(58, V(-1, 1, 2, 3), V(1, 1, 1, 1))));
        Assert.Equal([-1, 0, 0, -1], Lanes<int>(RunSimd(65, V(1f, float.NaN, 0f, -0f), V(1f, float.NaN, 1f, 0f))));
        Assert.Equal([-1L, 0L], Lanes<long>(RunSimd(217, V(0L, long.MinValue), V(long.MinValue, 0L))));
    }

    [Fact]
    public void Simd_bitwise_operations_and_tests()
    {
        var a = V(0x0F0F0F0F, -1, 0, 0x12345678);
        var b = V(0x00FF00FF, 0, -1, 0x0000FFFF);

        Assert.Equal([0x000F000F, 0, 0, 0x00005678], Lanes<int>(RunSimd(78, a, b)));
        Assert.Equal([0x0F000F00, -1, 0, 0x12340000], Lanes<int>(RunSimd(79, a, b)));
        Assert.Equal([0x0F0F0F0F, 0, 0, 0x12345678], Lanes<int>(RunSimd(82, a, V(0, 0, 0, 0), V(-1, 0, 0, -1))));
        Assert.Equal(1, RunSimd(I32, 83, [], V(0, 0, 0, 1)).AsI32());
        Assert.Equal(0, RunSimd(I32, 83, [], V(0, 0, 0, 0)).AsI32());
        Assert.Equal(0, RunSimd(I32, 163, [], V(1, 2, 0, 4)).AsI32());
        Assert.Equal(1, RunSimd(I32, 163, [], V(1, 2, 3, 4)).AsI32());
        Assert.Equal(0b1000_0000_0000_0011, RunSimd(I32, 100, [], V<sbyte>(-1, -128, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, -5)).AsI32());
    }

    [Fact]
    public void Simd_saturating_narrowing_extending_and_widening_operations()
    {
        Assert.Equal(127, Lanes<sbyte>(RunSimd(111, V(Enumerable.Repeat((sbyte)127, 16).ToArray()), V(Enumerable.Repeat((sbyte)1, 16).ToArray())))[0]);
        Assert.Equal(255, Lanes<byte>(RunSimd(112, V(Enumerable.Repeat((byte)255, 16).ToArray()), V(Enumerable.Repeat((byte)1, 16).ToArray())))[0]);
        Assert.Equal(0, Lanes<byte>(RunSimd(115, V(new byte[16]), V(Enumerable.Repeat((byte)1, 16).ToArray())))[0]);
        Assert.Equal([127, -128, 5, -5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            Lanes<sbyte>(RunSimd(101, V<short>(300, -300, 5, -5, 0, 0, 0, 0), V(new short[8]))));
        Assert.Equal([255, 0, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            Lanes<byte>(RunSimd(102, V<short>(300, -1, 7, 0, 0, 0, 0, 0), V(new short[8]))));
        Assert.Equal([65535, 0, 9, 0, 0, 0, 0, 0], Lanes<ushort>(RunSimd(134, V(70000, -1, 9, 0), V(0, 0, 0, 0))));
        Assert.Equal([8, 9, 10, 11, 12, 13, 14, 255],
            Lanes<short>(RunSimd(138, V<byte>(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 255))));
        Assert.Equal([-2 * 30000, 32767 * 32767, 0, 0], Lanes<int>(RunSimd(188, V<short>(-2, 32767, 0, 0, 9, 9, 9, 9), V<short>(30000, 32767, 0, 0, 9, 9, 9, 9))));
        Assert.Equal([-2, -1, 254, 0, 0, 0, 0, 0],
            Lanes<short>(RunSimd(124, V<sbyte>(-1, -1, 127, -128, 127, 127, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))));
        Assert.Equal([32767, -16384, 0, 0, 0, 0, 0, 0],
            Lanes<short>(RunSimd(130, V<short>(-32768, 16384, 0, 0, 0, 0, 0, 0), V<short>(-32768, -32768, 0, 0, 0, 0, 0, 0))));
    }

    [Fact]
    public void Simd_dot_product()
    {
        Assert.Equal([(1 * 5) + (2 * 6), (3 * 7) + (4 * 8), int.MinValue, -2],
            Lanes<int>(RunSimd(186, V<short>(1, 2, 3, 4, -32768, -32768, -1, 1), V<short>(5, 6, 7, 8, -32768, -32768, 1, -1))));
    }

    [Fact]
    public void Simd_conversions_saturate_and_round_exactly()
    {
        Assert.Equal([0, int.MaxValue, int.MinValue, -1], Lanes<int>(RunSimd(248, V(float.NaN, 3e9f, -3e9f, -1.7f))));
        Assert.Equal([0u, uint.MaxValue, 3u, 0u], Lanes<uint>(RunSimd(249, V(-1f, 5e9f, 3.9f, float.NaN))));
        Assert.Equal([4294967296f, 0f, 16777216f, 1f], Lanes<float>(RunSimd(251, V(uint.MaxValue, 0u, 16777217u, 1u))));
        Assert.Equal([int.MaxValue, -3, 0, 0], Lanes<int>(RunSimd(252, V(1e10, -3.9))));
        Assert.Equal([4294967295.0, 1.0], Lanes<double>(RunSimd(255, V(uint.MaxValue, 1u, 7u, 7u))));
        Assert.Equal([1.5f, float.PositiveInfinity, 0f, 0f], Lanes<float>(RunSimd(94, V(1.5, 1e300))));
        Assert.Equal([0.25, -2.0], Lanes<double>(RunSimd(95, V(0.25f, -2f, 9f, 9f))));
    }

    [Fact]
    public void V128_values_cross_host_calls_globals_and_select()
    {
        var engine = CreateEngine();
        var seen = new List<int[]>();
        var host = engine.CreateFunction(Fn([V128], V128), (arguments, results) =>
        {
            seen.Add(Lanes<int>(arguments[0]));
            results[0] = V(Lanes<int>(arguments[0]).Select(x => x * 10).ToArray());
        });
        var imported = engine.CreateGlobal(new WasmGlobalType(V128, false), V(9, 8, 7, 6));
        var builder = new WasmModuleBuilder();
        var hostIndex = builder.ImportFunction("env", "host", Fn([V128], V128));
        var importedIndex = builder.ImportGlobal("env", "g", new WasmGlobalType(V128, false));
        var mutable = builder.AddGlobal(new WasmGlobalType(V128, true), Simd(new WasmCode(), 12, MemoryMarshal.AsBytes<int>([1, 2, 3, 4]).ToArray()));
        builder.Export("mutable", WasmExternKind.Global, mutable);
        // host(x + mutable), then the result into mutable.
        builder.AddExportedFunction("f", Fn([V128], V128), Simd(new WasmCode().LocalGet(0).GlobalGet((uint)mutable), 174)
            .Call(hostIndex).GlobalSet((uint)mutable).GlobalGet((uint)mutable));
        builder.AddExportedFunction("imported", Fn([], V128), new WasmCode().GlobalGet((uint)importedIndex));
        builder.AddExportedFunction("pick", Fn([V128, V128, I32], V128), new WasmCode().LocalGet(0).LocalGet(1).LocalGet(2).Op(0x1B));
        var instance = engine.Instantiate(engine.Compile(builder.Build()), import => import.Name == "host" ? host : imported);

        Assert.Equal([110, 220, 330, 440], Lanes<int>(Call(instance, "f", V(10, 20, 30, 40)).Single()));
        Assert.Equal([11, 22, 33, 44], seen.Single());
        Assert.Equal([110, 220, 330, 440], Lanes<int>(((IWasmGlobal)instance.Exports["mutable"]).Value));
        ((IWasmGlobal)instance.Exports["mutable"]).Value = V(0, 0, 0, 1);
        Assert.Equal([0, 0, 0, 10], Lanes<int>(Call(instance, "f", V(0, 0, 0, 0)).Single()));
        Assert.Equal([9, 8, 7, 6], Lanes<int>(Call(instance, "imported").Single()));
        Assert.Equal([1, 1, 1, 1], Lanes<int>(Call(instance, "pick", V(1, 1, 1, 1), V(2, 2, 2, 2), WasmValue.I32(1)).Single()));
        Assert.Equal([2, 2, 2, 2], Lanes<int>(Call(instance, "pick", V(1, 1, 1, 1), V(2, 2, 2, 2), WasmValue.I32(0)).Single()));
    }
}
