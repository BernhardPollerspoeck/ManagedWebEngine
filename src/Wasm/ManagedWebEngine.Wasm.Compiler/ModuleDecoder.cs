namespace ManagedWebEngine.Wasm.Compiler;

internal enum SegmentMode
{
    Active,
    Passive,
    Declarative,
}

/// <summary>A constant expression of WebAssembly 2.0: one instruction (its opcode and immediate) before end.</summary>
internal readonly record struct ConstExpr(byte Opcode, long Value, uint Index, WasmValueType Type, int Offset, long High = 0);

internal sealed record GlobalDefinition(WasmGlobalType Type, ConstExpr Init);

internal sealed record ExportDefinition(string Name, WasmExternKind Kind, uint Index, int Offset);

internal sealed record ElementSegment(SegmentMode Mode, uint Table, ConstExpr Offset, WasmValueType Type, ConstExpr[] Items, int Position);

internal sealed record DataSegment(SegmentMode Mode, uint Memory, ConstExpr Offset, ReadOnlyMemory<byte> Bytes, int Position);

internal sealed record FunctionBody(WasmValueType[] Locals, int Start, int End);

/// <summary>A decoded module: its sections and its index spaces (imports first).</summary>
internal sealed class ModuleInfo
{
    public required byte[] Bytes { get; init; }

    public List<WasmFunctionType> Types { get; } = [];

    public List<WasmImportDescriptor> Imports { get; } = [];

    public List<uint> FunctionTypeIndices { get; } = [];

    public List<GlobalDefinition> Globals { get; } = [];

    public List<ExportDefinition> Exports { get; } = [];

    public uint? Start { get; set; }

    public int StartOffset { get; set; }

    public List<ElementSegment> Elements { get; } = [];

    public List<DataSegment> Data { get; } = [];

    public uint? DataCount { get; set; }

    public List<FunctionBody> Bodies { get; } = [];

    public List<WasmCustomSection> CustomSections { get; } = [];

    // The index spaces: imports first, then the module's own definitions.
    public List<WasmFunctionType> Functions { get; } = [];

    public List<WasmTableType> Tables { get; } = [];

    public List<WasmMemoryType> Memories { get; } = [];

    public List<WasmGlobalType> GlobalTypes { get; } = [];

    public List<WasmTagType> Tags { get; } = [];

    public int ImportedFunctions { get; set; }

    public int ImportedTables { get; set; }

    public int ImportedMemories { get; set; }

    public int ImportedGlobals { get; set; }

    public int ImportedTags { get; set; }
}

/// <summary>Decodes the binary format (WebAssembly 2.0, including the data count section, and the tag section of
/// exception handling) into a <see cref="ModuleInfo"/>.</summary>
internal static class ModuleDecoder
{
    // The order of the known sections: type, import, function, table, memory, tag, global, export, start, element,
    // data count, code, data.
    private static readonly int[] Order = [0, 1, 2, 3, 4, 5, 7, 8, 9, 10, 12, 13, 11, 6];

