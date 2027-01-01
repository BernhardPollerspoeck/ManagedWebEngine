using System.Security.Cryptography;
using System.Text;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>The composite type of a type definition.</summary>
internal enum CompositeKind : byte
{
    Func,
    Struct,
    Array,
}

/// <summary>A struct field or an array's element: a value type or a packed type (i8, i16), and its mutability.</summary>
internal readonly record struct FieldType(WasmValueType Type, byte Packed, bool Mutable)
{
    /// <summary>The type the field is read as and written from: i32 for a packed field.</summary>
    public WasmValueType Unpacked => Packed == 0 ? Type : WasmValueType.I32;

    /// <summary>The bytes of a numeric field (packed 1 or 2, i32/f32 4, i64/f64 8, v128 16); 0 for a reference.</summary>
    public int Size => Packed switch
    {
        8 => 1,
        16 => 2,
        _ => Type.Kind switch
        {
            WasmValueKind.I32 or WasmValueKind.F32 => 4,
            WasmValueKind.I64 or WasmValueKind.F64 => 8,
            WasmValueKind.V128 => 16,
            _ => 0,
        },
    };
}

/// <summary>
/// A type of the type section: its composite type (a function type, or the fields of a struct or array type), whether
/// it is final, its declared supertype (a type index, -1 for none) and its recursion group (first type index and size).
/// </summary>
internal sealed record TypeDefinition(
    CompositeKind Kind, WasmFunctionType Function, FieldType[] Fields, bool Final, int SuperType, int RecStart, int RecSize);

/// <summary>
/// A type at run time: its canonical key (equal keys are equivalent types, within a module and across modules), its kind,
/// its declared supertype, and the layout of a struct's fields or an array's elements. GC objects and functions carry
/// theirs, so casts, call_indirect and imports check subtyping by walking the supertypes and comparing keys.
/// </summary>
internal sealed class Rtt
{
    public Rtt(string key, CompositeKind kind, FieldType[] fields, Rtt? super)
    {
        Key = key;
        Kind = kind;
        Fields = fields;
        Super = super;
        Offsets = new int[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            var size = fields[i].Size;
            if (size == 0)
            {
                Offsets[i] = RefCount++;
            }
            else
            {
                Offsets[i] = DataSize;
                DataSize += size;
            }
        }

        ElementSize = kind == CompositeKind.Array ? fields[0].Size : 0;
    }

    public string Key { get; }

    public CompositeKind Kind { get; }

    public FieldType[] Fields { get; }

    public Rtt? Super { get; }

    /// <summary>A struct field's byte offset in the data (numbers) or its index in the references.</summary>
    public int[] Offsets { get; }

    public int DataSize { get; }

    public int RefCount { get; }

    /// <summary>An array's bytes per element; 0 for an array of references.</summary>
    public int ElementSize { get; }

