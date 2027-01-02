namespace ManagedWebEngine.Wasm.Text.Tests;

/// <summary>The binary encoding of every instruction group, and of the module sections.</summary>
public sealed class EncoderTests
{
    /// <summary>The code of the module's last function without the final end, as hex.</summary>
    private static string Body(string module)
    {
        var parsed = WatParser.Parse(module);
        var writer = new ByteWriter();
        foreach (var instruction in parsed.Functions[^1].Body.Instructions)
        {
            WasmEncoder.WriteInstruction(writer, instruction);
        }

        return Convert.ToHexString(writer.ToArray());
    }

    [Fact]
    public void Control_instructions()
    {
        // unreachable, nop, block, loop with a result, folded if/then/else, br, return.
        Assert.Equal("00010240" + "0B" + "037F41010B" + "4101047F41020541030B" + "1A0C000F",
            Body("(func unreachable nop block end loop (result i32) i32.const 1 end"
                 + " (if (result i32) (i32.const 1) (then (i32.const 2)) (else (i32.const 3))) drop br 0 return)"));
    }

    [Fact]
    public void Labels_resolve_to_depths_and_br_table_lists_targets()
    {
        Assert.Equal("0240" + "0240" + "2000" + "0E0300010100" + "0B" + "0B",
            Body("(func (param i32) (block $a (block $b local.get 0 br_table $b $a 1 0)))"));
        Assert.Equal("0240" + "2000" + "0D00" + "0B", Body("(func (param $x i32) block $l local.get $x br_if $l end $l)"));
    }

    [Fact]
    public void Block_types()
    {
        Assert.Equal("027F41010B", Body("(func (result i32) (block (result i32) (i32.const 1)))"));
        // A block with parameters uses a type index (s33), added implicitly after the explicit types.
        Assert.Equal("4101" + "0202" + "41020B", Body("(type (func)) (func (result i32 i32) (i32.const 1) (block (param i32) (result i32 i32) (i32.const 2)))"));
        Assert.Equal("0200" + "0B", Body("(type $t (func)) (func (block (type $t)))"));
    }

    [Fact]
    public void Calls_and_tail_calls()
    {
        Assert.Equal("10001200", Body("(func $f) (func (call $f) (return_call $f))"));
        Assert.Equal("4100" + "110000" + "4100" + "130001" + "2000" + "1400" + "2000" + "1500",
            Body("(type $t (func)) (table 2 funcref) (table $u 1 funcref) (func (param (ref null $t))"
                 + " (call_indirect (type $t) (i32.const 0)) (return_call_indirect $u (type $t) (i32.const 0))"
                 + " (call_ref $t (local.get 0)) (return_call_ref $t (local.get 0)))"));
    }

    [Fact]
    public void Parametric_and_variable_instructions()
    {
        Assert.Equal("1A" + "1B" + "1C017F" + "2000" + "2101" + "2202" + "2302" + "2402" + "2600" + "2501",
            Body("(global $g (mut i32) (i32.const 0)) (global i32 (i32.const 0)) (global $h (mut i32) (i32.const 0))"
                 + " (table 1 funcref) (table $t 1 funcref) (func (param i32) (local $x i32) (local f32)"
                 + " drop select select (result i32) local.get 0 local.set $x local.tee 2 global.get 2 global.set $h table.set 0 table.get $t)"));
    }

    [Fact]
    public void Memory_instructions()
    {
        Assert.Equal("280200" + "290308" + "2C0010" + "360200" + "370308" + "290200" + "3F00" + "4000"
                     + "FC080100" + "FC0901" + "FC0A0000" + "FC0B00",
            Body("(memory 1) (data \"a\") (data $d \"b\") (func i32.load i64.load offset=8 i32.load8_s offset=16 align=1"
                 + " i32.store i64.store offset=8 align=8 i64.load offset=0 align=4 memory.size memory.grow memory.init 1 data.drop $d memory.copy memory.fill)"));
    }

    [Fact]
    public void Numeric_constants()
    {
        Assert.Equal("417F" + "4180808080" + "78" + "41FFFFFFFF07" + "42808080808080808080" + "7F" + "430000" + "80BF" + "430000C07F"
                     + "440000000000000080" + "4400000000000000" + "00" + "4300002000",
            Body("(func i32.const -1 i32.const 0x8000_0000 i32.const 2147483647 i64.const -0x8000000000000000 f32.const -1 f32.const nan"
                 + " f64.const -0 f64.const 0 f32.const 0x1p-128)"));
    }

    [Theory]
    [InlineData("i32.const 1e1000")]
    [InlineData("i32.const 0x1_0000_0000")]
    [InlineData("i32.const +0xffffffff")]
    [InlineData("f32.const 1e39")]
    [InlineData("f32.const nan:0x80_0000")]
    [InlineData("i32.const 1__0")]
    [InlineData("i32.load align=3")]
    [InlineData("i32.frobnicate")]
    [InlineData("block $a end $b")]
    public void Malformed_instructions_are_reported(string instruction)
    {
        Assert.Throws<WatException>(() => WatParser.Parse($"(memory 1) (func {instruction})"));
    }

