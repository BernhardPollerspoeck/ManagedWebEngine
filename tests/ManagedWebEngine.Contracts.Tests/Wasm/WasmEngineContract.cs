using System.Runtime.CompilerServices;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Contracts.Tests.Wasm;

/// <summary>
/// The contract of <see cref="IWasmEngine"/> (design section 9.68): modules built in code with
/// <see cref="WasmModuleBuilder"/>, run through compile, instantiate and call.
/// </summary>
public abstract partial class WasmEngineContract
{
    private static readonly WasmValueType I32 = WasmValueType.I32;
    private static readonly WasmValueType I64 = WasmValueType.I64;
    private static readonly WasmValueType F32 = WasmValueType.F32;
    private static readonly WasmValueType F64 = WasmValueType.F64;
    private static readonly WasmValueType FuncRef = WasmValueType.FuncRef;
    private static readonly WasmValueType ExternRef = WasmValueType.ExternRef;
    private static readonly WasmValueType ExnRef = WasmValueType.ExnRef;

    protected abstract IWasmEngine CreateEngine();

    private static WasmFunctionType Fn(WasmValueType[] parameters, params WasmValueType[] results) => new(parameters, results);

    private IWasmInstance Instantiate(WasmModuleBuilder builder, WasmImportResolver? imports = null, WasmInterrupt? interrupt = null)
    {
        var engine = CreateEngine();
        return engine.Instantiate(engine.Compile(builder.Build()), imports ?? (_ => null), interrupt);
    }

    private static WasmValue[] Call(IWasmInstance instance, string name, params WasmValue[] arguments) =>
        ((IWasmFunction)instance.Exports[name]).Invoke(arguments);

    /// <summary>One exported function "f" of the given type and body.</summary>
    private IWasmInstance Single(WasmFunctionType type, WasmCode body, params WasmValueType[] locals)
    {
        var builder = new WasmModuleBuilder();
        builder.AddExportedFunction("f", type, body, locals);
        return Instantiate(builder);
    }

    private WasmValue Run(WasmFunctionType type, WasmCode body, params WasmValue[] arguments) =>
        Call(Single(type, body), "f", arguments).Single();

    // Numeric instructions.

    [Theory]
    [InlineData(0x6A, 7, 5, 12)]
    [InlineData(0x6A, int.MaxValue, 1, int.MinValue)]
    [InlineData(0x6B, 5, 7, -2)]
    [InlineData(0x6C, 123456, 654321, -824525248)]
    [InlineData(0x6D, -7, 2, -3)]
    [InlineData(0x6E, -7, 2, 2147483644)]
    [InlineData(0x6F, -7, 2, -1)]
    [InlineData(0x6F, int.MinValue, -1, 0)]
    [InlineData(0x70, -7, 2, 1)]
    [InlineData(0x71, 0b1100, 0b1010, 0b1000)]
    [InlineData(0x72, 0b1100, 0b1010, 0b1110)]
    [InlineData(0x73, 0b1100, 0b1010, 0b0110)]
    [InlineData(0x74, 1, 33, 2)]
    [InlineData(0x75, -8, 1, -4)]
    [InlineData(0x76, -8, 1, 0x7FFFFFFC)]
    [InlineData(0x77, unchecked((int)0x80000001), 1, 3)]
    [InlineData(0x78, 3, 1, unchecked((int)0x80000001))]
    [InlineData(0x46, 3, 3, 1)]
    [InlineData(0x47, 3, 3, 0)]
    [InlineData(0x48, -1, 1, 1)]
    [InlineData(0x49, -1, 1, 0)]
    [InlineData(0x4A, -1, 1, 0)]
    [InlineData(0x4B, -1, 1, 1)]
    [InlineData(0x4C, 2, 2, 1)]
    [InlineData(0x4D, 1, -1, 1)]
    [InlineData(0x4E, -2, -2, 1)]
    [InlineData(0x4F, 1, -1, 0)]
    public void I32_binary_and_comparison_instructions(byte opcode, int a, int b, int expected)
    {
        var result = Run(Fn([I32, I32], I32), new WasmCode().LocalGet(0).LocalGet(1).Op(opcode), WasmValue.I32(a), WasmValue.I32(b));

        Assert.Equal(expected, result.AsI32());
    }

    [Theory]
    [InlineData(0x45, 0, 1)]
    [InlineData(0x67, 1, 31)]
    [InlineData(0x67, 0, 32)]
    [InlineData(0x68, 8, 3)]
    [InlineData(0x68, 0, 32)]
    [InlineData(0x69, 0x0F0F, 8)]
    [InlineData(0xC0, 0x80, -128)]
    [InlineData(0xC1, 0x8000, -32768)]
    public void I32_unary_and_sign_extension_instructions(byte opcode, int a, int expected)
    {
        Assert.Equal(expected, Run(Fn([I32], I32), new WasmCode().LocalGet(0).Op(opcode), WasmValue.I32(a)).AsI32());
    }

    [Theory]
    [InlineData(0x7C, long.MaxValue, 1L, long.MinValue)]
    [InlineData(0x7E, 1L << 40, 1L << 30, 0L)]
    [InlineData(0x7F, -9L, 2L, -4L)]
    [InlineData(0x80, -1L, 2L, long.MaxValue)]
    [InlineData(0x81, long.MinValue, -1L, 0L)]
    [InlineData(0x82, 10L, 3L, 1L)]
    [InlineData(0x86, 1L, 65L, 2L)]
    [InlineData(0x87, -16L, 2L, -4L)]
    [InlineData(0x88, -1L, 60L, 15L)]
    [InlineData(0x89, long.MinValue, 1L, 1L)]
    [InlineData(0x8A, 1L, 1L, long.MinValue)]
    public void I64_binary_instructions(byte opcode, long a, long b, long expected)
    {
        var result = Run(Fn([I64, I64], I64), new WasmCode().LocalGet(0).LocalGet(1).Op(opcode), WasmValue.I64(a), WasmValue.I64(b));

        Assert.Equal(expected, result.AsI64());
    }

    [Theory]
    [InlineData(0x50, 0L, 1)]
    [InlineData(0x51, 5L, 0)]
    [InlineData(0xA7, 0x1_0000_0005L, 5)]
    public void I64_tests_and_wrap_give_i32(byte opcode, long a, int expected)
    {
        var body = opcode == 0x51 ? new WasmCode().LocalGet(0).I64Const(4).Op(opcode) : new WasmCode().LocalGet(0).Op(opcode);

        Assert.Equal(expected, Run(Fn([I64], I32), body, WasmValue.I64(a)).AsI32());
    }

    [Theory]
    [InlineData(0x79, 1L, 63L)]
    [InlineData(0x7A, 0L, 64L)]
    [InlineData(0x7B, -1L, 64L)]
    [InlineData(0xC2, 0xFFL, -1L)]
    [InlineData(0xC3, 0x7FFFL, 0x7FFFL)]
    [InlineData(0xC4, 0x8000_0000L, -2147483648L)]
    public void I64_unary_and_sign_extension_instructions(byte opcode, long a, long expected)
    {
        Assert.Equal(expected, Run(Fn([I64], I64), new WasmCode().LocalGet(0).Op(opcode), WasmValue.I64(a)).AsI64());
    }

    [Theory]
    [InlineData(0x92, 1.5, 2.25, 3.75)]
    [InlineData(0x93, 1.5, 2.25, -0.75)]
    [InlineData(0x94, 1.5, 2.0, 3.0)]
    [InlineData(0x95, 1.0, 4.0, 0.25)]
    [InlineData(0x96, -0.0, 0.0, -0.0)]
    [InlineData(0x97, -0.0, 0.0, 0.0)]
    [InlineData(0x96, 1.0, double.NaN, double.NaN)]
    [InlineData(0x97, double.NaN, 1.0, double.NaN)]
    [InlineData(0x98, 3.0, -1.0, -3.0)]
    public void F32_binary_instructions(byte opcode, double a, double b, double expected)
    {
        var result = Run(Fn([F32, F32], F32), new WasmCode().LocalGet(0).LocalGet(1).Op(opcode), WasmValue.F32((float)a), WasmValue.F32((float)b));

        Assert.Equal(BitConverter.SingleToInt32Bits((float)expected) & (float.IsNaN((float)expected) ? 0x7F800000 : -1),
            BitConverter.SingleToInt32Bits(result.AsF32()) & (float.IsNaN((float)expected) ? 0x7F800000 : -1));
    }

