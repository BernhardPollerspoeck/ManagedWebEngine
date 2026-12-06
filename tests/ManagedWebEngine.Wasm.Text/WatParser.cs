namespace ManagedWebEngine.Wasm.Text;

/// <summary>A position in the items of a list (or the top level).</summary>
internal sealed class Cursor(List<SNode> items, int position, int line)
{
    public List<SNode> Items { get; } = items;
    public int Position { get; set; } = position;
    public int Line { get; } = line;

    public bool AtEnd => Position >= Items.Count;

    public SNode? Peek(int ahead = 0) => Position + ahead < Items.Count ? Items[Position + ahead] : null;

    public SNode Next() => !AtEnd ? Items[Position++] : throw new WatException("unexpected end", LastLine);

    public int LastLine => Position < Items.Count ? Items[Position].Line : Items.Count > 0 ? Items[^1].Line : Line;

    public string? PeekKeyword(int ahead = 0) => Peek(ahead) is SAtom { Kind: AtomKind.Keyword } a ? a.Text : null;

    public SList? PeekList(string head) => Peek() is SList l && l.Head == head ? l : null;

    public string? TryId()
    {
        if (Peek() is SAtom { Kind: AtomKind.Id } a)
        {
            Position++;
            return a.Text;
        }

        return null;
    }

    public void ExpectEnd()
    {
        if (!AtEnd)
        {
            throw new WatException($"unexpected token {Describe(Peek()!)}", LastLine);
        }
    }

    public static Cursor Of(SList list, int skip = 1) => new(list.Items, skip, list.Line);

    public static string Describe(SNode node) => node is SAtom a ? a.ToString() : $"({(node as SList)!.Head}";
}

/// <summary>An index space with its identifiers.</summary>
internal sealed class Space(string kind)
{
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);

    public string Kind { get; } = kind;
    public int Count { get; private set; }

    public int Add(string? name, int line)
    {
        if (name != null && !_names.TryAdd(name, Count))
        {
            throw new WatException($"duplicate {Kind} ${name}", line);
        }

        return Count++;
    }

    public bool TryGet(string name, out int index) => _names.TryGetValue(name, out index);
}

/// <summary>Parses a module in the WebAssembly text format into a <see cref="WasmModule"/>.</summary>
public sealed class WatParser
{
    private readonly WasmModule _module = new();
    private readonly Space _types = new("type");
    private readonly Space _funcs = new("func");
    private readonly Space _tables = new("table");
    private readonly Space _memories = new("memory");
    private readonly Space _globals = new("global");
    private readonly Space _tags = new("tag");
    private readonly Space _elems = new("elem");
    private readonly Space _datas = new("data");
    private readonly List<SubType> _typeDefs = [];
    private readonly Dictionary<int, Space> _fieldNames = [];
    private readonly List<Action> _deferred = [];

    private WatParser()
    {
    }

    /// <summary>Parses a module: "(module ...)" or bare module fields.</summary>
    public static WasmModule Parse(string text)
    {
        var nodes = SExpressionReader.Read(text);
        if (nodes is [SList { Head: "module" } single])
        {
            var cursor = Cursor.Of(single);
            cursor.TryId();
            return ParseFields(cursor);
        }

        return ParseFields(new Cursor(nodes, 0, 1));
    }

    /// <summary>Parses a module and encodes it in the binary format.</summary>
    public static byte[] ParseToBinary(string text) => WasmEncoder.Encode(Parse(text));

    internal static WasmModule ParseFields(Cursor fields)
    {
        var parser = new WatParser();
        parser.Run(fields);
        return parser._module;
    }

    private void Run(Cursor fields)
    {
        var lists = new List<SList>();
        while (!fields.AtEnd)
        {
            if (fields.Next() is not SList list || list.Head == null)
            {
                throw new WatException("expected a module field", fields.LastLine);
            }

            lists.Add(list);
        }

        // Pass 1: the types, so every later reference can be resolved.
        foreach (var field in lists)
        {
            if (field.Head == "type")
            {
                _types.Add(Cursor.Of(field).TryId(), field.Line);
            }
            else if (field.Head == "rec")
            {
                var c = Cursor.Of(field);
                while (!c.AtEnd)
                {
                    if (c.Next() is not SList { Head: "type" } t)
                    {
                        throw new WatException("expected a type in rec", field.Line);
                    }

                    _types.Add(Cursor.Of(t).TryId(), t.Line);
                }
            }
        }

        foreach (var field in lists)
        {
            if (field.Head == "type")
            {
                _module.Types.Add(new RecGroup([ParseTypeDefinition(field)], false));
            }
            else if (field.Head == "rec")
            {
                var group = new List<SubType>();
                foreach (var t in field.Items.Skip(1))
                {
                    group.Add(ParseTypeDefinition((SList)t));
                }

                _module.Types.Add(new RecGroup(group, true));
            }
        }

        // Pass 2: the other fields' index spaces and signatures, in order.
        var sawDefinition = false;
        var functions = new List<(int Slot, SList Field, Cursor Body, List<string?> ParamNames, uint TypeIndex)>();
        foreach (var field in lists)
        {
            switch (field.Head)
            {
                case "type":
                case "rec":
                    break;
                case "import":
                    if (sawDefinition)
                    {
                        throw new WatException("import after definition", field.Line);
                    }

                    ParseImport(field);
                    break;
                case "func":
                case "table":
                case "memory":
                case "global":
                case "tag":
                    {
                        var c = Cursor.Of(field);
                        var id = c.TryId();
                        var exports = new List<string>();
                        while (c.PeekList("export") is { } e)
                        {
                            c.Next();
                            var ec = Cursor.Of(e);
                            exports.Add(ReadName(ec));
                            ec.ExpectEnd();
                        }

                        var kind = field.Head switch
                        {
                            "func" => ExternalKind.Func,
                            "table" => ExternalKind.Table,
                            "memory" => ExternalKind.Memory,
                            "global" => ExternalKind.Global,
                            _ => ExternalKind.Tag,
                        };
                        int index;
                        if (c.PeekList("import") is { } inlineImport)
                        {
                            if (sawDefinition)
                            {
                                throw new WatException("import after definition", field.Line);
                            }

                            c.Next();
                            var ic = Cursor.Of(inlineImport);
                            var module = ReadName(ic);
                            var name = ReadName(ic);
                            ic.ExpectEnd();
                            index = ParseImportDescription(kind, id, c, module, name, field.Line);
                            c.ExpectEnd();
                        }
                        else
                        {
                            sawDefinition = true;
                            index = ParseDefinition(kind, id, c, field, functions);
                        }

                        foreach (var export in exports)
                        {
                            _module.Exports.Add(new Export(export, kind, (uint)index));
                        }

                        break;
                    }
                case "export":
                    {
                        var c = Cursor.Of(field);
                        var name = ReadName(c);
                        var desc = c.Next() as SList ?? throw new WatException("expected an export description", field.Line);
                        var dc = Cursor.Of(desc);
                        var (kind, space) = desc.Head switch
                        {
                            "func" => (ExternalKind.Func, _funcs),
                            "table" => (ExternalKind.Table, _tables),
                            "memory" => (ExternalKind.Memory, _memories),
                            "global" => (ExternalKind.Global, _globals),
                            "tag" => (ExternalKind.Tag, _tags),
                            _ => throw new WatException($"unknown export kind {desc.Head}", desc.Line),
                        };
                        var slot = _module.Exports.Count;
                        _module.Exports.Add(null!);
                        _deferred.Add(() =>
                        {
                            _module.Exports[slot] = new Export(name, kind, ReadIndex(dc, space));
                            dc.ExpectEnd();
                        });
                        c.ExpectEnd();
                        break;
                    }
                case "start":
                    {
                        if (_module.Start != null)
                        {
                            throw new WatException("multiple start sections", field.Line);
                        }

                        var c = Cursor.Of(field);
                        _module.Start = 0;
                        _deferred.Add(() =>
                        {
                            _module.Start = ReadIndex(c, _funcs);
                            c.ExpectEnd();
                        });
                        break;
                    }
                case "elem":
                    ParseElem(field);
                    break;
                case "data":
                    ParseData(field);
                    break;
                default:
                    throw new WatException($"unknown module field {field.Head}", field.Line);
            }
        }

        // Pass 3: bodies and constant expressions, now that every name is known.
        foreach (var action in _deferred)
        {
            action();
        }

        foreach (var (_, _, body, paramNames, typeIndex) in functions)
        {
            _module.Functions.Add(ParseFunctionBody(body, paramNames, typeIndex));
        }
    }

