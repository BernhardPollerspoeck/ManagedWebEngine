using Jint.Native;
using Jint.Runtime;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// Jint's host with the string compilation check of the script host (<see cref="IScriptHost.CheckStringCompilation"/>):
/// eval and the Function constructors throw an <c>EvalError</c> with the host's message when it refuses (HTML,
/// "HostEnsureCanCompileStrings", which the Content Security Policy uses for 'unsafe-eval').
/// </summary>
internal sealed class CompilationCheckingHost(IScriptHost host) : Host
{
    public override void EnsureCanCompileStrings(Realm callerRealm, Realm evalRealm)
    {
        if (host.CheckStringCompilation() is { } refusal)
        {
            // The caller realm's own EvalError (Jint keeps its intrinsic internal), so instanceof EvalError holds in script.
            var evalError = callerRealm.GlobalObject.Get("EvalError");
            throw new JavaScriptException(Engine.Construct(evalError, [new JsString(refusal)]));
        }

        base.EnsureCanCompileStrings(callerRealm, evalRealm);
    }
}
