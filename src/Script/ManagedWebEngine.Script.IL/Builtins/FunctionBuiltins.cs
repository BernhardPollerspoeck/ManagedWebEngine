using System.Globalization;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Function and Function.prototype (ECMAScript 2025, 20.2).</summary>
internal sealed partial class Realm
{
    private void SetUpFunction()
    {
        var f = FunctionPrototype;
        f.DefineOwn("length", new PropertySlot(0.0, PropertyFlags.Configurable));
        f.DefineOwn("name", new PropertySlot(string.Empty, PropertyFlags.Configurable));
        // AddRestrictedFunctionProperties: caller and arguments throw on Function.prototype (10.2.4).
        f.DefineOwn("caller", new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = ThrowTypeError, Setter = ThrowTypeError });
        f.DefineOwn("arguments", new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = ThrowTypeError, Setter = ThrowTypeError });
        Constructor("Function", 1, f, (_, a) => CreateDynamicFunction(a, FunctionPrototype),
            (a, nt) => CreateDynamicFunction(a, PrototypeFrom(nt, FunctionPrototype)));
        Method(f, "call", 1, (t, a) => t is JsFunction fn ? fn.Call(A(a, 0), a.Length > 1 ? a[1..] : []) : throw TypeError("Function.prototype.call called on non-function"));
        Method(f, "apply", 2, (t, a) => t is JsFunction fn ? fn.Call(A(a, 0), ListFromArrayLike(A(a, 1))) : throw TypeError("Function.prototype.apply was called on non-function"));
        Method(f, "bind", 1, (t, a) => t is JsFunction fn ? new BoundFunction(fn, A(a, 0), a.Length > 1 ? a[1..] : []) : throw TypeError("Bind must be called on a function"));
        Method(f, "toString", 0, (t, _) => t switch
        {
            ScriptFunctionObject script => script.Template.SourceText,
            NativeFunction native => $"function {(native.GetOwn("name")?.Value as string) ?? string.Empty}() {{ [native code] }}",
            JsFunction => "function () { [native code] }",
            _ => throw TypeError("Function.prototype.toString requires that 'this' be a Function"),
        });
    }

    /// <summary>
    /// CreateDynamicFunction for normal functions. As the spec does, the parameters are checked on their own as formal
    /// parameters and the body on its own as a function body (so a comment or a brace cannot reach from one into the other),
    /// then the source text the spec assembles goes through the own parser like any script.
    /// </summary>
    private ScriptFunctionObject CreateDynamicFunction(object[] args, JsObject prototype)
    {
        var parameters = string.Join(",", args.SkipLast(1).Select(v => Operations.ToString(v)));
        var body = args.Length == 0 ? string.Empty : Operations.ToString(args[^1]);
        ParseSingleFunction($"function anonymous({parameters}\n) {{\n}}");
        ParseSingleFunction($"function anonymous(\n) {{\n{body}\n}}");
        var source = $"function anonymous({parameters}\n) {{\n{body}\n}}";
        var declaration = ParseSingleFunction(source);
        var template = new FunctionTemplate(declaration, new CompileScope(null, null), FunctionKind.Normal, "anonymous", source);
        return new ScriptFunctionObject(this, template, null) { Prototype = prototype };
    }

    /// <summary>Parses a text that must be exactly one function declaration up to its end, else a SyntaxError.</summary>
    private Parser.FunctionDeclaration ParseSingleFunction(string source)
    {
        var parsed = _engine.Parse(source);
        if (parsed.Error is { } error)
        {
            throw new JsThrow(MakeError("SyntaxError", error.Message));
        }

        return parsed.Program!.Body is [Parser.FunctionDeclaration declaration] && declaration.End.Offset == source.Length
            ? declaration
            : throw new JsThrow(MakeError("SyntaxError", "Arg string terminates parameters early"));
    }

    private object[] ListFromArrayLike(object value)
    {
        if (value is null or Undefined)
        {
            return [];
        }

        if (value is not JsObject o)
        {
            throw TypeError("CreateListFromArrayLike called on non-object");
        }

        if (o is JsArray array && array.Items.All(i => i is not Hole))
        {
            return [.. array.Items];
        }

        var length = (int)Math.Min(ToIntegerOrInfinity(Get(o, "length")), 1_000_000);
        var list = new object[Math.Max(length, 0)];
        for (var i = 0; i < list.Length; i++)
        {
            Tick();
            list[i] = Get(o, i.ToString(CultureInfo.InvariantCulture));
        }

        return list;
    }
}
