using System.Text;

namespace ManagedWebEngine.Wasm.Text;

internal sealed class ByteWriter
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public byte[] ToArray() => [.. _bytes];

    public void Byte(byte value) => _bytes.Add(value);

    public void Bytes(IEnumerable<byte> value) => _bytes.AddRange(value);

    public void U32(uint value) => U64(value);

    public void U64(ulong value)
    {
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
            {
                b |= 0x80;
            }

            _bytes.Add(b);
        }
        while (value != 0);
    }

    public void S64(long value)
    {
        while (true)
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if ((value == 0 && (b & 0x40) == 0) || (value == -1 && (b & 0x40) != 0))
            {
                _bytes.Add(b);
                return;
            }

            _bytes.Add((byte)(b | 0x80));
        }
    }

    public void Name(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        U32((uint)bytes.Length);
        Bytes(bytes);
    }

    public void HeapType(int heapType)
    {
        if (heapType < 0)
        {
            Byte((byte)-heapType);
        }
        else
        {
            S64(heapType);
        }
    }

    public void ValType(ValType type)
    {
        if (type.IsRef)
        {
            // (ref null <abstract>) has a one-byte shorthand.
            if (type.Code == 0x63 && type.HeapType < 0)
            {
                Byte((byte)-type.HeapType);
                return;
            }

            Byte(type.Code);
            HeapType(type.HeapType);
            return;
        }

        Byte(type.Code);
    }
}

/// <summary>Writes a parsed module in the WebAssembly binary format.</summary>
public static class WasmEncoder
{
    public static byte[] Encode(WasmModule module)
    {
        var w = new ByteWriter();
        w.Bytes([0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00]);
        Section(w, 1, module.Types.Count, s =>
        {
            foreach (var group in module.Types)
            {
                if (group.Types.Count != 1)
                {
                    s.Byte(0x4E);
                    s.U32((uint)group.Types.Count);
                }

                foreach (var sub in group.Types)
                {
                    WriteSubType(s, sub);
                }
            }
        });
        Section(w, 2, module.Imports.Count, s =>
        {
            foreach (var import in module.Imports)
            {
                s.Name(import.Module);
                s.Name(import.Name);
                s.Byte((byte)import.Kind);
                switch (import.Description)
                {
                    case uint typeIndex when import.Kind == ExternalKind.Tag:
                        s.Byte(0);
                        s.U32(typeIndex);
                        break;
                    case uint typeIndex:
                        s.U32(typeIndex);
                        break;
                    case TableType table:
                        WriteTableType(s, table);
                        break;
                    case Limits memory:
                        WriteLimits(s, memory);
                        break;
                    case GlobalType global:
                        s.ValType(global.Type);
                        s.Byte(global.Mutable ? (byte)1 : (byte)0);
                        break;
                }
            }
        });
        Section(w, 3, module.Functions.Count, s =>
        {
            foreach (var function in module.Functions)
            {
                s.U32(function.TypeIndex);
            }
        });
        Section(w, 4, module.Tables.Count, s =>
        {
            foreach (var table in module.Tables)
            {
                if (table.Init is { } init)
                {
                    s.Byte(0x40);
                    s.Byte(0x00);
                    WriteTableType(s, table.Type);
                    WriteExpression(s, init);
                }
                else
                {
                    WriteTableType(s, table.Type);
                }
            }
        });
        Section(w, 5, module.Memories.Count, s =>
        {
            foreach (var memory in module.Memories)
            {
                WriteLimits(s, memory);
            }
        });
        Section(w, 13, module.Tags.Count, s =>
        {
            foreach (var tag in module.Tags)
            {
                s.Byte(0);
                s.U32(tag);
            }
        });
        Section(w, 6, module.Globals.Count, s =>
        {
            foreach (var global in module.Globals)
            {
                s.ValType(global.Type.Type);
                s.Byte(global.Type.Mutable ? (byte)1 : (byte)0);
                WriteExpression(s, global.Init);
            }
        });
        Section(w, 7, module.Exports.Count, s =>
        {
            foreach (var export in module.Exports)
            {
                s.Name(export.Name);
                s.Byte((byte)export.Kind);
                s.U32(export.Index);
            }
        });
        if (module.Start is { } start)
        {
            Section(w, 8, 1, s => s.U32(start), withCount: false);
        }

        Section(w, 9, module.Elements.Count, s =>
        {
            foreach (var segment in module.Elements)
            {
                WriteElement(s, segment);
            }
        });
        // Code that names a data segment needs the data count section, also without segments: then the validator reports
        // the unknown data segment, as the text module's own validation does.
        if (UsesDataIndices(module))
        {
            Section(w, 12, 1, s => s.U32((uint)module.Data.Count), withCount: false);
        }

        Section(w, 10, module.Functions.Count, s =>
        {
            foreach (var function in module.Functions)
            {
                var body = new ByteWriter();
                var groups = new List<(uint Count, ValType Type)>();
                foreach (var local in function.Locals)
                {
                    if (groups.Count > 0 && groups[^1].Type == local)
                    {
                        groups[^1] = (groups[^1].Count + 1, local);
                    }
                    else
                    {
                        groups.Add((1, local));
                    }
                }

                body.U32((uint)groups.Count);
                foreach (var (count, type) in groups)
                {
                    body.U32(count);
                    body.ValType(type);
                }

                WriteExpression(body, function.Body);
                s.U32((uint)body.Length);
                s.Bytes(body.ToArray());
            }
        });
        Section(w, 11, module.Data.Count, s =>
        {
            foreach (var data in module.Data)
            {
                switch (data.Mode)
                {
                    case SegmentMode.Passive:
                        s.Byte(1);
                        break;
                    case SegmentMode.Active when data.Memory == 0:
                        s.Byte(0);
                        WriteExpression(s, data.Offset!);
                        break;
                    default:
                        s.Byte(2);
                        s.U32(data.Memory);
                        WriteExpression(s, data.Offset!);
                        break;
                }

                s.U32((uint)data.Bytes.Length);
                s.Bytes(data.Bytes);
            }
        });
        return w.ToArray();
    }

