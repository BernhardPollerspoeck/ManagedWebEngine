using System.Reflection.Emit;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The WebAssembly engine on an own compiler to IL: each function becomes a <see cref="DynamicMethod"/> (collected with
/// its module) that RyuJIT compiles to machine code on its first call. WebAssembly 2.0 (MVP, bulk memory, reference
/// types, multi-value, sign extension, non-trapping float-to-int); SIMD, exceptions, threads, GC and tail calls are
/// rejected with a <see cref="WasmCompileError"/> of kind <see cref="WasmCompileErrorKind.Unsupported"/>.
/// </summary>
public sealed class WasmCompilerEngine : IWasmEngine
{
    public IWasmModule Compile(ReadOnlySpan<byte> bytes)
    {
        var info = ModuleDecoder.Decode(bytes);
        var references = ModuleValidator.Validate(info);
        var methods = new DynamicMethod?[info.Functions.Count];
        for (var i = info.ImportedFunctions; i < methods.Length; i++)
        {
            var type = info.Functions[i];
            methods[i] = new DynamicMethod(
                $"wasm-function-{i}", Signatures.ReturnType(type), [typeof(Instance), .. Signatures.ParameterTypes(type)], typeof(Instance).Module, true);
        }

        for (var i = info.ImportedFunctions; i < methods.Length; i++)
        {
            new FunctionCompiler(info, references, i, methods[i]!.GetILGenerator(), methods).Compile();
        }

        return new CompiledModule(info, methods);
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
        int f = 0, t = 0, m = 0, g = 0;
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
                    memories[m++] = resolved is Memory memory && LimitsMatch(memory.Pages, memory.Type.Limits.Maximum, type.Limits)
                        ? memory
                        : throw Incompatible(import);
                    break;
                case WasmGlobalType type:
                    globals[g++] = resolved is Global global && global.Type == type ? global : throw Incompatible(import);
                    break;
            }
        }

        instance.Types = [.. info.Types.Select(Signatures.Canonicalize)];
        for (var i = info.ImportedFunctions; i < functions.Length; i++)
        {
            var type = Signatures.Canonicalize(info.Functions[i]);
            functions[i] = new WasmFunction(type, compiled.Methods[i]!.CreateDelegate(Signatures.DelegateType(type), instance), instance);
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
        if (type.Shared)
        {
            throw new ArgumentException("Shared memories (threads) are not supported yet.", nameof(type));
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

    private static void CheckSupported(WasmValueType type)
    {
        if (type.Kind == WasmValueKind.V128 || (type.IsReference && type != WasmValueType.FuncRef && type != WasmValueType.ExternRef))
        {
            throw new ArgumentException($"The type {type} is not supported yet.", nameof(type));
        }
    }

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
    public CompiledModule(ModuleInfo info, DynamicMethod?[] methods)
    {
        Info = info;
        Methods = methods;
        Imports = info.Imports;
        Exports = [.. info.Exports.Select(e => new WasmExportDescriptor(e.Name, e.Kind switch
        {
            WasmExternKind.Function => info.Functions[(int)e.Index],
            WasmExternKind.Table => info.Tables[(int)e.Index],
            WasmExternKind.Memory => info.Memories[(int)e.Index],
            _ => (WasmExternType)info.GlobalTypes[(int)e.Index],
        }))];
        CustomSections = info.CustomSections;
    }

    public ModuleInfo Info { get; }

    public DynamicMethod?[] Methods { get; }

    public IReadOnlyList<WasmImportDescriptor> Imports { get; }

    public IReadOnlyList<WasmExportDescriptor> Exports { get; }

    public IReadOnlyList<WasmCustomSection> CustomSections { get; }
}
