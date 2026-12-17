namespace ManagedWebEngine.Script.IL;

/// <summary>eval: the global function (indirect eval) and the code both kinds of eval run.</summary>
internal sealed partial class Realm
{
    /// <summary>%eval%: a call of this function by the name eval is a direct eval.</summary>
    public JsFunction EvalFunction { get; private set; } = null!;

    /// <summary>The global eval called other than directly: global code, strict only if the text says so.</summary>
    private object IndirectEval(object argument) => argument is string text ? RunEval(text, false, null) : argument;

    /// <summary>
    /// Compiles and runs eval code. The host decides first whether strings may be compiled (the Content Security Policy's
    /// 'unsafe-eval', as for Jint): a refusal throws an EvalError with its message.
    /// </summary>
    public object RunEval(string text, bool strict, Env? env)
    {
        if (Host.CheckStringCompilation() is { } refusal)
        {
            throw new JsThrow(MakeError("EvalError", refusal));
        }

        EvalCode code;
        try
        {
            code = _engine.CompileEval(text, strict, out var syntaxError) ?? throw new JsThrow(MakeError("SyntaxError", syntaxError!));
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
