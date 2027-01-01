using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Wasm.Compiler.Tests;

/// <summary>
/// The rules of WebAssembly 3.0 the spec suite's last core failures showed (#1599): limits are u64 and bounded by the
/// validator, the memory argument's flags with the memory index bit, the null types of the exception hierarchy
/// (nullexnref, noexn), an illegal opcode in a constant expression, and the bits of signaling NaNs.
/// </summary>
public sealed class Core30RulesTests
{
    private static readonly byte[] Header = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

    // Type () -> i32, one function of it, one memory of one page.
    private static readonly byte[] FunctionAndMemory =
        [0x01, 0x05, 0x01, 0x60, 0x00, 0x01, 0x7F, 0x03, 0x02, 0x01, 0x00, 0x05, 0x03, 0x01, 0x00, 0x01];

    private static WasmCompileError? Validate(params byte[][] sections) =>
        new WasmCompilerEngine().Validate([.. Header, .. sections.SelectMany(s => s)]);

    private static WasmCompileError Error(WasmCompileErrorKind kind, params byte[][] sections)
    {
        var error = Validate(sections);
        Assert.NotNull(error);
        Assert.Equal(kind, error.Kind);
        return error;
    }

    /// <summary>The module with one function whose body is i32.const 0, i32.load with the memarg bytes, end.</summary>
    private static byte[][] Load(params byte[] memarg)
    {
        byte[] body = [0x00, 0x41, 0x00, 0x28, .. memarg, 0x0B];
        return [FunctionAndMemory, [0x0A, (byte)(body.Length + 2), 0x01, (byte)body.Length, .. body]];
    }

    [Fact]
    public void Limits_from_2_to_the_32_decode_and_are_invalid()
    {
        // A memory and a table with the minimum 2^32 (u64 LEB128 80 80 80 80 10): well-formed, but too large.
        Assert.StartsWith("memory size", Error(WasmCompileErrorKind.Invalid, [0x05, 0x07, 0x01, 0x00, 0x80, 0x80, 0x80, 0x80, 0x10]).Reason);
        Assert.Equal("table size", Error(WasmCompileErrorKind.Invalid, [0x04, 0x08, 0x01, 0x70, 0x00, 0x80, 0x80, 0x80, 0x80, 0x10]).Reason);
        // The maximum 2^32 - 1 of a table is in range.
        Assert.Null(Validate([0x04, 0x09, 0x01, 0x70, 0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F]));
    }

    [Fact]
    public void Memarg_flags_carry_the_alignment_and_the_memory_index_bit()
    {
        // Bit 6: a memory index follows (0 here), the alignment is the low six bits (2).
        Assert.Null(Validate(Load(0x42, 0x00, 0x00)));
        Assert.Equal("unknown memory 1", Error(WasmCompileErrorKind.Invalid, Load(0x42, 0x01, 0x00)).Reason);
        // Flags of 128 and above are no memory argument.
        Assert.Equal("malformed memop flags", Error(WasmCompileErrorKind.Malformed, Load(0x80, 0x01, 0x00)).Reason);
        // An alignment exponent up to 63 decodes and is larger than natural.
        Assert.Equal("alignment must not be larger than natural", Error(WasmCompileErrorKind.Invalid, Load(0x20, 0x00)).Reason);
        Assert.Equal("alignment must not be larger than natural", Error(WasmCompileErrorKind.Invalid, Load(0x3F, 0x00)).Reason);
        // The offset is a u64; a 32-bit memory bounds it to 2^32 - 1.
        Assert.Equal("offset out of range", Error(WasmCompileErrorKind.Invalid, Load(0x02, 0x80, 0x80, 0x80, 0x80, 0x10)).Reason);
    }

    [Fact]
    public void Nullexnref_and_noexn_are_the_bottom_of_the_exception_hierarchy()
    {
        // (global nullexnref (ref.null noexn)) and (global exnref (ref.null noexn)).
        Assert.Null(Validate([0x06, 0x06, 0x01, 0x74, 0x00, 0xD0, 0x74, 0x0B]));
        Assert.Null(Validate([0x06, 0x06, 0x01, 0x69, 0x00, 0xD0, 0x74, 0x0B]));
        // exn is not below noexn, and noexn is not below extern.
        Assert.Equal("type mismatch", Error(WasmCompileErrorKind.Invalid, [0x06, 0x06, 0x01, 0x74, 0x00, 0xD0, 0x69, 0x0B]).Reason);
        Assert.Equal("type mismatch", Error(WasmCompileErrorKind.Invalid, [0x06, 0x06, 0x01, 0x6F, 0x00, 0xD0, 0x74, 0x0B]).Reason);
    }

    [Fact]
    public void Signaling_nan_constants_keep_their_bits_and_arithmetic_quiets_them()
    {
        var engine = new WasmCompilerEngine();
        var instance = engine.Instantiate(engine.Compile(WatParser.ParseToBinary("""
            (module
              (func (export "const") (result i32) (i32.reinterpret_f32 (f32.const nan:0x200000)))
              (func (export "const64") (result i64) (i64.reinterpret_f64 (f64.const nan:0x4000000000000)))
              (func (export "sub_zero") (param f32) (result i32) (i32.reinterpret_f32 (f32.sub (local.get 0) (f32.const 0.0))))
              (func (export "mul_one") (param f64) (result i64) (i64.reinterpret_f64 (f64.mul (local.get 0) (f64.const 1.0))))
              (func (export "promote_demote") (param f32) (result i32)
                (i32.reinterpret_f32 (f32.demote_f64 (f64.promote_f32 (local.get 0))))))
            """)), _ => null);
        WasmValue Call(string name, params WasmValue[] arguments) => ((IWasmFunction)instance.Exports[name]).Invoke(arguments)[0];

        var signaling = WasmValue.F32(BitConverter.Int32BitsToSingle(0x7FA0_0000));
        Assert.Equal(0x7FA0_0000, Call("const").AsI32());
        Assert.Equal(0x7FF4_0000_0000_0000, Call("const64").AsI64());
        // The JIT would fold these to x and keep the signaling NaN; WebAssembly's arithmetic quiets it.
        Assert.Equal(0x7FE0_0000, Call("sub_zero", signaling).AsI32());
        Assert.Equal(0x7FFC_0000_0000_0000, Call("mul_one", WasmValue.F64(BitConverter.Int64BitsToDouble(0x7FF4_0000_0000_0000))).AsI64());
        Assert.Equal(0x7FE0_0000, Call("promote_demote", signaling).AsI32());
    }

    [Fact]
    public void An_illegal_opcode_in_a_constant_expression_is_malformed()
    {
        Assert.Equal("illegal opcode", Error(WasmCompileErrorKind.Malformed, [0x06, 0x06, 0x01, 0x7F, 0x00, 0xF3, 0x00, 0x0B]).Reason);
        // A real instruction that is not constant stays invalid.
        Assert.Equal("constant expression required", Error(WasmCompileErrorKind.Invalid, [0x06, 0x05, 0x01, 0x7F, 0x00, 0x01, 0x0B]).Reason);
    }
}