    // ---- Types ----

    private SubType ParseTypeDefinition(SList field)
    {
        var c = Cursor.Of(field);
        c.TryId();
        var body = c.Next() as SList ?? throw new WatException("expected a type", field.Line);
        c.ExpectEnd();
        SubType sub;
        if (body.Head == "sub")
        {
            var sc = Cursor.Of(body);
            var final = false;
            if (sc.PeekKeyword() == "final")
            {
                sc.Next();
                final = true;
            }

            var supers = new List<int>();
            while (sc.Peek() is SAtom)
            {
                supers.Add((int)ReadIndex(sc, _types));
            }

            var comp = sc.Next() as SList ?? throw new WatException("expected a composite type", body.Line);
            sc.ExpectEnd();
            sub = new SubType(final, supers, ParseCompositeType(comp, _typeDefs.Count));
        }
        else
        {
            sub = new SubType(true, [], ParseCompositeType(body, _typeDefs.Count));
        }

        _typeDefs.Add(sub);
        return sub;
    }

    private CompositeType ParseCompositeType(SList list, int typeIndex)
    {
        var c = Cursor.Of(list);
        switch (list.Head)
        {
            case "func":
                {
                    var (parameters, results, _) = ParseSignature(c, allowNames: true);
                    c.ExpectEnd();
                    return new FuncType(parameters, results);
                }
            case "struct":
                {
                    var fields = new List<FieldType>();
                    var names = new Space("field");
                    _fieldNames[typeIndex] = names;
                    while (!c.AtEnd)
                    {
                        var f = c.Next() as SList;
                        if (f?.Head != "field")
                        {
                            throw new WatException("expected a field", list.Line);
                        }

                        var fc = Cursor.Of(f);
                        var id = fc.TryId();
                        if (id != null)
                        {
                            names.Add(id, f.Line);
                            fields.Add(ParseFieldType(fc));
                            fc.ExpectEnd();
                        }
                        else
                        {
                            while (!fc.AtEnd)
                            {
                                names.Add(null, f.Line);
                                fields.Add(ParseFieldType(fc));
                            }
                        }
                    }

                    return new StructType(fields);
                }
            case "array":
                {
                    var field = ParseFieldType(c);
                    c.ExpectEnd();
                    return new ArrayType(field);
                }
            default:
                throw new WatException($"unknown type {list.Head}", list.Line);
        }
    }

    private FieldType ParseFieldType(Cursor c)
    {
        if (c.PeekList("mut") is { } mut)
        {
            c.Next();
            var mc = Cursor.Of(mut);
            var storage = ParseStorageType(mc);
            mc.ExpectEnd();
            return new FieldType(storage, true);
        }

        return new FieldType(ParseStorageType(c), false);
    }

    private ValType ParseStorageType(Cursor c) => c.PeekKeyword() switch
    {
        "i8" => Take(c, new ValType(0x78)),
        "i16" => Take(c, new ValType(0x77)),
        _ => ParseValType(c),
    };

    private static ValType Take(Cursor c, ValType type)
    {
        c.Next();
        return type;
    }

    private static readonly Dictionary<string, int> AbstractHeapTypes = new(StringComparer.Ordinal)
    {
        ["func"] = 0x70, ["extern"] = 0x6F, ["any"] = 0x6E, ["eq"] = 0x6D, ["i31"] = 0x6C, ["struct"] = 0x6B,
        ["array"] = 0x6A, ["exn"] = 0x69, ["noexn"] = 0x74, ["nofunc"] = 0x73, ["noextern"] = 0x72, ["none"] = 0x71,
    };

    private static readonly Dictionary<string, int> RefShorthands = new(StringComparer.Ordinal)
    {
        ["funcref"] = 0x70, ["externref"] = 0x6F, ["anyref"] = 0x6E, ["eqref"] = 0x6D, ["i31ref"] = 0x6C,
        ["structref"] = 0x6B, ["arrayref"] = 0x6A, ["exnref"] = 0x69, ["nullexnref"] = 0x74, ["nullfuncref"] = 0x73,
        ["nullexternref"] = 0x72, ["nullref"] = 0x71,
    };