    public static ModuleInfo Decode(ReadOnlySpan<byte> span)
    {
        var bytes = span.ToArray();
        var module = new ModuleInfo { Bytes = bytes };
        var reader = new WasmReader(bytes, 0, bytes.Length);
        if (bytes.Length < 4 || bytes[0] != 0 || bytes[1] != 0x61 || bytes[2] != 0x73 || bytes[3] != 0x6D)
        {
            throw WasmReader.Malformed(bytes.Length < 4 ? "unexpected end" : "magic header not detected", 0);
        }

        if (bytes.Length < 8)
        {
            throw WasmReader.Malformed("unexpected end", 4);
        }

        if (BitConverter.ToUInt32(bytes, 4) != 1)
        {
            throw WasmReader.Malformed("unknown binary version", 4);
        }

        reader.Position = 8;
        var last = 0;
        var functionCount = -1;
        var hasCode = false;
        var hasData = false;
        while (!reader.AtEnd)
        {
            var idOffset = reader.Position;
            var id = reader.Byte();
            var size = reader.U32();
            if (size > (uint)(reader.End - reader.Position))
            {
                throw WasmReader.Malformed("unexpected end", reader.Position);
            }

            var sectionEnd = reader.Position + (int)size;
            var section = new WasmReader(bytes, reader.Position, sectionEnd);
            if (id > 13)
            {
                throw WasmReader.Malformed("malformed section id", idOffset);
            }

            if (id != 0)
            {
                if (Order[id] <= last)
                {
                    throw WasmReader.Malformed("unexpected content after last section", idOffset);
                }

                last = Order[id];
            }

            switch (id)
            {
                case 0:
                    var name = section.Name();
                    module.CustomSections.Add(new WasmCustomSection(name, section.Slice((uint)(section.End - section.Position))));
                    break;
                case 1:
                    ReadVector(section, () => module.Types.Add(ReadFunctionType(section)));
                    break;
                case 2:
                    ReadVector(section, () => ReadImport(section, module));
                    break;
                case 3:
                    ReadVector(section, () => module.FunctionTypeIndices.Add(section.U32()));
                    functionCount = module.FunctionTypeIndices.Count;
                    break;
                case 4:
                    ReadVector(section, () => module.Tables.Add(ReadTableType(section)));
                    break;
                case 5:
                    ReadVector(section, () => module.Memories.Add(ReadMemoryType(section)));
                    break;
                case 6:
                    ReadVector(section, () =>
                    {
                        var type = ReadGlobalType(section);
                        module.Globals.Add(new GlobalDefinition(type, ReadConstExpr(section)));
                        module.GlobalTypes.Add(type);
                    });
                    break;
                case 7:
                    ReadVector(section, () =>
                    {
                        var offset = section.Position;
                        var exportName = section.Name();
                        var kindOffset = section.Position;
                        var kind = section.Byte() switch
                        {
                            0 => WasmExternKind.Function,
                            1 => WasmExternKind.Table,
                            2 => WasmExternKind.Memory,
                            3 => WasmExternKind.Global,
                            4 => WasmExternKind.Tag,
                            _ => throw WasmReader.Malformed("malformed export kind", kindOffset),
                        };
                        module.Exports.Add(new ExportDefinition(exportName, kind, section.U32(), offset));
                    });
                    break;
                case 8:
                    module.StartOffset = section.Position;
                    module.Start = section.U32();
                    break;
                case 9:
                    ReadVector(section, () => module.Elements.Add(ReadElementSegment(section)));
                    break;
                case 10:
                    hasCode = true;
                    var count = section.U32();
                    if (count != (uint)Math.Max(functionCount, 0))
                    {
                        throw WasmReader.Malformed("function and code section have inconsistent lengths", idOffset);
                    }

                    for (var i = 0u; i < count; i++)
                    {
                        module.Bodies.Add(ReadBody(section));
                    }

                    break;
                case 11:
                    hasData = true;
                    var dataCount = section.U32();
                    if (module.DataCount is { } declared && declared != dataCount)
                    {
                        throw WasmReader.Malformed("data count and data section have inconsistent lengths", idOffset);
                    }

                    for (var i = 0u; i < dataCount; i++)
                    {
                        module.Data.Add(ReadDataSegment(section));
                    }

                    break;
                case 12:
                    module.DataCount = section.U32();
                    break;
                case 13:
                    ReadVector(section, () => module.Tags.Add(ReadTagType(section, module)));
                    break;
            }

            if (section.Position != sectionEnd)
            {
                throw WasmReader.Malformed("section size mismatch", section.Position);
            }

            reader.Position = sectionEnd;
        }

        if (!hasCode && functionCount > 0)
        {
            throw WasmReader.Malformed("function and code section have inconsistent lengths", reader.Position);
        }

        if (!hasData && module.DataCount is > 0)
        {
            throw WasmReader.Malformed("data count and data section have inconsistent lengths", reader.Position);
        }

        foreach (var index in module.FunctionTypeIndices)
        {
            module.Functions.Add(index < module.Types.Count ? module.Types[(int)index] : new WasmFunctionType([], []));
        }

        return module;
    }

    private static void ReadVector(WasmReader reader, Action item)
    {
        var count = reader.U32();
        for (var i = 0u; i < count; i++)
        {
            item();
        }
    }

    private static WasmFunctionType ReadFunctionType(WasmReader reader)
    {
        var offset = reader.Position;
        var form = reader.Byte();
        if (form is 0x4E or 0x50 or 0x4F or 0x5E or 0x5F)
        {
            throw WasmReader.Unsupported("GC", offset);
        }

        if (form != 0x60)
        {
            throw WasmReader.Malformed("malformed function type", offset);
        }

        var parameters = new List<WasmValueType>();
        ReadVector(reader, () => parameters.Add(reader.ValueType()));
        var results = new List<WasmValueType>();
        ReadVector(reader, () => results.Add(reader.ValueType()));
        return new WasmFunctionType(parameters, results);
    }

