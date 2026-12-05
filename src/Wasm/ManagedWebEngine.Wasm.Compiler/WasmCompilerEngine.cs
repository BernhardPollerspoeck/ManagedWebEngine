using System.Reflection.Emit;
using System.Runtime.Intrinsics;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The WebAssembly engine on an own compiler to IL: each function becomes a <see cref="DynamicMethod"/> (collected with
/// its module) that RyuJIT compiles to machine code on its first call. WebAssembly 2.0 (MVP, bulk memory, reference
/// types, multi-value, sign extension, non-trapping float-to-int, fixed-width SIMD on <c>Vector128</c>) and exception
/// handling (tags, throw, throw_ref, try_table, exnref; the legacy try/catch/delegate form is not compiled); threads,
/// GC and tail calls are rejected with a <see cref="WasmCompileError"/> of kind <see cref="WasmCompileErrorKind.Unsupported"/>.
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

        il.Emit(OpCodes.Call, body);
        il.Emit(OpCodes.Call, typeof(Ops).GetMethod(nameof(Ops.Leave))!);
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
                case WasmFunctionType type:
                    functions[f++] = resolved is WasmFunction function && function.Type.Equals(type)
                        ? function
                        : throw Incompatible(import);
                    break;
                case WasmTableType type:
                    tables[t++] = resolved is Table table && table.Type.ElementType == type.ElementType
                        && LimitsMatch(table.Size, table.Type.Limits.Maximum, type.Limits) ? table : throw Incompatible(import);
                    break;
                case WasmMemoryType type:
                    memories[m++] = resolved is Memory memory && memory.Type.Shared == type.Shared && LimitsMatch(memory.Pages, memory.Type.Limits.Maximum, type.Limits)
                        ? memory
                        : throw Incompatible(import);
                    break;
                case WasmGlobalType type:
                    globals[g++] = resolved is Global global && global.Type == type ? global : throw Incompatible(import);
                    break;
                case WasmTagType type:
                    tags[e++] = resolved is IWasmTag tag && tag.Type == type ? tag : throw Incompatible(import);
                    break;
            }
        }

        // A module's own tags are new identities per instance.
        for (var i = info.ImportedTags; i < tags.Length; i++)
        {
            tags[i] = new Tag(info.Tags[i]);
        }

        instance.Tags = tags;

        instance.Types = compiled.Types;
        for (var i = info.ImportedFunctions; i < functions.Length; i++)
        {
            var type = compiled.FunctionTypes[i];
            functions[i] = new WasmFunction(type, compiled.Methods[i]!.CreateDelegate(Signatures.DelegateType(type), instance));
        }

        instance.Functions = functions;
        for (var i = info.ImportedTables; i < tables.Length; i++)
        {
            tables[i] = new Table(info.Tables[i], null);
        }

        for (var i = info.ImportedMemories; i < memories.Length; i++)
        {
            memories[i] = new Memory(info.Memories[i]);
        }

        for (var i = info.ImportedGlobals; i < globals.Length; i++)
        {
            var definition = info.Globals[i - info.ImportedGlobals];
            var global = new Global(definition.Type);
            (global.Bits, global.Reference) = Evaluate(definition.Init, globals, functions);
            global.Vector = EvaluateV128(definition.Init, globals);
            globals[i] = global;
        }

        instance.Tables = tables;
        instance.Memory0 = memories.FirstOrDefault();
        instance.Globals = globals;
        instance.Data = [.. info.Data.Select(d => d.Bytes.ToArray())];
        instance.Elements = [.. info.Elements.Select(e => e.Items.Select(item => Evaluate(item, globals, functions).Reference).ToArray())];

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
                var offset = (int)Evaluate(segment.Offset, globals, functions).Bits;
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
                var offset = (int)Evaluate(segment.Offset, globals, functions).Bits;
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

        return new Table(type, Values.ToReference(initial, type.ElementType));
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

        return new Tag(type);
    }

    private static void CheckSupported(WasmValueType type)
    {
        if (type.IsReference && type != WasmValueType.FuncRef && type != WasmValueType.ExternRef)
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

    private static (long Bits, object? Reference) Evaluate(ConstExpr expr, Global[] globals, WasmFunction[] functions) => expr.Opcode switch
    {
        0x23 => (globals[expr.Index].Bits, globals[expr.Index].Reference),
        0xD2 => (0, functions[expr.Index]),
        0xD0 => (0, null),
        _ => (expr.Value, null),
    };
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
