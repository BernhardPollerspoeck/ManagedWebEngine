using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Modules;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// Jint's host with the string compilation check of the script host (<see cref="IScriptHost.CheckStringCompilation"/>):
/// eval and the Function constructors throw an <c>EvalError</c> with the host's message when it refuses (HTML,
/// "HostEnsureCanCompileStrings", which the Content Security Policy uses for 'unsafe-eval'), and <c>import.meta.url</c> of
/// a module script, its base URL (HTML, "HostGetImportMetaProperties"), which Jint up to 4.10 filled itself and 4.11 leaves to
/// the host; <paramref name="importMetaUrl"/> maps a module's key to it.
/// </summary>
internal sealed class CompilationCheckingHost(IScriptHost host, Func<string, string> importMetaUrl) : Host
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

    public override List<KeyValuePair<JsValue, JsValue>> GetImportMetaProperties(Module module) =>
        [new(new JsString("url"), new JsString(importMetaUrl(module.Location)))];
}