    [Theory]
    [InlineData("(func $f) (func $f)")]
    [InlineData("(func) (import \"m\" \"n\" (func))")]
    [InlineData("(func (result i32) (param i32))")]
    [InlineData("(type (func)) (func (type 0) (param i32))")]
    [InlineData("(func (call $missing))")]
    [InlineData("(start 0) (start 0) (func)")]
    public void Malformed_modules_are_reported(string module)
    {
        Assert.Throws<WatException>(() => WatParser.Parse(module));
    }

    [Fact]
    public void Floats_round_to_nearest_even()
    {
        Assert.True(WatNumbers.TryParseF32("0x1.000001p0", out var halfway));
        Assert.Equal(0x3F800000u, halfway);
        Assert.True(WatNumbers.TryParseF32("0x1.000003p0", out var up));
        Assert.Equal(0x3F800002u, up);
        Assert.True(WatNumbers.TryParseF64("0.1", out var tenth));
        Assert.Equal(BitConverter.DoubleToUInt64Bits(0.1), tenth);
        Assert.True(WatNumbers.TryParseF32("1.4e-45", out var smallest));
        Assert.Equal(1u, smallest);
        Assert.True(WatNumbers.TryParseF32("-nan:0x200000", out var payload));
        Assert.Equal(0xFFA00000u, payload);
        Assert.False(WatNumbers.TryParseF64("0x1.fffffffffffff8p1023", out _));
    }

    [Fact]
    public void Numeric_operators()
    {
        Assert.Equal("45" + "6A" + "7C" + "8B" + "99" + "A7" + "BB" + "BF" + "C0" + "C4" + "FC00" + "FC07",
            Body("(func i32.eqz i32.add i64.add f32.abs f64.abs i32.wrap_i64 f64.promote_f32 f64.reinterpret_i64"
                 + " i32.extend8_s i64.extend32_s i32.trunc_sat_f32_s i64.trunc_sat_f64_u)"));
    }

    [Fact]
    public void Reference_and_table_instructions()
    {
        Assert.Equal("D070" + "D06F" + "D000" + "D1" + "D200" + "D3" + "D4" + "D500" + "D600"
                     + "FC0C0000" + "FC0D00" + "FC0E0100" + "FC0F00" + "FC1000" + "FC1100",
            Body("(type $t (func)) (table 1 funcref) (table 1 funcref) (elem func $f) (func $f"
                 + " (ref.null func) (ref.null extern) (ref.null $t) ref.is_null (ref.func $f) ref.eq ref.as_non_null"
                 + " br_on_null 0 br_on_non_null 0 table.init 0 elem.drop 0 table.copy 1 0 table.grow table.size table.fill)"));
    }

    [Fact]
    public void Exception_handling()
    {
        // try_table: block type, then the catch clauses (kind, tag, label) with labels outside the try_table.
        Assert.Equal("0240" + "1F40" + "04" + "000000" + "010000" + "0200" + "0300" + "0800" + "0A" + "0B" + "0B",
            Body("(tag $e) (func (block $out (try_table (catch $e $out) (catch_ref $e 0) (catch_all 0) (catch_all_ref $out) (throw $e) throw_ref)))"));
    }

    [Fact]
    public void Gc_instructions()
    {
        Assert.Equal("FB0000" + "FB0100" + "FB020001" + "FB040001" + "FB050000" + "FB0601" + "FB0701" + "FB080102" + "FB090100" + "FB0A0100"
                     + "FB0B01" + "FB0C02" + "FB0E01" + "FB0F" + "FB1001" + "FB110101" + "FB120100" + "FB130100",
            Body("(type $s (struct (field i32) (field $f (mut i16)))) (type $a (array (mut i32))) (type $b (array i8)) (data \"\") (elem func) (func"
                 + " struct.new $s struct.new_default $s struct.get $s $f struct.get_u $s 1 struct.set $s 0 array.new $a array.new_default $a"
                 + " array.new_fixed $a 2 array.new_data $a 0 array.new_elem $a 0 array.get $a array.get_s $b array.set $a array.len array.fill $a"
                 + " array.copy $a $a array.init_data $a 0 array.init_elem $a 0)"));
        Assert.Equal("FB146E" + "FB156D" + "FB1600" + "FB176B" + "FB1803" + "00" + "70" + "6E" + "FB1902" + "00" + "70" + "6C"
                     + "FB1A" + "FB1B" + "FB1C" + "FB1D" + "FB1E",
            Body("(type $t (func)) (func ref.test (ref any) ref.test eqref ref.cast (ref $t) ref.cast (ref null struct) br_on_cast 0 funcref anyref"
                 + " br_on_cast_fail 0 (ref func) (ref null i31) any.convert_extern extern.convert_any ref.i31 i31.get_s i31.get_u)"));
    }

