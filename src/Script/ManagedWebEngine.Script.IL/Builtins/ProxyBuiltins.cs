using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The Proxy constructor and Proxy.revocable (ECMAScript 2025, 28.2).</summary>
internal sealed partial class Realm
{
    private void SetUpProxy()
    {
        // The Proxy constructor has no prototype property: a proxy's prototype is its target's.
        var ctor = new NativeFunction(this, "Proxy", 2,
            (_, _) => throw TypeError("Constructor Proxy requires 'new'"),
            (a, _) => ProxyCreate(A(a, 0), A(a, 1)));
        GlobalObject.DefineOwn("Proxy", new PropertySlot(ctor, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(ctor, "revocable", 2, (_, a) =>
        {
            var proxy = ProxyCreate(A(a, 0), A(a, 1));
            var core = proxy is JsProxy p ? p.Core : ((JsCallableProxy)proxy).Core;
            var revoke = new NativeFunction(this, string.Empty, 0, (_, _) =>
            {
                core.Revoke();
                return Undefined.Value;
            });
            var result = new JsObject(ObjectPrototype);
            Runtime.DefineData(result, "proxy", proxy);
            Runtime.DefineData(result, "revoke", revoke);
            return result;
        });
    }

    /// <summary>ProxyCreate (10.5.14): callable when the target is.</summary>
    private static JsObject ProxyCreate(object target, object handler)
    {
        if (target is not JsObject t || handler is not JsObject h)
        {
            throw TypeError("Cannot create proxy with a non-object as target or handler");
        }

        var core = new ProxyCore(t, h);
        return t is JsFunction function ? new JsCallableProxy(core, function) : new JsProxy(core);
    }
}
