using System.Reflection.Emit;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>The fixed-width SIMD instructions (prefix 0xFD): validation and IL that calls the v128 helpers of <see cref="Ops"/>.</summary>
internal sealed partial class FunctionCompiler
{
    private static readonly WasmValueType V128 = WasmValueType.V128;

    private enum SimdShape
    {
        Unary,
        Binary,
        Test,
        Shift,
    }

    // The instructions without immediates, by sub-opcode: their shape and helper.
    private static readonly Dictionary<uint, (SimdShape Shape, string Name)> SimdPlain = BuildSimdPlain();

    private static Dictionary<uint, (SimdShape, string)> BuildSimdPlain()
    {
        var table = new Dictionary<uint, (SimdShape, string)>();
        void Add(uint start, SimdShape shape, string names)
        {
            foreach (var name in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (name != "-")
                {
                    table[start] = (shape, name);
                }

                start++;
            }
        }

        Add(14, SimdShape.Binary, "I8x16Swizzle");
        Add(35, SimdShape.Binary, "I8x16Eq I8x16Ne I8x16LtS I8x16LtU I8x16GtS I8x16GtU I8x16LeS I8x16LeU I8x16GeS I8x16GeU");
        Add(45, SimdShape.Binary, "I16x8Eq I16x8Ne I16x8LtS I16x8LtU I16x8GtS I16x8GtU I16x8LeS I16x8LeU I16x8GeS I16x8GeU");
        Add(55, SimdShape.Binary, "I32x4Eq I32x4Ne I32x4LtS I32x4LtU I32x4GtS I32x4GtU I32x4LeS I32x4LeU I32x4GeS I32x4GeU");
        Add(65, SimdShape.Binary, "F32x4Eq F32x4Ne F32x4Lt F32x4Gt F32x4Le F32x4Ge F64x2Eq F64x2Ne F64x2Lt F64x2Gt F64x2Le F64x2Ge");
        Add(77, SimdShape.Unary, "V128Not");
        Add(78, SimdShape.Binary, "V128And V128AndNot V128Or V128Xor");
        Add(83, SimdShape.Test, "V128AnyTrue");
        Add(94, SimdShape.Unary, "F32x4DemoteF64x2Zero F64x2PromoteLowF32x4 I8x16Abs I8x16Neg I8x16Popcnt");
        Add(99, SimdShape.Test, "I8x16AllTrue I8x16Bitmask");
        Add(101, SimdShape.Binary, "I8x16NarrowI16x8S I8x16NarrowI16x8U");
        Add(103, SimdShape.Unary, "F32x4Ceil F32x4Floor F32x4Trunc F32x4Nearest");
        Add(107, SimdShape.Shift, "I8x16Shl I8x16ShrS I8x16ShrU");
        Add(110, SimdShape.Binary, "I8x16Add I8x16AddSatS I8x16AddSatU I8x16Sub I8x16SubSatS I8x16SubSatU");
        Add(116, SimdShape.Unary, "F64x2Ceil F64x2Floor");
        Add(118, SimdShape.Binary, "I8x16MinS I8x16MinU I8x16MaxS I8x16MaxU");
        Add(122, SimdShape.Unary, "F64x2Trunc");
        Add(123, SimdShape.Binary, "I8x16AvgrU");
        Add(124, SimdShape.Unary, "I16x8ExtaddPairwiseI8x16S I16x8ExtaddPairwiseI8x16U I32x4ExtaddPairwiseI16x8S I32x4ExtaddPairwiseI16x8U");
        Add(128, SimdShape.Unary, "I16x8Abs I16x8Neg");
        Add(130, SimdShape.Binary, "I16x8Q15mulrSatS");
        Add(131, SimdShape.Test, "I16x8AllTrue I16x8Bitmask");
        Add(133, SimdShape.Binary, "I16x8NarrowI32x4S I16x8NarrowI32x4U");
        Add(135, SimdShape.Unary, "I16x8ExtendLowI8x16S I16x8ExtendHighI8x16S I16x8ExtendLowI8x16U I16x8ExtendHighI8x16U");
        Add(139, SimdShape.Shift, "I16x8Shl I16x8ShrS I16x8ShrU");
        Add(142, SimdShape.Binary, "I16x8Add I16x8AddSatS I16x8AddSatU I16x8Sub I16x8SubSatS I16x8SubSatU");
        Add(148, SimdShape.Unary, "F64x2Nearest");
        Add(149, SimdShape.Binary, "I16x8Mul I16x8MinS I16x8MinU I16x8MaxS I16x8MaxU - I16x8AvgrU");
        Add(156, SimdShape.Binary, "I16x8ExtmulLowI8x16S I16x8ExtmulHighI8x16S I16x8ExtmulLowI8x16U I16x8ExtmulHighI8x16U");
        Add(160, SimdShape.Unary, "I32x4Abs I32x4Neg");
        Add(163, SimdShape.Test, "I32x4AllTrue I32x4Bitmask");
        Add(167, SimdShape.Unary, "I32x4ExtendLowI16x8S I32x4ExtendHighI16x8S I32x4ExtendLowI16x8U I32x4ExtendHighI16x8U");
        Add(171, SimdShape.Shift, "I32x4Shl I32x4ShrS I32x4ShrU");
        Add(174, SimdShape.Binary, "I32x4Add - - I32x4Sub - - - I32x4Mul I32x4MinS I32x4MinU I32x4MaxS I32x4MaxU I32x4DotI16x8S - "
            + "I32x4ExtmulLowI16x8S I32x4ExtmulHighI16x8S I32x4ExtmulLowI16x8U I32x4ExtmulHighI16x8U");
        Add(192, SimdShape.Unary, "I64x2Abs I64x2Neg");
        Add(195, SimdShape.Test, "I64x2AllTrue I64x2Bitmask");
        Add(199, SimdShape.Unary, "I64x2ExtendLowI32x4S I64x2ExtendHighI32x4S I64x2ExtendLowI32x4U I64x2ExtendHighI32x4U");
        Add(203, SimdShape.Shift, "I64x2Shl I64x2ShrS I64x2ShrU");
        Add(206, SimdShape.Binary, "I64x2Add - - I64x2Sub - - - I64x2Mul I64x2Eq I64x2Ne I64x2LtS I64x2GtS I64x2LeS I64x2GeS "
            + "I64x2ExtmulLowI32x4S I64x2ExtmulHighI32x4S I64x2ExtmulLowI32x4U I64x2ExtmulHighI32x4U");
        Add(224, SimdShape.Unary, "F32x4Abs F32x4Neg - F32x4Sqrt");
        Add(228, SimdShape.Binary, "F32x4Add F32x4Sub F32x4Mul F32x4Div F32x4Min F32x4Max F32x4Pmin F32x4Pmax");
        Add(236, SimdShape.Unary, "F64x2Abs F64x2Neg - F64x2Sqrt");
        Add(240, SimdShape.Binary, "F64x2Add F64x2Sub F64x2Mul F64x2Div F64x2Min F64x2Max F64x2Pmin F64x2Pmax");
        Add(248, SimdShape.Unary, "I32x4TruncSatF32x4S I32x4TruncSatF32x4U F32x4ConvertI32x4S F32x4ConvertI32x4U "
            + "I32x4TruncSatF64x2SZero I32x4TruncSatF64x2UZero F64x2ConvertLowI32x4S F64x2ConvertLowI32x4U");
        return table;
    }

