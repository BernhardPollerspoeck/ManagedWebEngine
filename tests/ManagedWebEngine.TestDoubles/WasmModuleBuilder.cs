using System.Text;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// Builds a WebAssembly module in the binary format in code, so the tests need no binary fixtures. Indices returned are
/// those of the module's index spaces (imports first). Function bodies are <see cref="WasmCode"/> without the final end,
/// which the builder appends.
/// </summary>
public sealed class WasmModuleBuilder
{
    private readonly List<WasmFunctionType> _types = [];
    private readonly List<byte[]> _imports = [];
    private readonly List<int> _functionTypes = [];
    private readonly List<byte[]> _bodies = [];
    private readonly List<byte[]> _tables = [];
    private readonly List<byte[]> _memories = [];
    private readonly List<byte[]> _globals = [];
    private readonly List<byte[]> _tags = [];
    private readonly List<byte[]> _exports = [];
    private readonly List<byte[]> _elements = [];
    private readonly List<byte[]> _data = [];
    private readonly List<(string Name, byte[] Contents)> _custom = [];
    private int _importedFunctions;
    private int _importedTables;
    private int _importedMemories;
    private int _importedGlobals;
    private int _importedTags;
    private int? _start;

    /// <summary>Writes the data count section (needed by memory.init and data.drop); on by default when there are data segments.</summary>
    public bool? WriteDataCount { get; set; }

    public int AddType(WasmFunctionType type)
    {
        var index = _types.IndexOf(type);
        if (index >= 0)
        {
            return index;
        }

        _types.Add(type);
        return _types.Count - 1;
    }

    /// <summary>The type at a type index (types that name other types by index are added in order with <see cref="AddType"/>).</summary>
    public WasmFunctionType TypeAt(int index) => _types[index];

    public int ImportFunction(string module, string name, WasmFunctionType type)
    {
        _imports.Add([.. Name(module), .. Name(name), 0, .. U32((uint)AddType(type))]);
        return _importedFunctions++;
    }

    public int ImportTable(string module, string name, WasmTableType type)
    {
        _imports.Add([.. Name(module), .. Name(name), 1, .. TableType(type)]);
        return _importedTables++;
    }

    public int ImportMemory(string module, string name, WasmMemoryType type)
    {
        _imports.Add([.. Name(module), .. Name(name), 2, .. MemoryLimits(type)]);
        return _importedMemories++;
    }

    public int ImportGlobal(string module, string name, WasmGlobalType type)
    {
        _imports.Add([.. Name(module), .. Name(name), 3, .. ValueType(type.ValueType), (byte)(type.Mutable ? 1 : 0)]);
        return _importedGlobals++;
    }

    public int ImportTag(string module, string name, WasmFunctionType type)
    {
        _imports.Add([.. Name(module), .. Name(name), 4, 0, .. U32((uint)AddType(type))]);
        return _importedTags++;
    }

    /// <summary>Adds an exception tag whose payload is the type's parameters.</summary>
    public int AddTag(WasmFunctionType type)
    {
        _tags.Add([0, .. U32((uint)AddType(type))]);
        return _importedTags + _tags.Count - 1;
    }

    public int AddFunction(WasmFunctionType type, WasmCode body, params WasmValueType[] locals)
    {
        _functionTypes.Add(AddType(type));
        var code = new List<byte>(U32((uint)locals.Length));
        foreach (var local in locals)
        {
            code.AddRange([1, .. ValueType(local)]);
        }

        code.AddRange(body.ToArray());
        code.Add(0x0B);
        _bodies.Add([.. U32((uint)code.Count), .. code]);
        return _importedFunctions + _functionTypes.Count - 1;
    }

    /// <summary>Adds a function and exports it under <paramref name="name"/>.</summary>
    public int AddExportedFunction(string name, WasmFunctionType type, WasmCode body, params WasmValueType[] locals)
    {
        var index = AddFunction(type, body, locals);
        Export(name, WasmExternKind.Function, index);
        return index;
    }

