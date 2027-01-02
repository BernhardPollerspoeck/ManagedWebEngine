using System.Reflection.Emit;
using System.Runtime.Intrinsics;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The WebAssembly engine on an own compiler to IL: each function becomes a <see cref="DynamicMethod"/> (collected with
/// its module) that RyuJIT compiles to machine code on its first call. WebAssembly 2.0 (MVP, bulk memory, reference
/// types, multi-value, sign extension, non-trapping float-to-int, fixed-width SIMD on <c>Vector128</c>), exception
/// handling (tags, throw, throw_ref, try_table, exnref, and the legacy try/catch/catch_all/delegate/rethrow form), tail calls,
/// typed function references, extended constant expressions and GC (structs and arrays are CLR objects the .NET GC
/// manages); threads are rejected with a <see cref="WasmCompileError"/> of kind <see cref="WasmCompileErrorKind.Unsupported"/>.
/// </summary>
public sealed class WasmCompilerEngine : IWasmEngine
{
    public IWasmModule Compile(ReadOnlySpan<byte> bytes)
    {
        var info = ModuleDecoder.Decode(bytes);
        var references = ModuleValidator.Validate(info);

        // Equal function types of the module become one object, so call_indirect within the module compares references.
        var canonical = new Dictionary<WasmFunctionType, WasmFunctionType>();
        WasmFunctionType Canonical(WasmFunctionType type) => canonical.TryGetValue(type, out var known) ? known : canonical[type] = type;
        var types = info.Types.Select(Canonical).ToArray();
        var functionTypes = info.Functions.Select(Canonical).ToArray();

        // First pass: validate every body and estimate its frame from its locals and its highest operand stack.
        var methods = new DynamicMethod?[info.Functions.Count];
        var frames = new int[methods.Length];
        for (var i = info.ImportedFunctions; i < methods.Length; i++)
        {
            var check = new FunctionCompiler(info, references, i, null, null);
            check.Compile();
            var localCount = (long)info.Functions[i].Parameters.Count + info.Bodies[i - info.ImportedFunctions].Locals.Length;
            frames[i] = (int)Math.Min(int.MaxValue, (16 * localCount) + (32L * check.MaxHeight) + 1024);
            methods[i] = NewMethod($"wasm-function-{i}", info.Functions[i]);
        }

        // Second pass: emit. A large frame gets a small wrapper that checks the stack for it before the body's frame exists.
        for (var i = info.ImportedFunctions; i < methods.Length; i++)
        {
            if (frames[i] <= Ops.LargeFrameBytes)
            {
                new FunctionCompiler(info, references, i, methods[i]!.GetILGenerator(), methods).Compile();
                continue;
            }

            var body = NewMethod($"wasm-function-{i}-body", info.Functions[i]);
            new FunctionCompiler(info, references, i, body.GetILGenerator(), methods, enterAndLeave: false).Compile();
            EmitLargeFrameWrapper(methods[i]!.GetILGenerator(), body, info.Functions[i].Parameters.Count, frames[i]);
        }

        return new CompiledModule(info, methods, types, functionTypes);
    }

    private static DynamicMethod NewMethod(string name, WasmFunctionType type) =>
        new(name, Signatures.ReturnType(type), [typeof(Instance), .. Signatures.ParameterTypes(type)], typeof(Instance).Module, true);

    private static void EmitLargeFrameWrapper(ILGenerator il, DynamicMethod body, int parameterCount, int frameBytes)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, frameBytes);
        il.Emit(OpCodes.Call, typeof(Ops).GetMethod(nameof(Ops.EnterLarge))!);
        for (var i = 0; i <= parameterCount; i++)
        {
            il.Emit(OpCodes.Ldarg, i);
        }

        // A tail call (the body leaves the call depth itself): a body that tail-calls its own wrapper (return_call of a
        // recursive large-frame function) keeps the stack constant.
        il.Emit(OpCodes.Tailcall);
        il.Emit(OpCodes.Call, body);
        il.Emit(OpCodes.Ret);
    }

    public WasmCompileError? Validate(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var info = ModuleDecoder.Decode(bytes);
            var references = ModuleValidator.Validate(info);
            for (var i = info.ImportedFunctions; i < info.Functions.Count; i++)
            {
                new FunctionCompiler(info, references, i, null, null).Compile();
            }

            return null;
        }
        catch (WasmCompileError error)
        {
            return error;
        }
    }

    public IWasmInstance Instantiate(IWasmModule module, WasmImportResolver imports, WasmInterrupt? interrupt = null)
    {
        var compiled = module as CompiledModule ?? throw new ArgumentException("The module was not compiled by this engine.", nameof(module));
        var info = compiled.Info;
        var instance = new Instance(compiled, interrupt ?? new WasmInterrupt());
        var functions = new WasmFunction[info.Functions.Count];
        var tables = new Table[info.Tables.Count];
        var memories = new Memory[info.Memories.Count];
        var globals = new Global[info.GlobalTypes.Count];
        var tags = new IWasmTag[info.Tags.Count];
        int f = 0, t = 0, m = 0, g = 0, e = 0;
        foreach (var import in info.Imports)
        {
            var resolved = imports(import) ?? throw new WasmLinkError($"Missing import {import.Module}.{import.Name}.");
            switch (import.Type)
            {
                case WasmFunctionType:
                    // The function's type must be a subtype of the import's: equivalent types by their canonical keys, so
                    // types naming other types compare by structure across modules, and declared subtypes.
                    var expected = info.Rtts[info.FunctionTypeIndexSpace[f]];
                    functions[f++] = resolved is WasmFunction function && function.Rtt.IsSubtypeOf(expected)
                        ? function
                        : throw Incompatible(import);
                    break;
                case WasmTableType type:
                    tables[t++] = resolved is Table table && ModuleTypes.Equivalent(table.Type.ElementType, table.Types, type.ElementType, info.Rtts)
                        && LimitsMatch(table.Size, table.Type.Limits.Maximum, type.Limits) ? table : throw Incompatible(import);
                    break;
                case WasmMemoryType type:
                    memories[m++] = resolved is Memory memory && memory.Type.Shared == type.Shared && LimitsMatch(memory.Pages, memory.Type.Limits.Maximum, type.Limits)
                        ? memory
                        : throw Incompatible(import);
                    break;
                case WasmGlobalType type:
                    // Immutable globals are covariant, mutable ones invariant.
                    globals[g++] = resolved is Global global && global.Type.Mutable == type.Mutable
                        && (type.Mutable
                            ? ModuleTypes.Equivalent(global.Type.ValueType, global.Types, type.ValueType, info.Rtts)
                            : ModuleTypes.Matches(global.Type.ValueType, global.Types, type.ValueType, info.Rtts))
                        ? global
                        : throw Incompatible(import);
                    break;
                case WasmTagType type:
                    // Tag types must be equivalent (canonical keys), not merely subtypes.
                    var tagType = info.Rtts[info.TagTypeIndices[e]];
                    tags[e++] = resolved is Tag tag && string.Equals(tag.Rtt.Key, tagType.Key, StringComparison.Ordinal)
                        ? tag
                        : throw Incompatible(import);
                    break;
            }
        }

        // A module's own tags are new identities per instance.
        for (var i = info.ImportedTags; i < tags.Length; i++)
        {
            tags[i] = new Tag(info.Tags[i], info.Rtts[info.TagTypeIndices[i]]);
        }

        instance.Tags = tags;
        var rtts = info.Rtts;
        instance.Rtts = rtts;
        for (var i = info.ImportedFunctions; i < functions.Length; i++)
        {
            var type = compiled.FunctionTypes[i];
            var rtt = rtts[info.FunctionTypeIndexSpace[i]];
            functions[i] = new WasmFunction(type, compiled.Methods[i]!.CreateDelegate(Signatures.DelegateType(type), instance), rtt, rtts);
        }

        instance.Functions = functions;
        for (var i = info.ImportedMemories; i < memories.Length; i++)
        {
            memories[i] = new Memory(info.Memories[i]);
        }

        // Globals before tables: a table's initialiser may read an (imported) global.
        for (var i = info.ImportedGlobals; i < globals.Length; i++)
        {
            var definition = info.Globals[i - info.ImportedGlobals];
            var global = new Global(definition.Type, rtts);
            (global.Bits, global.Reference) = Evaluate(definition.Init, globals, functions, rtts);
            global.Vector = EvaluateV128(definition.Init, globals);
            globals[i] = global;
        }

        for (var i = info.ImportedTables; i < tables.Length; i++)
        {
            var init = info.TableInits[i - info.ImportedTables];
            tables[i] = new Table(info.Tables[i], init is { } expr ? Evaluate(expr, globals, functions, rtts).Reference : null, rtts);
        }

        instance.Tables = tables;
        instance.Memory0 = memories.FirstOrDefault();
        instance.Globals = globals;
        instance.Data = [.. info.Data.Select(d => d.Bytes.ToArray())];
        instance.Elements = [.. info.Elements.Select(e => e.Items.Select(item => Evaluate(item, globals, functions, rtts).Reference).ToArray())];

        var exports = new Dictionary<string, IWasmExtern>(StringComparer.Ordinal);
        foreach (var export in info.Exports)
        {
            exports[export.Name] = export.Kind switch
            {
                WasmExternKind.Function => functions[export.Index],
                WasmExternKind.Table => tables[export.Index],
                WasmExternKind.Memory => memories[export.Index],
                WasmExternKind.Tag => tags[export.Index],
                _ => globals[export.Index],
            };
        }

        instance.Exports = exports;

        // Instantiation (2.0): active element segments, then active data segments, in order; a trap stops it.
        for (var i = 0; i < info.Elements.Count; i++)
        {
            var segment = info.Elements[i];
            if (segment.Mode == SegmentMode.Active)
            {
                var offset = (int)Evaluate(segment.Offset, globals, functions, rtts).Bits;
                Ops.TableInit(instance, (int)segment.Table, i, offset, 0, segment.Items.Length);
            }

            if (segment.Mode != SegmentMode.Passive)
            {
                Ops.ElemDrop(instance, i);
            }
        }

        for (var i = 0; i < info.Data.Count; i++)
        {
            var segment = info.Data[i];
            if (segment.Mode == SegmentMode.Active)
            {
                var offset = (int)Evaluate(segment.Offset, globals, functions, rtts).Bits;
                Ops.MemoryInit(instance, i, offset, 0, segment.Bytes.Length);
                Ops.DataDrop(instance, i);
            }
        }

        if (info.Start is { } start)
        {
            functions[start].Invoke();
        }

        return instance;
    }

    public IWasmFunction CreateFunction(WasmFunctionType type, WasmHostCallback callback)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(callback);
        foreach (var valueType in type.Parameters.Concat(type.Results))
        {
            CheckSupported(valueType);
        }

        return Signatures.HostFunction(type, callback);
    }

    public IWasmMemory CreateMemory(WasmMemoryType type)
    {
        if (type.Shared && type.Limits.Maximum is null)
        {
            throw new ArgumentException("A shared memory must have a maximum.", nameof(type));
        }

        if (type.Limits.Minimum > WasmMemoryType.MaximumPages || type.Limits.Maximum > WasmMemoryType.MaximumPages
            || type.Limits.Minimum > type.Limits.Maximum)
        {
            throw new ArgumentException("Invalid memory limits.", nameof(type));
        }

        return new Memory(type);
    }

    public IWasmTable CreateTable(WasmTableType type, WasmValue initial)
    {
        CheckSupported(type.ElementType);
        if (!type.ElementType.IsReference || type.Limits.Minimum > Table.MaximumElements || type.Limits.Minimum > type.Limits.Maximum
            || type.Limits.Maximum > uint.MaxValue)
        {
            throw new ArgumentException("Invalid table type.", nameof(type));
        }

        return new Table(type, Values.ToReference(initial, type.ElementType, null));
    }

    public IWasmGlobal CreateGlobal(WasmGlobalType type, WasmValue value)
    {
        CheckSupported(type.ValueType);
        var global = new Global(type);
        global.SetValue(value);
        return global;
    }

    public IWasmTag CreateTag(WasmTagType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.Type.Results.Count != 0)
        {
            throw new ArgumentException("A tag's type has no results.", nameof(type));
        }

        foreach (var valueType in type.Type.Parameters)
        {
            CheckSupported(valueType);
        }

        return new Tag(type, ModuleTypes.HostRtt(type.Type));
    }

    /// <summary>
    /// The host's functions, tables, globals and tags may use the numbers, v128 and the abstract reference types except
    /// exnref; a concrete type names a module's type, which the host cannot do.
    /// </summary>
    private static void CheckSupported(WasmValueType type)
    {
        if (type.IsReference && type.Heap.Kind is WasmHeapKind.Concrete or WasmHeapKind.Exn or WasmHeapKind.NoExn)
        {
            throw new ArgumentException($"The type {type} is not supported yet.", nameof(type));
        }
    }

    private static Vector128<byte> EvaluateV128(ConstExpr expr, Global[] globals) => expr.Opcode switch
    {
        0x23 => globals[expr.Index].Vector,
        0xFD => Vector128.Create(expr.Value, expr.High).AsByte(),
        _ => default,
    };

    private static WasmLinkError Incompatible(WasmImportDescriptor import) =>
        new($"Incompatible import type for {import.Module}.{import.Name}: {import.Type} expected.");

    private static bool LimitsMatch(ulong size, ulong? maximum, WasmLimits required) =>
        size >= required.Minimum && (required.Maximum is null || (maximum is { } max && max <= required.Maximum));

    private static (long Bits, object? Reference) Evaluate(ConstExpr expr, Global[] globals, WasmFunction[] functions, Rtt[] rtts)
    {
        if (expr.Code is not { } code)
        {
            var single = Single(expr.Opcode, expr.Value, expr.High, expr.Index);
            return (single.Bits, single.Reference);
        }

        // An extended constant expression, on a stack of values (validation proved the types); a v128 is Bits and High.
        var stack = new List<(long Bits, long High, object? Reference)>();
        (long Bits, long High, object? Reference) Pop()
        {
            var top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return top;
        }

        foreach (var c in code)
        {
            switch (c.Opcode)
            {
                case 0x6A or 0x6B or 0x6C:
                {
                    var b = (int)Pop().Bits;
                    var a = (int)Pop().Bits;
                    stack.Add((c.Opcode == 0x6A ? a + b : c.Opcode == 0x6B ? a - b : a * b, 0, null));
                    break;
                }

                case 0x7C or 0x7D or 0x7E:
                {
                    var b = Pop().Bits;
                    var a = Pop().Bits;
                    stack.Add((c.Opcode == 0x7C ? a + b : c.Opcode == 0x7D ? a - b : a * b, 0, null));
                    break;
                }

                case 0xFB when c.Sub is 0 or 1:
                {
                    var value = new GcStruct(rtts[c.Index]);
                    if (c.Sub == 0)
                    {
                        for (var i = value.Rtt.Fields.Length - 1; i >= 0; i--)
                        {
                            var (bits, high, reference) = Pop();
                            value.Set(i, bits, high, reference);
                        }
                    }

                    stack.Add((0, 0, value));
                    break;
                }

                case 0xFB when c.Sub is 6 or 7 or 8:
                {
                    var length = c.Sub == 8 ? (int)c.Count : (int)Pop().Bits;
                    var initial = c.Sub == 6 ? Pop() : default;
                    var array = GcArray.Create(rtts[c.Index], length);
                    for (var i = length - 1; i >= 0; i--)
                    {
                        var (bits, high, reference) = c.Sub == 8 ? Pop() : initial;
                        array.Set(i, bits, high, reference);
                    }

                    stack.Add((0, 0, array));
                    break;
                }

                case 0xFB when c.Sub is 28:
                    stack.Add((0, 0, I31.Of((int)Pop().Bits)));
                    break;
                case 0xFB:
                    // any.convert_extern and extern.convert_any: the same object.
                    break;
                default:
                    stack.Add(Single(c.Opcode, c.Value, c.High, c.Index));
                    break;
            }
        }

        return (stack[0].Bits, stack[0].Reference);

        (long Bits, long High, object? Reference) Single(byte opcode, long value, long high, uint index) => opcode switch
        {
            0x23 when globals[index].Type.ValueType.Kind == WasmValueKind.V128 =>
                (globals[index].Vector.AsInt64().GetElement(0), globals[index].Vector.AsInt64().GetElement(1), null),
            0x23 => (globals[index].Bits, 0, globals[index].Reference),
            0xD2 => (0, 0, functions[index]),
            0xD0 => (0, 0, null),
            _ => (value, high, null),
        };
    }
}