    [Theory]
    [InlineData(0xA4, -0.0, 0.0, -0.0)]
    [InlineData(0xA5, -0.0, 0.0, 0.0)]
    [InlineData(0xA4, double.NaN, 0.0, double.NaN)]
    [InlineData(0xA0, 0.1, 0.2, 0.30000000000000004)]
    [InlineData(0xA3, 1.0, 0.0, double.PositiveInfinity)]
    [InlineData(0xA6, 2.0, -0.0, -2.0)]
    public void F64_binary_instructions(byte opcode, double a, double b, double expected)
    {
        var result = Run(Fn([F64, F64], F64), new WasmCode().LocalGet(0).LocalGet(1).Op(opcode), WasmValue.F64(a), WasmValue.F64(b)).AsF64();

        if (double.IsNaN(expected))
        {
            Assert.True(double.IsNaN(result));
        }
        else
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(result));
        }
    }

    [Theory]
    [InlineData(0x99, -2.5, 2.5)]
    [InlineData(0x9A, 2.5, -2.5)]
    [InlineData(0x9B, 2.1, 3.0)]
    [InlineData(0x9C, -2.1, -3.0)]
    [InlineData(0x9D, -2.7, -2.0)]
    [InlineData(0x9E, 2.5, 2.0)]
    [InlineData(0x9E, 3.5, 4.0)]
    [InlineData(0x9E, -0.5, -0.0)]
    [InlineData(0x9F, 16.0, 4.0)]
    public void F64_unary_instructions(byte opcode, double a, double expected)
    {
        var result = Run(Fn([F64], F64), new WasmCode().LocalGet(0).Op(opcode), WasmValue.F64(a)).AsF64();

        Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(result));
    }

    [Theory]
    [InlineData(0x8B, -2.5f, 2.5f)]
    [InlineData(0x8C, 2.5f, -2.5f)]
    [InlineData(0x8D, 2.1f, 3.0f)]
    [InlineData(0x8E, -2.1f, -3.0f)]
    [InlineData(0x8F, -2.7f, -2.0f)]
    [InlineData(0x90, -1.5f, -2.0f)]
    [InlineData(0x91, 9.0f, 3.0f)]
    public void F32_unary_instructions(byte opcode, float a, float expected)
    {
        Assert.Equal(expected, Run(Fn([F32], F32), new WasmCode().LocalGet(0).Op(opcode), WasmValue.F32(a)).AsF32());
    }

    [Theory]
    [InlineData(0x5B, 1.0, double.NaN, 0)]
    [InlineData(0x5C, double.NaN, double.NaN, 1)]
    [InlineData(0x5D, 1.0, 2.0, 1)]
    [InlineData(0x5E, 1.0, 2.0, 0)]
    [InlineData(0x5F, double.NaN, 2.0, 0)]
    [InlineData(0x60, 2.0, 2.0, 1)]
    [InlineData(0x61, -0.0, 0.0, 1)]
    [InlineData(0x63, double.NaN, 2.0, 0)]
    [InlineData(0x65, 1.0, 2.0, 1)]
    [InlineData(0x66, double.NaN, 2.0, 0)]
    public void Float_comparisons_follow_ieee_with_nan(byte opcode, double a, double b, int expected)
    {
        var type = opcode <= 0x60 ? F32 : F64;
        WasmValue Value(double v) => type == F32 ? WasmValue.F32((float)v) : WasmValue.F64(v);

        Assert.Equal(expected, Run(Fn([type, type], I32), new WasmCode().LocalGet(0).LocalGet(1).Op(opcode), Value(a), Value(b)).AsI32());
    }

    [Fact]
    public void Conversions_between_numbers()
    {
        Assert.Equal(-3, Run(Fn([F64], I32), new WasmCode().LocalGet(0).Op(0xAA), WasmValue.F64(-3.9)).AsI32());
        Assert.Equal(-1, Run(Fn([F64], I32), new WasmCode().LocalGet(0).Op(0xAB), WasmValue.F64(4294967295.0)).AsI32());
        Assert.Equal(-1L, Run(Fn([I32], I64), new WasmCode().LocalGet(0).Op(0xAC), WasmValue.I32(-1)).AsI64());
        Assert.Equal(0xFFFFFFFFL, Run(Fn([I32], I64), new WasmCode().LocalGet(0).Op(0xAD), WasmValue.I32(-1)).AsI64());
        Assert.Equal(4294967295f, Run(Fn([I32], F32), new WasmCode().LocalGet(0).Op(0xB3), WasmValue.I32(-1)).AsF32());
        Assert.Equal(18446744073709551615.0, Run(Fn([I64], F64), new WasmCode().LocalGet(0).Op(0xBA), WasmValue.I64(-1)).AsF64());
        // u64 to f32 rounds once: 2^63 + 2^39 + 1 is above the midpoint between 2^63 and the next f32.
        Assert.Equal(9223373136366403584f, Run(Fn([I64], F32), new WasmCode().LocalGet(0).Op(0xB5), WasmValue.I64(unchecked((long)0x8000008000000001UL))).AsF32());
        Assert.Equal(0.5, Run(Fn([F32], F64), new WasmCode().LocalGet(0).Op(0xBB), WasmValue.F32(0.5f)).AsF64());
        Assert.Equal(0.5f, Run(Fn([F64], F32), new WasmCode().LocalGet(0).Op(0xB6), WasmValue.F64(0.5)).AsF32());
        Assert.Equal(0x3F800000, Run(Fn([F32], I32), new WasmCode().LocalGet(0).Op(0xBC), WasmValue.F32(1f)).AsI32());
        Assert.Equal(1.0, Run(Fn([I64], F64), new WasmCode().LocalGet(0).Op(0xBF), WasmValue.I64(0x3FF0000000000000)).AsF64());
        Assert.Equal(-7L, Run(Fn([F32], I64), new WasmCode().LocalGet(0).Op(0xAE), WasmValue.F32(-7.5f)).AsI64());
        Assert.Equal(3.0f, Run(Fn([I64], F32), new WasmCode().LocalGet(0).Op(0xB4), WasmValue.I64(3)).AsF32());
    }

    [Theory]
    [InlineData(0u, float.NaN, 0L)]
    [InlineData(0u, 3e9f, int.MaxValue)]
    [InlineData(1u, -5f, 0L)]
    [InlineData(1u, 5e9f, -1L)]
    [InlineData(4u, -1e30f, long.MinValue)]
    [InlineData(5u, 1e30f, -1L)]
    public void Non_trapping_float_to_int_saturates(uint sub, float input, long expected)
    {
        var resultType = sub < 4 ? I32 : I64;
        var result = Run(Fn([F32], resultType), new WasmCode().LocalGet(0).Prefixed(sub), WasmValue.F32(input));

        Assert.Equal(expected, resultType == I32 ? result.AsI32() : result.AsI64());
    }

    [Fact]
    public void Float_constants_keep_their_bits()
    {
        Assert.Equal(-0.0f, Run(Fn([], F32), new WasmCode().F32Const(-0.0f)).AsF32());
        Assert.Equal(Math.PI, Run(Fn([], F64), new WasmCode().F64Const(Math.PI)).AsF64());
        Assert.Equal(long.MinValue, Run(Fn([], I64), new WasmCode().I64Const(long.MinValue)).AsI64());
    }

    // Parametric and variable instructions.

    [Fact]
    public void Locals_select_drop_and_tee()
    {
        // (local i64) select between the parameters by the third, tee into the local, drop a constant.
        var body = new WasmCode().LocalGet(0).LocalGet(1).LocalGet(2).Op(0x1B).LocalTee(3).I64Const(99).Op(0x1A);
        var instance = Single(Fn([I64, I64, I32], I64), body, I64);

        Assert.Equal(10L, Call(instance, "f", WasmValue.I64(10), WasmValue.I64(20), WasmValue.I32(1)).Single().AsI64());
        Assert.Equal(20L, Call(instance, "f", WasmValue.I64(10), WasmValue.I64(20), WasmValue.I32(0)).Single().AsI64());

        var typed = Single(Fn([I32], FuncRef), new WasmCode().Op(0xD0, 0x70).Op(0xD0, 0x70).LocalGet(0).Op(0x1C, 1, 0x70));
        Assert.Null(Call(typed, "f", WasmValue.I32(1)).Single().AsReference());
    }

    [Fact]
    public void Globals_are_read_and_written()
    {
        var builder = new WasmModuleBuilder();
        var counter = builder.AddGlobal(new WasmGlobalType(I32, true), new WasmCode().I32Const(40));
        var constant = builder.AddGlobal(new WasmGlobalType(F64, false), new WasmCode().F64Const(1.5));
        builder.Export("counter", WasmExternKind.Global, counter);
        builder.AddExportedFunction("bump", Fn([], I32),
            new WasmCode().GlobalGet((uint)counter).I32Const(2).Op(0x6A).GlobalSet((uint)counter).GlobalGet((uint)counter));
        builder.AddExportedFunction("constant", Fn([], F64), new WasmCode().GlobalGet((uint)constant));
        var instance = Instantiate(builder);

        Assert.Equal(42, Call(instance, "bump").Single().AsI32());
        Assert.Equal(42, ((IWasmGlobal)instance.Exports["counter"]).Value.AsI32());
        ((IWasmGlobal)instance.Exports["counter"]).Value = WasmValue.I32(0);
        Assert.Equal(2, Call(instance, "bump").Single().AsI32());
        Assert.Equal(1.5, Call(instance, "constant").Single().AsF64());
    }

    // Control instructions.

    [Fact]
    public void Loops_blocks_and_branches_compute_a_factorial()
    {
        // result = 1; loop: if n == 0 break; result *= n; n--; continue.
        var body = new WasmCode().I64Const(1).LocalSet(1)
            .Block().Loop()
            .LocalGet(0).Op(0x50).BrIf(1)
            .LocalGet(1).LocalGet(0).Op(0x7E).LocalSet(1)
            .LocalGet(0).I64Const(1).Op(0x7D).LocalSet(0)
            .Br(0).End().End()
            .LocalGet(1);

        Assert.Equal(2432902008176640000L, Call(Single(Fn([I64], I64), body, I64), "f", WasmValue.I64(20)).Single().AsI64());
    }

    [Fact]
    public void If_else_with_results_and_br_table()
    {
        var ifElse = new WasmCode().LocalGet(0).If(0x7F).I32Const(10).Else().I32Const(20).End();
        var instance = Single(Fn([I32], I32), ifElse);
        Assert.Equal(10, Call(instance, "f", WasmValue.I32(7)).Single().AsI32());
        Assert.Equal(20, Call(instance, "f", WasmValue.I32(0)).Single().AsI32());

        // br_table over three cases, the default for the rest; each block's result is the case's number.
        var table = new WasmCode().Block(0x7F).Block().Block().Block()
            .LocalGet(0).Op(0x0E).U32(3).U32(0).U32(1).U32(2).U32(2)
            .End().I32Const(100).Br(2)
            .End().I32Const(101).Br(1)
            .End().I32Const(102)
            .End();
        var switcher = Single(Fn([I32], I32), table);
        Assert.Equal(100, Call(switcher, "f", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(101, Call(switcher, "f", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(102, Call(switcher, "f", WasmValue.I32(2)).Single().AsI32());
        Assert.Equal(102, Call(switcher, "f", WasmValue.I32(9)).Single().AsI32());
    }

    [Fact]
    public void Branches_carry_values_and_drop_the_rest_of_the_stack()
    {
        // block (result i32): push 1, push 2, push 3, br 0 carries 3 and drops 1 and 2; return leaves early too.
        var body = new WasmCode().Block(0x7F).I32Const(1).I32Const(2).I32Const(3).Br(0).End()
            .LocalGet(0).If().I32Const(77).Return().End();

        var instance = Single(Fn([I32], I32), body);

        Assert.Equal(3, Call(instance, "f", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(77, Call(instance, "f", WasmValue.I32(1)).Single().AsI32());
    }

    [Fact]
    public void Multi_value_returns_blocks_with_parameters_and_calls()
    {
        var builder = new WasmModuleBuilder();
        var pair = Fn([I32], I32, I64, F64);
        var swap = builder.AddFunction(pair, new WasmCode().LocalGet(0).LocalGet(0).Op(0xAC).F64Const(0.5));
        // A block of type [i32 i32] -> [i32 i32] that swaps its two parameters through locals.
        var blockType = builder.AddType(Fn([I32, I32], I32, I32));
        var ifType = builder.AddType(Fn([I32], I32));
        builder.AddExportedFunction("triple", pair, new WasmCode().LocalGet(0).Call(swap));
        builder.AddExportedFunction("swap", Fn([I32, I32], I32, I32),
            new WasmCode().LocalGet(0).LocalGet(1).Block((byte)blockType).LocalSet(2).LocalSet(3).LocalGet(2).LocalGet(3).End(), I32, I32);
        builder.AddExportedFunction("ifparam", Fn([I32, I32], I32),
            new WasmCode().LocalGet(0).LocalGet(1).If((byte)ifType).I32Const(1).Op(0x6A).Else().I32Const(2).Op(0x6C).End());
        var instance = Instantiate(builder);

        var triple = Call(instance, "triple", WasmValue.I32(-4));
        Assert.Equal([WasmValue.I32(-4), WasmValue.I64(-4), WasmValue.F64(0.5)], triple);
        Assert.Equal([WasmValue.I32(2), WasmValue.I32(1)], Call(instance, "swap", WasmValue.I32(1), WasmValue.I32(2)));
        Assert.Equal(6, Call(instance, "ifparam", WasmValue.I32(5), WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(10, Call(instance, "ifparam", WasmValue.I32(5), WasmValue.I32(0)).Single().AsI32());
    }

    // Memory.

    [Fact]
    public void Loads_and_stores_of_every_width()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddExportedFunction("store", Fn([]), new WasmCode()
            .I32Const(0).I64Const(unchecked((long)0xF1F2F3F4F5F6F7F8)).Memory(0x37, 3)
            .I32Const(16).F32Const(1.5f).Memory(0x38, 2)
            .I32Const(20).F64Const(-2.5).Memory(0x39, 3)
            .I32Const(30).I32Const(0x1234).Memory(0x3B, 1)
            .I32Const(32).I32Const(0xAB).Memory(0x3A)
            .I32Const(36).I64Const(0x1_2345_6789).Memory(0x3E, 2)
            .I32Const(40).I64Const(0x77).Memory(0x3C)
            .I32Const(42).I64Const(0x6655).Memory(0x3D)
            .I32Const(44).I32Const(-1).Memory(0x36, 2, 4));
        builder.AddExportedFunction("loads", Fn([], I32, I32, I32, I32, I64, I64, I64, I64, F32, F64, I32), new WasmCode()
            .I32Const(0).Memory(0x2C)
            .I32Const(0).Memory(0x2D)
            .I32Const(0).Memory(0x2E, 1)
            .I32Const(0).Memory(0x2F, 1)
            .I32Const(0).Memory(0x30)
            .I32Const(0).Memory(0x33, 1)
            .I32Const(0).Memory(0x34, 2)
            .I32Const(0).Memory(0x35, 2)
            .I32Const(16).Memory(0x2A, 2)
            .I32Const(20).Memory(0x2B, 3)
            .I32Const(44).Memory(0x28, 2, 4));
        var instance = Instantiate(builder);

        Call(instance, "store");
        var values = Call(instance, "loads");
        Assert.Equal(unchecked((sbyte)0xF8), values[0].AsI32());
        Assert.Equal(0xF8, values[1].AsI32());
        Assert.Equal(unchecked((short)0xF7F8), values[2].AsI32());
        Assert.Equal(0xF7F8, values[3].AsI32());
        Assert.Equal(unchecked((sbyte)0xF8), values[4].AsI64());
        Assert.Equal(0xF7F8L, values[5].AsI64());
        Assert.Equal(unchecked((int)0xF5F6F7F8), values[6].AsI64());
        Assert.Equal(0xF5F6F7F8L, values[7].AsI64());
        Assert.Equal(1.5f, values[8].AsF32());
        Assert.Equal(-2.5, values[9].AsF64());
        Assert.Equal(-1, values[10].AsI32());
        var memory = (IWasmMemory)instance.Exports["memory"];
        Assert.Equal([0x34, 0x12, 0xAB], [memory.GetSpan(30, 1)[0], memory.GetSpan(31, 1)[0], memory.GetSpan(32, 1)[0]]);
        Assert.Equal(0x23456789, BitConverter.ToInt32(memory.GetSpan(36, 4)));
        Assert.Equal(0x77, memory.GetSpan(40, 1)[0]);
        Assert.Equal(0x6655, BitConverter.ToUInt16(memory.GetSpan(42, 2)));
    }

    [Fact]
    public void Memory_grows_up_to_its_maximum()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1, 3)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddExportedFunction("grow", Fn([I32], I32), new WasmCode().LocalGet(0).Op(0x40, 0));
        builder.AddExportedFunction("size", Fn([], I32), new WasmCode().Op(0x3F, 0));
        builder.AddExportedFunction("poke", Fn([I32], I32), new WasmCode().LocalGet(0).I32Const(42).Memory(0x3A).LocalGet(0).Memory(0x2D));
        var instance = Instantiate(builder);

        Assert.Equal(1, Call(instance, "grow", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(2, Call(instance, "size").Single().AsI32());
        Assert.Equal(42, Call(instance, "poke", WasmValue.I32(2 * 65536 - 1)).Single().AsI32());
        Assert.Equal(-1, Call(instance, "grow", WasmValue.I32(2)).Single().AsI32());
        Assert.Equal(2, ((IWasmMemory)instance.Exports["memory"]).Grow(1));
        Assert.Equal(3 * 65536L, ((IWasmMemory)instance.Exports["memory"]).Length);
        Assert.Equal(0, Call(instance, "poke", WasmValue.I32(0)).Single().AsI32() - 42);
    }

    [Fact]
    public void Memory_bytes_are_the_memory_itself_for_webassembly_code_and_spans()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1, 3)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddExportedFunction("store", Fn([I32, I32]), new WasmCode().LocalGet(0).LocalGet(1).Memory(0x3A));
        builder.AddExportedFunction("load", Fn([I32], I32), new WasmCode().LocalGet(0).Memory(0x2D));
        var instance = Instantiate(builder);
        var memory = (IWasmMemory)instance.Exports["memory"];

        var bytes = memory.Bytes;
        Assert.Equal(memory.Length, bytes.LongLength);
        Call(instance, "store", WasmValue.I32(10), WasmValue.I32(42));
        Assert.Equal(42, bytes[10]);
        bytes[20] = 99;
        Assert.Equal(99, Call(instance, "load", WasmValue.I32(20)).Single().AsI32());
        Assert.Equal(99, memory.GetSpan(20, 1)[0]);
        Assert.Same(bytes, memory.Bytes);
    }

    [Fact]
    public void Growing_replaces_the_bytes_with_a_longer_copy_and_leaves_the_old_array_as_it_was()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1, 3)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddExportedFunction("store", Fn([I32, I32]), new WasmCode().LocalGet(0).LocalGet(1).Memory(0x3A));
        builder.AddExportedFunction("grow", Fn([I32], I32), new WasmCode().LocalGet(0).Op(0x40, 0));
        var instance = Instantiate(builder);
        var memory = (IWasmMemory)instance.Exports["memory"];
        var old = memory.Bytes;
        old[5] = 7;

        Assert.Equal(1, memory.Grow(1));
        var grown = memory.Bytes;
        Assert.NotSame(old, grown);
        Assert.Equal(2 * 65536L, grown.LongLength);
        Assert.Equal(7, grown[5]);
        Call(instance, "store", WasmValue.I32(5), WasmValue.I32(8));
        Assert.Equal(8, grown[5]);
        Assert.Equal(7, old[5]);
        Assert.Equal(65536, old.Length);

        // Growing from WebAssembly code (memory.grow) replaces the array too.
        Assert.Equal(2, Call(instance, "grow", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(3 * 65536L, memory.Bytes.LongLength);
        Assert.Equal(8, memory.Bytes[5]);
    }

    [Fact]
    public void Bulk_memory_fill_copy_init_and_data_drop()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddActiveData(100, [1, 2, 3, 4]);
        builder.AddPassiveData([9, 8, 7]);
        builder.AddExportedFunction("run", Fn([]), new WasmCode()
            .I32Const(0).I32Const(0xEE).I32Const(4).Prefixed(11, 0)
            .I32Const(10).I32Const(100).I32Const(4).Prefixed(10, 0, 0)
            .I32Const(20).I32Const(1).I32Const(2).Prefixed(8, 1, 0)
            .Prefixed(9, 1));
        builder.AddExportedFunction("init-again", Fn([]), new WasmCode().I32Const(20).I32Const(0).I32Const(1).Prefixed(8, 1, 0));
        var instance = Instantiate(builder);

        Call(instance, "run");
        var memory = (IWasmMemory)instance.Exports["memory"];
        Assert.Equal([0xEE, 0xEE, 0xEE, 0xEE, 0], memory.GetSpan(0, 5).ToArray());
        Assert.Equal([1, 2, 3, 4], memory.GetSpan(10, 4).ToArray());
        Assert.Equal([8, 7], memory.GetSpan(20, 2).ToArray());
        var error = Assert.Throws<WasmRuntimeError>(() => Call(instance, "init-again"));
        Assert.Equal(WasmTrapKind.MemoryOutOfBounds, error.Trap);
    }

    // Tables and references.

    [Fact]
    public void Tables_references_and_call_indirect()
    {
        var builder = new WasmModuleBuilder();
        var unary = Fn([I32], I32);
        var unaryType = builder.AddType(unary);
        var inc = builder.AddFunction(unary, new WasmCode().LocalGet(0).I32Const(1).Op(0x6A));
        var dbl = builder.AddFunction(unary, new WasmCode().LocalGet(0).I32Const(2).Op(0x6C));
        builder.AddTable(new WasmTableType(FuncRef, new WasmLimits(2, 10)));
        builder.AddTable(new WasmTableType(ExternRef, new WasmLimits(1)));
        builder.Export("table", WasmExternKind.Table, 0);
        builder.AddActiveElements(0, 0, inc, dbl);
        builder.AddPassiveElements(dbl, inc);
        builder.AddDeclarativeElements(inc);
        builder.AddExportedFunction("call", Fn([I32, I32], I32), new WasmCode().LocalGet(1).LocalGet(0).CallIndirect(unaryType));
        builder.AddExportedFunction("grow", Fn([], I32), new WasmCode().Op(0xD2).U32((uint)inc).I32Const(3).Prefixed(15, 0));
        builder.AddExportedFunction("size", Fn([], I32), new WasmCode().Prefixed(16, 0));
        builder.AddExportedFunction("init", Fn([]), new WasmCode().I32Const(2).I32Const(0).I32Const(2).Prefixed(12, 1, 0).Prefixed(13, 1));
        builder.AddExportedFunction("copy", Fn([]), new WasmCode().I32Const(4).I32Const(0).I32Const(1).Prefixed(14, 0, 0));
        builder.AddExportedFunction("fill", Fn([]), new WasmCode().I32Const(0).Op(0xD0, 0x70).I32Const(1).Prefixed(17, 0));
        builder.AddExportedFunction("isnull", Fn([I32], I32), new WasmCode().LocalGet(0).Op(0x25).U32(0).Op(0xD1));
        builder.AddExportedFunction("setext", Fn([ExternRef]), new WasmCode().I32Const(0).LocalGet(0).Op(0x26).U32(1));
        builder.AddExportedFunction("getext", Fn([], ExternRef), new WasmCode().I32Const(0).Op(0x25).U32(1));
        var instance = Instantiate(builder);

        Assert.Equal(6, Call(instance, "call", WasmValue.I32(0), WasmValue.I32(5)).Single().AsI32());
        Assert.Equal(10, Call(instance, "call", WasmValue.I32(1), WasmValue.I32(5)).Single().AsI32());
        Assert.Equal(2, Call(instance, "grow").Single().AsI32());
        Assert.Equal(5, Call(instance, "size").Single().AsI32());
        Assert.Equal(8, Call(instance, "call", WasmValue.I32(4), WasmValue.I32(7)).Single().AsI32());
        Call(instance, "init");
        Assert.Equal(14, Call(instance, "call", WasmValue.I32(2), WasmValue.I32(7)).Single().AsI32());
        Assert.Equal(8, Call(instance, "call", WasmValue.I32(3), WasmValue.I32(7)).Single().AsI32());
        Assert.Equal(WasmTrapKind.TableOutOfBounds, TrapOf(() => Call(instance, "init")));
        Call(instance, "copy");
        Assert.Equal(8, Call(instance, "call", WasmValue.I32(4), WasmValue.I32(7)).Single().AsI32());
        Call(instance, "fill");
        Assert.Equal(1, Call(instance, "isnull", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(0, Call(instance, "isnull", WasmValue.I32(1)).Single().AsI32());
        var host = new object();
        Call(instance, "setext", WasmValue.ExternRef(host));
        Assert.Same(host, Call(instance, "getext").Single().AsReference());
        var table = (IWasmTable)instance.Exports["table"];
        Assert.Equal(5u, table.Size);
        Assert.IsAssignableFrom<IWasmFunction>(table.Get(1).AsReference());
        Assert.Equal(-1, table.Grow(10, WasmValue.FuncRef(null)));
    }

    // Traps.

    public static TheoryData<string, WasmTrapKind> Traps() => new()
    {
        { "unreachable", WasmTrapKind.Unreachable },
        { "load-out-of-bounds", WasmTrapKind.MemoryOutOfBounds },
        { "store-out-of-bounds", WasmTrapKind.MemoryOutOfBounds },
        { "offset-out-of-bounds", WasmTrapKind.MemoryOutOfBounds },
        { "fill-out-of-bounds", WasmTrapKind.MemoryOutOfBounds },
        { "div-zero", WasmTrapKind.IntegerDivideByZero },
        { "rem-zero", WasmTrapKind.IntegerDivideByZero },
        { "div-overflow", WasmTrapKind.IntegerOverflow },
        { "trunc-overflow", WasmTrapKind.IntegerOverflow },
        { "trunc-nan", WasmTrapKind.InvalidConversionToInteger },
        { "indirect-mismatch", WasmTrapKind.IndirectCallTypeMismatch },
        { "indirect-null", WasmTrapKind.NullReference },
        { "indirect-out-of-bounds", WasmTrapKind.TableOutOfBounds },
        { "table-get-out-of-bounds", WasmTrapKind.TableOutOfBounds },
    };

    [Theory]
    [MemberData(nameof(Traps))]
    public void Every_trap_kind_is_a_runtime_error(string name, WasmTrapKind expected)
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.AddTable(new WasmTableType(FuncRef, new WasmLimits(2)));
        var nullary = builder.AddType(Fn([]));
        var other = builder.AddFunction(Fn([I32]), new WasmCode());
        builder.AddActiveElements(0, 0, other);
        builder.AddExportedFunction("unreachable", Fn([]), new WasmCode().Op(0x00));
        builder.AddExportedFunction("load-out-of-bounds", Fn([], I32), new WasmCode().I32Const(65533).Memory(0x28, 2));
        builder.AddExportedFunction("store-out-of-bounds", Fn([]), new WasmCode().I32Const(-1).I32Const(0).Memory(0x3A));
        builder.AddExportedFunction("offset-out-of-bounds", Fn([], I64), new WasmCode().I32Const(0).Memory(0x29, 3, 65530));
        builder.AddExportedFunction("fill-out-of-bounds", Fn([]), new WasmCode().I32Const(65530).I32Const(0).I32Const(7).Prefixed(11, 0));
        builder.AddExportedFunction("div-zero", Fn([], I32), new WasmCode().I32Const(1).I32Const(0).Op(0x6D));
        builder.AddExportedFunction("rem-zero", Fn([], I64), new WasmCode().I64Const(1).I64Const(0).Op(0x82));
        builder.AddExportedFunction("div-overflow", Fn([], I32), new WasmCode().I32Const(int.MinValue).I32Const(-1).Op(0x6D));
        builder.AddExportedFunction("trunc-overflow", Fn([], I32), new WasmCode().F32Const(3e9f).Op(0xA8));
        builder.AddExportedFunction("trunc-nan", Fn([], I64), new WasmCode().F64Const(double.NaN).Op(0xB0));
        builder.AddExportedFunction("indirect-mismatch", Fn([]), new WasmCode().I32Const(0).CallIndirect(nullary));
        builder.AddExportedFunction("indirect-null", Fn([]), new WasmCode().I32Const(1).CallIndirect(nullary));
        builder.AddExportedFunction("indirect-out-of-bounds", Fn([]), new WasmCode().I32Const(2).CallIndirect(nullary));
        builder.AddExportedFunction("table-get-out-of-bounds", Fn([], FuncRef), new WasmCode().I32Const(5).Op(0x25).U32(0));
        var instance = Instantiate(builder);

        Assert.Equal(expected, TrapOf(() => Call(instance, name)));
    }

    private static WasmTrapKind TrapOf(Action action) => Assert.ThrowsAny<WasmRuntimeError>(action).Trap;

    [Fact]
    public void Deep_recursion_is_reported_as_exhaustion_not_a_crash()
    {
        var builder = new WasmModuleBuilder();
        builder.AddExportedFunction("f", Fn([I32], I32), new WasmCode().LocalGet(0).I32Const(1).Op(0x6A).Call(0));
        var instance = Instantiate(builder);

        var error = Assert.Throws<WasmExhaustionError>(() => Call(instance, "f", WasmValue.I32(0)));

        Assert.Equal(WasmTrapKind.CallStackExhausted, error.Trap);
        // The instance stays usable after the exhaustion.
        Assert.Throws<WasmExhaustionError>(() => Call(instance, "f", WasmValue.I32(0)));
    }

    [Fact]
    public void Traps_and_exhaustion_across_instances_leave_every_instance_usable()
    {
        var engine = CreateEngine();
        var callee = new WasmModuleBuilder();
        callee.AddExportedFunction("deep", Fn([]), new WasmCode().Call(0));
        callee.AddExportedFunction("trap", Fn([]), new WasmCode().Op(0x00));
        // sum(n) = n + sum(n - 1), recursive: it needs a call depth of n.
        callee.AddExportedFunction("sum", Fn([I32], I32), new WasmCode()
            .LocalGet(0).Op(0x45).If(0x7F).I32Const(0).Else().LocalGet(0).LocalGet(0).I32Const(1).Op(0x6B).Call(2).Op(0x6A).End());
        var b = engine.Instantiate(engine.Compile(callee.Build()), _ => null);
        var caller = new WasmModuleBuilder();
        var deep = caller.ImportFunction("b", "deep", Fn([]));
        var trap = caller.ImportFunction("b", "trap", Fn([]));
        caller.AddExportedFunction("deep", Fn([]), new WasmCode().Call(deep));
        caller.AddExportedFunction("trap", Fn([]), new WasmCode().Call(trap));
        var a = engine.Instantiate(engine.Compile(caller.Build()), import => b.Exports[import.Name]);

        for (var i = 0; i < 3; i++)
        {
            Assert.Throws<WasmExhaustionError>(() => Call(a, "deep"));
            Assert.Equal(WasmTrapKind.Unreachable, TrapOf(() => Call(a, "trap")));
        }

        Assert.Equal(500500, Call(b, "sum", WasmValue.I32(1000)).Single().AsI32());
    }

    [Fact]
    public void Recursion_with_large_frames_is_reported_as_exhaustion_not_a_crash()
    {
        // f(n): 20,000 i64 locals (a frame of more than 160 KB), f(0) = 7, f(n) = f(n - 1).
        var builder = new WasmModuleBuilder();
        var body = new WasmCode().LocalGet(0).Op(0x45).If().I32Const(7).Return().End()
            .LocalGet(0).I32Const(1).Op(0x6B).Call(0);
        builder.AddExportedFunction("f", Fn([I32], I32), body, Enumerable.Repeat(I64, 20000).ToArray());
        var instance = Instantiate(builder);
        int shallow = 0;
        Exception? deep = null;

        // On a thread with a 1 MB stack: without the check before each large frame, a few frames would overflow it.
        var thread = new Thread(() =>
        {
            shallow = Call(instance, "f", WasmValue.I32(2)).Single().AsI32();
            try
            {
                Call(instance, "f", WasmValue.I32(1_000_000));
            }
            catch (Exception e)
            {
                deep = e;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal(7, shallow);
        Assert.IsType<WasmExhaustionError>(deep);
    }

    // Tail calls.

    /// <summary>Runs the call on a thread with a 1 MB stack, so a tail call that kept its frame would exhaust it.</summary>
    private static WasmValue[] OnSmallStack(Func<WasmValue[]> call)
    {
        WasmValue[]? results = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                results = call();
            }
            catch (Exception e)
            {
                error = e;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        return error is null ? results! : throw new Xunit.Sdk.XunitException($"The call failed: {error}");
    }

    [Fact]
    public void Tail_recursion_of_ten_million_calls_keeps_the_stack_constant()
    {
        // sum(n, acc) = n == 0 ? acc : return_call sum(n - 1, acc + n), with i64 accumulator.
        var builder = new WasmModuleBuilder();
        builder.AddExportedFunction("sum", Fn([I32, I64], I64), new WasmCode()
            .LocalGet(0).Op(0x45).If().LocalGet(1).Return().End()
            .LocalGet(0).I32Const(1).Op(0x6B)
            .LocalGet(1).LocalGet(0).Op(0xAD).Op(0x7C)
            .ReturnCall(0));
        var instance = Instantiate(builder);

        var result = OnSmallStack(() => Call(instance, "sum", WasmValue.I32(10_000_000), WasmValue.I64(0)));

        Assert.Equal(50_000_005_000_000L, result.Single().AsI64());
    }

    [Fact]
    public void Mutual_tail_recursion_through_return_call_indirect_and_with_many_arguments()
    {
        // even(n) and odd(n) call each other through the table; the extra parameters make the callee's arguments
        // larger than the registers, so the runtime's tail call helpers carry them.
        WasmValueType[] parameters = [I32, I64, I64, I64, I64, I64, I64, I64, I64];
        var type = Fn(parameters, I32);
        var builder = new WasmModuleBuilder();
        var typeIndex = builder.AddType(type);
        builder.AddTable(new WasmTableType(FuncRef, new WasmLimits(2)));
        WasmCode Body(int result, int other)
        {
            var code = new WasmCode().LocalGet(0).Op(0x45).If().I32Const(result).Return().End()
                .LocalGet(0).I32Const(1).Op(0x6B);
            for (var i = 1u; i < parameters.Length; i++)
            {
                code.LocalGet(i);
            }

            return code.I32Const(other).ReturnCallIndirect(typeIndex);
        }

        var even = builder.AddExportedFunction("even", type, Body(1, 1));
        var odd = builder.AddExportedFunction("odd", type, Body(0, 0));
        builder.AddActiveElements(0, 0, even, odd);
        var instance = Instantiate(builder);
        WasmValue[] Arguments(int n) => [WasmValue.I32(n), .. Enumerable.Range(1, 8).Select(i => WasmValue.I64(i))];

        Assert.Equal(1, OnSmallStack(() => Call(instance, "even", Arguments(1_000_000))).Single().AsI32());
        Assert.Equal(0, OnSmallStack(() => Call(instance, "even", Arguments(1_000_001))).Single().AsI32());
        Assert.Equal(1, OnSmallStack(() => Call(instance, "odd", Arguments(1_000_001))).Single().AsI32());
    }

    [Fact]
    public void Tail_calls_to_imports_with_several_results_and_with_large_frames()
    {
        var engine = CreateEngine();
        var host = engine.CreateFunction(Fn([I32], I32, I64), (arguments, results) =>
        {
            results[0] = WasmValue.I32(arguments[0].AsI32() * 2);
            results[1] = WasmValue.I64(9);
        });
        var builder = new WasmModuleBuilder();
        var import = builder.ImportFunction("env", "pair", Fn([I32], I32, I64));
        builder.AddExportedFunction("pair", Fn([I32], I32, I64), new WasmCode().LocalGet(0).ReturnCall(import));
        // A large frame (20,000 i64 locals): its wrapper and its body together still keep tail recursion constant.
        var large = builder.AddExportedFunction("large", Fn([I32], I32), new WasmCode()
            .LocalGet(0).Op(0x45).If().I32Const(7).Return().End()
            .LocalGet(0).I32Const(1).Op(0x6B).ReturnCall(2), Enumerable.Repeat(I64, 20000).ToArray());
        var instance = engine.Instantiate(engine.Compile(builder.Build()), i => i.Name == "pair" ? host : null);

        var pair = Call(instance, "pair", WasmValue.I32(21));
        Assert.Equal(42, pair[0].AsI32());
        Assert.Equal(9, pair[1].AsI64());
        Assert.Equal(7, OnSmallStack(() => Call(instance, "large", WasmValue.I32(100_000))).Single().AsI32());
        Assert.Equal(2, large);
    }

    [Fact]
    public void A_tail_call_whose_results_differ_from_the_callers_is_invalid()
    {
        var builder = new WasmModuleBuilder();
        var callee = builder.AddFunction(Fn([], I64), new WasmCode().I64Const(1));
        builder.AddExportedFunction("f", Fn([], I32), new WasmCode().ReturnCall(callee));

        var error = CreateEngine().Validate(builder.Build());

        Assert.NotNull(error);
        Assert.Equal(WasmCompileErrorKind.Invalid, error.Kind);
    }

    // Typed function references.

    private static WasmValueType Ref(int type, bool nullable = false) =>
        WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Concrete, (uint)type), nullable);

    private static WasmHeapType Heap(int type) => new(WasmHeapKind.Concrete, (uint)type);

    [Fact]
    public void Call_ref_calls_a_typed_function_reference_and_traps_on_null()
    {
        var builder = new WasmModuleBuilder();
        var binary = builder.AddType(Fn([I32, I32], I32));
        var sub = builder.AddFunction(Fn([I32, I32], I32), new WasmCode().LocalGet(0).LocalGet(1).Op(0x6B));
        builder.AddDeclarativeElements(sub);
        builder.AddExportedFunction("call", Fn([I32, I32], I32), new WasmCode().LocalGet(0).LocalGet(1).RefFunc(sub).CallRef(binary));
        builder.AddExportedFunction("null", Fn([], I32), new WasmCode().I32Const(1).I32Const(2).RefNull(Heap(binary)).CallRef(binary));
        builder.AddExportedFunction("as-non-null", Fn([], I32), new WasmCode()
            .I32Const(1).I32Const(2).RefNull(Heap(binary)).Op(0xD4).CallRef(binary));
        var instance = Instantiate(builder);

        Assert.Equal(7, Call(instance, "call", WasmValue.I32(10), WasmValue.I32(3)).Single().AsI32());
        Assert.Equal(WasmTrapKind.NullReference, Assert.Throws<WasmRuntimeError>(() => Call(instance, "null")).Trap);
        Assert.Equal(WasmTrapKind.NullReference, Assert.Throws<WasmRuntimeError>(() => Call(instance, "as-non-null")).Trap);
    }

    [Fact]
    public void Br_on_null_and_br_on_non_null_branch_on_the_reference_and_a_non_nullable_local_holds_it()
    {
        var builder = new WasmModuleBuilder();
        var nullary = builder.AddType(Fn([], I32));
        var seven = builder.AddFunction(Fn([], I32), new WasmCode().I32Const(7));
        builder.AddDeclarativeElements(seven);
        // The reference: ref.func when the parameter is non-zero, else ref.null (an if with the result (ref null $t)).
        WasmCode Reference() => new WasmCode().LocalGet(0).Op(0x04, 0x63).Op(WasmModuleBuilder.HeapType(Heap(nullary)))
            .RefFunc(seven).Else().RefNull(Heap(nullary)).End();

        // br_on_null: -1 for null, else call_ref on the non-null reference left on the stack.
        builder.AddExportedFunction("on-null", Fn([I32], I32), new WasmCode()
            .Block().Op(Reference().ToArray()).Op(0xD5, 0x00).CallRef(nullary).Return().End()
            .I32Const(-1));
        // br_on_non_null: the reference leaves the block into a (ref $t) local, which is called; null falls through to -1.
        builder.AddExportedFunction("on-non-null", Fn([I32], I32), new WasmCode()
            .Op(0x02, 0x64).Op(WasmModuleBuilder.HeapType(Heap(nullary)))
            .Op(Reference().ToArray()).Op(0xD6, 0x00).I32Const(-1).Return().End()
            .LocalSet(1).LocalGet(1).CallRef(nullary), Ref(nullary));
        var instance = Instantiate(builder);

        Assert.Equal(7, Call(instance, "on-null", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(-1, Call(instance, "on-null", WasmValue.I32(0)).Single().AsI32());
        Assert.Equal(7, Call(instance, "on-non-null", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(-1, Call(instance, "on-non-null", WasmValue.I32(0)).Single().AsI32());
    }

    [Fact]
    public void A_non_nullable_local_must_be_set_before_it_is_read_within_the_same_block()
    {
        var engine = CreateEngine();
        var unset = new WasmModuleBuilder();
        var t = unset.AddType(Fn([]));
        unset.AddExportedFunction("f", Fn([]), new WasmCode().LocalGet(0).Op(0x1A), Ref(t));
        var setInBlock = new WasmModuleBuilder();
        var u = setInBlock.AddType(Fn([]));
        var target = setInBlock.AddFunction(Fn([]), new WasmCode());
        setInBlock.AddDeclarativeElements(target);
        setInBlock.AddExportedFunction("f", Fn([]), new WasmCode()
            .Block().RefFunc(target).LocalSet(0).End().LocalGet(0).Op(0x1A), Ref(u));
        var setBefore = new WasmModuleBuilder();
        var v = setBefore.AddType(Fn([]));
        var other = setBefore.AddFunction(Fn([]), new WasmCode());
        setBefore.AddDeclarativeElements(other);
        setBefore.AddExportedFunction("f", Fn([]), new WasmCode()
            .RefFunc(other).LocalSet(0).Block().LocalGet(0).CallRef(v).End(), Ref(v));

        Assert.Equal("uninitialized local", engine.Validate(unset.Build())?.Reason);
        Assert.Equal("uninitialized local", engine.Validate(setInBlock.Build())?.Reason);
        Assert.Null(engine.Validate(setBefore.Build()));
    }

    [Fact]
    public void A_nullable_reference_does_not_match_a_non_nullable_one()
    {
        var builder = new WasmModuleBuilder();
        var t = builder.AddType(Fn([]));
        builder.AddExportedFunction("f", Fn([], Ref(t)), new WasmCode().RefNull(Heap(t)));

        var error = CreateEngine().Validate(builder.Build());

        Assert.Equal("type mismatch", error?.Reason);
    }

    [Fact]
    public void Return_call_ref_tail_recursion_of_ten_million_calls_keeps_the_stack_constant()
    {
        var builder = new WasmModuleBuilder();
        var type = Fn([I32, I64], I64);
        var t = builder.AddType(type);
        var sum = builder.AddExportedFunction("sum", type, new WasmCode()
            .LocalGet(0).Op(0x45).If().LocalGet(1).Return().End()
            .LocalGet(0).I32Const(1).Op(0x6B)
            .LocalGet(1).LocalGet(0).Op(0xAD).Op(0x7C)
            .RefFunc(0).ReturnCallRef(t));
        builder.AddDeclarativeElements(sum);
        var instance = Instantiate(builder);

        var result = OnSmallStack(() => Call(instance, "sum", WasmValue.I32(10_000_000), WasmValue.I64(0)));

        Assert.Equal(50_000_005_000_000L, result.Single().AsI64());
    }

    [Fact]
    public void A_table_of_non_nullable_references_starts_with_its_initialiser()
    {
        var builder = new WasmModuleBuilder();
        var t = builder.AddType(Fn([], I32));
        var five = builder.AddFunction(Fn([], I32), new WasmCode().I32Const(5));
        builder.AddDeclarativeElements(five);
        builder.AddTable(new WasmTableType(Ref(t), new WasmLimits(3)), new WasmCode().RefFunc(five));
        builder.AddExportedFunction("f", Fn([], I32), new WasmCode().I32Const(2).CallIndirect(t));
        var withoutInit = new WasmModuleBuilder();
        var u = withoutInit.AddType(Fn([], I32));
        withoutInit.AddTable(new WasmTableType(Ref(u), new WasmLimits(1)));

        Assert.Equal(5, Call(Instantiate(builder), "f").Single().AsI32());
        Assert.Equal(WasmCompileErrorKind.Invalid, CreateEngine().Validate(withoutInit.Build())?.Kind);
    }

    [Fact]
    public void Function_types_naming_other_types_match_across_modules_by_structure_not_by_index()
    {
        var engine = CreateEngine();
        // Module A: $0 = [] -> [i32], $1 = [(ref $0)] -> [i32]; apply calls the reference it gets.
        var a = new WasmModuleBuilder();
        var a0 = a.AddType(Fn([], I32));
        var a1 = a.AddType(Fn([Ref(a0)], I32));
        a.AddExportedFunction("apply", a.TypeAt(a1), new WasmCode().LocalGet(0).CallRef(a0));
        var apply = (IWasmFunction)engine.Instantiate(engine.Compile(a.Build()), _ => null).Exports["apply"];

        // Module B declares the same types at other indices and passes its own function.
        var b = new WasmModuleBuilder();
        b.AddType(Fn([I64]));
        var b1 = b.AddType(Fn([], I32));
        var b2 = b.AddType(Fn([Ref(b1)], I32));
        var import = b.ImportFunction("a", "apply", b.TypeAt(b2));
        var answer = b.AddFunction(Fn([], I32), new WasmCode().I32Const(42));
        b.AddDeclarativeElements(answer);
        b.AddExportedFunction("run", Fn([], I32), new WasmCode().RefFunc(answer).Call(import));
        var instance = engine.Instantiate(engine.Compile(b.Build()), _ => apply);

        // Module C names a different referenced type ([] -> [i64]): the import does not match.
        var c = new WasmModuleBuilder();
        var c0 = c.AddType(Fn([], I64));
        var c1 = c.AddType(Fn([Ref(c0)], I32));
        c.ImportFunction("a", "apply", c.TypeAt(c1));
        var compiledC = engine.Compile(c.Build());

        Assert.Equal(42, Call(instance, "run").Single().AsI32());
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(compiledC, _ => apply));
    }

    [Fact]
    public void A_running_loop_is_stopped_by_the_interrupt_from_another_thread()
    {
        using var running = new ManualResetEventSlim();
        var engine = CreateEngine();
        var builder = new WasmModuleBuilder();
        var started = builder.ImportFunction("host", "started", Fn([]));
        builder.AddExportedFunction("spin", Fn([]), new WasmCode().Call(started).Loop().Br(0).End());
        var signal = engine.CreateFunction(Fn([]), (_, _) => running.Set());
        var interrupt = new WasmInterrupt();
        var instance = engine.Instantiate(engine.Compile(builder.Build()), _ => signal, interrupt);

        var call = Task.Run(() => Call(instance, "spin"));
        running.Wait(TestContext.Current.CancellationToken);
        instance.Interrupt.Request();

        Assert.Same(interrupt, instance.Interrupt);
        Assert.Throws<WasmInterruptedError>(() => call.GetAwaiter().GetResult());
        interrupt.Reset();
    }

    // Imports, exports, start.

    [Fact]
    public void Imports_and_exports_of_every_kind()
    {
        var engine = CreateEngine();
        var memory = engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 2)));
        var table = engine.CreateTable(new WasmTableType(FuncRef, new WasmLimits(1)), WasmValue.FuncRef(null));
        var global = engine.CreateGlobal(new WasmGlobalType(I64, true), WasmValue.I64(5));
        var calls = new List<int>();
        var log = engine.CreateFunction(Fn([I32], I32), (arguments, results) =>
        {
            calls.Add(arguments[0].AsI32());
            results[0] = WasmValue.I32(arguments[0].AsI32() * 10);
        });
        table.Set(0, WasmValue.FuncRef(log));

        var builder = new WasmModuleBuilder();
        var logIndex = builder.ImportFunction("env", "log", Fn([I32], I32));
        builder.ImportMemory("env", "memory", new WasmMemoryType(new WasmLimits(1)));
        builder.ImportTable("env", "table", new WasmTableType(FuncRef, new WasmLimits(1)));
        var globalIndex = builder.ImportGlobal("env", "global", new WasmGlobalType(I64, true));
        builder.Export("log", WasmExternKind.Function, logIndex);
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.Export("table", WasmExternKind.Table, 0);
        builder.Export("global", WasmExternKind.Global, globalIndex);
        var unary = builder.AddType(Fn([I32], I32));
        builder.AddExportedFunction("run", Fn([], I32), new WasmCode()
            .I32Const(0).I32Const(3).Call(logIndex).Memory(0x36, 2)
            .GlobalGet((uint)globalIndex).I64Const(1).Op(0x7C).GlobalSet((uint)globalIndex)
            .I32Const(4).I32Const(0).CallIndirect(unary)
            .I32Const(0).Memory(0x28, 2).Op(0x6A));
        var imports = new Dictionary<string, IWasmExtern> { ["log"] = log, ["memory"] = memory, ["table"] = table, ["global"] = global };
        var module = engine.Compile(builder.Build());
        var instance = engine.Instantiate(module, import => imports[import.Name]);

        Assert.Equal(70, Call(instance, "run").Single().AsI32());
        Assert.Equal([3, 4], calls);
        Assert.Equal(30, BitConverter.ToInt32(memory.GetSpan(0, 4)));
        Assert.Equal(6L, global.Value.AsI64());
        Assert.Same(log, instance.Exports["log"]);
        Assert.Same(memory, instance.Exports["memory"]);
        Assert.Same(table, instance.Exports["table"]);
        Assert.Same(global, instance.Exports["global"]);
        Assert.Equal(["env.log:Function", "env.memory:Memory", "env.table:Table", "env.global:Global"],
            module.Imports.Select(i => $"{i.Module}.{i.Name}:{i.Kind}"));
        Assert.Equal(Fn([I32], I32), module.Imports[0].Type);
        Assert.Equal(["log", "memory", "table", "global", "run"], module.Exports.Select(e => e.Name));
        Assert.Equal(new WasmGlobalType(I64, true), module.Exports[3].Type);
    }

    [Fact]
    public void Missing_or_mismatched_imports_are_link_errors()
    {
        var engine = CreateEngine();
        var builder = new WasmModuleBuilder();
        builder.ImportFunction("env", "f", Fn([I32]));
        builder.ImportGlobal("env", "g", new WasmGlobalType(I32, false));
        builder.ImportMemory("env", "m", new WasmMemoryType(new WasmLimits(2)));
        var module = engine.Compile(builder.Build());
        var f = engine.CreateFunction(Fn([I32]), (_, _) => { });
        var g = engine.CreateGlobal(new WasmGlobalType(I32, false), WasmValue.I32(1));
        var m = engine.CreateMemory(new WasmMemoryType(new WasmLimits(2)));

        Assert.Throws<WasmLinkError>(() => engine.Instantiate(module, _ => null));
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(module, i => i.Name == "f" ? engine.CreateFunction(Fn([I64]), (_, _) => { }) : i.Name == "g" ? g : m));
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(module, i => i.Name == "f" ? f : i.Name == "g" ? engine.CreateGlobal(new WasmGlobalType(I32, true), WasmValue.I32(1)) : m));
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(module, i => i.Name == "f" ? f : i.Name == "g" ? g : engine.CreateMemory(new WasmMemoryType(new WasmLimits(1)))));
        Assert.NotNull(engine.Instantiate(module, i => i.Name == "f" ? f : i.Name == "g" ? g : m));
    }

    [Fact]
    public void The_start_function_runs_at_instantiation_after_the_segments()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.Export("memory", WasmExternKind.Memory, 0);
        builder.AddActiveData(0, [5]);
        var start = builder.AddFunction(Fn([]), new WasmCode().I32Const(1).I32Const(0).Memory(0x2D).I32Const(1).Op(0x6A).Memory(0x3A));
        builder.SetStart(start);
        var instance = Instantiate(builder);

        Assert.Equal(6, ((IWasmMemory)instance.Exports["memory"]).GetSpan(1, 1)[0]);
    }

    [Fact]
    public void Active_segments_out_of_bounds_and_a_trapping_start_fail_the_instantiation()
    {
        var data = new WasmModuleBuilder();
        data.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        data.AddActiveData(65535, [1, 2]);
        Assert.Equal(WasmTrapKind.MemoryOutOfBounds, TrapOf(() => Instantiate(data)));

        var elements = new WasmModuleBuilder();
        var f = elements.AddFunction(Fn([]), new WasmCode());
        elements.AddTable(new WasmTableType(FuncRef, new WasmLimits(1)));
        elements.AddActiveElements(0, 1, f);
        Assert.Equal(WasmTrapKind.TableOutOfBounds, TrapOf(() => Instantiate(elements)));

        var start = new WasmModuleBuilder();
        start.SetStart(start.AddFunction(Fn([]), new WasmCode().Op(0x00)));
        Assert.Equal(WasmTrapKind.Unreachable, TrapOf(() => Instantiate(start)));
    }

    [Fact]
    public void Host_functions_return_several_values_and_their_exceptions_pass_through()
    {
        var engine = CreateEngine();
        var builder = new WasmModuleBuilder();
        var divmod = builder.ImportFunction("env", "divmod", Fn([I32, I32], I32, I32));
        var fail = builder.ImportFunction("env", "fail", Fn([]));
        builder.AddExportedFunction("run", Fn([], I32), new WasmCode().I32Const(17).I32Const(5).Call(divmod).Op(0x6B));
        builder.AddExportedFunction("fail", Fn([]), new WasmCode().Call(fail));
        var host = engine.CreateFunction(Fn([I32, I32], I32, I32), (a, r) =>
        {
            r[0] = WasmValue.I32(a[0].AsI32() / a[1].AsI32());
            r[1] = WasmValue.I32(a[0].AsI32() % a[1].AsI32());
        });
        var thrower = engine.CreateFunction(Fn([]), (_, _) => throw new InvalidOperationException("host"));
        var instance = engine.Instantiate(engine.Compile(builder.Build()), i => i.Name == "divmod" ? host : thrower);

        Assert.Equal(1, Call(instance, "run").Single().AsI32());
        Assert.Equal("host", Assert.Throws<InvalidOperationException>(() => Call(instance, "fail")).Message);
    }

    [Fact]
    public void Custom_sections_are_exposed()
    {
        var builder = new WasmModuleBuilder();
        builder.AddCustomSection("name", [1, 2, 3]);
        var module = CreateEngine().Compile(builder.Build());

        var section = Assert.Single(module.CustomSections);
        Assert.Equal("name", section.Name);
        Assert.Equal([1, 2, 3], section.Contents.ToArray());
    }

    [Fact]
    public void A_module_is_shared_by_instances_on_several_threads()
    {
        var engine = CreateEngine();
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1)));
        builder.AddExportedFunction("sum", Fn([I32], I32), new WasmCode()
            .Block().Loop()
            .LocalGet(0).Op(0x45).BrIf(1)
            .I32Const(0).I32Const(0).Memory(0x28, 2).LocalGet(0).Op(0x6A).Memory(0x36, 2)
            .LocalGet(0).I32Const(1).Op(0x6B).LocalSet(0)
            .Br(0).End().End()
            .I32Const(0).Memory(0x28, 2));
        var module = engine.Compile(builder.Build());

        var results = Enumerable.Range(0, 8).AsParallel().Select(i =>
            Call(engine.Instantiate(module, _ => null), "sum", WasmValue.I32(1000 + i)).Single().AsI32()).ToArray();

        Assert.Equal(Enumerable.Range(0, 8).Select(i => (1000 + i) * (1001 + i) / 2).Order(), results.Order());
    }

    // Threads: shared memories and atomics.

    private static readonly WasmMemoryType SharedMemory = new(new WasmLimits(1, 1), Shared: true);

    /// <summary>A module importing "env.memory" (shared) with the given exported functions.</summary>
    private IWasmInstance SharedInstance(IWasmEngine engine, IWasmModule module, IWasmMemory memory) =>
        engine.Instantiate(module, import => import.Name == "memory" ? memory : null);

    [Fact]
    public void Two_threads_increment_a_shared_counter_atomically()
    {
        var engine = CreateEngine();
        var memory = engine.CreateMemory(SharedMemory);
        var builder = new WasmModuleBuilder();
        builder.ImportMemory("env", "memory", SharedMemory);
        // f(n): n times i32.atomic.rmw.add [0] += 1.
        builder.AddExportedFunction("f", Fn([I32], []), new WasmCode()
            .Block().Loop()
            .LocalGet(0).Op(0x45).BrIf(1)
            .I32Const(0).I32Const(1).Atomic(0x1E, 2).Op(0x1A)
            .LocalGet(0).I32Const(1).Op(0x6B).LocalSet(0)
            .Br(0).End().End());
        builder.AddExportedFunction("get", Fn([], I32), new WasmCode().I32Const(0).Atomic(0x10, 2));
        var module = engine.Compile(builder.Build());

        var threads = Enumerable.Range(0, 2).Select(_ => new Thread(() => Call(SharedInstance(engine, module, memory), "f", WasmValue.I32(200_000)))).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.Equal(400_000, Call(SharedInstance(engine, module, memory), "get").Single().AsI32());
        Assert.True(memory.Type.Shared);
    }

    [Fact]
    public void Atomic_operations_return_the_old_value_and_compare_exchange_only_on_a_match()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(SharedMemory);
        builder.AddExportedFunction("xchg8", Fn([I32], I32), new WasmCode().I32Const(8).LocalGet(0).Atomic(0x41 + 2, 0));
        builder.AddExportedFunction("cmpxchg64", Fn([I64, I64], I64), new WasmCode().I32Const(16).LocalGet(0).LocalGet(1).Atomic(0x49, 3));
        builder.AddExportedFunction("load64", Fn([], I64), new WasmCode().I32Const(16).Atomic(0x11, 3));
        builder.AddExportedFunction("sub16", Fn([I32], I32), new WasmCode().I32Const(24).LocalGet(0).Atomic(0x25 + 3, 1));
        var instance = Instantiate(builder);

        Assert.Equal(0, Call(instance, "xchg8", WasmValue.I32(0x1FF)).Single().AsI32());
        Assert.Equal(0xFF, Call(instance, "xchg8", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(0L, Call(instance, "cmpxchg64", WasmValue.I64(5), WasmValue.I64(7)).Single().AsI64());
        Assert.Equal(0L, Call(instance, "load64").Single().AsI64());
        Assert.Equal(0L, Call(instance, "cmpxchg64", WasmValue.I64(0), WasmValue.I64(7)).Single().AsI64());
        Assert.Equal(7L, Call(instance, "load64").Single().AsI64());
        Assert.Equal(0, Call(instance, "sub16", WasmValue.I32(1)).Single().AsI32());
        Assert.Equal(0xFFFF, Call(instance, "sub16", WasmValue.I32(1)).Single().AsI32());
    }

    [Theory]
    [InlineData(0x10u, 2u, 2)] // i32.atomic.load at 2
    [InlineData(0x11u, 3u, 4)] // i64.atomic.load at 4
    [InlineData(0x13u, 1u, 1)] // i32.atomic.load16_u at 1
    public void Misaligned_atomic_accesses_trap(uint opcode, uint align, int address)
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1, 1)));
        var result = opcode == 0x11 ? I64 : I32;
        builder.AddExportedFunction("f", Fn([I32], result), new WasmCode().LocalGet(0).Atomic(opcode, align));
        builder.AddExportedFunction("store", Fn([I32], []), new WasmCode().LocalGet(0).I32Const(1).Atomic(0x17, 2));
        builder.AddExportedFunction("notify", Fn([I32], I32), new WasmCode().LocalGet(0).I32Const(1).Atomic(0x00, 2));
        var instance = Instantiate(builder);

        Assert.Equal(WasmTrapKind.UnalignedAtomic, Assert.Throws<WasmRuntimeError>(() => Call(instance, "f", WasmValue.I32(address))).Trap);
        Assert.Equal(WasmTrapKind.UnalignedAtomic, Assert.Throws<WasmRuntimeError>(() => Call(instance, "store", WasmValue.I32(6))).Trap);
        Assert.Equal(WasmTrapKind.UnalignedAtomic, Assert.Throws<WasmRuntimeError>(() => Call(instance, "notify", WasmValue.I32(3))).Trap);
        Assert.Equal("unaligned atomic", Assert.Throws<WasmRuntimeError>(() => Call(instance, "f", WasmValue.I32(address))).Message);
        Assert.Equal(WasmTrapKind.MemoryOutOfBounds, Assert.Throws<WasmRuntimeError>(() => Call(instance, "store", WasmValue.I32(65536))).Trap);
        Call(instance, "f", WasmValue.I32(8));
    }

    private (IWasmEngine Engine, IWasmModule Module, IWasmMemory Memory) WaitModule()
    {
        var engine = CreateEngine();
        var builder = new WasmModuleBuilder();
        builder.ImportMemory("env", "memory", SharedMemory);
        builder.AddExportedFunction("wait", Fn([I32, I64], I32), new WasmCode().I32Const(0).LocalGet(0).LocalGet(1).Atomic(0x01, 2));
        builder.AddExportedFunction("wait64", Fn([I64, I64], I32), new WasmCode().I32Const(8).LocalGet(0).LocalGet(1).Atomic(0x02, 3));
        builder.AddExportedFunction("notify", Fn([I32], I32), new WasmCode().I32Const(0).LocalGet(0).Atomic(0x00, 2));
        builder.AddExportedFunction("waiting", Fn([], I32), new WasmCode().I32Const(0).I32Const(0).Atomic(0x00, 2));
        return (engine, engine.Compile(builder.Build()), engine.CreateMemory(SharedMemory));
    }

    [Fact]
    public void Wait_with_a_timeout_times_out_and_a_different_value_returns_at_once()
    {
        var (engine, module, memory) = WaitModule();
        var instance = SharedInstance(engine, module, memory);

        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(2, Call(instance, "wait", WasmValue.I32(0), WasmValue.I64(50_000_000)).Single().AsI32());
        Assert.InRange(started.ElapsedMilliseconds, 40, 5000);
        Assert.Equal(2, Call(instance, "wait64", WasmValue.I64(0), WasmValue.I64(0)).Single().AsI32());
        Assert.Equal(1, Call(instance, "wait", WasmValue.I32(1), WasmValue.I64(-1)).Single().AsI32());
        Assert.Equal(0, Call(instance, "notify", WasmValue.I32(1)).Single().AsI32());
    }

    [Fact]
    public void Wait_without_a_timeout_blocks_until_another_thread_notifies()
    {
        var (engine, module, memory) = WaitModule();
        var main = SharedInstance(engine, module, memory);
        var result = -1;
        var worker = new Thread(() => result = Call(SharedInstance(engine, module, memory), "wait", WasmValue.I32(0), WasmValue.I64(-1)).Single().AsI32());
        worker.Start();

        // Notify until the worker has queued (notify returns how many woke).
        var woken = 0;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (woken == 0 && DateTime.UtcNow < deadline)
        {
            woken = Call(main, "notify", WasmValue.I32(1)).Single().AsI32();
            Thread.Yield();
        }

        Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, woken);
        Assert.Equal(0, result);
    }

    [Fact]
    public void A_shared_memory_has_one_array_of_its_maximum_that_wasm_writes_and_grows_into()
    {
        var engine = CreateEngine();
        var memory = engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 3), Shared: true));
        var builder = new WasmModuleBuilder();
        builder.ImportMemory("env", "memory", memory.Type);
        builder.AddExportedFunction("store", Fn([I32, I32], []), new WasmCode().LocalGet(0).LocalGet(1).Atomic(0x17, 2));
        var instance = SharedInstance(engine, engine.Compile(builder.Build()), memory);
        var array = memory.Bytes;

        Assert.Equal(3 * WasmMemoryType.PageSize, array.Length);
        Assert.Equal(WasmMemoryType.PageSize, memory.Length);
        Call(instance, "store", WasmValue.I32(8), WasmValue.I32(0x01020304));
        Assert.Equal(0x04, array[8]);
        array[12] = 7;
        Assert.Equal(7, memory.GetSpan(12, 1)[0]);
        Assert.Equal(1, memory.Grow(1));
        Assert.Same(array, memory.Bytes);
        Assert.Equal(2 * WasmMemoryType.PageSize, memory.Length);
        Call(instance, "store", WasmValue.I32(WasmMemoryType.PageSize + 4), WasmValue.I32(9));
        Assert.Equal(9, array[WasmMemoryType.PageSize + 4]);
        Assert.Equal(WasmTrapKind.MemoryOutOfBounds,
            Assert.Throws<WasmRuntimeError>(() => Call(instance, "store", WasmValue.I32(2 * WasmMemoryType.PageSize), WasmValue.I32(1))).Trap);
    }

    [Fact]
    public void Wait_and_notify_of_a_shared_memory_use_the_waiter_list_the_host_sets()
    {
        var (engine, module, memory) = WaitModule();
        var list = new RecordingWaiterList();
        memory.WaiterList = list;
        var main = SharedInstance(engine, module, memory);
        var result = -1;
        var worker = new Thread(() => result = Call(SharedInstance(engine, module, memory), "wait", WasmValue.I32(0), WasmValue.I64(-1)).Single().AsI32());
        worker.Start();

        // The host's own notify (JavaScript's Atomics.notify) wakes the wasm waiter.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (list.Notify(0, 1) == 0 && DateTime.UtcNow < deadline)
        {
            Thread.Yield();
        }

        Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, result);
        Assert.Same(list, memory.WaiterList);
        Assert.Equal(1, Call(main, "wait", WasmValue.I32(1), WasmValue.I64(-1)).Single().AsI32());

        // A notify of wasm reaches the host's waiters.
        var waiter = list.Add(0);
        Assert.Equal(1, Call(main, "notify", WasmValue.I32(5)).Single().AsI32());
        Assert.True(list.Wait(waiter, 0));
        Assert.Throws<NotSupportedException>(() => engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 1))).WaiterList = list);
    }

    [Theory]
    [InlineData(1, -1L, 1)]
    [InlineData(0, 0L, 2)]
    public void A_wasm_waiter_that_a_count_limited_notify_picked_but_that_does_not_wait_passes_the_notify_on(int expected, long timeout, int returned)
    {
        // A notify of count 1 picks the wasm waiter right after it was added, before it compared the value (or as it times
        // out); a host waiter queues behind it. The wasm waiter returns without waiting, so the notify must reach the host's.
        var (engine, module, memory) = WaitModule();
        var list = new RecordingWaiterList();
        memory.WaiterList = list;
        var instance = SharedInstance(engine, module, memory);
        object? later = null;
        var counted = 0;
        list.Added = address =>
        {
            list.Added = null;
            counted = list.Notify(address, 1);
            later = list.Add(address);
        };

        Assert.Equal(returned, Call(instance, "wait", WasmValue.I32(expected), WasmValue.I64(timeout)).Single().AsI32());
        Assert.Equal(1, counted);
        Assert.True(list.Wait(later!, 0));
    }

    /// <summary>A waiter list as a host keeps one: waiters per address, oldest first.</summary>
    private sealed class RecordingWaiterList : IWasmWaiterList
    {
        private readonly Dictionary<long, List<StrongBox<bool>>> _waiters = [];

        /// <summary>Runs after each <see cref="Add"/>, outside the lock: a notify or another waiter racing in right then.</summary>
        public Action<long>? Added { get; set; }

        public object Add(long address)
        {
            var waiter = new StrongBox<bool>();
            lock (_waiters)
            {
                (_waiters.TryGetValue(address, out var list) ? list : _waiters[address] = []).Add(waiter);
            }

            Added?.Invoke(address);
            return waiter;
        }

        public bool Wait(object waiter, int milliseconds)
        {
            lock (_waiters)
            {
                var box = (StrongBox<bool>)waiter;
                if (!box.Value)
                {
                    Monitor.Wait(_waiters, milliseconds);
                }

                return box.Value;
            }
        }

        public bool Remove(long address, object waiter)
        {
            lock (_waiters)
            {
                if (_waiters.TryGetValue(address, out var list))
                {
                    list.Remove((StrongBox<bool>)waiter);
                }

                return ((StrongBox<bool>)waiter).Value;
            }
        }

        public int Notify(long address, int count)
        {
            lock (_waiters)
            {
                if (!_waiters.TryGetValue(address, out var list))
                {
                    return 0;
                }

                var woken = list.Where(w => !w.Value).Take(count).ToList();
                woken.ForEach(w => w.Value = true);
                list.RemoveAll(woken.Contains);
                Monitor.PulseAll(_waiters);
                return woken.Count;
            }
        }
    }

    [Fact]
    public void Wait_traps_on_an_unshared_memory_and_on_a_thread_that_may_not_block()
    {
        var builder = new WasmModuleBuilder();
        builder.AddMemory(new WasmMemoryType(new WasmLimits(1, 1)));
        builder.AddExportedFunction("wait", Fn([], I32), new WasmCode().I32Const(0).I32Const(0).I64Const(0).Atomic(0x01, 2));
        builder.AddExportedFunction("notify", Fn([], I32), new WasmCode().I32Const(0).I32Const(1).Atomic(0x00, 2));
        var unshared = Instantiate(builder);
        var (engine, module, memory) = WaitModule();
        var shared = SharedInstance(engine, module, memory);

        Assert.Equal(WasmTrapKind.ExpectedSharedMemory, Assert.Throws<WasmRuntimeError>(() => Call(unshared, "wait")).Trap);
        Assert.Equal(0, Call(unshared, "notify").Single().AsI32());
        WasmThread.MayBlock = false;
        try
        {
            Assert.Equal(WasmTrapKind.WaitNotAllowed,
                Assert.Throws<WasmRuntimeError>(() => Call(shared, "wait", WasmValue.I32(0), WasmValue.I64(0))).Trap);
        }
        finally
        {
            WasmThread.MayBlock = true;
        }
    }

    [Fact]
    public void Shared_memories_need_a_maximum_and_match_only_shared_imports()
    {
        var engine = CreateEngine();
        var noMaximum = new WasmModuleBuilder();
        noMaximum.AddMemory(new WasmMemoryType(new WasmLimits(1), Shared: true));
        var importsShared = new WasmModuleBuilder();
        importsShared.ImportMemory("env", "memory", SharedMemory);
        var unshared = engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 1)));

        Assert.Equal("shared memory must have maximum", engine.Validate(noMaximum.Build())?.Reason);
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(engine.Compile(importsShared.Build()), _ => unshared));
        Assert.Throws<ArgumentException>(() => engine.CreateMemory(new WasmMemoryType(new WasmLimits(1), Shared: true)));
        var shared = engine.CreateMemory(new WasmMemoryType(new WasmLimits(1, 3), Shared: true));
        Assert.Equal(1, shared.Grow(2));
        Assert.Equal(-1, shared.Grow(1));
        Assert.Equal(3 * WasmMemoryType.PageSize, shared.Length);
    }

    // Exception handling.

    /// <summary>A module exporting the tag "e" (param i32) and "throw" (i32), which throws it.</summary>
    private static WasmModuleBuilder Thrower()
    {
        var builder = new WasmModuleBuilder();
        var tag = builder.AddTag(Fn([I32]));
        builder.Export("e", WasmExternKind.Tag, tag);
        builder.AddExportedFunction("throw", Fn([I32]), new WasmCode().LocalGet(0).Throw(tag));
        return builder;
    }

    [Fact]
    public void Exceptions_are_thrown_and_caught_across_functions_and_instances_by_tag_identity()
    {
        var engine = CreateEngine();
        var throwerModule = engine.Compile(Thrower().Build());
        var thrower = engine.Instantiate(throwerModule, _ => null);
        var other = engine.Instantiate(throwerModule, _ => null);
        var catcher = new WasmModuleBuilder();
        var throwFunction = catcher.ImportFunction("m", "throw", Fn([I32]));
        var tag = catcher.ImportTag("m", "e", Fn([I32]));
        // f(x, other): block (result i32) try_table (catch e 0) call throw end; i32.const -1 end
        catcher.AddExportedFunction("f", Fn([I32], I32), new WasmCode()
            .Block(0x7F).TryTable(0x40, WasmCode.Catch(tag, 0)).LocalGet(0).Call(throwFunction).End().I32Const(-1).End());
        var resolvedThrower = thrower;
        var instance = engine.Instantiate(engine.Compile(catcher.Build()), import => resolvedThrower.Exports[import.Name]);

        Assert.Equal(42, Call(instance, "f", WasmValue.I32(42)).Single().AsI32());
        Assert.Equal(WasmExternKind.Tag, throwerModule.Exports.Single(e => e.Name == "e").Kind);
        Assert.Equal(new WasmTagType(Fn([I32])), thrower.Exports["e"].ExternType);

        // The tag of another instance of the same module is another identity: not caught.
        resolvedThrower = other;
        var otherThrows = engine.Instantiate(engine.Compile(catcher.Build()), import => import.Kind == WasmExternKind.Tag
            ? thrower.Exports["e"]
            : other.Exports[import.Name]);
        var uncaught = Assert.Throws<WasmTagException>(() => Call(otherThrows, "f", WasmValue.I32(7)));
        Assert.Same(other.Exports["e"], uncaught.Tag);
        Assert.Equal([WasmValue.I32(7)], uncaught.Payload);
    }

    [Fact]
    public void Payload_values_of_every_type_cross_between_host_and_WebAssembly()
    {
        var engine = CreateEngine();
        WasmValueType[] types = [I32, I64, F32, F64, FuncRef, ExternRef];
        var tag = engine.CreateTag(new WasmTagType(Fn(types)));
        var host = engine.CreateFunction(Fn([]), (_, _) => { });
        var external = new object();
        var nanBits = 0x7FA00001;
        WasmValue[] payload =
        [
            WasmValue.I32(-5), WasmValue.I64(long.MinValue), WasmValue.F32(BitConverter.Int32BitsToSingle(nanBits)),
            WasmValue.F64(-0.0), WasmValue.FuncRef(host), WasmValue.ExternRef(external),
        ];
        var thrower = engine.CreateFunction(Fn([]), (_, _) => throw new WasmTagException(tag, payload));
        var builder = new WasmModuleBuilder();
        var throwFunction = builder.ImportFunction("host", "throw", Fn([]));
        var tagIndex = builder.ImportTag("host", "tag", Fn(types));
        var all = builder.AddType(Fn([], types));
        // catch: the host's exception arrives as the label's values.
        builder.AddExportedFunction("catch", Fn([], types), new WasmCode()
            .Block((byte)all).TryTable(0x40, WasmCode.Catch(tagIndex, 0)).Call(throwFunction).End().Op(0x00).End());
        // rethrow: the six values thrown again by WebAssembly.
        builder.AddExportedFunction("rethrow", Fn([]), new WasmCode()
            .Block((byte)all).TryTable(0x40, WasmCode.Catch(tagIndex, 0)).Call(throwFunction).End().Op(0x00).End().Throw(tagIndex));
        var instance = engine.Instantiate(engine.Compile(builder.Build()), import => import.Name == "tag" ? tag : thrower);

        var caught = Call(instance, "catch");
        Assert.Equal(payload, caught);
        Assert.Equal(nanBits, (int)caught[2].Bits);
        var thrown = Assert.Throws<WasmTagException>(() => Call(instance, "rethrow"));
        Assert.Same(tag, thrown.Tag);
        Assert.Equal(payload, thrown.Payload);
        Assert.Equal(nanBits, (int)thrown.Payload[2].Bits);
    }

    [Fact]
    public void Catch_ref_and_throw_ref_rethrow_the_same_exception_and_catch_all_catches_any_tag()
    {
        var engine = CreateEngine();
        var tag = engine.CreateTag(new WasmTagType(Fn([I32])));
        var original = new WasmTagException(tag, WasmValue.I32(3));
        var thrower = engine.CreateFunction(Fn([]), (_, _) => throw original);
        var builder = new WasmModuleBuilder();
        var throwFunction = builder.ImportFunction("host", "throw", Fn([]));
        var tagIndex = builder.ImportTag("host", "tag", Fn([I32]));
        var intAndExn = builder.AddType(Fn([], I32, ExnRef));
        // catch_ref gives the payload and the exception; throw_ref throws the same object again.
        builder.AddExportedFunction("catch_ref", Fn([], I32), new WasmCode()
            .Block((byte)intAndExn).TryTable(0x40, WasmCode.CatchRef(tagIndex, 0)).Call(throwFunction).End().Op(0x00).End()
            .ThrowRef());
        builder.AddExportedFunction("catch_all_ref", Fn([]), new WasmCode()
            .Block(0x69).TryTable(0x40, WasmCode.CatchAllRef(0)).Call(throwFunction).End().Op(0x00).End().ThrowRef());
        builder.AddExportedFunction("catch_all", Fn([], I32), new WasmCode()
            .Block().TryTable(0x40, WasmCode.CatchAll(0)).Call(throwFunction).End().End().I32Const(1));
        builder.AddExportedFunction("throw_null", Fn([]), new WasmCode().Op(0xD0, 0x69).ThrowRef());
        var instance = engine.Instantiate(engine.Compile(builder.Build()), import => import.Name == "tag" ? tag : thrower);

        Assert.Same(original, Assert.Throws<WasmTagException>(() => Call(instance, "catch_ref")));
        Assert.Same(original, Assert.Throws<WasmTagException>(() => Call(instance, "catch_all_ref")));
        Assert.Equal(1, Call(instance, "catch_all").Single().AsI32());
        Assert.Equal(WasmTrapKind.NullReference, Assert.Throws<WasmRuntimeError>(() => Call(instance, "throw_null")).Trap);
    }

    [Fact]
    public void Traps_and_host_exceptions_pass_through_catch_all_unchanged()
    {
        var engine = CreateEngine();
        var hostError = new InvalidOperationException("host");
        var thrower = engine.CreateFunction(Fn([]), (_, _) => throw hostError);
        var builder = new WasmModuleBuilder();
        var throwFunction = builder.ImportFunction("host", "throw", Fn([]));
        var trap = builder.AddFunction(Fn([]), new WasmCode().Op(0x00));
        builder.AddExportedFunction("host", Fn([]), new WasmCode()
            .Block().TryTable(0x40, WasmCode.CatchAll(0)).Call(throwFunction).End().End());
        builder.AddExportedFunction("trap", Fn([]), new WasmCode()
            .Block(0x69).TryTable(0x40, WasmCode.CatchAllRef(0)).Call(trap).End().Return().End().Op(0x1A));
        var instance = engine.Instantiate(engine.Compile(builder.Build()), _ => thrower);

        Assert.Same(hostError, Assert.Throws<InvalidOperationException>(() => Call(instance, "host")));
        Assert.Equal(WasmTrapKind.Unreachable, Assert.Throws<WasmRuntimeError>(() => Call(instance, "trap")).Trap);
    }

    [Fact]
    public void Catching_an_exception_from_deep_recursion_restores_the_call_depth()
    {
        var builder = new WasmModuleBuilder();
        var tag = builder.AddTag(Fn([]));
        // dive(n): if n == 0 throw, else dive(n - 1)
        var dive = builder.AddFunction(Fn([I32]), new WasmCode()
            .LocalGet(0).Op(0x45).If().Throw(tag).End().LocalGet(0).I32Const(1).Op(0x6B).Call(0));
        // f: 100 times dive(1000) inside a try_table that catches it; the depth of the unwound frames must not add up.
        builder.AddExportedFunction("f", Fn([], I32), new WasmCode()
            .Loop().Block().TryTable(0x40, WasmCode.Catch(tag, 0)).I32Const(1000).Call(dive).End().End()
            .LocalGet(0).I32Const(1).Op(0x6A).LocalTee(0).I32Const(100).Op(0x48).BrIf(0).End().LocalGet(0), I32);
        var instance = Instantiate(builder);

        Assert.Equal(100, Call(instance, "f").Single().AsI32());
    }

    [Fact]
    public void Tag_imports_are_checked_and_host_tags_must_have_no_results()
    {
        var engine = CreateEngine();
        var builder = new WasmModuleBuilder();
        builder.ImportTag("host", "tag", Fn([I32]));
        var module = engine.Compile(builder.Build());

        Assert.Equal(new WasmTagType(Fn([I32])), module.Imports.Single().Type);
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(module, _ => engine.CreateTag(new WasmTagType(Fn([I64])))));
        Assert.Throws<WasmLinkError>(() => engine.Instantiate(module, _ => engine.CreateGlobal(new WasmGlobalType(I32, false), WasmValue.I32(0))));
        Assert.NotNull(engine.Instantiate(module, _ => engine.CreateTag(new WasmTagType(Fn([I32])))));
        Assert.Throws<ArgumentException>(() => engine.CreateTag(new WasmTagType(Fn([], I32))));
        Assert.Throws<ArgumentException>(() => new WasmTagException(engine.CreateTag(new WasmTagType(Fn([I32]))), WasmValue.I64(1)));
    }

    // The legacy exception handling (#1311), once a feature of a later ticket that failed as Unsupported.

    [Fact]
    public void A_module_with_the_legacy_try_compiles_and_its_catch_all_catches()
    {
        var engine = CreateEngine();
        var tag = engine.CreateTag(new WasmTagType(Fn([])));
        var thrower = engine.CreateFunction(Fn([]), (_, _) => throw new WasmTagException(tag));
        byte[] header = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];
        // Types: () -> (), () -> i32; import "host" "throw"; one function of type 1, exported as "f".
        byte[] types = [0x01, 0x08, 0x02, 0x60, 0x00, 0x00, 0x60, 0x00, 0x01, 0x7F];
        byte[] imports = [0x02, 0x0E, 0x01, 0x04, (byte)'h', (byte)'o', (byte)'s', (byte)'t', 0x05, (byte)'t', (byte)'h', (byte)'r', (byte)'o', (byte)'w', 0x00, 0x00];
        byte[] functions = [0x03, 0x02, 0x01, 0x01];
        byte[] exports = [0x07, 0x05, 0x01, 0x01, (byte)'f', 0x00, 0x01];
        // try (result i32) call 0; i32.const 0 catch_all i32.const 1 end end
        byte[] code = [0x06, 0x7F, 0x10, 0x00, 0x41, 0x00, 0x19, 0x41, 0x01, 0x0B];
        byte[] body = [0x0A, (byte)(code.Length + 4), 0x01, (byte)(code.Length + 2), 0x00, .. code, 0x0B];
        byte[] bytes = [.. header, .. types, .. imports, .. functions, .. exports, .. body];

        Assert.Null(engine.Validate(bytes));
        var instance = engine.Instantiate(engine.Compile(bytes), _ => thrower);
        Assert.Equal(1, Call(instance, "f").Single().AsI32());
    }

    [Fact]
    public void Validate_accepts_a_valid_module_and_reports_an_invalid_one()
    {
        var engine = CreateEngine();
        var valid = new WasmModuleBuilder();
        valid.AddExportedFunction("f", Fn([], I32), new WasmCode().I32Const(1));
        var invalid = new WasmModuleBuilder();
        invalid.AddExportedFunction("f", Fn([], I32), new WasmCode().I64Const(1));

        Assert.Null(engine.Validate(valid.Build()));
        var error = engine.Validate(invalid.Build());
        Assert.Equal(WasmCompileErrorKind.Invalid, error?.Kind);
        Assert.Equal("type mismatch", error?.Reason);
        Assert.Throws<WasmCompileError>(() => engine.Compile(invalid.Build()));
    }
}