    public int AddTable(WasmTableType type)
    {
        _tables.Add(TableType(type));
        return _importedTables + _tables.Count - 1;
    }

    /// <summary>Adds a table whose elements start as the value of <paramref name="init"/> (a constant expression without its end).</summary>
    public int AddTable(WasmTableType type, WasmCode init)
    {
        _tables.Add([0x40, 0x00, .. TableType(type), .. init.ToArray(), 0x0B]);
        return _importedTables + _tables.Count - 1;
    }

    public int AddMemory(WasmMemoryType type)
    {
        _memories.Add(MemoryLimits(type));
        return _importedMemories + _memories.Count - 1;
    }

    /// <summary>Adds a global; <paramref name="init"/> is the constant expression without its end.</summary>
    public int AddGlobal(WasmGlobalType type, WasmCode init)
    {
        _globals.Add([.. ValueType(type.ValueType), (byte)(type.Mutable ? 1 : 0), .. init.ToArray(), 0x0B]);
        return _importedGlobals + _globals.Count - 1;
    }

    public void Export(string name, WasmExternKind kind, int index) => _exports.Add([.. Name(name), (byte)kind, .. U32((uint)index)]);

    public void SetStart(int function) => _start = function;

    /// <summary>An active element segment of function indices at the constant offset.</summary>
    public void AddActiveElements(int table, int offset, params int[] functions)
    {
        byte[] offsetExpr = [0x41, .. S64(offset), 0x0B];
        _elements.Add(table == 0
            ? [0, .. offsetExpr, .. Vector(functions)]
            : [2, .. U32((uint)table), .. offsetExpr, 0, .. Vector(functions)]);
    }

    public void AddPassiveElements(params int[] functions) => _elements.Add([1, 0, .. Vector(functions)]);

    public void AddDeclarativeElements(params int[] functions) => _elements.Add([3, 0, .. Vector(functions)]);

    /// <summary>A passive segment of element expressions (each without its end) of the reference type.</summary>
    public void AddPassiveElementExpressions(WasmValueType type, params WasmCode[] items)
    {
        var bytes = new List<byte> { 5 };
        bytes.AddRange(ValueType(type));
        bytes.AddRange(U32((uint)items.Length));
        foreach (var item in items)
        {
            bytes.AddRange(item.ToArray());
            bytes.Add(0x0B);
        }

        _elements.Add([.. bytes]);
    }

    public void AddActiveData(int offset, byte[] bytes) => _data.Add([0, 0x41, .. S64(offset), 0x0B, .. U32((uint)bytes.Length), .. bytes]);

    public void AddPassiveData(byte[] bytes) => _data.Add([1, .. U32((uint)bytes.Length), .. bytes]);

    public void AddCustomSection(string name, byte[] contents) => _custom.Add((name, contents));

    public byte[] Build()
    {
        var module = new List<byte> { 0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00 };
        foreach (var (name, contents) in _custom)
        {
            Section(module, 0, [.. Name(name), .. contents]);
        }

        if (_types.Count > 0)
        {
            Section(module, 1, Vector(_types.Select(FunctionType)));
        }

        Optional(module, 2, _imports);
        if (_functionTypes.Count > 0)
        {
            Section(module, 3, Vector(_functionTypes.Select(t => U32((uint)t))));
        }

        Optional(module, 4, _tables);
        Optional(module, 5, _memories);
        Optional(module, 13, _tags);
        Optional(module, 6, _globals);
        Optional(module, 7, _exports);
        if (_start is { } start)
        {
            Section(module, 8, U32((uint)start));
        }

        Optional(module, 9, _elements);
        if (WriteDataCount ?? _data.Count > 0)
        {
            Section(module, 12, U32((uint)_data.Count));
        }

        if (_bodies.Count > 0)
        {
            Section(module, 10, Vector(_bodies));
        }

        Optional(module, 11, _data);
        return [.. module];
    }

