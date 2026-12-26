using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>eval: the global function (indirect eval) and the code both kinds of eval run.</summary>
internal sealed partial class Realm
{
    /// <summary>%eval%: a call of this function by the name eval is a direct eval.</summary>
    public JsFunction EvalFunction { get; private set; } = null!;

    /// <summary>The global eval called other than directly: global code, strict only if the text says so.</summary>
    private object IndirectEval(object argument) => argument is string text ? RunEval(text, false, null, false) : argument;

    /// <summary>
    /// Compiles and runs eval code. The host decides first whether strings may be compiled (the Content Security Policy's
    /// 'unsafe-eval', as for Jint): a refusal throws an EvalError with its message.
    /// </summary>
    public object RunEval(string text, bool strict, Env? env, bool inParameters)
    {
        if (Host.CheckStringCompilation() is { } refusal)
        {
            throw new JsThrow(MakeError("EvalError", refusal));
        }

        return DebugState is { } debugger ? CompileAndRunDebuggableEval(text, strict, env, inParameters, debugger)
            : CompileAndRunEval(text, strict, env, inParameters);
    }

    /// <summary>
    /// The page's eval with a debugger: its code is a script of its own (no URL, as Chrome's VM scripts) with sequence points,
    /// compiled outside the engine's eval cache.
    /// </summary>
    private object CompileAndRunDebuggableEval(string text, bool strict, Env? env, bool inParameters, ILDebugger debugger)
    {
        var parsed = JavaScriptParser.ParseScript(text, new ParserOptions { Strict = strict });
        if (parsed.Error is { } error)
        {
            throw new JsThrow(MakeError("SyntaxError", error.Message));
        }

        var program = parsed.Program!;
        if (inParameters && !program.Strict && program.Scope.VarNames.Contains("arguments"))
        {
            throw new JsThrow(MakeError("SyntaxError", "Identifier 'arguments' has already been declared"));
        }

        EvalCode code;
        try
        {
            code = Compiler.CompileEval(program, text, debugger.Parsed(string.Empty, text, 0, program));
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            throw new JsThrow(MakeError("SyntaxError", notSupported.Message));
        }
        catch (InvalidOperationException compileError)
        {
            throw new JsThrow(MakeError("SyntaxError", "This control flow is not supported yet (" + compileError.Message + ")"));
        }

        return code(env);
    }

    /// <summary>
    /// A tool's evaluation (CDP Runtime.evaluate and callFunctionOn, #1473): global eval code without the host's check, as in
    /// Jint and Chrome, where the page's Content Security Policy does not apply to the tools.
    /// </summary>
    private object ToolEval(string text) => CompileAndRunEval(text, false, null, false);

    private object CompileAndRunEval(string text, bool strict, Env? env, bool inParameters)
    {
        EvalCode code;
        try
        {
            code = _engine.CompileEval(text, strict, out var declaresArguments, out var syntaxError)
                ?? throw new JsThrow(MakeError("SyntaxError", syntaxError!));
            // A sloppy eval in a parameter's default value must not declare a var named arguments (PerformEval).
            if (inParameters && declaresArguments)
            {
                throw new JsThrow(MakeError("SyntaxError", "Identifier 'arguments' has already been declared"));
            }
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            throw new JsThrow(MakeError("SyntaxError", notSupported.Message));
        }
        catch (InvalidOperationException compileError)
        {
            throw new JsThrow(MakeError("SyntaxError", "This control flow is not supported yet (" + compileError.Message + ")"));
        }

        return code(env);
    }
}