    private static bool UsesDataIndices(WasmModule module) =>
        module.Functions.Any(f => f.Body.Instructions.Any(i =>
            i.Name is "memory.init" or "data.drop" or "array.new_data" or "array.init_data"));

    private static void Section(ByteWriter w, byte id, int count, Action<ByteWriter> content, bool withCount = true)
    {
        if (withCount && count == 0)
        {
            return;
        }

        var s = new ByteWriter();
        if (withCount)
        {
            s.U32((uint)count);
        }

        content(s);
        w.Byte(id);
        w.U32((uint)s.Length);
        w.Bytes(s.ToArray());
    }

    private static void WriteSubType(ByteWriter s, SubType sub)
    {
        if (!sub.Final || sub.Supertypes.Count > 0)
        {
            s.Byte(sub.Final ? (byte)0x4F : (byte)0x50);
            s.U32((uint)sub.Supertypes.Count);
            foreach (var super in sub.Supertypes)
            {
                s.U32((uint)super);
            }
        }

        switch (sub.Composite)
        {
            case FuncType func:
                s.Byte(0x60);
                s.U32((uint)func.Params.Count);
                foreach (var p in func.Params)
                {
                    s.ValType(p);
                }

                s.U32((uint)func.Results.Count);
                foreach (var r in func.Results)
                {
                    s.ValType(r);
                }
                break;
            case StructType structType:
                s.Byte(0x5F);
                s.U32((uint)structType.Fields.Count);
                foreach (var field in structType.Fields)
                {
                    WriteField(s, field);
                }
                break;
            case ArrayType array:
                s.Byte(0x5E);
                WriteField(s, array.Element);
                break;
        }
    }

    private static void WriteField(ByteWriter s, FieldType field)
    {
        s.ValType(field.Storage);
        s.Byte(field.Mutable ? (byte)1 : (byte)0);
    }

    private static void WriteLimits(ByteWriter s, Limits limits)
    {
        var flags = (byte)((limits.Max.HasValue ? 1 : 0) | (limits.Shared ? 2 : 0) | (limits.Is64 ? 4 : 0));
        s.Byte(flags);
        s.U64(limits.Min);
        if (limits.Max is { } max)
        {
            s.U64(max);
        }
    }

    private static void WriteTableType(ByteWriter s, TableType table)
    {
        s.ValType(table.Element);
        WriteLimits(s, table.Limits);
    }

    private static void WriteElement(ByteWriter s, ElementSegment segment)
    {
        var funcIndices = segment.Init.All(e => e.Instructions is [{ Name: "ref.func" }]);
        var nonNullFunc = segment.Type == ValType.Ref(false, -0x70);
        var nullableFunc = segment.Type == ValType.Ref(true, -0x70);
        if (nonNullFunc && funcIndices)
        {
            switch (segment.Mode)
            {
                case SegmentMode.Active when segment.Table == 0:
                    s.Byte(0);
                    WriteExpression(s, segment.Offset!);
                    break;
                case SegmentMode.Passive:
                    s.Byte(1);
                    s.Byte(0);
                    break;
                case SegmentMode.Active:
                    s.Byte(2);
                    s.U32(segment.Table);
                    WriteExpression(s, segment.Offset!);
                    s.Byte(0);
                    break;
                default:
                    s.Byte(3);
                    s.Byte(0);
                    break;
            }

            s.U32((uint)segment.Init.Count);
            foreach (var e in segment.Init)
            {
                e.Instructions[0].Immediates[0].Write(s);
            }

            return;
        }

        switch (segment.Mode)
        {
            case SegmentMode.Active when segment.Table == 0 && nullableFunc:
                s.Byte(4);
                WriteExpression(s, segment.Offset!);
                break;
            case SegmentMode.Passive:
                s.Byte(5);
                s.ValType(segment.Type);
                break;
            case SegmentMode.Active:
                s.Byte(6);
                s.U32(segment.Table);
                WriteExpression(s, segment.Offset!);
                s.ValType(segment.Type);
                break;
            default:
                s.Byte(7);
                s.ValType(segment.Type);
                break;
        }

        s.U32((uint)segment.Init.Count);
        foreach (var e in segment.Init)
        {
            WriteExpression(s, e);
        }
    }

    internal static void WriteExpression(ByteWriter s, Expression expression)
    {
        foreach (var instruction in expression.Instructions)
        {
            WriteInstruction(s, instruction);
        }

        s.Byte(0x0B);
    }

    internal static void WriteInstruction(ByteWriter s, Instruction instruction)
    {
        s.Bytes(instruction.Opcode);
        foreach (var immediate in instruction.Immediates)
        {
            immediate.Write(s);
        }
    }
}