    internal ValType ParseValType(Cursor c)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Keyword } a)
        {
            switch (a.Text)
            {
                case "i32": return ValType.I32;
                case "i64": return ValType.I64;
                case "f32": return ValType.F32;
                case "f64": return ValType.F64;
                case "v128": return ValType.V128;
            }

            if (RefShorthands.TryGetValue(a.Text, out var shorthand))
            {
                return ValType.Ref(true, -shorthand);
            }
        }

        if (node is SList { Head: "ref" } r)
        {
            return ParseRefTypeList(r);
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a value type", node.Line);
    }

    private bool IsValTypeStart(SNode? node) =>
        node is SAtom { Kind: AtomKind.Keyword } a
            && (a.Text is "i32" or "i64" or "f32" or "f64" or "v128" || RefShorthands.ContainsKey(a.Text))
        || node is SList { Head: "ref" };

    private ValType ParseRefTypeList(SList r)
    {
        var rc = Cursor.Of(r);
        var nullable = false;
        if (rc.PeekKeyword() == "null")
        {
            rc.Next();
            nullable = true;
        }

        var heap = ParseHeapType(rc);
        rc.ExpectEnd();
        return ValType.Ref(nullable, heap);
    }

    private ValType ParseRefType(Cursor c)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Keyword } a && RefShorthands.TryGetValue(a.Text, out var shorthand))
        {
            return ValType.Ref(true, -shorthand);
        }

        if (node is SList { Head: "ref" } r)
        {
            return ParseRefTypeList(r);
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a reference type", node.Line);
    }

    private int ParseHeapType(Cursor c)
    {
        if (c.Peek() is SAtom { Kind: AtomKind.Keyword } a)
        {
            if (AbstractHeapTypes.TryGetValue(a.Text, out var code))
            {
                c.Next();
                return -code;
            }

            throw new WatException($"unknown heap type {a.Text}", a.Line);
        }

        return (int)ReadIndex(c, _types);
    }

    /// <summary>(param ...)* (result ...)*; parameter names only where allowed.</summary>
    private (List<ValType> Params, List<ValType> Results, List<string?> Names) ParseSignature(Cursor c, bool allowNames)
    {
        var parameters = new List<ValType>();
        var results = new List<ValType>();
        var names = new List<string?>();
        while (c.PeekList("param") is { } p)
        {
            c.Next();
            var pc = Cursor.Of(p);
            var id = pc.TryId();
            if (id != null)
            {
                if (!allowNames)
                {
                    throw new WatException("unexpected parameter name", p.Line);
                }

                names.Add(id);
                parameters.Add(ParseValType(pc));
                pc.ExpectEnd();
            }
            else
            {
                while (!pc.AtEnd)
                {
                    names.Add(null);
                    parameters.Add(ParseValType(pc));
                }
            }
        }

        while (c.PeekList("result") is { } r)
        {
            c.Next();
            var rc = Cursor.Of(r);
            while (!rc.AtEnd)
            {
                results.Add(ParseValType(rc));
            }
        }

        return (parameters, results, names);
    }

    /// <summary>A type use: (type x)? with an optional inline signature, which must match the type.</summary>
    private (uint TypeIndex, List<string?> ParamNames) ParseTypeUse(Cursor c, bool allowNames)
    {
        uint? explicitIndex = null;
        if (c.PeekList("type") is { } t)
        {
            c.Next();
            var tc = Cursor.Of(t);
            explicitIndex = ReadIndex(tc, _types);
            tc.ExpectEnd();
        }

        var hasInline = c.PeekList("param") != null || c.PeekList("result") != null;
        var (parameters, results, names) = ParseSignature(c, allowNames);
        if (explicitIndex is { } index)
        {
            if (hasInline)
            {
                var def = index < _typeDefs.Count ? _typeDefs[(int)index].Composite as FuncType : null;
                if (def == null || !def.Equals(new FuncType(parameters, results)))
                {
                    throw new WatException("inline function type does not match", c.LastLine);
                }
            }
            else if (index < _typeDefs.Count && _typeDefs[(int)index].Composite is FuncType ft)
            {
                names = [.. ft.Params.Select(_ => (string?)null)];
            }

            return (index, names);
        }

        return (FindOrAddFuncType(new FuncType(parameters, results)), names);
    }

    private uint FindOrAddFuncType(FuncType type)
    {
        var index = 0;
        foreach (var group in _module.Types)
        {
            if (group.Types is [{ Final: true, Supertypes.Count: 0, Composite: FuncType ft }] && ft.Equals(type))
            {
                return (uint)index;
            }

            index += group.Types.Count;
        }

        _types.Add(null, 0);
        var sub = new SubType(true, [], type);
        _typeDefs.Add(sub);
        _module.Types.Add(new RecGroup([sub], false));
        return (uint)index;
    }

    // ---- Imports and definitions ----

    private static string ReadName(Cursor c)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.String } s)
        {
            return SExpressionReader.DecodeUtf8(s.Bytes, s.Line);
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a name", node.Line);
    }

    private void ParseImport(SList field)
    {
        var c = Cursor.Of(field);
        var module = ReadName(c);
        var name = ReadName(c);
        var desc = c.Next() as SList ?? throw new WatException("expected an import description", field.Line);
        c.ExpectEnd();
        var kind = desc.Head switch
        {
            "func" => ExternalKind.Func,
            "table" => ExternalKind.Table,
            "memory" => ExternalKind.Memory,
            "global" => ExternalKind.Global,
            "tag" => ExternalKind.Tag,
            _ => throw new WatException($"unknown import kind {desc.Head}", desc.Line),
        };
        var dc = Cursor.Of(desc);
        var id = dc.TryId();
        ParseImportDescription(kind, id, dc, module, name, desc.Line);
        dc.ExpectEnd();
    }

    private int ParseImportDescription(ExternalKind kind, string? id, Cursor c, string module, string name, int line)
    {
        switch (kind)
        {
            case ExternalKind.Func:
                {
                    var (typeIndex, _) = ParseTypeUse(c, allowNames: true);
                    _module.Imports.Add(new Import(module, name, kind, typeIndex));
                    return _funcs.Add(id, line);
                }
            case ExternalKind.Tag:
                {
                    var (typeIndex, _) = ParseTypeUse(c, allowNames: true);
                    _module.Imports.Add(new Import(module, name, kind, typeIndex));
                    return _tags.Add(id, line);
                }
            case ExternalKind.Table:
                {
                    var is64 = TakeAddressType(c);
                    var limits = ParseLimits(c, is64);
                    var element = ParseRefType(c);
                    _module.Imports.Add(new Import(module, name, kind, new TableType(element, limits)));
                    return _tables.Add(id, line);
                }
            case ExternalKind.Memory:
                {
                    var is64 = TakeAddressType(c);
                    var limits = ParseLimits(c, is64);
                    if (c.PeekKeyword() == "shared")
                    {
                        c.Next();
                        limits = limits with { Shared = true };
                    }

                    _module.Imports.Add(new Import(module, name, kind, limits));
                    return _memories.Add(id, line);
                }
            default:
                {
                    var type = ParseGlobalType(c);
                    _module.Imports.Add(new Import(module, name, kind, type));
                    return _globals.Add(id, line);
                }
        }
    }

    private GlobalType ParseGlobalType(Cursor c)
    {
        if (c.PeekList("mut") is { } mut)
        {
            c.Next();
            var mc = Cursor.Of(mut);
            var type = ParseValType(mc);
            mc.ExpectEnd();
            return new GlobalType(type, true);
        }

        return new GlobalType(ParseValType(c), false);
    }

    private static bool TakeAddressType(Cursor c)
    {
        if (c.PeekKeyword() == "i64")
        {
            c.Next();
            return true;
        }

        if (c.PeekKeyword() == "i32")
        {
            c.Next();
        }

        return false;
    }

    private static Limits ParseLimits(Cursor c, bool is64)
    {
        var min = ReadNat(c, 64);
        ulong? max = null;
        if (c.Peek() is SAtom { Kind: AtomKind.Reserved })
        {
            max = ReadNat(c, 64);
        }

        return new Limits(min, max, false, is64);
    }

    private static ulong ReadNat(Cursor c, int bits)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Reserved } a && WatNumbers.TryParseUnsigned(a.Text, bits, out var value))
        {
            return value;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a natural number", node.Line);
    }

    private int ParseDefinition(ExternalKind kind, string? id, Cursor c, SList field,
        List<(int, SList, Cursor, List<string?>, uint)> functions)
    {
        switch (kind)
        {
            case ExternalKind.Func:
                {
                    var (typeIndex, names) = ParseTypeUse(c, allowNames: true);
                    var index = _funcs.Add(id, field.Line);
                    functions.Add((functions.Count, field, c, names, typeIndex));
                    return index;
                }
            case ExternalKind.Tag:
                {
                    var (typeIndex, _) = ParseTypeUse(c, allowNames: true);
                    c.ExpectEnd();
                    _module.Tags.Add(typeIndex);
                    return _tags.Add(id, field.Line);
                }
            case ExternalKind.Memory:
                {
                    var is64 = TakeAddressType(c);
                    var index = _memories.Add(id, field.Line);
                    if (c.PeekList("data") is { } data)
                    {
                        c.Next();
                        c.ExpectEnd();
                        var bytes = new List<byte>();
                        var dc = Cursor.Of(data);
                        while (!dc.AtEnd)
                        {
                            bytes.AddRange(ReadString(dc));
                        }

                        var pages = (ulong)((bytes.Count + 65535) / 65536);
                        _module.Memories.Add(new Limits(pages, pages, false, is64));
                        _datas.Add(null, data.Line);
                        _module.Data.Add(new DataSegment(SegmentMode.Active, (uint)index, ConstOffset(is64), [.. bytes]));
                        return index;
                    }

                    var limits = ParseLimits(c, is64);
                    if (c.PeekKeyword() == "shared")
                    {
                        c.Next();
                        limits = limits with { Shared = true };
                    }

                    c.ExpectEnd();
                    _module.Memories.Add(limits);
                    return index;
                }
            case ExternalKind.Table:
                {
                    var is64 = TakeAddressType(c);
                    var index = _tables.Add(id, field.Line);
                    if (c.Peek() is not SAtom { Kind: AtomKind.Reserved })
                    {
                        // (table reftype (elem ...)): the size follows from the elements.
                        var element = ParseRefType(c);
                        var elem = c.Next() as SList;
                        if (elem?.Head != "elem")
                        {
                            throw new WatException("expected inline elements", field.Line);
                        }

                        c.ExpectEnd();
                        var ec = Cursor.Of(elem);
                        var slot = _module.Elements.Count;
                        _elems.Add(null, elem.Line);
                        _module.Elements.Add(null!);
                        var tableSlot = _module.Tables.Count;
                        _module.Tables.Add(null!);
                        _deferred.Add(() =>
                        {
                            var items = new List<Expression>();
                            if (ec.Peek() is SList)
                            {
                                while (!ec.AtEnd)
                                {
                                    items.Add(ParseElemItem(ec));
                                }
                            }
                            else
                            {
                                while (!ec.AtEnd)
                                {
                                    items.Add(RefFunc(ReadIndex(ec, _funcs)));
                                }
                            }

                            var size = (ulong)items.Count;
                            _module.Tables[tableSlot] = new Table(new TableType(element, new Limits(size, size, false, is64)), null);
                            _module.Elements[slot] = new ElementSegment(SegmentMode.Active, (uint)index, ConstOffset(is64), element, items);
                        });
                        return index;
                    }

                    var limits = ParseLimits(c, is64);
                    var type = ParseRefType(c);
                    var tableIndex = _module.Tables.Count;
                    _module.Tables.Add(new Table(new TableType(type, limits), null));
                    if (!c.AtEnd)
                    {
                        _deferred.Add(() =>
                        {
                            var init = ParseExpression(c, new FunctionContext());
                            _module.Tables[tableIndex] = _module.Tables[tableIndex] with { Init = init };
                        });
                    }

                    return index;
                }
            default:
                {
                    var type = ParseGlobalType(c);
                    var slot = _module.Globals.Count;
                    _module.Globals.Add(new Global(type, new Expression([])));
                    _deferred.Add(() => _module.Globals[slot] = new Global(type, ParseExpression(c, new FunctionContext())));
                    return _globals.Add(id, field.Line);
                }
        }
    }

    private static Expression ConstOffset(bool is64) => is64
        ? new Expression([Instr("i64.const", new S64Immediate(0))])
        : new Expression([Instr("i32.const", new S32Immediate(0))]);

    private static Expression RefFunc(uint index) => new([Instr("ref.func", new U32Immediate(index))]);

    private static Instruction Instr(string name, params Immediate[] immediates) =>
        new(name, Opcodes.ByName[name].Opcode, immediates);

    private static byte[] ReadString(Cursor c)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.String } s)
        {
            return s.Bytes;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a string", node.Line);
    }

    private void ParseElem(SList field)
    {
        var c = Cursor.Of(field);
        var id = c.TryId();
        _elems.Add(id, field.Line);
        var slot = _module.Elements.Count;
        _module.Elements.Add(null!);
        _deferred.Add(() =>
        {
            var mode = SegmentMode.Passive;
            uint table = 0;
            var explicitTable = false;
            Expression? offset = null;
            if (c.PeekKeyword() == "declare")
            {
                c.Next();
                mode = SegmentMode.Declarative;
            }
            else
            {
                if (c.PeekList("table") is { } t)
                {
                    c.Next();
                    var tc = Cursor.Of(t);
                    table = ReadIndex(tc, _tables);
                    tc.ExpectEnd();
                    mode = SegmentMode.Active;
                    explicitTable = true;
                    offset = ParseOffset(c, field.Line);
                }
                else if (IsIndexAtom(c.Peek()))
                {
                    // The MVP form with a bare table index (still used by the threads proposal's tests).
                    table = ReadIndex(c, _tables);
                    mode = SegmentMode.Active;
                    offset = ParseOffset(c, field.Line);
                }
                else if (c.Peek() is SList l && !IsValTypeStart(l))
                {
                    mode = SegmentMode.Active;
                    offset = ParseOffset(c, field.Line);
                }
            }

            ValType type;
            var items = new List<Expression>();
            if (c.PeekKeyword() == "func")
            {
                c.Next();
                type = ValType.Ref(false, -0x70);
                while (!c.AtEnd)
                {
                    items.Add(RefFunc(ReadIndex(c, _funcs)));
                }
            }
            else if (IsValTypeStart(c.Peek()))
            {
                type = ParseRefType(c);
                while (!c.AtEnd)
                {
                    items.Add(ParseElemItem(c));
                }
            }
            else
            {
                // The legacy abbreviation: function indices right after the offset.
                if (mode != SegmentMode.Active || explicitTable)
                {
                    throw new WatException("expected an element list", field.Line);
                }

                type = ValType.Ref(false, -0x70);
                while (!c.AtEnd)
                {
                    items.Add(RefFunc(ReadIndex(c, _funcs)));
                }
            }

            _module.Elements[slot] = new ElementSegment(mode, table, offset, type, items);
        });
    }

    private Expression ParseElemItem(Cursor c)
    {
        var node = c.Next() as SList ?? throw new WatException("expected an element expression", c.LastLine);
        if (node.Head == "item")
        {
            var ic = Cursor.Of(node);
            return ParseExpression(ic, new FunctionContext());
        }

        return ParseExpression(new Cursor([node], 0, node.Line), new FunctionContext());
    }

    private Expression ParseOffset(Cursor c, int line)
    {
        var node = c.Next() as SList ?? throw new WatException("expected an offset", line);
        if (node.Head == "offset")
        {
            return ParseExpression(Cursor.Of(node), new FunctionContext());
        }

        return ParseExpression(new Cursor([node], 0, node.Line), new FunctionContext());
    }

    private void ParseData(SList field)
    {
        var c = Cursor.Of(field);
        var id = c.TryId();
        _datas.Add(id, field.Line);
        var slot = _module.Data.Count;
        _module.Data.Add(null!);
        _deferred.Add(() =>
        {
            var mode = SegmentMode.Passive;
            uint memory = 0;
            Expression? offset = null;
            if (c.PeekList("memory") is { } m)
            {
                c.Next();
                var mc = Cursor.Of(m);
                memory = ReadIndex(mc, _memories);
                mc.ExpectEnd();
                mode = SegmentMode.Active;
                offset = ParseOffset(c, field.Line);
            }
            else if (IsIndexAtom(c.Peek()))
            {
                // The MVP form with a bare memory index (still used by the threads proposal's tests).
                memory = ReadIndex(c, _memories);
                mode = SegmentMode.Active;
                offset = ParseOffset(c, field.Line);
            }
            else if (c.Peek() is SList)
            {
                mode = SegmentMode.Active;
                offset = ParseOffset(c, field.Line);
            }

            var bytes = new List<byte>();
            while (!c.AtEnd)
            {
                bytes.AddRange(ReadString(c));
            }

            _module.Data[slot] = new DataSegment(mode, memory, offset, [.. bytes]);
        });
    }

    // ---- Function bodies and instructions ----

    private sealed class FunctionContext
    {
        public Space Locals { get; } = new("local");
        public List<string?> Labels { get; } = [];
    }

    private Function ParseFunctionBody(Cursor c, List<string?> paramNames, uint typeIndex)
    {
        var context = new FunctionContext();
        foreach (var name in paramNames)
        {
            context.Locals.Add(name, c.Line);
        }

        var locals = new List<ValType>();
        while (c.PeekList("local") is { } l)
        {
            c.Next();
            var lc = Cursor.Of(l);
            var id = lc.TryId();
            if (id != null)
            {
                context.Locals.Add(id, l.Line);
                locals.Add(ParseValType(lc));
                lc.ExpectEnd();
            }
            else
            {
                while (!lc.AtEnd)
                {
                    context.Locals.Add(null, l.Line);
                    locals.Add(ParseValType(lc));
                }
            }
        }

        return new Function(typeIndex, locals, ParseExpression(c, context));
    }

    private Expression ParseExpression(Cursor c, FunctionContext context)
    {
        var output = new List<Instruction>();
        var stop = ParseSequence(c, output, context);
        if (stop != null)
        {
            throw new WatException($"unexpected {stop}", c.LastLine);
        }

        return new Expression(output);
    }

    /// <summary>Parses instructions until the end of the cursor or a block keyword (end, else, and the legacy try's catch,
    /// catch_all and delegate), which it leaves.</summary>
    private string? ParseSequence(Cursor c, List<Instruction> output, FunctionContext context)
    {
        while (!c.AtEnd)
        {
            var node = c.Peek()!;
            if (node is SList list)
            {
                c.Next();
                ParseFolded(list, output, context);
                continue;
            }

            if (node is not SAtom { Kind: AtomKind.Keyword } keyword)
            {
                throw new WatException($"unexpected token {Cursor.Describe(node)}", node.Line);
            }

            if (keyword.Text is "end" or "else" or "catch" or "catch_all" or "delegate")
            {
                return keyword.Text;
            }

            c.Next();
            ParsePlain(keyword, c, output, context);
        }

        return null;
    }

    private static OpInfo Lookup(SAtom keyword) =>
        Opcodes.ByName.TryGetValue(keyword.Text, out var info)
            ? info
            : throw new WatException($"unknown operator {keyword.Text}", keyword.Line);

    private void ParsePlain(SAtom keyword, Cursor c, List<Instruction> output, FunctionContext context)
    {
        var info = Lookup(keyword);
        switch (info.Kind)
        {
            case Imm.Block:
            case Imm.Loop:
            case Imm.If:
            case Imm.TryTable:
                {
                    var label = c.TryId();
                    var catches = info.Kind == Imm.TryTable ? null : (CatchesImmediate?)null;
                    var blockType = ParseBlockType(c);
                    if (info.Kind == Imm.TryTable)
                    {
                        catches = ParseCatches(c, context);
                    }

                    output.Add(new Instruction(info.Name, info.Opcode,
                        catches == null ? [blockType] : [blockType, catches]));
                    context.Labels.Add(label);
                    var stop = ParseSequence(c, output, context);
                    if (info.Kind == Imm.If && stop == "else")
                    {
                        c.Next();
                        MatchLabel(c, label);
                        output.Add(Instr("else"));
                        stop = ParseSequence(c, output, context);
                    }

                    if (stop != "end")
                    {
                        throw new WatException($"expected end of {info.Name}", c.LastLine);
                    }

                    c.Next();
                    MatchLabel(c, label);
                    context.Labels.RemoveAt(context.Labels.Count - 1);
                    output.Add(Instr("end"));
                    return;
                }
            case Imm.Try:
                {
                    // try bt instr* (catch x instr*)* (catch_all instr*)? end, or try bt instr* delegate l.
                    var label = c.TryId();
                    output.Add(new Instruction(info.Name, info.Opcode, [ParseBlockType(c)]));
                    context.Labels.Add(label);
                    var stop = ParseSequence(c, output, context);
                    if (stop == "delegate")
                    {
                        c.Next();
                        context.Labels.RemoveAt(context.Labels.Count - 1);
                        output.Add(Instr("delegate", new U32Immediate(ReadLabel(c, context))));
                        return;
                    }

                    while (stop == "catch")
                    {
                        c.Next();
                        output.Add(Instr("catch", new U32Immediate(ReadIndex(c, _tags))));
                        stop = ParseSequence(c, output, context);
                    }

                    if (stop == "catch_all")
                    {
                        c.Next();
                        output.Add(Instr("catch_all"));
                        stop = ParseSequence(c, output, context);
                    }

                    if (stop != "end")
                    {
                        throw new WatException($"expected end of {info.Name}", c.LastLine);
                    }

                    c.Next();
                    MatchLabel(c, label);
                    context.Labels.RemoveAt(context.Labels.Count - 1);
                    output.Add(Instr("end"));
                    return;
                }
            default:
                output.Add(new Instruction(info.Name, AdjustOpcode(info, c, out var immediates, context), immediates));
                return;
        }
    }

    private static void MatchLabel(Cursor c, string? label)
    {
        var id = c.TryId();
        if (id != null && id != label)
        {
            throw new WatException("mismatching label", c.LastLine);
        }
    }

    private void ParseFolded(SList list, List<Instruction> output, FunctionContext context)
    {
        if (list.Items.Count == 0 || list.Items[0] is not SAtom { Kind: AtomKind.Keyword } keyword)
        {
            throw new WatException("expected an instruction", list.Line);
        }

        if (keyword.Text is "end" or "else" or "catch" or "catch_all" or "delegate")
        {
            throw new WatException($"unexpected token {keyword.Text}", keyword.Line);
        }

        var info = Lookup(keyword);
        var c = Cursor.Of(list);
        switch (info.Kind)
        {
            case Imm.Block:
            case Imm.Loop:
            case Imm.TryTable:
                {
                    var label = c.TryId();
                    var blockType = ParseBlockType(c);
                    var catches = info.Kind == Imm.TryTable ? ParseCatches(c, context) : null;
                    output.Add(new Instruction(info.Name, info.Opcode, catches == null ? [blockType] : [blockType, catches]));
                    context.Labels.Add(label);
                    var stop = ParseSequence(c, output, context);
                    if (stop != null)
                    {
                        throw new WatException($"unexpected {stop}", c.LastLine);
                    }

                    context.Labels.RemoveAt(context.Labels.Count - 1);
                    output.Add(Instr("end"));
                    return;
                }
            case Imm.Try:
                {
                    // (try bt (do instr*) (catch x instr*)* (catch_all instr*)?), or (try bt (do instr*) (delegate l)).
                    var label = c.TryId();
                    output.Add(new Instruction(info.Name, info.Opcode, [ParseBlockType(c)]));
                    context.Labels.Add(label);
                    var body = c.Next() as SList;
                    if (body?.Head != "do")
                    {
                        throw new WatException("expected (do ...)", list.Line);
                    }

                    ParseFoldedBody(Cursor.Of(body), body, output, context);
                    if (c.PeekList("delegate") is { } delegation)
                    {
                        c.Next();
                        context.Labels.RemoveAt(context.Labels.Count - 1);
                        var dc = Cursor.Of(delegation);
                        output.Add(Instr("delegate", new U32Immediate(ReadLabel(dc, context))));
                        dc.ExpectEnd();
                        c.ExpectEnd();
                        return;
                    }

                    while (c.PeekList("catch") is { } handler)
                    {
                        c.Next();
                        var hc = Cursor.Of(handler);
                        output.Add(Instr("catch", new U32Immediate(ReadIndex(hc, _tags))));
                        ParseFoldedBody(hc, handler, output, context);
                    }

                    if (c.PeekList("catch_all") is { } all)
                    {
                        c.Next();
                        output.Add(Instr("catch_all"));
                        ParseFoldedBody(Cursor.Of(all), all, output, context);
                    }

                    c.ExpectEnd();
                    context.Labels.RemoveAt(context.Labels.Count - 1);
                    output.Add(Instr("end"));
                    return;
                }
            case Imm.If:
                {
                    var label = c.TryId();
                    var blockType = ParseBlockType(c);
                    while (c.Peek() is SList condition && condition.Head != "then")
                    {
                        c.Next();
                        ParseFolded(condition, output, context);
                    }

                    var then = c.Next() as SList;
                    if (then?.Head != "then")
                    {
                        throw new WatException("expected (then ...)", list.Line);
                    }

                    output.Add(new Instruction(info.Name, info.Opcode, [blockType]));
                    context.Labels.Add(label);
                    var tc = Cursor.Of(then);
                    if (ParseSequence(tc, output, context) is { } stop)
                    {
                        throw new WatException($"unexpected {stop}", then.Line);
                    }

                    if (c.PeekList("else") is { } otherwise)
                    {
                        c.Next();
                        output.Add(Instr("else"));
                        var ec = Cursor.Of(otherwise);
                        if (ParseSequence(ec, output, context) is { } stop2)
                        {
                            throw new WatException($"unexpected {stop2}", otherwise.Line);
                        }
                    }

                    c.ExpectEnd();
                    context.Labels.RemoveAt(context.Labels.Count - 1);
                    output.Add(Instr("end"));
                    return;
                }
            default:
                {
                    var opcode = AdjustOpcode(info, c, out var immediates, context);
                    while (!c.AtEnd)
                    {
                        if (c.Next() is not SList operand)
                        {
                            throw new WatException($"unexpected token {Cursor.Describe(c.Items[c.Position - 1])}", list.Line);
                        }

                        ParseFolded(operand, output, context);
                    }

                    output.Add(new Instruction(info.Name, opcode, immediates));
                    return;
                }
        }
    }

    /// <summary>The instructions of a folded clause (then, else, do, catch, catch_all) up to its closing parenthesis.</summary>
    private void ParseFoldedBody(Cursor c, SList clause, List<Instruction> output, FunctionContext context)
    {
        if (ParseSequence(c, output, context) is { } stop)
        {
            throw new WatException($"unexpected {stop}", clause.Line);
        }
    }

    private BlockTypeImmediate ParseBlockType(Cursor c)
    {
        if (c.PeekList("type") == null && c.PeekList("param") == null)
        {
            var (_, results, _) = ParseSignature(c, allowNames: false);
            if (results.Count == 0)
            {
                return new BlockTypeImmediate(null, null);
            }

            if (results.Count == 1)
            {
                return new BlockTypeImmediate(results[0], null);
            }

            return new BlockTypeImmediate(null, (int)FindOrAddFuncType(new FuncType([], results)));
        }

        var (typeIndex, _) = ParseTypeUse(c, allowNames: false);
        return new BlockTypeImmediate(null, (int)typeIndex);
    }

    private CatchesImmediate ParseCatches(Cursor c, FunctionContext context)
    {
        var catches = new List<Catch>();
        while (c.Peek() is SList { Head: "catch" or "catch_ref" or "catch_all" or "catch_all_ref" } clause)
        {
            c.Next();
            var cc = Cursor.Of(clause);
            byte kind = clause.Head switch { "catch" => 0, "catch_ref" => 1, "catch_all" => 2, _ => 3 };
            var tag = kind < 2 ? ReadIndex(cc, _tags) : 0;
            var label = ReadLabel(cc, context);
            cc.ExpectEnd();
            catches.Add(new Catch(kind, tag, label));
        }

        return new CatchesImmediate(catches);
    }

    private static bool IsIndexAtom(SNode? node) =>
        node is SAtom { Kind: AtomKind.Id }
        || node is SAtom { Kind: AtomKind.Reserved } a && WatNumbers.TryParseUnsigned(a.Text, 32, out _);

    internal static uint ReadIndex(Cursor c, Space space)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Id } id)
        {
            if (space.TryGet(id.Text, out var index))
            {
                return (uint)index;
            }

            throw new WatException($"unknown {space.Kind} ${id.Text}", id.Line);
        }

        if (node is SAtom { Kind: AtomKind.Reserved } n && WatNumbers.TryParseUnsigned(n.Text, 32, out var value))
        {
            return (uint)value;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a {space.Kind} index", node.Line);
    }

    private static uint ReadLabel(Cursor c, FunctionContext context)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Id } id)
        {
            for (var i = context.Labels.Count - 1; i >= 0; i--)
            {
                if (context.Labels[i] == id.Text)
                {
                    return (uint)(context.Labels.Count - 1 - i);
                }
            }

            throw new WatException($"unknown label ${id.Text}", id.Line);
        }

        if (node is SAtom { Kind: AtomKind.Reserved } n && WatNumbers.TryParseUnsigned(n.Text, 32, out var value))
        {
            return (uint)value;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a label", node.Line);
    }

    private uint OptionalIndex(Cursor c, Space space) => IsIndexAtom(c.Peek()) ? ReadIndex(c, space) : 0;

    /// <summary>Parses the immediates of a plain instruction; returns its opcode (ref.test and ref.cast depend on them).</summary>
    private byte[] AdjustOpcode(OpInfo info, Cursor c, out Immediate[] immediates, FunctionContext context)
    {
        var opcode = info.Opcode;
        immediates = info.Kind switch
        {
            Imm.None => [],
            Imm.Label => [new U32Immediate(ReadLabel(c, context))],
            Imm.BrTable => ParseBrTable(c, context),
            Imm.Func => [new U32Immediate(ReadIndex(c, _funcs))],
            Imm.Local => [new U32Immediate(ReadIndex(c, context.Locals))],
            Imm.Global => [new U32Immediate(ReadIndex(c, _globals))],
            Imm.Tag => [new U32Immediate(ReadIndex(c, _tags))],
            Imm.Data => [new U32Immediate(ReadIndex(c, _datas))],
            Imm.Elem => [new U32Immediate(ReadIndex(c, _elems))],
            Imm.Type => [new U32Immediate(ReadIndex(c, _types))],
            Imm.Table => [new U32Immediate(OptionalIndex(c, _tables))],
            Imm.Memory => [new U32Immediate(OptionalIndex(c, _memories))],
            Imm.MemArg => [ParseMemArg(c, info.NaturalAlign, OptionalIndex(c, _memories))],
            Imm.MemArgLane => ParseMemArgLane(c, info.NaturalAlign),
            Imm.Lane => [new ByteImmediate((byte)ReadNat(c, 8))],
            Imm.Shuffle => [new BytesImmediate([.. Enumerable.Range(0, 16).Select(_ => (byte)ReadNat(c, 8))])],
            Imm.I32 => [new S32Immediate((int)(uint)ReadInteger(c, 32))],
            Imm.I64 => [new S64Immediate((long)ReadInteger(c, 64))],
            Imm.F32 => [new F32Immediate(ReadF32(c))],
            Imm.F64 => [new F64Immediate(ReadF64(c))],
            Imm.V128 => [new BytesImmediate(ParseV128(c))],
            Imm.CallIndirect => ParseCallIndirect(c),
            Imm.Select => ParseSelect(c, ref opcode),
            Imm.HeapType => [new HeapTypeImmediate(ParseHeapType(c))],
            Imm.TypeField => ParseTypeField(c),
            Imm.TypeU32 => [new U32Immediate(ReadIndex(c, _types)), new U32Immediate((uint)ReadNat(c, 32))],
            Imm.TypeType => [new U32Immediate(ReadIndex(c, _types)), new U32Immediate(ReadIndex(c, _types))],
            Imm.TypeData => [new U32Immediate(ReadIndex(c, _types)), new U32Immediate(ReadIndex(c, _datas))],
            Imm.TypeElem => [new U32Immediate(ReadIndex(c, _types)), new U32Immediate(ReadIndex(c, _elems))],
            Imm.MemoryInit => TwoIndices(c, _memories, _datas, swap: true),
            Imm.TableInit => TwoIndices(c, _tables, _elems, swap: true),
            Imm.MemoryCopy => ZeroOrTwo(c, _memories),
            Imm.TableCopy => ZeroOrTwo(c, _tables),
            Imm.RefTest or Imm.RefCast => ParseRefTest(c, ref opcode),
            Imm.BrOnCast => ParseBrOnCast(c, context),
            Imm.Fence => [new ByteImmediate(0)],
            _ => throw new WatException($"unexpected {info.Name}", c.LastLine),
        };
        return opcode;
    }

    private static Immediate[] ParseBrTable(Cursor c, FunctionContext context)
    {
        var labels = new List<uint>();
        while (IsIndexAtom(c.Peek()))
        {
            labels.Add(ReadLabel(c, context));
        }

        if (labels.Count == 0)
        {
            throw new WatException("br_table needs a label", c.LastLine);
        }

        return [new LabelsImmediate(labels[..^1], labels[^1])];
    }

    private static ulong ReadInteger(Cursor c, int bits)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Reserved } a && WatNumbers.TryParseInteger(a.Text, bits, out var value))
        {
            return value;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected an i{bits} constant", node.Line);
    }

    private static uint ReadF32(Cursor c)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Reserved or AtomKind.Keyword } a && WatNumbers.TryParseF32(a.Text, out var bits))
        {
            return bits;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected an f32 constant", node.Line);
    }

    private static ulong ReadF64(Cursor c)
    {
        var node = c.Next();
        if (node is SAtom { Kind: AtomKind.Reserved or AtomKind.Keyword } a && WatNumbers.TryParseF64(a.Text, out var bits))
        {
            return bits;
        }

        throw new WatException($"unexpected token {Cursor.Describe(node)}, expected an f64 constant", node.Line);
    }

    internal static byte[] ParseV128(Cursor c)
    {
        var shape = c.Next() as SAtom;
        var bytes = new List<byte>();
        switch (shape?.Text)
        {
            case "i8x16":
                for (var i = 0; i < 16; i++)
                {
                    bytes.Add((byte)ReadInteger(c, 8));
                }
                break;
            case "i16x8":
                for (var i = 0; i < 8; i++)
                {
                    bytes.AddRange(BitConverter.GetBytes((ushort)ReadInteger(c, 16)));
                }
                break;
            case "i32x4":
                for (var i = 0; i < 4; i++)
                {
                    bytes.AddRange(BitConverter.GetBytes((uint)ReadInteger(c, 32)));
                }
                break;
            case "i64x2":
                for (var i = 0; i < 2; i++)
                {
                    bytes.AddRange(BitConverter.GetBytes(ReadInteger(c, 64)));
                }
                break;
            case "f32x4":
                for (var i = 0; i < 4; i++)
                {
                    bytes.AddRange(BitConverter.GetBytes(ReadF32(c)));
                }
                break;
            case "f64x2":
                for (var i = 0; i < 2; i++)
                {
                    bytes.AddRange(BitConverter.GetBytes(ReadF64(c)));
                }
                break;
            default:
                throw new WatException("unexpected token, expected a v128 shape", c.LastLine);
        }

        return [.. bytes];
    }

    private static MemArgImmediate ParseMemArg(Cursor c, int naturalAlign, uint memory)
    {
        ulong offset = 0;
        var align = (uint)naturalAlign;
        if (c.PeekKeyword() is { } k && k.StartsWith("offset=", StringComparison.Ordinal))
        {
            c.Next();
            if (!WatNumbers.TryParseUnsigned(k[7..], 64, out offset))
            {
                throw new WatException($"malformed offset {k}", c.LastLine);
            }
        }

        if (c.PeekKeyword() is { } a && a.StartsWith("align=", StringComparison.Ordinal))
        {
            c.Next();
            if (!WatNumbers.TryParseUnsigned(a[6..], 64, out var value) || value == 0 || (value & (value - 1)) != 0)
            {
                throw new WatException("alignment must be a power of two", c.LastLine);
            }

            align = (uint)ulong.Log2(value);
        }

        return new MemArgImmediate(align, memory, offset);
    }

    private Immediate[] ParseMemArgLane(Cursor c, int naturalAlign)
    {
        uint memory = 0;
        if (c.Peek() is SAtom { Kind: AtomKind.Id })
        {
            memory = ReadIndex(c, _memories);
        }
        else if (IsIndexAtom(c.Peek()))
        {
            var ahead = 1;
            while (c.PeekKeyword(ahead) is { } k && (k.StartsWith("offset=", StringComparison.Ordinal) || k.StartsWith("align=", StringComparison.Ordinal)))
            {
                ahead++;
            }

            if (c.Peek(ahead) is SAtom { Kind: AtomKind.Reserved })
            {
                memory = ReadIndex(c, _memories);
            }
        }

        var memArg = ParseMemArg(c, naturalAlign, memory);
        return [memArg, new ByteImmediate((byte)ReadNat(c, 8))];
    }

    private Immediate[] ParseCallIndirect(Cursor c)
    {
        var table = OptionalIndex(c, _tables);
        var (typeIndex, _) = ParseTypeUse(c, allowNames: false);
        return [new U32Immediate(typeIndex), new U32Immediate(table)];
    }

    private Immediate[] ParseSelect(Cursor c, ref byte[] opcode)
    {
        if (c.PeekList("result") == null)
        {
            return [];
        }

        var types = new List<ValType>();
        while (c.PeekList("result") is { } r)
        {
            c.Next();
            var rc = Cursor.Of(r);
            while (!rc.AtEnd)
            {
                types.Add(ParseValType(rc));
            }
        }

        opcode = [0x1C];
        return [new ValTypesImmediate(types)];
    }

    private Immediate[] ParseTypeField(Cursor c)
    {
        var type = ReadIndex(c, _types);
        uint field;
        if (c.Peek() is SAtom { Kind: AtomKind.Id } id)
        {
            if (!_fieldNames.TryGetValue((int)type, out var names) || !names.TryGet(id.Text, out var index))
            {
                throw new WatException($"unknown field ${id.Text}", id.Line);
            }

            c.Next();
            field = (uint)index;
        }
        else
        {
            field = (uint)ReadNat(c, 32);
        }

        return [new U32Immediate(type), new U32Immediate(field)];
    }

    private static Immediate[] TwoIndices(Cursor c, Space first, Space second, bool swap)
    {
        uint a = 0;
        uint b;
        if (IsIndexAtom(c.Peek()) && IsIndexAtom(c.Peek(1)))
        {
            a = ReadIndex(c, first);
            b = ReadIndex(c, second);
        }
        else
        {
            b = ReadIndex(c, second);
        }

        return swap ? [new U32Immediate(b), new U32Immediate(a)] : [new U32Immediate(a), new U32Immediate(b)];
    }

    private static Immediate[] ZeroOrTwo(Cursor c, Space space)
    {
        if (!IsIndexAtom(c.Peek()))
        {
            return [new U32Immediate(0), new U32Immediate(0)];
        }

        return [new U32Immediate(ReadIndex(c, space)), new U32Immediate(ReadIndex(c, space))];
    }

    private Immediate[] ParseRefTest(Cursor c, ref byte[] opcode)
    {
        var type = ParseRefType(c);
        if (type.Code == 0x63)
        {
            var w = new ByteWriter();
            w.Byte(0xFB);
            w.U32((uint)(opcode[1] + 1));
            opcode = w.ToArray();
        }

        return [new HeapTypeImmediate(type.HeapType)];
    }

    private Immediate[] ParseBrOnCast(Cursor c, FunctionContext context)
    {
        var label = ReadLabel(c, context);
        var from = ParseRefType(c);
        var to = ParseRefType(c);
        var flags = (byte)((from.Code == 0x63 ? 1 : 0) | (to.Code == 0x63 ? 2 : 0));
        return [new ByteImmediate(flags), new U32Immediate(label), new HeapTypeImmediate(from.HeapType), new HeapTypeImmediate(to.HeapType)];
    }
}
