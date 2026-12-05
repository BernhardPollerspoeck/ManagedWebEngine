using ManagedWebEngine.Wasm;
using ManagedWebEngine.Wasm.Text;

namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>An external reference of a script, <c>(ref.extern N)</c> or <c>(ref.host N)</c>: equal by its index.</summary>
internal sealed record HostReference(uint Index);

/// <summary>
/// Converts script constants to values and compares results with the suite's expectations: bit for bit, with the NaN
/// patterns <c>nan:canonical</c> and <c>nan:arithmetic</c>, lane by lane for v128.
/// </summary>
internal static class ValueMatcher
{
    /// <summary>An argument of an invoke as a value of the parameter type <paramref name="type"/>.</summary>
    public static WasmValue ToValue(WastValue value, WasmValueType type) => value.Kind switch
    {
        "i32" => WasmValue.I32(BitConverter.ToInt32(value.Bits)),
        "i64" => WasmValue.I64(BitConverter.ToInt64(value.Bits)),
        "f32" => WasmValue.F32(BitConverter.Int32BitsToSingle(BitConverter.ToInt32(value.Bits))),
        "f64" => WasmValue.F64(BitConverter.Int64BitsToDouble(BitConverter.ToInt64(value.Bits))),
        "v128" => WasmValue.V128(BitConverter.ToInt64(value.Bits, 0), BitConverter.ToInt64(value.Bits, 8)),
        "ref.null" => WasmValue.Reference(type, null),
        "ref.extern" or "ref.host" => WasmValue.Reference(type, new HostReference(value.HostIndex ?? 0)),
        _ => throw new ArgumentException($"unsupported argument {value.Kind}"),
    };

    /// <summary>Whether <paramref name="actual"/> matches the expected result (one of its alternatives).</summary>
    public static bool Matches(WasmValue actual, WastResult expected) => expected.Alternatives.Any(alternative => Matches(actual, alternative));

    public static bool Matches(WasmValue actual, WastValue expected)
    {
        switch (expected.Kind)
        {
            case "i32":
                return actual.Type.Kind == WasmValueKind.I32 && (int)actual.Bits == BitConverter.ToInt32(expected.Bits);
            case "i64":
                return actual.Type.Kind == WasmValueKind.I64 && actual.Bits == BitConverter.ToInt64(expected.Bits);
            case "f32":
                return actual.Type.Kind == WasmValueKind.F32 && LaneMatches(BitConverter.GetBytes((int)actual.Bits), 0, 4, expected.Bits, expected.Pattern);
            case "f64":
                return actual.Type.Kind == WasmValueKind.F64 && LaneMatches(BitConverter.GetBytes(actual.Bits), 0, 8, expected.Bits, expected.Pattern);
            case "v128":
                {
                    if (actual.Type.Kind != WasmValueKind.V128)
                    {
                        return false;
                    }

                    var (low, high) = actual.AsV128();
                    var bytes = new byte[16];
                    BitConverter.TryWriteBytes(bytes.AsSpan(0, 8), low);
                    BitConverter.TryWriteBytes(bytes.AsSpan(8, 8), high);
                    if (expected.LanePatterns is not { } patterns)
                    {
                        return bytes.AsSpan().SequenceEqual(expected.Bits);
                    }

                    var size = 16 / patterns.Count;
                    for (var lane = 0; lane < patterns.Count; lane++)
                    {
                        if (!LaneMatches(bytes, lane * size, size, expected.Bits.AsSpan(lane * size, size).ToArray(), patterns[lane]))
                        {
                            return false;
                        }
                    }

                    return true;
                }
            case "ref.null":
                return actual.Type.IsReference && actual.AsReference() is null;
            case "ref.extern" or "ref.host":
                return actual.Type.IsReference && actual.AsReference() is { } reference
                    && (expected.HostIndex is not { } index || Equals(reference, new HostReference(index)));
            case "ref.func":
                return actual.Type.IsReference && actual.AsReference() is IWasmFunction;
            default:
                // ref.any, ref.eq, ref.i31, ref.struct, ref.array, ref.exn: any non-null reference.
                return expected.Kind.StartsWith("ref.", StringComparison.Ordinal) && actual.Type.IsReference && actual.AsReference() is not null;
        }
    }

    /// <summary>One float (or integer) lane: a NaN pattern, or the same bits.</summary>
    private static bool LaneMatches(byte[] actual, int offset, int size, byte[] expected, string? pattern)
    {
        if (pattern == null)
        {
            return actual.AsSpan(offset, size).SequenceEqual(expected);
        }

        if (size == 4)
        {
            var bits = BitConverter.ToInt32(actual, offset);
            return pattern == "nan:canonical" ? IsCanonicalNan(bits) : IsArithmeticNan(bits);
        }

        var bits64 = BitConverter.ToInt64(actual, offset);
        return pattern == "nan:canonical" ? IsCanonicalNan(bits64) : IsArithmeticNan(bits64);
    }

    /// <summary>A canonical f32 NaN: either sign, only the quiet bit set in the payload.</summary>
    public static bool IsCanonicalNan(int bits) => (bits & 0x7fffffff) == 0x7fc00000;

    /// <summary>An arithmetic f32 NaN: either sign, the quiet bit set, any other payload.</summary>
    public static bool IsArithmeticNan(int bits) => (bits & 0x7fc00000) == 0x7fc00000;

    public static bool IsCanonicalNan(long bits) => (bits & 0x7fffffffffffffff) == 0x7ff8000000000000;

    public static bool IsArithmeticNan(long bits) => (bits & 0x7ff8000000000000) == 0x7ff8000000000000;

    /// <summary>A result for the notes: floats by their bits, so NaN payloads show.</summary>
    public static string Describe(WasmValue value) => value.Type.Kind switch
    {
        WasmValueKind.F32 => $"f32:0x{(int)value.Bits:x8}",
        WasmValueKind.F64 => $"f64:0x{value.Bits:x16}",
        _ => value.ToString(),
    };

    public static string Describe(WastValue value) => value.Kind switch
    {
        _ when value.Pattern != null => $"{value.Kind}:{value.Pattern}",
        "i32" => $"i32:{BitConverter.ToInt32(value.Bits)}",
        "i64" => $"i64:{BitConverter.ToInt64(value.Bits)}",
        "f32" => $"f32:0x{BitConverter.ToInt32(value.Bits):x8}",
        "f64" => $"f64:0x{BitConverter.ToInt64(value.Bits):x16}",
        "v128" => $"v128:{Convert.ToHexString(value.Bits.Reverse().ToArray()).ToLowerInvariant()}",
        _ => value.HostIndex is { } index ? $"{value.Kind} {index}" : value.Kind,
    };
}
