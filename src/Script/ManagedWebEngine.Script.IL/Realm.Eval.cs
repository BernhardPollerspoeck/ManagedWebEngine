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

        return CompileAndRunEval(text, strict, env, inParameters);
    }

    /// <summary>
    /// A tool's evaluation (CDP Runtime.evaluate and callFunctionOn, #1473): global eval code without the host's check, as in
    /// Jint and Chrome, where the page's Content Security Policy does not apply to the tools.
    /// </summary>
    private object ToolEval(string text) => CompileAndRunEval(text, false, null, false);

    /// <summary>
    /// The factory of an event handler content attribute (#1475): global code without the string compilation check, since
    /// inline handlers are checked by the host's own CSP check of the attribute (IScriptHost.AllowsEventHandlerAttribute).
    /// </summary>
    public object HandlerEval(string text) => CompileAndRunEval(text, false, null, false);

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
