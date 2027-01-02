using System.Globalization;
using System.Text;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The standard library's registration and shared helpers; each built-in lives in its own file under Builtins/.
/// </summary>
internal sealed partial class Realm
{
    private NativeFunction Method(JsObject target, string name, int length, Func<object, object[], object> code)
    {
        var function = new NativeFunction(this, name, length, code);
        target.DefineOwn(name, new PropertySlot(function, PropertyFlags.Writable | PropertyFlags.Configurable));
        return function;
    }

    private NativeFunction Constructor(string name, int length, JsObject prototype, Func<object, object[], object> call, Func<object[], JsFunction, object> construct)
    {
        var constructor = new NativeFunction(this, name, length, call, construct);
        constructor.DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.None));
        prototype.DefineOwn("constructor", new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        GlobalObject.DefineOwn(name, new PropertySlot(constructor, PropertyFlags.Writable | PropertyFlags.Configurable));
        return constructor;
    }

    private JsObject PrototypeFrom(JsFunction newTarget, JsObject fallback) => Get(newTarget, "prototype") as JsObject ?? fallback;

    private static object A(object[] args, int i) => Arg(args, i);

    private static double Clamp(object value, double length, double fallback)
    {
        if (value is Undefined)
        {
            return fallback;
        }

        var relative = ToIntegerOrInfinity(value);
        return relative < 0 ? Math.Max(length + relative, 0) : Math.Min(relative, length);
    }

    private void SetUpGlobals()
    {
        var g = GlobalObject;
        g.DefineOwn("globalThis", new PropertySlot(g, PropertyFlags.Writable | PropertyFlags.Configurable));
        g.DefineOwn("NaN", new PropertySlot(double.NaN, PropertyFlags.None));
        g.DefineOwn("Infinity", new PropertySlot(double.PositiveInfinity, PropertyFlags.None));
        g.DefineOwn("undefined", new PropertySlot(Undefined.Value, PropertyFlags.None));
        SetUpGlobalFunctions();
        EvalFunction = Method(g, "eval", 1, (_, a) => IndirectEval(A(a, 0)));
        SetUpObject();
        SetUpFunction();
        SetUpArray();
        SetUpString();
        SetUpNumberAndBoolean();
        SetUpMath();
        SetUpJson();
        SetUpDate();
        SetUpIntl();
        SetUpErrors();
        SetUpSymbol();
        SetUpIterators();
        SetUpRegExp();
        SetUpIteratorHelpers();
        SetUpSegmenter();
        SetUpAggregateError();
        SetUpPromise();
        SetUpGenerators();
        SetUpDisposables();
        SetUpBigInt();
        SetUpMapAndSet();
        SetUpWeakCollections();
        SetUpBinaryData();
        SetUpProxy();
        SetUpReflect();
        SetUpTemporal();
        SetUpHost();
        // As in Chrome and the Jint realm: only a cross-origin isolated realm has SharedArrayBuffer on its global (#1469).
        if (!_options.CrossOriginIsolated)
        {
            g.DeleteOwn("SharedArrayBuffer");
        }
    }

    private double LengthOf(JsObject o) => o is JsArray array ? array.Items.Count : Math.Max(0, Math.Min(ToIntegerOrInfinity(Get(o, "length")), 9007199254740991));

    private void SetUpHost()
    {
        var console = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("console", new PropertySlot(console, PropertyFlags.Writable | PropertyFlags.Configurable));
        foreach (var (name, level) in new[] { ("log", ScriptConsoleLevel.Log), ("info", ScriptConsoleLevel.Info), ("warn", ScriptConsoleLevel.Warn), ("error", ScriptConsoleLevel.Error), ("debug", ScriptConsoleLevel.Debug) })
        {
            Method(console, name, 0, (_, a) =>
            {
                Host.Console(level, string.Join(" ", a.Select(v => Operations.ToString(v))), _options.DocumentUrl, 0);
                return Undefined.Value;
            });
        }

        // console.assert (Console Standard, #1614): nothing for a true condition, otherwise an error line "Assertion failed" with the rest.
        Method(console, "assert", 0, (_, a) =>
        {
            if (a.Length == 0 || !Operations.ToBoolean(a[0]))
            {
                Host.Console(ScriptConsoleLevel.Error,
                    a.Length > 1 ? "Assertion failed: " + string.Join(" ", a.Skip(1).Select(v => Operations.ToString(v))) : "Assertion failed",
                    _options.DocumentUrl, 0);
            }

            return Undefined.Value;
        });

        Method(GlobalObject, "queueMicrotask", 1, (_, a) =>
        {
            QueueMicrotask(new Callback(A(a, 0) as JsFunction ?? throw TypeError("The callback provided as parameter 1 is not a function.")));
            return Undefined.Value;
        });
        Method(GlobalObject, "setTimeout", 2, (_, a) => (double)Host.SetTimer(new Callback(A(a, 0) as JsFunction ?? throw TypeError("The callback is not a function.")), ToNumber(A(a, 1)) is var d && double.IsNaN(d) ? 0 : d, false));
        Method(GlobalObject, "setInterval", 2, (_, a) => (double)Host.SetTimer(new Callback(A(a, 0) as JsFunction ?? throw TypeError("The callback is not a function.")), ToNumber(A(a, 1)) is var d && double.IsNaN(d) ? 0 : d, true));
        Method(GlobalObject, "clearTimeout", 1, (_, a) =>
        {
            Host.ClearTimer((int)ToNumber(A(a, 0)));
            return Undefined.Value;
        });
        Method(GlobalObject, "clearInterval", 1, (_, a) =>
        {
            Host.ClearTimer((int)ToNumber(A(a, 0)));
            return Undefined.Value;
        });
    }


}