    /// <summary>A value type's encoding; typed references ((ref $t), (ref null $t), (ref func), ...) take several bytes.</summary>
    public static byte[] ValueType(WasmValueType type) => type.Kind switch
    {
        WasmValueKind.I32 => [0x7F],
        WasmValueKind.I64 => [0x7E],
        WasmValueKind.F32 => [0x7D],
        WasmValueKind.F64 => [0x7C],
        WasmValueKind.V128 => [0x7B],
        _ when type == WasmValueType.FuncRef => [0x70],
        _ when type == WasmValueType.ExternRef => [0x6F],
        _ when type == WasmValueType.ExnRef => [0x69],
        _ => [type.Nullable ? (byte)0x63 : (byte)0x64, .. HeapType(type.Heap)],
    };

    /// <summary>A heap type's encoding: func, extern, exn or a type index (s33).</summary>
    public static byte[] HeapType(WasmHeapType heap) => heap.Kind switch
    {
        WasmHeapKind.Func => [0x70],
        WasmHeapKind.Extern => [0x6F],
        WasmHeapKind.Exn => [0x69],
        WasmHeapKind.Concrete => S64(heap.TypeIndex),
        _ => throw new NotSupportedException($"The builder writes no heap type {heap}."),
    };

    public static byte[] U32(uint value)
    {
        var bytes = new List<byte>();
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(b | 0x80) : b);
        }
        while (value != 0);
        return [.. bytes];
    }

    public static byte[] S64(long value)
    {
        var bytes = new List<byte>();
        while (true)
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if ((value == 0 && (b & 0x40) == 0) || (value == -1 && (b & 0x40) != 0))
            {
                bytes.Add(b);
                return [.. bytes];
            }

            bytes.Add((byte)(b | 0x80));
        }
    }

    public static byte[] Name(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        return [.. U32((uint)bytes.Length), .. bytes];
    }

    private static byte[] FunctionType(WasmFunctionType type) =>
        [0x60, .. U32((uint)type.Parameters.Count), .. type.Parameters.SelectMany(ValueType), .. U32((uint)type.Results.Count), .. type.Results.SelectMany(ValueType)];

    private static byte[] TableType(WasmTableType type) => [.. ValueType(type.ElementType), .. Limits(type.Limits)];

    private static byte[] Limits(WasmLimits limits) => limits.Maximum is { } maximum
        ? [1, .. U32((uint)limits.Minimum), .. U32((uint)maximum)]
        : [0, .. U32((uint)limits.Minimum)];

    // A shared memory (threads) sets bit 1 of the limits' flags.
    private static byte[] MemoryLimits(WasmMemoryType type) =>
        type.Shared ? [(byte)(Limits(type.Limits)[0] | 2), .. Limits(type.Limits)[1..]] : Limits(type.Limits);

    private static byte[] Vector(IEnumerable<int> items) => Vector(items.Select(i => U32((uint)i)));

    private static byte[] Vector(IEnumerable<byte[]> items)
    {
        var list = items.ToList();
        return [.. U32((uint)list.Count), .. list.SelectMany(i => i)];
    }

    private static void Optional(List<byte> module, byte id, List<byte[]> items)
    {
        if (items.Count > 0)
        {
            Section(module, id, Vector(items));
        }
    }

    private static void Section(List<byte> module, byte id, byte[] contents)
    {
        module.Add(id);
        module.AddRange(U32((uint)contents.Length));
        module.AddRange(contents);
    }
}

/// <summary>A function body or constant expression as bytes, with the common instructions by name.</summary>
public sealed class WasmCode
{
    private readonly List<byte> _bytes = [];

    public byte[] ToArray() => [.. _bytes];

