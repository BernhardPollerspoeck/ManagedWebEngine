using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>The Reflect object (ECMAScript 2025, 28.1): each function calls one internal method of its target.</summary>
internal sealed partial class Realm
{
    private void SetUpReflect()
    {
        var r = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("Reflect", new PropertySlot(r, PropertyFlags.Writable | PropertyFlags.Configurable));
        r.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Reflect", PropertyFlags.Configurable));

        static JsObject Target(object value, string name) =>
            value as JsObject ?? throw TypeError($"Reflect.{name} called on non-object");

        Method(r, "apply", 3, (_, a) =>
        {
            if (A(a, 0) is not JsFunction function)
            {
                throw TypeError("Function.prototype.apply was called on " + ToDisplay(A(a, 0)) + ", which is not a function");
            }

            return function.Call(A(a, 1), Operations.ListFromArrayLike(A(a, 2)));
        });
        Method(r, "construct", 2, (_, a) =>
        {
            if (A(a, 0) is not JsFunction { IsConstructor: true } target)
            {
                throw TypeError(ToDisplay(A(a, 0)) + " is not a constructor");
            }

            var newTarget = a.Length > 2 ? A(a, 2) : target;
            if (newTarget is not JsFunction { IsConstructor: true } nt)
            {
                throw TypeError(ToDisplay(newTarget) + " is not a constructor");
            }

            return target.Construct(Operations.ListFromArrayLike(A(a, 1)), nt);
        });
        Method(r, "defineProperty", 3, (_, a) =>
        {
            var target = Target(A(a, 0), "defineProperty");
            var key = ToPropertyKey(A(a, 1));
            return target.DefineOwnProperty(key, ToPropertyDescriptor(A(a, 2)));
        });
        Method(r, "deleteProperty", 2, (_, a) => Target(A(a, 0), "deleteProperty").Delete(ToPropertyKey(A(a, 1))));
        Method(r, "get", 2, (_, a) =>
        {
            var target = Target(A(a, 0), "get");
            return target.Get(ToPropertyKey(A(a, 1)), a.Length > 2 ? a[2] : target);
        });
        Method(r, "getOwnPropertyDescriptor", 2, (_, a) =>
        {
            var target = Target(A(a, 0), "getOwnPropertyDescriptor");
            return target.GetOwnProperty(ToPropertyKey(A(a, 1))) is { } slot ? FromPropertyDescriptor(PropertyDescriptor.FromSlot(slot)) : Undefined.Value;
        });
        Method(r, "getPrototypeOf", 1, (_, a) => (object?)Target(A(a, 0), "getPrototypeOf").GetPrototypeOf()!);
        Method(r, "has", 2, (_, a) => Target(A(a, 0), "has").HasProperty(ToPropertyKey(A(a, 1))));
        Method(r, "isExtensible", 1, (_, a) => Target(A(a, 0), "isExtensible").IsExtensible());
        Method(r, "ownKeys", 1, (_, a) => MakeArray(Target(A(a, 0), "ownKeys").OwnPropertyKeys()));
        Method(r, "preventExtensions", 1, (_, a) => Target(A(a, 0), "preventExtensions").PreventExtensions());
        Method(r, "set", 3, (_, a) =>
        {
            var target = Target(A(a, 0), "set");
            return target.Set(ToPropertyKey(A(a, 1)), A(a, 2), a.Length > 3 ? a[3] : target);
        });
        Method(r, "setPrototypeOf", 2, (_, a) =>
        {
            var target = Target(A(a, 0), "setPrototypeOf");
            return A(a, 1) is JsObject or null
                ? target.SetPrototypeOf(A(a, 1) as JsObject)
                : throw TypeError("Object prototype may only be an Object or null: " + ToDisplay(A(a, 1)));
        });
    }
}
