using System.Text;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The type system of typed function references: the canonical keys of a module's types, the check of type indices in
/// value types, and subtyping of value types ((ref $t) &lt;: (ref func), (ref ht) &lt;: (ref null ht), equivalent concrete
/// types by their keys).
/// </summary>
internal static class ModuleTypes
{
    /// <summary>Computes <see cref="ModuleInfo.TypeKeys"/>; a type may refer only to earlier types and to itself.</summary>
    public static void ComputeKeys(ModuleInfo module)
    {
        var keys = new string[module.Types.Count];
        var unique = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
        {
            var type = module.Types[i];
            var key = new StringBuilder("func[");
            AppendAll(key, type.Parameters, keys, i);
            key.Append("]->[");
            AppendAll(key, type.Results, keys, i);
            key.Append(']');
            var text = key.ToString();
            keys[i] = unique.TryGetValue(text, out var known) ? known : unique[text] = text;
        }

        module.TypeKeys = keys;
    }

    /// <summary>The key of a function type that is not a type of a module (a host function's): its own text.</summary>
    public static string HostKey(WasmFunctionType type)
    {
        var key = new StringBuilder("func[");
        AppendAll(key, type.Parameters, null, -1);
        key.Append("]->[");
        AppendAll(key, type.Results, null, -1);
        key.Append(']');
        return key.ToString();
    }

    /// <summary>Throws "unknown type" when a reference type names a type index the module does not have.</summary>
    public static void Check(ModuleInfo module, WasmValueType type, int offset)
    {
        if (type.IsReference && type.Heap.Kind == WasmHeapKind.Concrete && type.Heap.TypeIndex >= module.Types.Count)
        {
            throw WasmReader.Invalid("unknown type", offset);
        }
    }

    /// <summary>Whether a value type is a subtype of another.</summary>
    public static bool Matches(ModuleInfo module, WasmValueType actual, WasmValueType expected)
    {
        if (!actual.IsReference || !expected.IsReference)
        {
            return actual == expected;
        }

        if (actual.Nullable && !expected.Nullable)
        {
            return false;
        }

        return HeapMatches(module, actual.Heap, expected.Heap);
    }

    public static bool HeapMatches(ModuleInfo module, WasmHeapType actual, WasmHeapType expected)
    {
        if (actual.Kind == WasmHeapKind.Concrete)
        {
            return expected.Kind switch
            {
                WasmHeapKind.Concrete => ReferenceEquals(module.TypeKeys[actual.TypeIndex], module.TypeKeys[expected.TypeIndex]),
                // Every concrete type is a function type until GC brings struct and array types.
                WasmHeapKind.Func => true,
                _ => false,
            };
        }

        return actual.Kind == expected.Kind;
    }

    /// <summary>Whether a value type has a default value (numbers and nullable references): locals without one need initialising.</summary>
    public static bool IsDefaultable(WasmValueType type) => !type.IsReference || type.Nullable;

    private static void AppendAll(StringBuilder key, IReadOnlyList<WasmValueType> types, string[]? keys, int self)
    {
        for (var i = 0; i < types.Count; i++)
        {
            if (i > 0)
            {
                key.Append(' ');
            }

            Append(key, types[i], keys, self);
        }
    }

    private static void Append(StringBuilder key, WasmValueType type, string[]? keys, int self)
    {
        if (!type.IsReference || type.Heap.Kind != WasmHeapKind.Concrete)
        {
            key.Append(type.IsReference ? (type.Nullable ? "(ref null " : "(ref ") + type.Heap + ")" : type.ToString());
            return;
        }

        key.Append(type.Nullable ? "(ref null " : "(ref ");
        var index = type.Heap.TypeIndex;
        if (keys is null)
        {
            // A host function's type cannot name a module's type: its index stays a number that no module key has.
            key.Append("host.").Append(index);
        }
        else if (index == self)
        {
            key.Append("rec.0");
        }
        else if (index < self)
        {
            key.Append('{').Append(keys[index]).Append('}');
        }
        else
        {
            throw WasmReader.Invalid("unknown type", -1);
        }

        key.Append(')');
    }
}