    /// <summary>Raw bytes: an opcode and its immediates.</summary>
    public WasmCode Op(params byte[] bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    public WasmCode U32(uint value) => Op(WasmModuleBuilder.U32(value));

    public WasmCode I32Const(int value) => Op(0x41).Op(WasmModuleBuilder.S64(value));

    public WasmCode I64Const(long value) => Op(0x42).Op(WasmModuleBuilder.S64(value));

    public WasmCode F32Const(float value) => Op(0x43).Op(BitConverter.GetBytes(value));

    public WasmCode F64Const(double value) => Op(0x44).Op(BitConverter.GetBytes(value));

    public WasmCode LocalGet(uint index) => Op(0x20).U32(index);

    public WasmCode LocalSet(uint index) => Op(0x21).U32(index);

    public WasmCode LocalTee(uint index) => Op(0x22).U32(index);

    public WasmCode GlobalGet(uint index) => Op(0x23).U32(index);

    public WasmCode GlobalSet(uint index) => Op(0x24).U32(index);

    public WasmCode Call(int function) => Op(0x10).U32((uint)function);

    public WasmCode CallIndirect(int type, int table = 0) => Op(0x11).U32((uint)type).U32((uint)table);

    public WasmCode ReturnCall(int function) => Op(0x12).U32((uint)function);

    public WasmCode ReturnCallIndirect(int type, int table = 0) => Op(0x13).U32((uint)type).U32((uint)table);

    public WasmCode CallRef(int type) => Op(0x14).U32((uint)type);

    public WasmCode ReturnCallRef(int type) => Op(0x15).U32((uint)type);

    public WasmCode RefFunc(int function) => Op(0xD2).U32((uint)function);

    /// <summary>ref.null of a heap type (func, extern or a type index).</summary>
    public WasmCode RefNull(WasmHeapType heap) => Op(0xD0).Op(WasmModuleBuilder.HeapType(heap));

    /// <summary>block, loop or if with an empty block type (0x40), a value type byte, or a type index.</summary>
    public WasmCode Block(byte blockType = 0x40) => Op(0x02, blockType);

    public WasmCode Loop(byte blockType = 0x40) => Op(0x03, blockType);

    public WasmCode If(byte blockType = 0x40) => Op(0x04, blockType);

    public WasmCode Else() => Op(0x05);

    public WasmCode End() => Op(0x0B);

    public WasmCode Br(uint depth) => Op(0x0C).U32(depth);

    public WasmCode BrIf(uint depth) => Op(0x0D).U32(depth);

    public WasmCode Return() => Op(0x0F);

    public WasmCode Throw(int tag) => Op(0x08).U32((uint)tag);

    public WasmCode ThrowRef() => Op(0x0A);

    /// <summary>try_table with a block type and its catch clauses (<see cref="Catch"/>, <see cref="CatchAll"/>, ...).</summary>
    public WasmCode TryTable(byte blockType, params byte[][] clauses)
    {
        Op(0x1F, blockType).U32((uint)clauses.Length);
        foreach (var clause in clauses)
        {
            Op(clause);
        }

        return this;
    }

    public static byte[] Catch(int tag, uint label) => [0x00, .. WasmModuleBuilder.U32((uint)tag), .. WasmModuleBuilder.U32(label)];

    public static byte[] CatchRef(int tag, uint label) => [0x01, .. WasmModuleBuilder.U32((uint)tag), .. WasmModuleBuilder.U32(label)];

    public static byte[] CatchAll(uint label) => [0x02, .. WasmModuleBuilder.U32(label)];

    public static byte[] CatchAllRef(uint label) => [0x03, .. WasmModuleBuilder.U32(label)];

    /// <summary>A load or store opcode with its alignment exponent and offset.</summary>
    public WasmCode Memory(byte opcode, uint align = 0, uint offset = 0) => Op(opcode).U32(align).U32(offset);

    /// <summary>A 0xFE-prefixed atomic memory instruction (threads) with its alignment exponent and offset.</summary>
    public WasmCode Atomic(uint sub, uint align, uint offset = 0) => Op(0xFE).U32(sub).U32(align).U32(offset);

    /// <summary>A 0xFC-prefixed instruction and its immediates.</summary>
    public WasmCode Prefixed(uint sub, params uint[] immediates)
    {
        Op(0xFC).U32(sub);
        foreach (var immediate in immediates)
        {
            U32(immediate);
        }

        return this;
    }
}