    public bool IsSubtypeOf(Rtt other)
    {
        for (var type = this; type is not null; type = type.Super)
        {
            if (ReferenceEquals(type, other) || string.Equals(type.Key, other.Key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// The type system of WebAssembly 3.0 (typed function references and GC): recursion groups, declared subtypes, the
/// canonical keys of iso-recursive type equivalence, and subtyping of value types over the abstract heap types (any, eq,
/// i31, struct, array, none; func, nofunc; extern, noextern) and the concrete types.
/// </summary>
internal static class ModuleTypes
{
    /// <summary>
    /// Computes <see cref="ModuleInfo.TypeKeys"/> and <see cref="ModuleInfo.Rtts"/> and validates the declared subtypes. A
    /// group's key describes its types with references into the group as "rec.i" and references to earlier groups as their
    /// keys; a key is a hash of that text (so keys stay short however deep the types nest), and a type in a group of
    /// several is its group's key and its position.
    /// </summary>
    public static void ComputeTypes(ModuleInfo module)
    {
        var definitions = module.Definitions;
        var keys = new string[definitions.Count];
        var unique = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var start = 0; start < definitions.Count;)
        {
            var size = Math.Max(definitions[start].RecSize, 1);
            var text = new StringBuilder();
            for (var i = start; i < start + size; i++)
            {
                if (i > start)
                {
                    text.Append(';');
                }

                Describe(text, definitions[i], keys, start, size);
            }

            var group = text.ToString();
            for (var i = 0; i < size; i++)
            {
                var key = Hash(size == 1 ? group : $"rec[{group}].{i}");
                keys[start + i] = unique.TryGetValue(key, out var known) ? known : unique[key] = key;
            }

            start += size;
        }

        var rtts = new Rtt[definitions.Count];
        for (var i = 0; i < rtts.Length; i++)
        {
            var definition = definitions[i];
            if (definition.SuperType >= i)
            {
                throw WasmReader.Invalid(definition.SuperType < rtts.Length ? "forward use of type" : "unknown type", -1);
            }

            rtts[i] = new Rtt(keys[i], definition.Kind, definition.Fields, definition.SuperType >= 0 ? rtts[definition.SuperType] : null);
        }

        module.TypeKeys = keys;
        module.Rtts = rtts;
        for (var i = 0; i < rtts.Length; i++)
        {
            var definition = definitions[i];
            if (definition.SuperType >= 0 && !SubtypeDeclarationMatches(module, definition, definitions[definition.SuperType]))
            {
                throw WasmReader.Invalid("sub type", -1);
            }
        }
    }

    /// <summary>The key of a function type that is not a type of a module (a host function's).</summary>
    public static string HostKey(WasmFunctionType type)
    {
        var text = new StringBuilder();
        Describe(text, new TypeDefinition(CompositeKind.Func, type, [], true, -1, 0, 1), null, 0, 1);
        return Hash(text.ToString());
    }

    /// <summary>The run-time type of a host function.</summary>
    public static Rtt HostRtt(WasmFunctionType type) => new(HostKey(type), CompositeKind.Func, [], null);

    /// <summary>
    /// The bottom reference type of validation: what ref.as_non_null and br_on_null leave of an unknown operand in
    /// unreachable code. It is a reference (so a number does not match it) below every reference type.
    /// </summary>
    public static readonly WasmValueType BottomReference = WasmValueType.Ref(new WasmHeapType((WasmHeapKind)0xFF), false);

    /// <summary>Throws "unknown type" when a reference type names a type index the module does not have.</summary>
    public static void Check(ModuleInfo module, WasmValueType type, int offset)
    {
        if (type.IsReference && type.Heap.Kind == WasmHeapKind.Concrete && type.Heap.TypeIndex >= module.Types.Count)
        {
            throw WasmReader.Invalid("unknown type", offset);
        }
    }

    /// <summary>Whether a value type is a subtype of another, both of the module.</summary>
    public static bool Matches(ModuleInfo module, WasmValueType actual, WasmValueType expected) =>
        Matches(actual, module.Rtts, expected, module.Rtts);

    /// <summary>Whether a value type (its concrete types in <paramref name="actualTypes"/>) is a subtype of another (in <paramref name="expectedTypes"/>).</summary>
    public static bool Matches(WasmValueType actual, Rtt[]? actualTypes, WasmValueType expected, Rtt[]? expectedTypes)
    {
        if (!actual.IsReference || !expected.IsReference)
        {
            return actual == expected;
        }

        if (actual.Nullable && !expected.Nullable)
        {
            return false;
        }

        return HeapMatches(actual.Heap, actualTypes, expected.Heap, expectedTypes);
    }

    /// <summary>Whether two value types are equivalent (each a subtype of the other).</summary>
    public static bool Equivalent(WasmValueType a, Rtt[]? aTypes, WasmValueType b, Rtt[]? bTypes) =>
        Matches(a, aTypes, b, bTypes) && Matches(b, bTypes, a, aTypes);

    public static bool HeapMatches(WasmHeapType actual, Rtt[]? actualTypes, WasmHeapType expected, Rtt[]? expectedTypes)
    {
        if (actual == BottomReference.Heap)
        {
            return true;
        }

        if (expected.Kind == WasmHeapKind.Concrete)
        {
            if (expectedTypes is null || expected.TypeIndex >= expectedTypes.Length)
            {
                return false;
            }

            var target = expectedTypes[expected.TypeIndex];
            if (actual.Kind == WasmHeapKind.Concrete)
            {
                return actualTypes is not null && actual.TypeIndex < actualTypes.Length && actualTypes[actual.TypeIndex].IsSubtypeOf(target);
            }

            // Only the bottom type of the hierarchy is below a concrete type.
            return actual.Kind == (target.Kind == CompositeKind.Func ? WasmHeapKind.NoFunc : WasmHeapKind.None);
        }

        var kind = actual.Kind;
        if (kind == WasmHeapKind.Concrete)
        {
            if (actualTypes is null || actual.TypeIndex >= actualTypes.Length)
            {
                return false;
            }

            kind = Abstract(actualTypes[actual.TypeIndex].Kind);
        }

        return kind == expected.Kind || expected.Kind switch
        {
            WasmHeapKind.Any => kind is WasmHeapKind.Eq or WasmHeapKind.I31 or WasmHeapKind.Struct or WasmHeapKind.Array or WasmHeapKind.None,
            WasmHeapKind.Eq => kind is WasmHeapKind.I31 or WasmHeapKind.Struct or WasmHeapKind.Array or WasmHeapKind.None,
            WasmHeapKind.I31 or WasmHeapKind.Struct or WasmHeapKind.Array => kind == WasmHeapKind.None,
            WasmHeapKind.Func => kind == WasmHeapKind.NoFunc,
            WasmHeapKind.Extern => kind == WasmHeapKind.NoExtern,
            WasmHeapKind.Exn => kind == WasmHeapKind.NoExn,
            _ => false,
        };
    }

    /// <summary>The top heap type of a heap type's hierarchy: any, func or extern (exn for exn).</summary>
    public static WasmHeapKind Top(ModuleInfo module, WasmHeapType heap) => heap.Kind switch
    {
        WasmHeapKind.Concrete => module.Rtts[heap.TypeIndex].Kind == CompositeKind.Func ? WasmHeapKind.Func : WasmHeapKind.Any,
        WasmHeapKind.Func or WasmHeapKind.NoFunc => WasmHeapKind.Func,
        WasmHeapKind.Extern or WasmHeapKind.NoExtern => WasmHeapKind.Extern,
        WasmHeapKind.Exn or WasmHeapKind.NoExn => WasmHeapKind.Exn,
        WasmHeapKind.Any or WasmHeapKind.Eq or WasmHeapKind.I31 or WasmHeapKind.Struct or WasmHeapKind.Array or WasmHeapKind.None => WasmHeapKind.Any,
        _ => heap.Kind,
    };

    /// <summary>Whether a value type has a default value (numbers and nullable references): locals without one need initialising.</summary>
    public static bool IsDefaultable(WasmValueType type) => !type.IsReference || type.Nullable;

    private static WasmHeapKind Abstract(CompositeKind kind) => kind switch
    {
        CompositeKind.Func => WasmHeapKind.Func,
        CompositeKind.Struct => WasmHeapKind.Struct,
        _ => WasmHeapKind.Array,
    };

    private static bool SubtypeDeclarationMatches(ModuleInfo module, TypeDefinition sub, TypeDefinition super)
    {
        if (super.Final || sub.Kind != super.Kind)
        {
            return false;
        }

        switch (sub.Kind)
        {
            case CompositeKind.Func:
                var (a, b) = (sub.Function, super.Function);
                return a.Parameters.Count == b.Parameters.Count && a.Results.Count == b.Results.Count
                    && a.Parameters.Zip(b.Parameters).All(p => Matches(module, p.Second, p.First))
                    && a.Results.Zip(b.Results).All(p => Matches(module, p.First, p.Second));
            default:
                return sub.Fields.Length >= super.Fields.Length && super.Fields.Select((f, i) => FieldMatches(module, sub.Fields[i], f)).All(m => m);
        }
    }

    /// <summary>Field subtyping: equal mutability and packing; immutable fields are covariant, mutable ones invariant.</summary>
    public static bool FieldMatches(ModuleInfo module, FieldType actual, FieldType expected)
    {
        if (actual.Mutable != expected.Mutable || actual.Packed != expected.Packed)
        {
            return false;
        }

        return actual.Packed != 0
            || (Matches(module, actual.Type, expected.Type) && (!actual.Mutable || Matches(module, expected.Type, actual.Type)));
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);

    private static void Describe(StringBuilder key, TypeDefinition definition, string[]? keys, int start, int size)
    {
        if (!definition.Final || definition.SuperType >= 0)
        {
            key.Append(definition.Final ? "sub final " : "sub ");
            if (definition.SuperType >= 0)
            {
                AppendIndex(key, (uint)definition.SuperType, keys, start, size);
                key.Append(' ');
            }
        }

        switch (definition.Kind)
        {
            case CompositeKind.Func:
                key.Append("func[");
                AppendAll(key, definition.Function.Parameters, keys, start, size);
                key.Append("]->[");
                AppendAll(key, definition.Function.Results, keys, start, size);
                key.Append(']');
                break;
            default:
                key.Append(definition.Kind == CompositeKind.Struct ? "struct[" : "array[");
                for (var i = 0; i < definition.Fields.Length; i++)
                {
                    var field = definition.Fields[i];
                    key.Append(i > 0 ? " " : string.Empty).Append(field.Mutable ? "mut " : string.Empty);
                    if (field.Packed != 0)
                    {
                        key.Append('i').Append(field.Packed);
                    }
                    else
                    {
                        Append(key, field.Type, keys, start, size);
                    }
                }

                key.Append(']');
                break;
        }
    }

    private static void AppendAll(StringBuilder key, IReadOnlyList<WasmValueType> types, string[]? keys, int start, int size)
    {
        for (var i = 0; i < types.Count; i++)
        {
            if (i > 0)
            {
                key.Append(' ');
            }

            Append(key, types[i], keys, start, size);
        }
    }

    private static void Append(StringBuilder key, WasmValueType type, string[]? keys, int start, int size)
    {
        if (!type.IsReference)
        {
            key.Append(type.ToString());
            return;
        }

        key.Append(type.Nullable ? "(ref null " : "(ref ");
        if (type.Heap.Kind == WasmHeapKind.Concrete)
        {
            AppendIndex(key, type.Heap.TypeIndex, keys, start, size);
        }
        else
        {
            key.Append(type.Heap.Kind.ToString().ToLowerInvariant());
        }

        key.Append(')');
    }

    private static void AppendIndex(StringBuilder key, uint index, string[]? keys, int start, int size)
    {
        if (keys is null)
        {
            // A host function's type cannot name a module's type: its index stays a number that no module key has.
            key.Append("host.").Append(index);
        }
        else if (index >= start && index < start + size)
        {
            key.Append("rec.").Append(index - start);
        }
        else if (index < start)
        {
            key.Append('{').Append(keys[index]).Append('}');
        }
        else
        {
            // A forward reference beyond the own recursion group, or no such type.
            throw WasmReader.Invalid("unknown type", -1);
        }
    }
}
