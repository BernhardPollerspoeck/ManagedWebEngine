using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Error and the native errors (ECMAScript 2025, 20.5), with the cause option and a Chrome-style stack.</summary>
internal sealed partial class Realm
{
    /// <summary>The one frame of a stack without real frames (a realm without a debugger).</summary>
    public const string AnonymousFrame = "\n    at <anonymous>";

    /// <summary>The stack text as Chrome writes it: the frames of a realm with a debugger, otherwise one anonymous frame.</summary>
    private string StackOf(string name, string message) =>
        (message.Length == 0 ? name : name + ": " + message) + (StackFrames() ?? AnonymousFrame);

    /// <summary>The real frames of Error.prototype.stack (Debugger.cs), in a realm with a debugger only; null otherwise.</summary>
    public string? StackFrames() => DebugState?.StackFrames();

    private JsObject NewError(JsObject prototype, object message, object options)
    {
        // Its stack is made when it is first read (JsError), so a subclass can still set name and message (#1407).
        var error = new JsError(prototype);
        var text = message is Undefined ? string.Empty : Operations.ToString(message);
        if (message is not Undefined)
        {
            error.SetHidden("message", text);
        }

        if (options is JsObject o && HasProperty(o, "cause"))
        {
            error.SetHidden("cause", Get(o, "cause"));
        }

        return error;
    }

    private void SetUpErrors()
    {
        var p = ErrorPrototype;
        var errorCtor = Constructor("Error", 1, p, (_, a) => NewError(ErrorPrototype, A(a, 0), A(a, 1)),
            (a, nt) => NewError(PrototypeFrom(nt, ErrorPrototype), A(a, 0), A(a, 1)));
        // Error.isError (TC39 proposal, stage 3): whether the value has [[ErrorData]].
        Method(errorCtor, "isError", 1, (_, a) => A(a, 0) is JsObject { Internal: "Error" });
        p.SetHidden("name", "Error");
        p.SetHidden("message", string.Empty);
        Method(p, "toString", 0, (t, _) =>
        {
            if (t is not JsObject o)
            {
                throw TypeError("Error.prototype.toString called on non-object");
            }

            var name = Get(o, "name") is Undefined ? "Error" : Operations.ToString(Get(o, "name"));
            var message = Get(o, "message") is Undefined ? string.Empty : Operations.ToString(Get(o, "message"));
            return name.Length == 0 ? message : message.Length == 0 ? name : name + ": " + message;
        });
        ErrorPrototypes["Error"] = p;
        foreach (var name in new[] { "TypeError", "RangeError", "ReferenceError", "SyntaxError", "EvalError", "URIError" })
        {
            var prototype = new JsObject(p);
            ErrorPrototypes[name] = prototype;
            prototype.SetHidden("name", name);
            prototype.SetHidden("message", string.Empty);
            var ctor = Constructor(name, 1, prototype, (_, a) => NewError(prototype, A(a, 0), A(a, 1)),
                (a, nt) => NewError(PrototypeFrom(nt, prototype), A(a, 0), A(a, 1)));
            ctor.Prototype = errorCtor;
        }
    }
}