    private void Simd()
    {
        var sub = _reader.U32();
        if (SimdPlain.TryGetValue(sub, out var plain))
        {
            switch (plain.Shape)
            {
                case SimdShape.Unary: Op([V128], V128, null, () => Call(plain.Name)); break;
                case SimdShape.Binary: Op([V128, V128], V128, null, () => Call(plain.Name)); break;
                case SimdShape.Test: Op([V128], I32, null, () => Call(plain.Name)); break;
                default: Op([V128, I32], V128, null, () => Call(plain.Name)); break;
            }

            return;
        }

        switch (sub)
        {
            case <= 11:
            {
                var (size, name) = sub switch
                {
                    0 => (16, "V128Load"),
                    1 => (8, "V128Load8x8S"),
                    2 => (8, "V128Load8x8U"),
                    3 => (8, "V128Load16x4S"),
                    4 => (8, "V128Load16x4U"),
                    5 => (8, "V128Load32x2S"),
                    6 => (8, "V128Load32x2U"),
                    7 => (1, "V128Load8Splat"),
                    8 => (2, "V128Load16Splat"),
                    9 => (4, "V128Load32Splat"),
                    10 => (8, "V128Load64Splat"),
                    _ => (16, "V128Store"),
                };
                var offset = MemArg(size);
                if (sub == 11)
                {
                    Op([I32, V128], null, LoadMemory, () => CallWithOffset(name, offset));
                }
                else
                {
                    Op([I32], V128, LoadMemory, () => CallWithOffset(name, offset));
                }

                break;
            }

            case 12:
            {
                var low = 0L;
                var high = 0L;
                for (var i = 0; i < 8; i++)
                {
                    low |= (long)_reader.Byte() << (8 * i);
                }

                for (var i = 0; i < 8; i++)
                {
                    high |= (long)_reader.Byte() << (8 * i);
                }

                Op([], V128, null, () => EmitV128(low, high));
                break;
            }

            case 13:
            {
                // The lanes of a get their index in the first constant (others 0xFF, which selects zero), the lanes of b in the second.
                long fromA = 0, fromAHigh = 0, fromB = 0, fromBHigh = 0;
                for (var i = 0; i < 16; i++)
                {
                    var lane = _reader.Byte();
                    if (lane >= 32)
                    {
                        throw Invalid("invalid lane index");
                    }

                    var a = lane < 16 ? lane : 0xFFL;
                    var b = lane >= 16 ? lane - 16 : 0xFFL;
                    var shift = 8 * (i % 8);
                    if (i < 8)
                    {
                        fromA |= a << shift;
                        fromB |= b << shift;
                    }
                    else
                    {
                        fromAHigh |= a << shift;
                        fromBHigh |= b << shift;
                    }
                }

                Op([V128, V128], V128, null, () =>
                {
                    EmitV128(fromA, fromAHigh);
                    EmitV128(fromB, fromBHigh);
                    Call(nameof(Ops.I8x16Shuffle));
                });
                break;
            }

            case 15: Op([I32], V128, null, () => Call(nameof(Ops.I8x16Splat))); break;
            case 16: Op([I32], V128, null, () => Call(nameof(Ops.I16x8Splat))); break;
            case 17: Op([I32], V128, null, () => Call(nameof(Ops.I32x4Splat))); break;
            case 18: Op([I64], V128, null, () => Call(nameof(Ops.I64x2Splat))); break;
            case 19: Op([F32], V128, null, () => Call(nameof(Ops.F32x4Splat))); break;
            case 20: Op([F64], V128, null, () => Call(nameof(Ops.F64x2Splat))); break;
            case >= 21 and <= 34:
            {
                var (lanes, scalar, name) = sub switch
                {
                    21 => (16, I32, "I8x16ExtractLaneS"),
                    22 => (16, I32, "I8x16ExtractLaneU"),
                    23 => (16, I32, "I8x16ReplaceLane"),
                    24 => (8, I32, "I16x8ExtractLaneS"),
                    25 => (8, I32, "I16x8ExtractLaneU"),
                    26 => (8, I32, "I16x8ReplaceLane"),
                    27 => (4, I32, "I32x4ExtractLane"),
                    28 => (4, I32, "I32x4ReplaceLane"),
                    29 => (2, I64, "I64x2ExtractLane"),
                    30 => (2, I64, "I64x2ReplaceLane"),
                    31 => (4, F32, "F32x4ExtractLane"),
                    32 => (4, F32, "F32x4ReplaceLane"),
                    33 => (2, F64, "F64x2ExtractLane"),
                    _ => (2, F64, "F64x2ReplaceLane"),
                };
                var lane = Lane(lanes);
                if (name.EndsWith("ReplaceLane", StringComparison.Ordinal))
                {
                    Op([V128, scalar], V128, null, () => CallWithLane(name, lane));
                }
                else
                {
                    Op([V128], scalar, null, () => CallWithLane(name, lane));
                }

                break;
            }

            case 82: Op([V128, V128, V128], V128, null, () => Call(nameof(Ops.V128Bitselect))); break;
            case >= 84 and <= 91:
            {
                var size = 1 << (int)((sub - 84) % 4);
                var name = sub switch
                {
                    84 => "V128Load8Lane",
                    85 => "V128Load16Lane",
                    86 => "V128Load32Lane",
                    87 => "V128Load64Lane",
                    88 => "V128Store8Lane",
                    89 => "V128Store16Lane",
                    90 => "V128Store32Lane",
                    _ => "V128Store64Lane",
                };
                var offset = MemArg(size);
                var lane = Lane(16 / size);
                Op([I32, V128], sub < 88 ? V128 : null, LoadMemory, () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    IL.Emit(OpCodes.Ldc_I4, lane);
                    Call(name);
                });
                break;
            }

            case 92:
            {
                var offset = MemArg(4);
                Op([I32], V128, LoadMemory, () => CallWithOffset(nameof(Ops.V128Load32Zero), offset));
                break;
            }

            case 93:
            {
                var offset = MemArg(8);
                Op([I32], V128, LoadMemory, () => CallWithOffset(nameof(Ops.V128Load64Zero), offset));
                break;
            }

            default:
                throw WasmReader.Malformed("illegal opcode", _offset);
        }
    }

    /// <summary>A memory argument of an access of <paramref name="size"/> bytes: checks the alignment, returns the offset.</summary>
    private long MemArg(int size)
    {
        var alignOffset = _reader.Position;
        var align = _reader.U32();
        var offset = _reader.U64();
        if (align >= 32)
        {
            throw WasmReader.Malformed("malformed memop flags", alignOffset);
        }

        RequireMemory();
        if (offset > uint.MaxValue)
        {
            throw Invalid("offset out of range");
        }

        if ((1L << (int)align) > size)
        {
            throw Invalid("alignment must not be larger than natural");
        }

        return (long)offset;
    }

    private int Lane(int lanes)
    {
        var lane = _reader.Byte();
        return lane < lanes ? lane : throw Invalid("invalid lane index");
    }

    private void CallWithOffset(string name, long offset)
    {
        IL.Emit(OpCodes.Ldc_I8, offset);
        Call(name);
    }

    private void CallWithLane(string name, int lane)
    {
        IL.Emit(OpCodes.Ldc_I4, lane);
        Call(name);
    }

    private void EmitV128(long low, long high)
    {
        IL.Emit(OpCodes.Ldc_I8, low);
        IL.Emit(OpCodes.Ldc_I8, high);
        Call(nameof(Ops.V128Const));
    }
}