    private static void ReadImport(WasmReader reader, ModuleInfo module)
    {
        var moduleName = reader.Name();
        var name = reader.Name();
        var kindOffset = reader.Position;
        switch (reader.Byte())
        {
            case 0:
                var typeOffset = reader.Position;
                var index = reader.U32();
                if (index >= module.Types.Count)
                {
                    throw WasmReader.Invalid("unknown type", typeOffset);
                }

                module.Imports.Add(new WasmImportDescriptor(moduleName, name, module.Types[(int)index]));
                module.Functions.Add(module.Types[(int)index]);
                module.ImportedFunctions++;
                break;
            case 1:
                var table = ReadTableType(reader);
                module.Imports.Add(new WasmImportDescriptor(moduleName, name, table));
                module.Tables.Add(table);
                module.ImportedTables++;
                break;
            case 2:
                var memory = ReadMemoryType(reader);
                module.Imports.Add(new WasmImportDescriptor(moduleName, name, memory));
                module.Memories.Add(memory);
                module.ImportedMemories++;
                break;
            case 3:
                var global = ReadGlobalType(reader);
                module.Imports.Add(new WasmImportDescriptor(moduleName, name, global));
                module.GlobalTypes.Add(global);
                module.ImportedGlobals++;
                break;
            case 4:
                var tag = ReadTagType(reader, module);
                module.Imports.Add(new WasmImportDescriptor(moduleName, name, tag));
                module.Tags.Add(tag);
                module.ImportedTags++;
                break;
            default:
                throw WasmReader.Malformed("malformed import kind", kindOffset);
        }
    }

    /// <summary>A tag type: the exception attribute (0) and a function type index whose results must be empty.</summary>
    private static WasmTagType ReadTagType(WasmReader reader, ModuleInfo module)
    {
        var attributeOffset = reader.Position;
        if (reader.Byte() != 0)
        {
            throw WasmReader.Malformed("malformed tag attribute", attributeOffset);
        }

        var typeOffset = reader.Position;
        var index = reader.U32();
        if (index >= module.Types.Count)
        {
            throw WasmReader.Invalid("unknown type", typeOffset);
        }

        var type = module.Types[(int)index];
        return type.Results.Count == 0 ? new WasmTagType(type) : throw WasmReader.Invalid("non-empty tag result type", typeOffset);
    }

    private static WasmTableType ReadTableType(WasmReader reader)
    {
        if (reader.Peek() == 0x40)
        {
            throw WasmReader.Unsupported("GC", reader.Position);
        }

        var type = reader.ReferenceType();
        return new WasmTableType(type, ReadLimits(reader, false, out _));
    }

    private static WasmMemoryType ReadMemoryType(WasmReader reader)
    {
        var limits = ReadLimits(reader, true, out var shared);
        return new WasmMemoryType(limits, shared);
    }

    private static WasmLimits ReadLimits(WasmReader reader, bool memory, out bool shared)
    {
        var offset = reader.Position;
        var flags = reader.Byte();
        shared = false;
        if (memory && flags is 2 or 3)
        {
            throw WasmReader.Unsupported("threads (shared memory)", offset);
        }

        if (memory && flags is >= 4 and <= 7)
        {
            throw WasmReader.Unsupported("memory64", offset);
        }

        if (flags > 1)
        {
            throw WasmReader.Malformed("integer too large", offset);
        }

        var minimum = reader.U32();
        return flags == 1 ? new WasmLimits(minimum, reader.U32()) : new WasmLimits(minimum);
    }

    private static WasmGlobalType ReadGlobalType(WasmReader reader)
    {
        var type = reader.ValueType();
        var offset = reader.Position;
        return reader.Byte() switch
        {
            0 => new WasmGlobalType(type, false),
            1 => new WasmGlobalType(type, true),
            _ => throw WasmReader.Malformed("malformed mutability", offset),
        };
    }

