using System.Text;

namespace ManagedWebEngine.Wasm.Text;

public enum WastModuleKind { Text, Binary, Quote }

/// <summary>A module of a script. Bytes is its binary form; null for a quoted module that is malformed, then
/// MalformedReason says why.</summary>
public sealed record WastModule(string? Name, WastModuleKind Kind, byte[]? Bytes, string? MalformedReason, int Line)
{
    /// <summary>The source text of a text or quoted module.</summary>
    public string? Text { get; init; }

    public bool IsMalformed => Bytes == null;
}

/// <summary>A script constant or expected result. Kind is the type ("i32", "f64", "v128", "ref.null", "ref.extern",
/// "ref.func", ...); Bits holds the value's little-endian bytes; Pattern is "nan:canonical", "nan:arithmetic" or null
/// (per lane for v128 in LanePatterns); HeapType is the heap type of ref.null or null when the result names none.</summary>
public sealed record WastValue(string Kind, byte[] Bits, string? Pattern = null)
{
    public string? Shape { get; init; }
    public IReadOnlyList<string?>? LanePatterns { get; init; }
    public string? HeapType { get; init; }
    public uint? HostIndex { get; init; }
}

/// <summary>An expected result: one value, or any of several ("either").</summary>
public sealed record WastResult(IReadOnlyList<WastValue> Alternatives);

public abstract record WastAction(string? Module, string Name, int Line);

public sealed record WastInvoke(string? Module, string Name, IReadOnlyList<WastValue> Arguments, int Line) : WastAction(Module, Name, Line);

public sealed record WastGet(string? Module, string Name, int Line) : WastAction(Module, Name, Line);

public abstract record WastCommand(int Line);

/// <summary>(module ...): instantiates the module, or only defines it with "definition".</summary>
public sealed record WastModuleCommand(WastModule Module, bool IsDefinition) : WastCommand(Module.Line);

/// <summary>(module instance $instance $definition).</summary>
public sealed record WastModuleInstance(string? Instance, string? Definition, int Line) : WastCommand(Line);

public sealed record WastRegister(string As, string? Module, int Line) : WastCommand(Line);

public sealed record WastActionCommand(WastAction Action) : WastCommand(Action.Line);

public sealed record WastAssertReturn(WastAction Action, IReadOnlyList<WastResult> Results, int Line) : WastCommand(Line);

/// <summary>assert_trap on an action or on a module whose instantiation traps.</summary>
public sealed record WastAssertTrap(WastAction? Action, WastModule? Module, string Message, int Line) : WastCommand(Line);

public sealed record WastAssertExhaustion(WastAction Action, string Message, int Line) : WastCommand(Line);

public sealed record WastAssertException(WastAction Action, int Line) : WastCommand(Line);

public sealed record WastAssertMalformed(WastModule Module, string Message, int Line) : WastCommand(Line);

public sealed record WastAssertInvalid(WastModule Module, string Message, int Line) : WastCommand(Line);

public sealed record WastAssertUnlinkable(WastModule Module, string Message, int Line) : WastCommand(Line);

/// <summary>(thread $name (shared (module $m))* command*): commands run in their own thread.</summary>
public sealed record WastThread(string? Name, IReadOnlyList<string> SharedModules, IReadOnlyList<WastCommand> Commands, int Line) : WastCommand(Line);

public sealed record WastWait(string? Thread, int Line) : WastCommand(Line);

/// <summary>Reads a spec test script (.wast): modules as binary bytes and the script commands as data.</summary>
public static class WastReader
{
    public static IReadOnlyList<WastCommand> Read(string text)
    {
        var nodes = SExpressionReader.Read(text);
        if (nodes.Count > 0 && nodes[0] is SList { Head: { } head } && IsModuleField(head))
        {
            // A script of bare module fields is one module.
            var module = WatParser.ParseFields(new Cursor(nodes, 0, 1));
            return [new WastModuleCommand(new WastModule(null, WastModuleKind.Text, WasmEncoder.Encode(module), null, 1), false)];
        }

        return [.. nodes.Select(ReadCommand)];
    }

    private static bool IsModuleField(string head) =>
        head is "type" or "rec" or "import" or "func" or "table" or "memory" or "global" or "tag" or "export" or "start" or "elem" or "data";

