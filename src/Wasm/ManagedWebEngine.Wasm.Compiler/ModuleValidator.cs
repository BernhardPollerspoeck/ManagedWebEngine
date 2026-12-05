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
        ModuleTypes.ComputeTypes(module);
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
            if (index >= module.Types.Count || module.Definitions[(int)index].Kind != CompositeKind.Func)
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
            if (memory.Shared && memory.Limits.Maximum is null)
            {
                throw WasmReader.Invalid("shared memory must have maximum", -1);
            }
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
            if (!ModuleTypes.Matches(module, ConstType(module, global.Init, module.ImportedGlobals + i, references), global.Type.ValueType))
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
                WasmExternKind.Tag => (module.Tags.Count, "tag"),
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
        if (expr.Code is { } code)
        {
            return ExtendedConstType(module, code, expr.Offset, visibleGlobals, references);
        }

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

    /// <summary>The type of an extended constant expression, by its instructions on a type stack; it must leave one value.</summary>
    private static WasmValueType ExtendedConstType(ModuleInfo module, ConstInstr[] code, int offset, int visibleGlobals, HashSet<uint> references)
    {
        var stack = new List<WasmValueType>();
        WasmValueType Pop(WasmValueType expected, int at)
        {
            if (stack.Count == 0 || !ModuleTypes.Matches(module, stack[^1], expected))
            {
                throw WasmReader.Invalid("type mismatch", at);
            }

            var top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return top;
        }

        TypeDefinition Definition(ConstInstr c, CompositeKind kind) =>
            module.Definition(c.Index) is { } d ? d.Kind == kind ? d : throw WasmReader.Invalid("type mismatch", c.Offset)
                : throw WasmReader.Invalid("unknown type", c.Offset);

        foreach (var c in code)
        {
            var concrete = WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Concrete, c.Index), false);
            switch (c.Opcode)
            {
                case 0x6A or 0x6B or 0x6C or 0x7C or 0x7D or 0x7E:
                    Pop(c.Type, c.Offset);
                    Pop(c.Type, c.Offset);
                    stack.Add(c.Type);
                    break;
                case 0xFB when c.Sub is 0:
                    var fields = Definition(c, CompositeKind.Struct).Fields;
                    for (var i = fields.Length - 1; i >= 0; i--)
                    {
                        Pop(fields[i].Unpacked, c.Offset);
                    }

                    stack.Add(concrete);
                    break;
                case 0xFB when c.Sub is 1:
                    if (!Definition(c, CompositeKind.Struct).Fields.All(f => ModuleTypes.IsDefaultable(f.Type)))
                    {
                        throw WasmReader.Invalid("field type is not defaultable", c.Offset);
                    }

                    stack.Add(concrete);
                    break;
                case 0xFB when c.Sub is 6 or 7 or 8:
                    var element = Definition(c, CompositeKind.Array).Fields[0];
                    if (c.Sub == 7 && !ModuleTypes.IsDefaultable(element.Type))
                    {
                        throw WasmReader.Invalid("array type is not defaultable", c.Offset);
                    }

                    if (c.Sub != 8)
                    {
                        Pop(WasmValueType.I32, c.Offset);
                    }

                    for (var i = 0u; i < (c.Sub == 6 ? 1 : c.Sub == 8 ? c.Count : 0); i++)
                    {
                        Pop(element.Unpacked, c.Offset);
                    }

                    stack.Add(concrete);
                    break;
                case 0xFB when c.Sub is 28:
                    Pop(WasmValueType.I32, c.Offset);
                    stack.Add(WasmValueType.Ref(new WasmHeapType(WasmHeapKind.I31), false));
                    break;
                case 0xFB when c.Sub is 26 or 27:
                    var from = c.Sub == 26 ? WasmHeapKind.Extern : WasmHeapKind.Any;
                    var popped = Pop(WasmValueType.Ref(new WasmHeapType(from), true), c.Offset);
                    stack.Add(WasmValueType.Ref(new WasmHeapType(c.Sub == 26 ? WasmHeapKind.Any : WasmHeapKind.Extern), popped.Nullable));
                    break;
                default:
                    stack.Add(ConstType(module, new ConstExpr(c.Opcode, c.Value, c.Index, c.Type, c.Offset), visibleGlobals, references));
                    break;
            }
        }

        return stack.Count == 1 ? stack[0] : throw WasmReader.Invalid("type mismatch", offset);
    }
}
