using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Error and the native errors (ECMAScript 2025, 20.5), with the cause option and a Chrome-style stack.</summary>
internal sealed partial class Realm
{
    /// <summary>The one frame of a stack made while no script code runs.</summary>
    public const string AnonymousFrame = "\n    at <anonymous>";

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
        SetUpErrorStack(p);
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

    /// <summary>
    /// The accessor Error.prototype.stack (the error stack accessor proposal): the getter returns the stack text of an object
    /// with [[ErrorData]] and undefined for any other; the setter is SetterThatIgnoresPrototypeProperties, so it makes an own
    /// data property on the receiver, and throws for this realm's Error.prototype itself.
    /// </summary>
    private void SetUpErrorStack(JsObject home)
    {
        var getter = new NativeFunction(this, "get stack", 0, (t, _) => t switch
        {
            JsError error => error.Stack,
            // An error object that is no JsError (AggregateError, DOMException): the first line of a stack, no frames.
            JsObject { Internal: "Error" } error => ErrorLine(error),
            JsObject => Undefined.Value,
            _ => throw new JsThrow(MakeError("TypeError", "Error.prototype.stack getter called on non-object")),
        });
        var setter = new NativeFunction(this, "set stack", 1, (t, a) =>
        {
            if (t is not JsObject o)
            {
                throw new JsThrow(MakeError("TypeError", "Error.prototype.stack setter called on non-object"));
            }

            if (A(a, 0) is not string value)
            {
                throw new JsThrow(MakeError("TypeError", "Error.prototype.stack must be set to a string"));
            }

            if (ReferenceEquals(o, home))
            {
                throw new JsThrow(MakeError("TypeError", "Cannot set stack on Error.prototype"));
            }

            if (o.GetOwnProperty("stack") is null)
            {
                var descriptor = PropertyDescriptor.Data(value, PropertyFlags.Writable | PropertyFlags.Enumerable | PropertyFlags.Configurable);
                if (!o.DefineOwnProperty("stack", descriptor))
                {
                    throw new JsThrow(MakeError("TypeError", "Cannot define property stack, object is not extensible"));
                }
            }
            else if (!o.Set("stack", value, o))
            {
                throw new JsThrow(MakeError("TypeError", "Cannot assign to read only property 'stack' of object"));
            }

            return Undefined.Value;
        });
        home.DefineOwn("stack", new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = getter, Setter = setter });
    }

    private static string ErrorLine(JsObject error)
    {
        var name = Get(error, "name") is Undefined ? "Error" : Operations.ToString(Get(error, "name"));
        var message = Get(error, "message") is Undefined ? string.Empty : Operations.ToString(Get(error, "message"));
        return name.Length == 0 ? message : message.Length == 0 ? name : name + ": " + message;
    }
}
