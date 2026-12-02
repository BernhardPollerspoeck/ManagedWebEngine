namespace ManagedWebEngine.Script.Jint;

/// <summary>The script engine on Jint: one Jint engine per realm, with the limits of the realm's options.</summary>
public sealed class JintScriptEngine : IScriptEngine
{
    public IScriptRealm CreateRealm(ScriptRealmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new JintRealm(options);
    }
}
