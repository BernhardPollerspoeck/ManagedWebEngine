using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Code made from strings at run time: the Function constructor (CreateDynamicFunction, so <c>class X extends Function</c>
/// constructs) and the global <c>eval</c> called indirectly (PerformEval with direct false). A direct <c>eval(...)</c> call,
/// which sees the caller's scope, still fails to compile with "eval is not supported yet".
/// </summary>
internal sealed partial class Realm
{
    /// <summary>The Function constructor: <c>new Function('a', 'b', 'return a + b')</c>; new.target gives the prototype.</summary>
    private object CreateDynamicFunction(object[] arguments, JsFunction? newTarget)
    {
        var parameters = arguments.Length > 1 ? string.Join(",", arguments[..^1].Select(a => Operations.ToString(a))) : string.Empty;
        var body = arguments.Length > 0 ? Operations.ToString(arguments[^1]) : string.Empty;
        EnsureCanCompileStrings();

        // As the spec does, the parameters are checked on their own as formal parameters and the body on its own as a
        // function body, so a comment or a brace cannot reach from one into the other (#1409).
        ParseSingleFunction($"function anonymous({parameters}\n) {{\n}}");
        ParseSingleFunction($"function anonymous(\n) {{\n{body}\n}}");
        var text = $"(function anonymous({parameters}\n) {{\n{body}\n}})";
        var parsed = JavaScriptParser.ParseScript(text);
        if (parsed.Error is { } error)
        {
            throw new JsThrow(MakeError("SyntaxError", error.Message));
        }

        // Parameters or a body that close the function early (e.g. "}, function () {") leave more than the one function.
        if (parsed.Program!.Body is not [ExpressionStatement { Expression: ParenthesizedExpression { Expression: FunctionExpression node } }]
            || node.End.Offset != text.Length - 1)
        {
            throw new JsThrow(MakeError("SyntaxError", "Arg string terminates parameters early"));
        }

        if (node.Generator || node.Async)
        {
            throw new JsThrow(MakeError("SyntaxError", "A generator or async function is not supported yet"));
        }

        // Compiled now, not on the first call: syntax the engine does not have yet is a SyntaxError of the constructor.
        var template = Compiler.DynamicFunction(node, text);
        try
        {
            _ = template.Code;
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            throw new JsThrow(MakeError("SyntaxError", notSupported.Message));
        }

        var function = new ScriptFunctionObject(this, template, null);
        if (newTarget is not null)
        {
            function.Prototype = PrototypeFrom(newTarget, FunctionPrototype);
        }

        return function;
    }

    /// <summary>HostEnsureCanCompileStrings: the host (its Content Security Policy) may refuse with an EvalError.</summary>
    private void EnsureCanCompileStrings()
    {
        if (Host.CheckStringCompilation() is { } refusal)
        {
            throw new JsThrow(MakeError("EvalError", refusal));
        }
    }

    /// <summary>The global eval, called indirectly: the code runs in the global scope; its value is its completion value.</summary>
    private object IndirectEval(object value)
    {
        if (value is not string text)
        {
            return value;
        }

        EnsureCanCompileStrings();
        var parsed = JavaScriptParser.ParseScript(text);
        if (parsed.Error is { } error)
        {
            throw new JsThrow(MakeError("SyntaxError", error.Message));
        }

        FunctionCode code;
        try
        {
            code = Compiler.CompileProgram(parsed.Program!, text, eval: true);
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            throw new JsThrow(MakeError("SyntaxError", notSupported.Message));
        }

        return code(null, GlobalObject, [], Undefined.Value);
    }
}
