namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The module-level validation rules of WebAssembly 2.0 (types, limits, constant expressions, segments, start, exports).
/// Function bodies are validated by <see cref="FunctionCompiler"/>; this returns the declared function references
/// (C.refs) they need for ref.func.
/// </summary>
internal static class ModuleValidator
{
    public static HashSet<uint> Validate(ModuleInfo module)
    {
        ModuleTypes.ComputeKeys(module);
        foreach (var import in module.Imports)
        {
            switch (import.Type)
            {
                case WasmTableType table:
                    ModuleTypes.Check(module, table.ElementType, -1);
                    break;
                case WasmGlobalType global:
                    ModuleTypes.Check(module, global.ValueType, -1);
                    break;
            }
        }

        foreach (var index in module.FunctionTypeIndices)
        {
            if (index >= module.Types.Count)
            {
                throw WasmReader.Invalid("unknown type", -1);
            }
        }

        foreach (var table in module.Tables)
        {
            ModuleTypes.Check(module, table.ElementType, -1);
            CheckLimits(table.Limits, uint.MaxValue, "table size");
            // The JS API's implementation limit (WebAssembly JavaScript Interface, section 7): an initial size above it
            // fails the compilation instead of giving a smaller table.
            if (table.Limits.Minimum > Table.MaximumElements)
            {
                throw WasmReader.Invalid($"table size must be at most {Table.MaximumElements} elements", -1);
            }
        }

        if (module.Memories.Count > 1)
        {
            throw WasmReader.Invalid("multiple memories", -1);
        }

        foreach (var memory in module.Memories)
        {
            CheckLimits(memory.Limits, WasmMemoryType.MaximumPages, "memory size must be at most 65536 pages (4GiB)");
        }

        var references = new HashSet<uint>();
        for (var i = 0; i < module.TableInits.Count; i++)
        {
            var table = module.Tables[module.ImportedTables + i];
            if (module.TableInits[i] is { } init)
            {
                if (!ModuleTypes.Matches(module, ConstType(module, init, module.ImportedGlobals, references), table.ElementType))
                {
                    throw WasmReader.Invalid("type mismatch", init.Offset);
                }
            }
            else if (!ModuleTypes.IsDefaultable(table.ElementType))
            {
                throw WasmReader.Invalid("type mismatch", -1);
            }
        }

        for (var i = 0; i < module.Globals.Count; i++)
        {
            var global = module.Globals[i];
            ModuleTypes.Check(module, global.Type.ValueType, global.Init.Offset);
            if (!ModuleTypes.Matches(module, ConstType(module, global.Init, module.ImportedGlobals, references), global.Type.ValueType))
            {
                throw WasmReader.Invalid("type mismatch", global.Init.Offset);
            }
        }

        foreach (var segment in module.Elements)
        {
            ModuleTypes.Check(module, segment.Type, segment.Position);
            foreach (var item in segment.Items)
            {
                if (!ModuleTypes.Matches(module, ConstType(module, item, module.GlobalTypes.Count, references), segment.Type))
                {
                    throw WasmReader.Invalid("type mismatch", item.Offset);
                }
            }

            if (segment.Mode == SegmentMode.Active)
            {
                if (segment.Table >= module.Tables.Count)
                {
                    throw WasmReader.Invalid("unknown table", segment.Position);
                }

                if (!ModuleTypes.Matches(module, segment.Type, module.Tables[(int)segment.Table].ElementType))
                {
                    throw WasmReader.Invalid("type mismatch", segment.Position);
                }

                if (ConstType(module, segment.Offset, module.GlobalTypes.Count, references) != WasmValueType.I32)
                {
                    throw WasmReader.Invalid("type mismatch", segment.Offset.Offset);
                }
            }
        }

        foreach (var segment in module.Data)
        {
            if (segment.Mode != SegmentMode.Active)
            {
                continue;
            }

            if (segment.Memory >= module.Memories.Count)
            {
                throw WasmReader.Invalid($"unknown memory {segment.Memory}", segment.Position);
            }

            if (ConstType(module, segment.Offset, module.GlobalTypes.Count, references) != WasmValueType.I32)
            {
                throw WasmReader.Invalid("type mismatch", segment.Offset.Offset);
            }
        }

        if (module.Start is { } start)
        {
            if (start >= module.Functions.Count)
            {
                throw WasmReader.Invalid("unknown function", module.StartOffset);
            }

            var type = module.Functions[(int)start];
            if (type.Parameters.Count != 0 || type.Results.Count != 0)
            {
                throw WasmReader.Invalid("start function", module.StartOffset);
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var export in module.Exports)
        {
            if (!names.Add(export.Name))
            {
                throw WasmReader.Invalid("duplicate export name", export.Offset);
            }

            var (count, what) = export.Kind switch
            {
                WasmExternKind.Function => (module.Functions.Count, "function"),
                WasmExternKind.Table => (module.Tables.Count, "table"),
                WasmExternKind.Memory => (module.Memories.Count, "memory"),
                _ => (module.GlobalTypes.Count, "global"),
            };
            if (export.Index >= count)
            {
                throw WasmReader.Invalid($"unknown {what}", export.Offset);
            }

            if (export.Kind == WasmExternKind.Function)
            {
                references.Add(export.Index);
            }
        }

        return references;
    }

    private static void CheckLimits(WasmLimits limits, ulong bound, string boundMessage)
    {
        if (limits.Minimum > bound || limits.Maximum > bound)
        {
            throw WasmReader.Invalid(boundMessage, -1);
        }

        if (limits.Maximum is { } maximum && limits.Minimum > maximum)
        {
            throw WasmReader.Invalid("size minimum must not be greater than maximum", -1);
        }
    }

    /// <summary>The type of a constant expression; global.get may name only the first <paramref name="visibleGlobals"/> globals, immutable ones.</summary>
    private static WasmValueType ConstType(ModuleInfo module, ConstExpr expr, int visibleGlobals, HashSet<uint> references)
    {
        switch (expr.Opcode)
        {
            case 0xD2:
                if (expr.Index >= module.Functions.Count)
                {
                    throw WasmReader.Invalid("unknown function", expr.Offset);
                }

                references.Add(expr.Index);
                return WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Concrete, module.FunctionTypeIndexSpace[(int)expr.Index]), false);
            case 0x23:
                if (expr.Index >= visibleGlobals)
                {
                    throw WasmReader.Invalid("unknown global", expr.Offset);
                }

                var global = module.GlobalTypes[(int)expr.Index];
                if (global.Mutable)
                {
                    throw WasmReader.Invalid("constant expression required", expr.Offset);
                }

                return global.ValueType;
            default:
                ModuleTypes.Check(module, expr.Type, expr.Offset);
                return expr.Type;
        }
    }
}
