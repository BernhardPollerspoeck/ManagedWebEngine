namespace ManagedWebEngine.Wasm.Text;

/// <summary>A value, storage or reference type. Code is the binary type code; for a reference type with a heap type
/// (0x63 nullable, 0x64 non-null) HeapType is a type index (>= 0) or the negated abstract heap type byte.</summary>
public readonly record struct ValType(byte Code, int HeapType = 0)
{
    public static readonly ValType I32 = new(0x7F);
    public static readonly ValType I64 = new(0x7E);
    public static readonly ValType F32 = new(0x7D);
    public static readonly ValType F64 = new(0x7C);
    public static readonly ValType V128 = new(0x7B);

    public static ValType Ref(bool nullable, int heapType) => new(nullable ? (byte)0x63 : (byte)0x64, heapType);

    public bool IsRef => Code is 0x63 or 0x64;
}

/// <summary>A field of a struct or the element of an array.</summary>
public readonly record struct FieldType(ValType Storage, bool Mutable);

public abstract record CompositeType;

public sealed record FuncType(IReadOnlyList<ValType> Params, IReadOnlyList<ValType> Results) : CompositeType
{
    public bool Equals(FuncType? other) =>
        other is not null && Params.SequenceEqual(other.Params) && Results.SequenceEqual(other.Results);

    public override int GetHashCode() => HashCode.Combine(Params.Count, Results.Count);
}

public sealed record StructType(IReadOnlyList<FieldType> Fields) : CompositeType;

public sealed record ArrayType(FieldType Element) : CompositeType;

/// <summary>A type definition: a composite type with its finality and supertypes.</summary>
public sealed record SubType(bool Final, IReadOnlyList<int> Supertypes, CompositeType Composite);

/// <summary>A recursion group; Explicit is false for a type defined outside (rec ...).</summary>
public sealed record RecGroup(IReadOnlyList<SubType> Types, bool Explicit);

public readonly record struct Limits(ulong Min, ulong? Max, bool Shared = false, bool Is64 = false);

public sealed record TableType(ValType Element, Limits Limits);

public sealed record GlobalType(ValType Type, bool Mutable);

public enum ExternalKind : byte { Func = 0, Table = 1, Memory = 2, Global = 3, Tag = 4 }

/// <summary>An import: Description is a type index (func, tag), a TableType, a Limits (memory) or a GlobalType.</summary>
public sealed record Import(string Module, string Name, ExternalKind Kind, object Description);

public sealed record Export(string Name, ExternalKind Kind, uint Index);

public sealed record Function(uint TypeIndex, IReadOnlyList<ValType> Locals, Expression Body);

public sealed record Table(TableType Type, Expression? Init);

public sealed record Global(GlobalType Type, Expression Init);

public enum SegmentMode { Active, Passive, Declarative }

/// <summary>An element segment; Init holds one constant expression per element.</summary>
public sealed record ElementSegment(SegmentMode Mode, uint Table, Expression? Offset, ValType Type, IReadOnlyList<Expression> Init);

public sealed record DataSegment(SegmentMode Mode, uint Memory, Expression? Offset, byte[] Bytes);

/// <summary>An instruction sequence (without the final end), as resolved instructions.</summary>
public sealed record Expression(IReadOnlyList<Instruction> Instructions);

/// <summary>An instruction: its opcode bytes (prefix and LEB-encoded sub-opcode included) and its immediates.</summary>
public sealed record Instruction(string Name, byte[] Opcode, IReadOnlyList<Immediate> Immediates);

/// <summary>An immediate operand of an instruction, which writes itself in the binary format.</summary>
public abstract record Immediate
{
    internal abstract void Write(ByteWriter writer);
}

public sealed record U32Immediate(uint Value) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.U32(Value);
}

public sealed record ByteImmediate(byte Value) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.Byte(Value);
}

public sealed record S32Immediate(int Value) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.S64(Value);
}

public sealed record S64Immediate(long Value) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.S64(Value);
}

public sealed record F32Immediate(uint Bits) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.Bytes(BitConverter.GetBytes(Bits));
}

public sealed record F64Immediate(ulong Bits) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.Bytes(BitConverter.GetBytes(Bits));
}

public sealed record BytesImmediate(byte[] Value) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.Bytes(Value);
}

/// <summary>A memory argument; the memory index is written only when it is not 0 (flag bit 6).</summary>
public sealed record MemArgImmediate(uint AlignLog2, uint Memory, ulong Offset) : Immediate
{
    internal override void Write(ByteWriter writer)
    {
        if (Memory != 0)
        {
            writer.U32(AlignLog2 | 0x40);
            writer.U32(Memory);
        }
        else
        {
            writer.U32(AlignLog2);
        }

        writer.U64(Offset);
    }
}

/// <summary>A block type: empty, one value type or a type index (s33).</summary>
public sealed record BlockTypeImmediate(ValType? Type, int? TypeIndex) : Immediate
{
    internal override void Write(ByteWriter writer)
    {
        if (TypeIndex is { } index)
        {
            writer.S64(index);
        }
        else if (Type is { } type)
        {
            writer.ValType(type);
        }
        else
        {
            writer.Byte(0x40);
        }
    }
}

public sealed record HeapTypeImmediate(int HeapType) : Immediate
{
    internal override void Write(ByteWriter writer) => writer.HeapType(HeapType);
}

public sealed record ValTypesImmediate(IReadOnlyList<ValType> Types) : Immediate
{
    internal override void Write(ByteWriter writer)
    {
        writer.U32((uint)Types.Count);
        foreach (var type in Types)
        {
            writer.ValType(type);
        }
    }
}

public sealed record LabelsImmediate(IReadOnlyList<uint> Labels, uint Default) : Immediate
{
    internal override void Write(ByteWriter writer)
    {
        writer.U32((uint)Labels.Count);
        foreach (var label in Labels)
        {
            writer.U32(label);
        }

        writer.U32(Default);
    }
}

/// <summary>A catch clause of try_table: kind 0 catch, 1 catch_ref, 2 catch_all, 3 catch_all_ref.</summary>
public sealed record Catch(byte Kind, uint Tag, uint Label);

public sealed record CatchesImmediate(IReadOnlyList<Catch> Catches) : Immediate
{
    internal override void Write(ByteWriter writer)
    {
        writer.U32((uint)Catches.Count);
        foreach (var c in Catches)
        {
            writer.Byte(c.Kind);
            if (c.Kind < 2)
            {
                writer.U32(c.Tag);
            }

            writer.U32(c.Label);
        }
    }
}

/// <summary>A parsed module, ready for the binary encoder. Index spaces put the imports first.</summary>
public sealed class WasmModule
{
    public List<RecGroup> Types { get; } = [];
    public List<Import> Imports { get; } = [];
    public List<Function> Functions { get; } = [];
    public List<Table> Tables { get; } = [];
    public List<Limits> Memories { get; } = [];
    public List<uint> Tags { get; } = [];
    public List<Global> Globals { get; } = [];
    public List<Export> Exports { get; } = [];
    public uint? Start { get; set; }
    public List<ElementSegment> Elements { get; } = [];
    public List<DataSegment> Data { get; } = [];

    /// <summary>The type definitions flattened over the recursion groups, by type index.</summary>
    public IEnumerable<SubType> AllTypes => Types.SelectMany(g => g.Types);
}
