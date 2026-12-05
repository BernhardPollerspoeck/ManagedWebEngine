using System.Globalization;

namespace ManagedWebEngine.Wasm;

/// <summary>
/// A WebAssembly value with its type: a number, a vector (two 64-bit halves) or a reference. A function reference is an
/// <see cref="IWasmFunction"/>; an external reference is any host object; null is the null reference of its type.
/// </summary>
public readonly struct WasmValue : IEquatable<WasmValue>
{
    private readonly long _low;
    private readonly long _high;
    private readonly object? _reference;

    private WasmValue(WasmValueType type, long low, long high, object? reference)
    {
        Type = type;
        _low = low;
        _high = high;
        _reference = reference;
    }

    public WasmValueType Type { get; }

    public static WasmValue I32(int value) => new(WasmValueType.I32, value, 0, null);

    public static WasmValue I64(long value) => new(WasmValueType.I64, value, 0, null);

    public static WasmValue F32(float value) => new(WasmValueType.F32, BitConverter.SingleToInt32Bits(value), 0, null);

    public static WasmValue F64(double value) => new(WasmValueType.F64, BitConverter.DoubleToInt64Bits(value), 0, null);

    /// <summary>A v128 value from its low and high 64 bits (little-endian lanes).</summary>
    public static WasmValue V128(long low, long high) => new(WasmValueType.V128, low, high, null);

    /// <summary>A reference of the given reference type; null is the null reference.</summary>
    public static WasmValue Reference(WasmValueType type, object? reference)
    {
        if (!type.IsReference)
        {
            throw new ArgumentException($"{type} is not a reference type.", nameof(type));
        }

        return new(type, 0, 0, reference);
    }

    public static WasmValue FuncRef(IWasmFunction? function) => Reference(WasmValueType.FuncRef, function);

    public static WasmValue ExternRef(object? value) => Reference(WasmValueType.ExternRef, value);

    /// <summary>The default value of a type: zero, or the null reference.</summary>
    public static WasmValue Default(WasmValueType type) => new(type, 0, 0, null);

    public int AsI32() => Kind(WasmValueKind.I32) ? (int)_low : throw Mismatch(WasmValueKind.I32);

    public long AsI64() => Kind(WasmValueKind.I64) ? _low : throw Mismatch(WasmValueKind.I64);

    public float AsF32() => Kind(WasmValueKind.F32) ? BitConverter.Int32BitsToSingle((int)_low) : throw Mismatch(WasmValueKind.F32);

    public double AsF64() => Kind(WasmValueKind.F64) ? BitConverter.Int64BitsToDouble(_low) : throw Mismatch(WasmValueKind.F64);

    public (long Low, long High) AsV128() => Kind(WasmValueKind.V128) ? (_low, _high) : throw Mismatch(WasmValueKind.V128);

    public object? AsReference() => Kind(WasmValueKind.Ref) ? _reference : throw Mismatch(WasmValueKind.Ref);

    /// <summary>
    /// Whether the value is a null reference. A GC reference (struct, array, i31) is an opaque object of the engine: the
    /// host may hold it, pass it back as a reference of its type and test it for null, but not look inside.
    /// </summary>
    public bool IsNull => Kind(WasmValueKind.Ref) ? _reference is null : throw Mismatch(WasmValueKind.Ref);

    /// <summary>The raw bits of a number (f32 and f64 as their bit pattern): NaN payloads stay as they are.</summary>
    public long Bits => _low;

    public bool Equals(WasmValue other) =>
        Type == other.Type && _low == other._low && _high == other._high && ReferenceEquals(_reference, other._reference);

    public override bool Equals(object? obj) => obj is WasmValue other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Type, _low, _high, _reference);

    public static bool operator ==(WasmValue left, WasmValue right) => left.Equals(right);

    public static bool operator !=(WasmValue left, WasmValue right) => !left.Equals(right);

    public override string ToString() => Type.Kind switch
    {
        WasmValueKind.I32 => $"i32:{(int)_low}",
        WasmValueKind.I64 => $"i64:{_low}",
        WasmValueKind.F32 => $"f32:{AsF32().ToString(CultureInfo.InvariantCulture)}",
        WasmValueKind.F64 => $"f64:{AsF64().ToString(CultureInfo.InvariantCulture)}",
        WasmValueKind.V128 => $"v128:{_high:x16}{_low:x16}",
        _ => $"{Type}:{_reference ?? "null"}",
    };

    private bool Kind(WasmValueKind kind) => Type.Kind == kind;

    private InvalidOperationException Mismatch(WasmValueKind expected) => new($"The value is {Type}, not {expected.ToString().ToLowerInvariant()}.");
}
