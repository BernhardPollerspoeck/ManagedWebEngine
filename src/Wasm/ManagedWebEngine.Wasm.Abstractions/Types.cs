namespace ManagedWebEngine.Wasm;

/// <summary>The kind of a value type: the four numeric types, the vector type and the reference types.</summary>
public enum WasmValueKind : byte
{
    I32,
    I64,
    F32,
    F64,
    /// <summary>The 128-bit vector type of SIMD (not compiled yet).</summary>
    V128,
    /// <summary>A reference type: its heap type and nullability are in <see cref="WasmValueType.Heap"/> and <see cref="WasmValueType.Nullable"/>.</summary>
    Ref,
}

/// <summary>The abstract heap types of WebAssembly 2.0, of exception handling and of GC, and concrete type indices.</summary>
public enum WasmHeapKind : byte
{
    Func,
    Extern,
    Any,
    Eq,
    I31,
    Struct,
    Array,
    None,
    NoFunc,
    NoExtern,
    Exn,
    /// <summary>The bottom of the exception hierarchy (nullexnref).</summary>
    NoExn,
    /// <summary>A concrete type of the module, by type index (typed function references and GC).</summary>
    Concrete,
}

/// <summary>A heap type: an abstract one, or a concrete type index of the module.</summary>
public readonly record struct WasmHeapType(WasmHeapKind Kind, uint TypeIndex = 0)
{
    public static WasmHeapType Func => new(WasmHeapKind.Func);
    public static WasmHeapType Extern => new(WasmHeapKind.Extern);

    public override string ToString() => Kind == WasmHeapKind.Concrete ? TypeIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) : Kind.ToString().ToLowerInvariant();
}

/// <summary>A value type: i32, i64, f32, f64, v128 or a reference type (heap type plus nullability).</summary>
public readonly record struct WasmValueType(WasmValueKind Kind, WasmHeapType Heap = default, bool Nullable = false)
{
    public static WasmValueType I32 => new(WasmValueKind.I32);
    public static WasmValueType I64 => new(WasmValueKind.I64);
    public static WasmValueType F32 => new(WasmValueKind.F32);
    public static WasmValueType F64 => new(WasmValueKind.F64);
    public static WasmValueType V128 => new(WasmValueKind.V128);

    /// <summary>funcref: (ref null func).</summary>
    public static WasmValueType FuncRef => new(WasmValueKind.Ref, WasmHeapType.Func, true);

    /// <summary>externref: (ref null extern).</summary>
    public static WasmValueType ExternRef => new(WasmValueKind.Ref, WasmHeapType.Extern, true);

    /// <summary>exnref: (ref null exn), a caught <see cref="WasmTagException"/> or null.</summary>
    public static WasmValueType ExnRef => new(WasmValueKind.Ref, new WasmHeapType(WasmHeapKind.Exn), true);

    public static WasmValueType Ref(WasmHeapType heap, bool nullable) => new(WasmValueKind.Ref, heap, nullable);

    public bool IsReference => Kind == WasmValueKind.Ref;

    public bool IsNumeric => Kind is WasmValueKind.I32 or WasmValueKind.I64 or WasmValueKind.F32 or WasmValueKind.F64;

    public override string ToString() => Kind switch
    {
        WasmValueKind.Ref when Nullable && Heap.Kind == WasmHeapKind.Func => "funcref",
        WasmValueKind.Ref when Nullable && Heap.Kind == WasmHeapKind.Extern => "externref",
        WasmValueKind.Ref when Nullable && Heap.Kind == WasmHeapKind.Exn => "exnref",
        WasmValueKind.Ref => Nullable ? $"(ref null {Heap})" : $"(ref {Heap})",
        _ => Kind.ToString().ToLowerInvariant(),
    };
}

/// <summary>Limits of a memory (in pages of 64 KiB) or a table (in elements).</summary>
public readonly record struct WasmLimits(ulong Minimum, ulong? Maximum = null);

/// <summary>The kind of an import or export.</summary>
public enum WasmExternKind : byte
{
    Function,
    Table,
    Memory,
    Global,
    /// <summary>An exception tag (exception handling).</summary>
    Tag,
}

/// <summary>The type of an import or export: one of the derived records.</summary>
public abstract record WasmExternType
{
    public abstract WasmExternKind Kind { get; }
}

/// <summary>A function type: parameters and results (several results with multi-value).</summary>
public sealed record WasmFunctionType : WasmExternType
{
    public WasmFunctionType(IReadOnlyList<WasmValueType> parameters, IReadOnlyList<WasmValueType> results)
    {
        Parameters = [.. parameters];
        Results = [.. results];
    }

    public IReadOnlyList<WasmValueType> Parameters { get; }

    public IReadOnlyList<WasmValueType> Results { get; }

    public override WasmExternKind Kind => WasmExternKind.Function;

    public bool Equals(WasmFunctionType? other) =>
        other is not null && Parameters.SequenceEqual(other.Parameters) && Results.SequenceEqual(other.Results);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var type in Parameters)
        {
            hash.Add(type);
        }

        hash.Add(-1);
        foreach (var type in Results)
        {
            hash.Add(type);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => $"[{string.Join(' ', Parameters)}] -> [{string.Join(' ', Results)}]";
}

/// <summary>A table type: the element's reference type and the limits in elements.</summary>
public sealed record WasmTableType(WasmValueType ElementType, WasmLimits Limits) : WasmExternType
{
    public override WasmExternKind Kind => WasmExternKind.Table;
}

/// <summary>A memory type: the limits in pages of 64 KiB, and whether the memory is shared between threads (threads proposal).</summary>
public sealed record WasmMemoryType(WasmLimits Limits, bool Shared = false) : WasmExternType
{
    /// <summary>The size of a page in bytes.</summary>
    public const int PageSize = 65536;

    /// <summary>The largest number of pages a 32-bit memory can have (4 GiB).</summary>
    public const uint MaximumPages = 65536;

    public override WasmExternKind Kind => WasmExternKind.Memory;
}

/// <summary>A global type: the value type and whether the global is mutable.</summary>
public sealed record WasmGlobalType(WasmValueType ValueType, bool Mutable) : WasmExternType
{
    public override WasmExternKind Kind => WasmExternKind.Global;
}

/// <summary>An exception tag's type: the function type of its payload (results are empty).</summary>
public sealed record WasmTagType(WasmFunctionType Type) : WasmExternType
{
    public override WasmExternKind Kind => WasmExternKind.Tag;
}