    [Fact]
    public void Gc_types_and_recursion_groups()
    {
        var bytes = Convert.ToHexString(WatParser.ParseToBinary(
            "(rec (type $a (sub (struct (field (ref null $b))))) (type $b (sub final $a (struct (field (ref null $b)) (field i8)))))"
            + " (type $c (array (mut funcref)))"));
        // rec of two: a non-final sub without supertypes, and a final sub of $a; then a plain array type.
        Assert.Equal("0061736D01000000" + "0117" + "02" + "4E02" + "50005F01630100" + "4F01005F026301007800" + "5E7001", bytes);
    }

    [Fact]
    public void Simd_instructions()
    {
        Assert.Equal("FD000400" + "FD0C" + "01000000020000000300000004000000" + "FD0D" + "000102030405060708090A0B0C0D0E0F"
                     + "FD1503" + "FD5400020F" + "FD62" + "FD9C01" + "FDFF01",
            Body("(memory 1) (func v128.load v128.const i32x4 1 2 3 4 i8x16.shuffle 0 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15"
                 + " i8x16.extract_lane_s 3 v128.load8_lane offset=2 15 i8x16.popcnt i16x8.extmul_low_i8x16_s f64x2.convert_low_i32x4_u)"));
    }

    [Fact]
    public void Thread_instructions()
    {
        Assert.Equal("FE000200" + "FE010200" + "FE020300" + "FE0300" + "FE100200" + "FE1E0204" + "FE4E0200",
            Body("(memory 1 1 shared) (func memory.atomic.notify memory.atomic.wait32 memory.atomic.wait64 atomic.fence"
                 + " i32.atomic.load i32.atomic.rmw.add offset=4 i64.atomic.rmw32.cmpxchg_u)"));
    }

    [Fact]
    public void A_module_with_every_section_encodes_in_order()
    {
        var bytes = WatParser.ParseToBinary("""
            (module
              (type $t (func (param i32) (result i32)))
              (import "m" "f" (func $imported (type $t)))
              (func $f (export "f") (type $t) (local.get 0))
              (table 1 funcref)
              (memory 1 2)
              (tag $e (param i32))
              (global $g (mut i32) (i32.const 7))
              (start $s) (func $s)
              (elem (i32.const 0) $f)
              (data (i32.const 0) "hi"))
            """);

        Assert.Equal(
            "0061736D01000000"
            + "010D" + "03" + "60017F017F" + "60017F00" + "600000" // types: $t, then the implicit ones of $e and $s
            + "0207" + "01" + "016D" + "0166" + "00" + "00" // import m.f func type 0
            + "0303" + "02" + "00" + "02" // functions $f and $s
            + "0404" + "01" + "70" + "0001" // table
            + "0504" + "01" + "01" + "0102" // memory 1 2
            + "0D03" + "01" + "00" + "01" // tag with type 1
            + "0606" + "01" + "7F01" + "41070B" // global
            + "0705" + "01" + "0166" + "00" + "01" // export "f" func 1
            + "0801" + "02" // start func 2
            + "0907" + "01" + "00" + "41000B" + "01" + "01" // elem segment 0 with func 1
            + "0A09" + "02" + "04" + "00" + "20000B" + "02" + "00" + "0B" // code
            + "0B08" + "01" + "00" + "41000B" + "02" + "6869", // data
            Convert.ToHexString(bytes));
    }

    [Fact]
    public void Limits_from_2_to_the_32_are_written_as_u64_for_the_validator()
    {
        // Memory section: one memory, flags 0, minimum 2^32 (u64 LEB128); core 3.0 makes it invalid, not malformed text.
        Assert.Contains("05070100" + "8080808010", Convert.ToHexString(WatParser.ParseToBinary("(module (memory 0x1_0000_0000))")));
        Assert.Contains("0408017000" + "8080808010", Convert.ToHexString(WatParser.ParseToBinary("(module (table 0x1_0000_0000 funcref))")));
    }

    [Fact]
    public void Code_that_names_a_data_segment_gets_a_data_count_section_without_segments()
    {
        // The data count section (id 12) with count 0, so the validator reports the unknown data segment.
        Assert.Contains("0C0100", Convert.ToHexString(WatParser.ParseToBinary("(module (func (data.drop 0)))")));
        Assert.DoesNotContain("0C01", Convert.ToHexString(WatParser.ParseToBinary("(module (func nop))")));
    }

    [Fact]
    public void A_line_comment_ends_at_a_carriage_return()
    {
        // i32.const 1, then the return after the comment (a lone CR is a newline, WebAssembly 3.0, 6.2.4).
        Assert.Equal("4101" + "41020F", Body("(func (result i32) (i32.const 1) ;; comment\r (return (i32.const 2)))"));
    }
}