/// <summary>A compiled module: the decoded module and one dynamic method per function it defines.</summary>
internal sealed class CompiledModule : IWasmModule
{
    public CompiledModule(ModuleInfo info, DynamicMethod?[] methods, WasmFunctionType[] types, WasmFunctionType[] functionTypes)
    {
        Info = info;
        Methods = methods;
        Types = types;
        FunctionTypes = functionTypes;
        Imports = info.Imports;
        Exports = [.. info.Exports.Select(e => new WasmExportDescriptor(e.Name, e.Kind switch
        {
            WasmExternKind.Function => info.Functions[(int)e.Index],
            WasmExternKind.Table => info.Tables[(int)e.Index],
            WasmExternKind.Memory => info.Memories[(int)e.Index],
            WasmExternKind.Tag => info.Tags[(int)e.Index],
            _ => (WasmExternType)info.GlobalTypes[(int)e.Index],
        }))];
        CustomSections = info.CustomSections;
    }

    public ModuleInfo Info { get; }

    public DynamicMethod?[] Methods { get; }

    /// <summary>The module's function types by type index, equal ones as one object.</summary>
    public WasmFunctionType[] Types { get; }

    /// <summary>The types of the function index space, the same objects as <see cref="Types"/>.</summary>
    public WasmFunctionType[] FunctionTypes { get; }

    public IReadOnlyList<WasmImportDescriptor> Imports { get; }

    public IReadOnlyList<WasmExportDescriptor> Exports { get; }

    public IReadOnlyList<WasmCustomSection> CustomSections { get; }
}
