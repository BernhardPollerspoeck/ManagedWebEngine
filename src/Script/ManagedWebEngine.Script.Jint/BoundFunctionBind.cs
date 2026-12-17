using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// Function.prototype.bind of a bound function (ECMA-262, 20.2.3.2): Jint 4.6.2 throws a TypeError without a message when a
/// bound function is bound again, which TinyMCE does with its walker's methods (#1432). Such a call binds the bound
/// function's target with its this value and its arguments followed by the new ones, which calls and constructs the same,
/// and names the result "bound " and the bound function's name, as the standard does. Every other call is Jint's.
/// </summary>
internal static class BoundFunctionBind
{
    /// <summary>Replaces the realm's Function.prototype.bind.</summary>
    public static void Install(Engine engine)
    {
        var prototype = engine.Intrinsics.Function.Get("prototype").AsObject();
        var original = prototype.Get("bind");
        var bind = new ClrFunction(engine, "bind", (thisValue, arguments) =>
        {
            if (thisValue is not BindFunction bound)
            {
                return engine.Call(original, thisValue, arguments);
            }

            var name = bound.Get("name");
            JsValue[] boundArguments = [bound.BoundThis, .. bound.BoundArguments, .. arguments.Length > 1 ? arguments[1..] : []];
            var result = engine.Call(original, bound.BoundTargetFunction, boundArguments).AsObject();
            result.DefineOwnProperty("name", new PropertyDescriptor("bound " + (name is JsString text ? text.ToString() : string.Empty),
                writable: false, enumerable: false, configurable: true));
            return result;
        }, 1);
        prototype.FastSetProperty("bind", new PropertyDescriptor(bind, writable: true, enumerable: false, configurable: true));
    }
}
