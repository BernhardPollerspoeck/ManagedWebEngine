using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Code made from strings at run time: the Function constructor (CreateDynamicFunction, so <c>class X extends Function</c>
/// constructs). eval, direct and indirect, is in Realm.Eval.cs (#1417).
/// </summary>
internal sealed partial class Realm
{
    // The Function constructor's templates with a debugger, by text (see CreateDynamicFunction).
    private readonly Dictionary<string, FunctionTemplate> _debugFunctions = new(StringComparer.Ordinal);

    /// <summary>The Function constructor: <c>new Function('a', 'b', 'return a + b')</c>; new.target gives the prototype.</summary>
    private object CreateDynamicFunction(object[] arguments, JsFunction? newTarget)
    {
        var parameters = arguments.Length > 1 ? string.Join(",", arguments[..^1].Select(a => Operations.ToString(a))) : string.Empty;
        var body = arguments.Length > 0 ? Operations.ToString(arguments[^1]) : string.Empty;
        EnsureCanCompileStrings();

        // As the spec does, the parameters are checked on their own as formal parameters and the body on its own as a
        // function body, so a comment or a brace cannot reach from one into the other (#1409).
        // The parses count as compiling (#1650).
        CompileTime.Measure(() =>
        {
            ParseSingleFunction($"function anonymous({parameters}\n) {{\n}}");
            ParseSingleFunction($"function anonymous(\n) {{\n{body}\n}}");
            return 0;
        });
        var text = $"(function anonymous({parameters}\n) {{\n{body}\n}})";
        var parsed = CompileTime.Measure(() => JavaScriptParser.ParseScript(text));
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
        // With a debugger the function's text is a script of its own (no URL, as Chrome's VM scripts) with sequence points, made
        // once per text in the realm, so a page that makes the same function again and again adds one script to the Sources tab.
        if (DebugState is null || !_debugFunctions.TryGetValue(text, out var template))
        {
            template = Compiler.DynamicFunction(node, text);
            try
            {
                _ = template.Code;
            }
            catch (NotSupportedSyntaxException notSupported)
            {
                throw new JsThrow(MakeError("SyntaxError", notSupported.Message));
            }

            if (DebugState is { } debugger)
            {
                template = Compiler.DynamicFunction(node, text, debugger.Parsed(string.Empty, text, 0, parsed.Program));
                _debugFunctions[text] = template;
            }
        }

        // Its frames are <anonymous> in Error.prototype.stack, as V8's, with the lines of its text (the body on line 3).
        var function = new ScriptFunctionObject(this, template, null) { Origin = AnonymousOrigin() };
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
}