    private static WastCommand ReadCommand(SNode node)
    {
        var list = node as SList ?? throw new WatException($"unexpected token {Cursor.Describe(node)}", node.Line);
        var c = Cursor.Of(list);
        switch (list.Head)
        {
            case "module":
                {
                    if (c.PeekKeyword() == "instance")
                    {
                        c.Next();
                        var instance = c.TryId();
                        var definition = c.TryId();
                        c.ExpectEnd();
                        return new WastModuleInstance(instance, definition, list.Line);
                    }

                    var isDefinition = false;
                    if (c.PeekKeyword() == "definition")
                    {
                        c.Next();
                        isDefinition = true;
                    }

                    return new WastModuleCommand(ReadModule(list, c, mustParse: true), isDefinition);
                }
            case "register":
                {
                    var name = ReadText(c);
                    var module = c.TryId();
                    c.ExpectEnd();
                    return new WastRegister(name, module, list.Line);
                }
            case "invoke":
            case "get":
                return new WastActionCommand(ReadAction(list));
            case "assert_return":
                {
                    var action = ReadAction(c.Next());
                    var results = new List<WastResult>();
                    while (!c.AtEnd)
                    {
                        results.Add(ReadResult(c.Next()));
                    }

                    return new WastAssertReturn(action, results, list.Line);
                }
            case "assert_trap":
                {
                    var target = c.Next() as SList ?? throw new WatException("expected an action or module", list.Line);
                    var message = ReadText(c);
                    c.ExpectEnd();
                    return target.Head == "module"
                        ? new WastAssertTrap(null, ReadModule(target, Cursor.Of(target), mustParse: true), message, list.Line)
                        : new WastAssertTrap(ReadAction(target), null, message, list.Line);
                }
            case "assert_exhaustion":
                {
                    var action = ReadAction(c.Next());
                    var message = ReadText(c);
                    c.ExpectEnd();
                    return new WastAssertExhaustion(action, message, list.Line);
                }
            case "assert_exception":
                {
                    var action = ReadAction(c.Next());
                    c.ExpectEnd();
                    return new WastAssertException(action, list.Line);
                }
            case "assert_malformed":
            case "assert_invalid":
            case "assert_unlinkable":
                {
                    var target = c.Next() as SList;
                    if (target?.Head != "module")
                    {
                        throw new WatException("expected a module", list.Line);
                    }

                    var module = ReadModule(target, Cursor.Of(target), mustParse: list.Head != "assert_malformed");
                    var message = ReadText(c);
                    c.ExpectEnd();
                    return list.Head switch
                    {
                        "assert_malformed" => new WastAssertMalformed(module, message, list.Line),
                        "assert_invalid" => new WastAssertInvalid(module, message, list.Line),
                        _ => new WastAssertUnlinkable(module, message, list.Line),
                    };
                }
            case "thread":
                {
                    var name = c.TryId();
                    var shared = new List<string>();
                    while (c.PeekList("shared") is { } s)
                    {
                        c.Next();
                        var sc = Cursor.Of(s);
                        var m = sc.Next() as SList;
                        if (m?.Head != "module")
                        {
                            throw new WatException("expected (module $name)", s.Line);
                        }

                        var mc = Cursor.Of(m);
                        shared.Add(mc.TryId() ?? throw new WatException("expected a module name", m.Line));
                        mc.ExpectEnd();
                        sc.ExpectEnd();
                    }

                    var commands = new List<WastCommand>();
                    while (!c.AtEnd)
                    {
                        commands.Add(ReadCommand(c.Next()));
                    }

                    return new WastThread(name, shared, commands, list.Line);
                }
            case "wait":
                {
                    var name = c.TryId();
                    c.ExpectEnd();
                    return new WastWait(name, list.Line);
                }
            default:
                throw new WatException($"unknown script command {list.Head}", list.Line);
        }
    }

    private static WastModule ReadModule(SList list, Cursor c, bool mustParse)
    {
        if (c.PeekKeyword() == "definition")
        {
            c.Next();
        }

        var name = c.TryId();
        if (c.PeekKeyword() is "binary" or "quote")
        {
            var kind = c.Next() is SAtom { Text: "binary" } ? WastModuleKind.Binary : WastModuleKind.Quote;
            var bytes = new List<byte>();
            while (!c.AtEnd)
            {
                var s = c.Next() as SAtom;
                if (s?.Kind != AtomKind.String)
                {
                    throw new WatException("expected a string", list.Line);
                }

                bytes.AddRange(s.Bytes);
            }

            if (kind == WastModuleKind.Binary)
            {
                return new WastModule(name, kind, [.. bytes], null, list.Line);
            }

            string text;
            try
            {
                text = SExpressionReader.DecodeUtf8([.. bytes], list.Line);
            }
            catch (WatException e) when (!mustParse)
            {
                return new WastModule(name, kind, null, e.Message, list.Line);
            }

            try
            {
                return new WastModule(name, kind, WatParser.ParseToBinary(text), null, list.Line) { Text = text };
            }
            catch (WatException e) when (!mustParse)
            {
                return new WastModule(name, kind, null, e.Message, list.Line) { Text = text };
            }
        }

        var module = WatParser.ParseFields(c);
        return new WastModule(name, WastModuleKind.Text, WasmEncoder.Encode(module), null, list.Line);
    }

    private static string ReadText(Cursor c)
    {
        var node = c.Next();
        return node is SAtom { Kind: AtomKind.String } s
            ? Encoding.UTF8.GetString(s.Bytes)
            : throw new WatException($"unexpected token {Cursor.Describe(node)}, expected a string", node.Line);
    }

