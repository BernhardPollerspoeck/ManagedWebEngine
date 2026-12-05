namespace ManagedWebEngine.Wasm.Text;

/// <summary>How the text format writes an instruction's immediates.</summary>
internal enum Imm
{
    None, Block, If, Loop, TryTable, Try, Label, BrTable, Func, Local, Global, Table, Memory, MemArg, MemArgLane, Lane, Shuffle,
    I32, I64, F32, F64, V128, CallIndirect, Select, HeapType, Type, TypeField, TypeU32, TypeType, TypeData, TypeElem,
    Data, Elem, MemoryInit, MemoryCopy, TableInit, TableCopy, RefTest, RefCast, BrOnCast, Tag, Fence,
}

internal sealed record OpInfo(string Name, byte[] Opcode, Imm Kind, int NaturalAlign = 0);

/// <summary>The instruction table: names, opcodes and immediate kinds of WebAssembly 2.0, SIMD, exception handling,
/// tail calls, function references, GC and threads.</summary>
internal static class Opcodes
{
    public static readonly Dictionary<string, OpInfo> ByName = Build();

    private static Dictionary<string, OpInfo> Build()
    {
        var d = new Dictionary<string, OpInfo>(StringComparer.Ordinal);
        void Op(string name, byte code, Imm kind = Imm.None, int align = 0) => d[name] = new OpInfo(name, [code], kind, align);
        void Pre(string name, byte prefix, uint code, Imm kind = Imm.None, int align = 0)
        {
            var w = new ByteWriter();
            w.Byte(prefix);
            w.U32(code);
            d[name] = new OpInfo(name, w.ToArray(), kind, align);
        }

        Op("unreachable", 0x00); Op("nop", 0x01); Op("block", 0x02, Imm.Block); Op("loop", 0x03, Imm.Loop);
        Op("if", 0x04, Imm.If); Op("else", 0x05); Op("throw", 0x08, Imm.Tag); Op("throw_ref", 0x0A); Op("end", 0x0B);
        Op("br", 0x0C, Imm.Label); Op("br_if", 0x0D, Imm.Label); Op("br_table", 0x0E, Imm.BrTable); Op("return", 0x0F);
        Op("call", 0x10, Imm.Func); Op("call_indirect", 0x11, Imm.CallIndirect); Op("return_call", 0x12, Imm.Func);
        Op("return_call_indirect", 0x13, Imm.CallIndirect); Op("call_ref", 0x14, Imm.Type); Op("return_call_ref", 0x15, Imm.Type);
        Op("drop", 0x1A); Op("select", 0x1B, Imm.Select); Op("try_table", 0x1F, Imm.TryTable);
        // The legacy exception handling (try, catch, catch_all, delegate, rethrow), before try_table replaced it.
        Op("try", 0x06, Imm.Try); Op("catch", 0x07, Imm.Tag); Op("rethrow", 0x09, Imm.Label); Op("delegate", 0x18, Imm.Label);
        Op("catch_all", 0x19);
        Op("local.get", 0x20, Imm.Local); Op("local.set", 0x21, Imm.Local); Op("local.tee", 0x22, Imm.Local);
        Op("global.get", 0x23, Imm.Global); Op("global.set", 0x24, Imm.Global);
        Op("table.get", 0x25, Imm.Table); Op("table.set", 0x26, Imm.Table);
        string[] loads = ["i32.load:2", "i64.load:3", "f32.load:2", "f64.load:3", "i32.load8_s:0", "i32.load8_u:0",
            "i32.load16_s:1", "i32.load16_u:1", "i64.load8_s:0", "i64.load8_u:0", "i64.load16_s:1", "i64.load16_u:1",
            "i64.load32_s:2", "i64.load32_u:2", "i32.store:2", "i64.store:3", "f32.store:2", "f64.store:3", "i32.store8:0",
            "i32.store16:1", "i64.store8:0", "i64.store16:1", "i64.store32:2"];
        for (var i = 0; i < loads.Length; i++)
        {
            var parts = loads[i].Split(':');
            Op(parts[0], (byte)(0x28 + i), Imm.MemArg, int.Parse(parts[1]));
        }

        Op("memory.size", 0x3F, Imm.Memory); Op("memory.grow", 0x40, Imm.Memory);
        Op("i32.const", 0x41, Imm.I32); Op("i64.const", 0x42, Imm.I64); Op("f32.const", 0x43, Imm.F32); Op("f64.const", 0x44, Imm.F64);
        var numeric = new[]
        {
            "i32.eqz i32.eq i32.ne i32.lt_s i32.lt_u i32.gt_s i32.gt_u i32.le_s i32.le_u i32.ge_s i32.ge_u",
            "i64.eqz i64.eq i64.ne i64.lt_s i64.lt_u i64.gt_s i64.gt_u i64.le_s i64.le_u i64.ge_s i64.ge_u",
            "f32.eq f32.ne f32.lt f32.gt f32.le f32.ge f64.eq f64.ne f64.lt f64.gt f64.le f64.ge",
            "i32.clz i32.ctz i32.popcnt i32.add i32.sub i32.mul i32.div_s i32.div_u i32.rem_s i32.rem_u i32.and i32.or i32.xor i32.shl i32.shr_s i32.shr_u i32.rotl i32.rotr",
            "i64.clz i64.ctz i64.popcnt i64.add i64.sub i64.mul i64.div_s i64.div_u i64.rem_s i64.rem_u i64.and i64.or i64.xor i64.shl i64.shr_s i64.shr_u i64.rotl i64.rotr",
            "f32.abs f32.neg f32.ceil f32.floor f32.trunc f32.nearest f32.sqrt f32.add f32.sub f32.mul f32.div f32.min f32.max f32.copysign",
            "f64.abs f64.neg f64.ceil f64.floor f64.trunc f64.nearest f64.sqrt f64.add f64.sub f64.mul f64.div f64.min f64.max f64.copysign",
            "i32.wrap_i64 i32.trunc_f32_s i32.trunc_f32_u i32.trunc_f64_s i32.trunc_f64_u i64.extend_i32_s i64.extend_i32_u",
            "i64.trunc_f32_s i64.trunc_f32_u i64.trunc_f64_s i64.trunc_f64_u f32.convert_i32_s f32.convert_i32_u f32.convert_i64_s",
            "f32.convert_i64_u f32.demote_f64 f64.convert_i32_s f64.convert_i32_u f64.convert_i64_s f64.convert_i64_u f64.promote_f32",
            "i32.reinterpret_f32 i64.reinterpret_f64 f32.reinterpret_i32 f64.reinterpret_i64",
            "i32.extend8_s i32.extend16_s i64.extend8_s i64.extend16_s i64.extend32_s",
        };
        var code = 0x45;
        foreach (var name in string.Join(' ', numeric).Split(' '))
        {
            Op(name, (byte)code++);
        }

        Op("ref.null", 0xD0, Imm.HeapType); Op("ref.is_null", 0xD1); Op("ref.func", 0xD2, Imm.Func); Op("ref.eq", 0xD3);
        Op("ref.as_non_null", 0xD4); Op("br_on_null", 0xD5, Imm.Label); Op("br_on_non_null", 0xD6, Imm.Label);

        string[] sat = ["i32.trunc_sat_f32_s", "i32.trunc_sat_f32_u", "i32.trunc_sat_f64_s", "i32.trunc_sat_f64_u",
            "i64.trunc_sat_f32_s", "i64.trunc_sat_f32_u", "i64.trunc_sat_f64_s", "i64.trunc_sat_f64_u"];
        for (var i = 0; i < sat.Length; i++)
        {
            Pre(sat[i], 0xFC, (uint)i);
        }

        Pre("memory.init", 0xFC, 8, Imm.MemoryInit); Pre("data.drop", 0xFC, 9, Imm.Data); Pre("memory.copy", 0xFC, 10, Imm.MemoryCopy);
        Pre("memory.fill", 0xFC, 11, Imm.Memory); Pre("table.init", 0xFC, 12, Imm.TableInit); Pre("elem.drop", 0xFC, 13, Imm.Elem);
        Pre("table.copy", 0xFC, 14, Imm.TableCopy); Pre("table.grow", 0xFC, 15, Imm.Table); Pre("table.size", 0xFC, 16, Imm.Table);
        Pre("table.fill", 0xFC, 17, Imm.Table);

        // GC (0xFB).
        Pre("struct.new", 0xFB, 0, Imm.Type); Pre("struct.new_default", 0xFB, 1, Imm.Type); Pre("struct.get", 0xFB, 2, Imm.TypeField);
        Pre("struct.get_s", 0xFB, 3, Imm.TypeField); Pre("struct.get_u", 0xFB, 4, Imm.TypeField); Pre("struct.set", 0xFB, 5, Imm.TypeField);
        Pre("array.new", 0xFB, 6, Imm.Type); Pre("array.new_default", 0xFB, 7, Imm.Type); Pre("array.new_fixed", 0xFB, 8, Imm.TypeU32);
        Pre("array.new_data", 0xFB, 9, Imm.TypeData); Pre("array.new_elem", 0xFB, 10, Imm.TypeElem); Pre("array.get", 0xFB, 11, Imm.Type);
        Pre("array.get_s", 0xFB, 12, Imm.Type); Pre("array.get_u", 0xFB, 13, Imm.Type); Pre("array.set", 0xFB, 14, Imm.Type);
        Pre("array.len", 0xFB, 15); Pre("array.fill", 0xFB, 16, Imm.Type); Pre("array.copy", 0xFB, 17, Imm.TypeType);
        Pre("array.init_data", 0xFB, 18, Imm.TypeData); Pre("array.init_elem", 0xFB, 19, Imm.TypeElem);
        Pre("ref.test", 0xFB, 20, Imm.RefTest); Pre("ref.cast", 0xFB, 22, Imm.RefCast);
        Pre("br_on_cast", 0xFB, 24, Imm.BrOnCast); Pre("br_on_cast_fail", 0xFB, 25, Imm.BrOnCast);
        Pre("any.convert_extern", 0xFB, 26); Pre("extern.convert_any", 0xFB, 27); Pre("ref.i31", 0xFB, 28);
        Pre("i31.get_s", 0xFB, 29); Pre("i31.get_u", 0xFB, 30);

        // Threads (0xFE).
        Pre("memory.atomic.notify", 0xFE, 0, Imm.MemArg, 2); Pre("memory.atomic.wait32", 0xFE, 1, Imm.MemArg, 2);
        Pre("memory.atomic.wait64", 0xFE, 2, Imm.MemArg, 3); Pre("atomic.fence", 0xFE, 3, Imm.Fence);
        string[] atomics = ["i32.atomic.load:2", "i64.atomic.load:3", "i32.atomic.load8_u:0", "i32.atomic.load16_u:1",
            "i64.atomic.load8_u:0", "i64.atomic.load16_u:1", "i64.atomic.load32_u:2", "i32.atomic.store:2", "i64.atomic.store:3",
            "i32.atomic.store8:0", "i32.atomic.store16:1", "i64.atomic.store8:0", "i64.atomic.store16:1", "i64.atomic.store32:2"];
        var atomic = 0x10u;
        foreach (var entry in atomics)
        {
            var parts = entry.Split(':');
            Pre(parts[0], 0xFE, atomic++, Imm.MemArg, int.Parse(parts[1]));
        }

        foreach (var rmw in new[] { "add", "sub", "and", "or", "xor", "xchg", "cmpxchg" })
        {
            Pre($"i32.atomic.rmw.{rmw}", 0xFE, atomic++, Imm.MemArg, 2);
            Pre($"i64.atomic.rmw.{rmw}", 0xFE, atomic++, Imm.MemArg, 3);
            Pre($"i32.atomic.rmw8.{rmw}_u", 0xFE, atomic++, Imm.MemArg, 0);
            Pre($"i32.atomic.rmw16.{rmw}_u", 0xFE, atomic++, Imm.MemArg, 1);
            Pre($"i64.atomic.rmw8.{rmw}_u", 0xFE, atomic++, Imm.MemArg, 0);
            Pre($"i64.atomic.rmw16.{rmw}_u", 0xFE, atomic++, Imm.MemArg, 1);
            Pre($"i64.atomic.rmw32.{rmw}_u", 0xFE, atomic++, Imm.MemArg, 2);
        }

        // SIMD (0xFD).
        string[] simdMem = ["v128.load:4", "v128.load8x8_s:3", "v128.load8x8_u:3", "v128.load16x4_s:3", "v128.load16x4_u:3",
            "v128.load32x2_s:3", "v128.load32x2_u:3", "v128.load8_splat:0", "v128.load16_splat:1", "v128.load32_splat:2",
            "v128.load64_splat:3", "v128.store:4"];
        for (var i = 0; i < simdMem.Length; i++)
        {
            var parts = simdMem[i].Split(':');
            Pre(parts[0], 0xFD, (uint)i, Imm.MemArg, int.Parse(parts[1]));
        }

        Pre("v128.const", 0xFD, 12, Imm.V128); Pre("i8x16.shuffle", 0xFD, 13, Imm.Shuffle);
        var simd = new (uint Code, string Names)[]
        {
            (14, "i8x16.swizzle i8x16.splat i16x8.splat i32x4.splat i64x2.splat f32x4.splat f64x2.splat"),
            (35, "i8x16.eq i8x16.ne i8x16.lt_s i8x16.lt_u i8x16.gt_s i8x16.gt_u i8x16.le_s i8x16.le_u i8x16.ge_s i8x16.ge_u"),
            (45, "i16x8.eq i16x8.ne i16x8.lt_s i16x8.lt_u i16x8.gt_s i16x8.gt_u i16x8.le_s i16x8.le_u i16x8.ge_s i16x8.ge_u"),
            (55, "i32x4.eq i32x4.ne i32x4.lt_s i32x4.lt_u i32x4.gt_s i32x4.gt_u i32x4.le_s i32x4.le_u i32x4.ge_s i32x4.ge_u"),
            (65, "f32x4.eq f32x4.ne f32x4.lt f32x4.gt f32x4.le f32x4.ge f64x2.eq f64x2.ne f64x2.lt f64x2.gt f64x2.le f64x2.ge"),
            (77, "v128.not v128.and v128.andnot v128.or v128.xor v128.bitselect v128.any_true"),
            (94, "f32x4.demote_f64x2_zero f64x2.promote_low_f32x4 i8x16.abs i8x16.neg i8x16.popcnt i8x16.all_true i8x16.bitmask"
                + " i8x16.narrow_i16x8_s i8x16.narrow_i16x8_u f32x4.ceil f32x4.floor f32x4.trunc f32x4.nearest i8x16.shl i8x16.shr_s"
                + " i8x16.shr_u i8x16.add i8x16.add_sat_s i8x16.add_sat_u i8x16.sub i8x16.sub_sat_s i8x16.sub_sat_u f64x2.ceil"
                + " f64x2.floor i8x16.min_s i8x16.min_u i8x16.max_s i8x16.max_u f64x2.trunc i8x16.avgr_u"
                + " i16x8.extadd_pairwise_i8x16_s i16x8.extadd_pairwise_i8x16_u i32x4.extadd_pairwise_i16x8_s"
                + " i32x4.extadd_pairwise_i16x8_u i16x8.abs i16x8.neg i16x8.q15mulr_sat_s i16x8.all_true i16x8.bitmask"
                + " i16x8.narrow_i32x4_s i16x8.narrow_i32x4_u i16x8.extend_low_i8x16_s i16x8.extend_high_i8x16_s"
                + " i16x8.extend_low_i8x16_u i16x8.extend_high_i8x16_u i16x8.shl i16x8.shr_s i16x8.shr_u i16x8.add"
                + " i16x8.add_sat_s i16x8.add_sat_u i16x8.sub i16x8.sub_sat_s i16x8.sub_sat_u f64x2.nearest i16x8.mul"
                + " i16x8.min_s i16x8.min_u i16x8.max_s i16x8.max_u - i16x8.avgr_u i16x8.extmul_low_i8x16_s"
                + " i16x8.extmul_high_i8x16_s i16x8.extmul_low_i8x16_u i16x8.extmul_high_i8x16_u"
                + " i32x4.abs i32x4.neg - i32x4.all_true i32x4.bitmask - - i32x4.extend_low_i16x8_s i32x4.extend_high_i16x8_s"
                + " i32x4.extend_low_i16x8_u i32x4.extend_high_i16x8_u i32x4.shl i32x4.shr_s i32x4.shr_u i32x4.add - - i32x4.sub"
                + " - - - i32x4.mul i32x4.min_s i32x4.min_u i32x4.max_s i32x4.max_u i32x4.dot_i16x8_s - i32x4.extmul_low_i16x8_s"
                + " i32x4.extmul_high_i16x8_s i32x4.extmul_low_i16x8_u i32x4.extmul_high_i16x8_u"
                + " i64x2.abs i64x2.neg - i64x2.all_true i64x2.bitmask - - i64x2.extend_low_i32x4_s i64x2.extend_high_i32x4_s"
                + " i64x2.extend_low_i32x4_u i64x2.extend_high_i32x4_u i64x2.shl i64x2.shr_s i64x2.shr_u i64x2.add - - i64x2.sub"
                + " - - - i64x2.mul i64x2.eq i64x2.ne i64x2.lt_s i64x2.gt_s i64x2.le_s i64x2.ge_s i64x2.extmul_low_i32x4_s"
                + " i64x2.extmul_high_i32x4_s i64x2.extmul_low_i32x4_u i64x2.extmul_high_i32x4_u"
                + " f32x4.abs f32x4.neg - f32x4.sqrt f32x4.add f32x4.sub f32x4.mul f32x4.div f32x4.min f32x4.max f32x4.pmin f32x4.pmax"
                + " f64x2.abs f64x2.neg - f64x2.sqrt f64x2.add f64x2.sub f64x2.mul f64x2.div f64x2.min f64x2.max f64x2.pmin f64x2.pmax"
                + " i32x4.trunc_sat_f32x4_s i32x4.trunc_sat_f32x4_u f32x4.convert_i32x4_s f32x4.convert_i32x4_u"
                + " i32x4.trunc_sat_f64x2_s_zero i32x4.trunc_sat_f64x2_u_zero f64x2.convert_low_i32x4_s f64x2.convert_low_i32x4_u"),
        };
        foreach (var (start, names) in simd)
        {
            var c = start;
            foreach (var name in names.Split(' '))
            {
                if (name != "-")
                {
                    Pre(name, 0xFD, c);
                }

                c++;
            }
        }

        string[] lanes = ["i8x16.extract_lane_s", "i8x16.extract_lane_u", "i8x16.replace_lane", "i16x8.extract_lane_s",
            "i16x8.extract_lane_u", "i16x8.replace_lane", "i32x4.extract_lane", "i32x4.replace_lane", "i64x2.extract_lane",
            "i64x2.replace_lane", "f32x4.extract_lane", "f32x4.replace_lane", "f64x2.extract_lane", "f64x2.replace_lane"];
        for (var i = 0; i < lanes.Length; i++)
        {
            Pre(lanes[i], 0xFD, (uint)(21 + i), Imm.Lane);
        }

        string[] laneMem = ["v128.load8_lane:0", "v128.load16_lane:1", "v128.load32_lane:2", "v128.load64_lane:3",
            "v128.store8_lane:0", "v128.store16_lane:1", "v128.store32_lane:2", "v128.store64_lane:3"];
        for (var i = 0; i < laneMem.Length; i++)
        {
            var parts = laneMem[i].Split(':');
            Pre(parts[0], 0xFD, (uint)(84 + i), Imm.MemArgLane, int.Parse(parts[1]));
        }

        Pre("v128.load32_zero", 0xFD, 92, Imm.MemArg, 2); Pre("v128.load64_zero", 0xFD, 93, Imm.MemArg, 3);
        return d;
    }
}
