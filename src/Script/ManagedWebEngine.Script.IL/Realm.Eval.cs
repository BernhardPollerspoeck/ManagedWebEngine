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

        return CompileAndRunEval(text, strict, env, inParameters, DebugState);
    }

    /// <summary>
    /// A tool's evaluation (CDP Runtime.evaluate and callFunctionOn, #1473): global eval code without the host's check, as in
    /// Jint and Chrome, where the page's Content Security Policy does not apply to the tools. It is no script of the debugger.
    /// </summary>
    private object ToolEval(string text) => CompileAndRunEval(text, false, null, false, null);

    /// <summary>
    /// The factory of an event handler content attribute (#1475): global code without the string compilation check, since
    /// inline handlers are checked by the host's own CSP check of the attribute (IScriptHost.AllowsEventHandlerAttribute). With
    /// a debugger it is a script of its own and pauses, as the page's eval code. It runs in this realm also when another realm's
    /// code compiles the handler (the parent reads a frame element's handler, #1638), so the handler is this realm's function.
    /// </summary>
    public object HandlerEval(string text) => ReferenceEquals(Operations.CurrentRealm, this)
        ? CompileAndRunEval(text, false, null, false, DebugState)
        : RunCalledFromOtherRealm(() => CompileAndRunEval(text, false, null, false, DebugState));

    /// <summary>
    /// Compiles and runs eval code in a frame of its own (Error.prototype.stack names it &lt;anonymous&gt;, as V8 does). With a
    /// <paramref name="debugger"/> the code is a script of its own (no URL, as Chrome's VM scripts) with sequence points, made
    /// once per text and strictness in the realm (<see cref="DebugEval"/>); otherwise it comes from the engine's eval cache.
    /// <paramref name="origin"/> names the frame of an engine's own script (RunBindingScript), so the console leaves it out.
    /// </summary>
    private object CompileAndRunEval(string text, bool strict, Env? env, bool inParameters, ILDebugger? debugger,
        ScriptOrigin? origin = null)
    {
        EvalCode code;
        try
        {
            bool declaresArguments;
            string? syntaxError;
            code = (debugger is null
                    ? _engine.CompileEval(text, strict, out declaresArguments, out syntaxError)
                    : DebugEval(text, strict, debugger, out declaresArguments, out syntaxError))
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

        EnterCall(null, origin ?? AnonymousOrigin());
        try
        {
            return code(env);
        }
        finally
        {
            ExitCall();
        }
    }

    // The page's eval code with a debugger, by strictness and text: so a page that evaluates the same text again and again adds
    // one script to the Sources tab, not one per call.
    private readonly Dictionary<(bool Strict, string Text), (EvalCode Code, bool DeclaresArguments)> _debugEval = [];

    private EvalCode? DebugEval(string text, bool strict, ILDebugger debugger, out bool declaresArguments, out string? syntaxError)
    {
        syntaxError = null;
        if (_debugEval.TryGetValue((strict, text), out var known))
        {
            declaresArguments = known.DeclaresArguments;
            return known.Code;
        }

        declaresArguments = false;
        var parsed = CompileTime.Measure(() => JavaScriptParser.ParseScript(text, new ParserOptions { Strict = strict }));
        if (parsed.Error is { } error)
        {
            syntaxError = error.Message;
            return null;
        }

        var program = parsed.Program!;
        var code = CompileTime.Measure(() => Compiler.CompileEval(program, text, debugger.Parsed(string.Empty, text, 0, program)));
        declaresArguments = !program.Strict && program.Scope.VarNames.Contains("arguments");
        _debugEval[(strict, text)] = (code, declaresArguments);
        return code;
    }
}