    private static WastAction ReadAction(SNode node)
    {
        var list = node as SList ?? throw new WatException("expected an action", node.Line);
        var c = Cursor.Of(list);
        var module = c.TryId();
        var name = ReadText(c);
        switch (list.Head)
        {
            case "invoke":
                {
                    var arguments = new List<WastValue>();
                    while (!c.AtEnd)
                    {
                        arguments.Add(ReadValue(c.Next(), allowPatterns: false));
                    }

                    return new WastInvoke(module, name, arguments, list.Line);
                }
            case "get":
                c.ExpectEnd();
                return new WastGet(module, name, list.Line);
            default:
                throw new WatException($"unknown action {list.Head}", list.Line);
        }
    }

    private static WastResult ReadResult(SNode node)
    {
        if (node is SList { Head: "either" } either)
        {
            return new WastResult([.. either.Items.Skip(1).Select(n => ReadValue(n, allowPatterns: true))]);
        }

        return new WastResult([ReadValue(node, allowPatterns: true)]);
    }

    private static WastValue ReadValue(SNode node, bool allowPatterns)
    {
        var list = node as SList ?? throw new WatException("expected a constant", node.Line);
        var c = Cursor.Of(list);
        switch (list.Head)
        {
            case "i32.const":
            case "i64.const":
                {
                    var bits = list.Head == "i32.const" ? 32 : 64;
                    var a = c.Next() as SAtom;
                    if (a == null || !WatNumbers.TryParseInteger(a.Text, bits, out var value))
                    {
                        throw new WatException("malformed integer constant", list.Line);
                    }

                    c.ExpectEnd();
                    return new WastValue(list.Head[..3], bits == 32 ? BitConverter.GetBytes((uint)value) : BitConverter.GetBytes(value));
                }
            case "f32.const":
            case "f64.const":
                {
                    var a = c.Next() as SAtom ?? throw new WatException("malformed float constant", list.Line);
                    c.ExpectEnd();
                    var kind = list.Head[..3];
                    if (allowPatterns && a.Text is "nan:canonical" or "nan:arithmetic")
                    {
                        return new WastValue(kind, [], a.Text);
                    }

                    return new WastValue(kind, ParseFloatBytes(kind, a));
                }
            case "v128.const":
                {
                    var shape = c.PeekKeyword() ?? throw new WatException("expected a v128 shape", list.Line);
                    if (allowPatterns && shape is "f32x4" or "f64x2")
                    {
                        c.Next();
                        var lanes = shape == "f32x4" ? 4 : 2;
                        var kind = shape == "f32x4" ? "f32" : "f64";
                        var bytes = new List<byte>();
                        var patterns = new List<string?>();
                        for (var i = 0; i < lanes; i++)
                        {
                            var a = c.Next() as SAtom ?? throw new WatException("malformed lane", list.Line);
                            if (a.Text is "nan:canonical" or "nan:arithmetic")
                            {
                                patterns.Add(a.Text);
                                bytes.AddRange(new byte[kind == "f32" ? 4 : 8]);
                            }
                            else
                            {
                                patterns.Add(null);
                                bytes.AddRange(ParseFloatBytes(kind, a));
                            }
                        }

                        c.ExpectEnd();
                        return new WastValue("v128", [.. bytes]) { Shape = shape, LanePatterns = patterns };
                    }

                    var value = WatParser.ParseV128(c);
                    c.ExpectEnd();
                    return new WastValue("v128", value) { Shape = shape };
                }
            case "ref.null":
                {
                    var heap = c.PeekKeyword() ?? (c.Peek() is SAtom a ? a.ToString() : null);
                    if (heap != null)
                    {
                        c.Next();
                    }

                    c.ExpectEnd();
                    return new WastValue("ref.null", []) { HeapType = heap };
                }
            case "ref.extern":
            case "ref.host":
                {
                    uint? index = null;
                    if (!c.AtEnd)
                    {
                        var a = c.Next() as SAtom;
                        if (a == null || !WatNumbers.TryParseUnsigned(a.Text, 32, out var value))
                        {
                            throw new WatException("malformed host reference", list.Line);
                        }

                        index = (uint)value;
                    }

                    c.ExpectEnd();
                    return new WastValue(list.Head, []) { HostIndex = index };
                }
            case { } head when head.StartsWith("ref.", StringComparison.Ordinal) && allowPatterns:
                c.ExpectEnd();
                return new WastValue(head, []);
            default:
                throw new WatException($"unknown constant {list.Head}", list.Line);
        }
    }

    private static byte[] ParseFloatBytes(string kind, SAtom a)
    {
        if (kind == "f32")
        {
            return WatNumbers.TryParseF32(a.Text, out var bits)
                ? BitConverter.GetBytes(bits)
                : throw new WatException("malformed f32 constant", a.Line);
        }

        return WatNumbers.TryParseF64(a.Text, out var bits64)
            ? BitConverter.GetBytes(bits64)
            : throw new WatException("malformed f64 constant", a.Line);
    }
}