    public static ConstExpr ReadConstExpr(WasmReader reader)
    {
        var offset = reader.Position;
        var opcode = reader.Byte();
        ConstExpr expr = opcode switch
        {
            0x41 => new ConstExpr(opcode, reader.S32(), 0, WasmValueType.I32, offset),
            0x42 => new ConstExpr(opcode, reader.S64(), 0, WasmValueType.I64, offset),
            0x43 => new ConstExpr(opcode, reader.F32Bits(), 0, WasmValueType.F32, offset),
            0x44 => new ConstExpr(opcode, reader.F64Bits(), 0, WasmValueType.F64, offset),
            0xD0 => new ConstExpr(opcode, 0, 0, reader.HeapType(), offset),
            0xD2 => new ConstExpr(opcode, 0, reader.U32(), WasmValueType.FuncRef, offset),
            0x23 => new ConstExpr(opcode, 0, reader.U32(), default, offset),
            0xFD => ReadV128Const(reader, offset),
            0x0B => throw WasmReader.Invalid("type mismatch", offset),
            _ => throw WasmReader.Invalid("constant expression required", offset),
        };
        var endOffset = reader.Position;
        if (reader.Byte() != 0x0B)
        {
            throw WasmReader.Invalid("constant expression required", endOffset);
        }

        return expr;
    }

    /// <summary>v128.const in a constant expression: the sub-opcode 12 and its 16 bytes.</summary>
    private static ConstExpr ReadV128Const(WasmReader reader, int offset)
    {
        if (reader.U32() != 12)
        {
            throw WasmReader.Invalid("constant expression required", offset);
        }

        long low = 0, high = 0;
        for (var i = 0; i < 8; i++)
        {
            low |= (long)reader.Byte() << (8 * i);
        }

        for (var i = 0; i < 8; i++)
        {
            high |= (long)reader.Byte() << (8 * i);
        }

        return new ConstExpr(0xFD, low, 0, WasmValueType.V128, offset, high);
    }

    private static ElementSegment ReadElementSegment(WasmReader reader)
    {
        var position = reader.Position;
        var flags = reader.U32();
        if (flags > 7)
        {
            throw WasmReader.Malformed("malformed elements segment kind", position);
        }

        var mode = (flags & 1) == 0 ? SegmentMode.Active : (flags & 2) == 0 ? SegmentMode.Passive : SegmentMode.Declarative;
        var table = 0u;
        var offset = default(ConstExpr);
        if (mode == SegmentMode.Active)
        {
            if ((flags & 2) != 0)
            {
                table = reader.U32();
            }

            offset = ReadConstExpr(reader);
        }

        var usesExpressions = (flags & 4) != 0;
        var type = WasmValueType.FuncRef;
        if ((flags & 3) != 0)
        {
            if (usesExpressions)
            {
                type = reader.ReferenceType();
            }
            else
            {
                var kindOffset = reader.Position;
                if (reader.Byte() != 0)
                {
                    throw WasmReader.Malformed("malformed element kind", kindOffset);
                }
            }
        }

        var items = new List<ConstExpr>();
        ReadVector(reader, () =>
        {
            var itemOffset = reader.Position;
            items.Add(usesExpressions ? ReadConstExpr(reader) : new ConstExpr(0xD2, 0, reader.U32(), WasmValueType.FuncRef, itemOffset));
        });
        return new ElementSegment(mode, table, offset, type, [.. items], position);
    }

    private static DataSegment ReadDataSegment(WasmReader reader)
    {
        var position = reader.Position;
        var flags = reader.U32();
        return flags switch
        {
            0 => new DataSegment(SegmentMode.Active, 0, ReadConstExpr(reader), reader.Slice(reader.U32()), position),
            1 => new DataSegment(SegmentMode.Passive, 0, default, reader.Slice(reader.U32()), position),
            2 => new DataSegment(SegmentMode.Active, reader.U32(), ReadConstExpr(reader), reader.Slice(reader.U32()), position),
            _ => throw WasmReader.Malformed("malformed data segment kind", position),
        };
    }

    private static FunctionBody ReadBody(WasmReader reader)
    {
        var sizeOffset = reader.Position;
        var size = reader.U32();
        if (size > (uint)(reader.End - reader.Position))
        {
            throw WasmReader.Malformed("unexpected end", sizeOffset);
        }

        var end = reader.Position + (int)size;
        var body = new WasmReader(reader.Bytes, reader.Position, end);
        var locals = new List<WasmValueType>();
        var groups = body.U32();
        ulong total = 0;
        for (var i = 0u; i < groups; i++)
        {
            var countOffset = body.Position;
            var count = body.U32();
            total += count;
            if (total > 50000)
            {
                throw WasmReader.Malformed("too many locals", countOffset);
            }

            var type = body.ValueType();
            for (var j = 0u; j < count; j++)
            {
                locals.Add(type);
            }
        }

        reader.Position = end;
        return new FunctionBody([.. locals], body.Position, end);
    }
}
