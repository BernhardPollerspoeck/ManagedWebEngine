using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>A DisposableStack or AsyncDisposableStack: its [[DisposableState]] and [[DisposeCapability]].</summary>
internal sealed class JsDisposableStack(JsObject prototype, bool async, DisposeCapability capability) : JsObject(prototype)
{
    public bool Async { get; } = async;

    public DisposeCapability Capability { get; set; } = capability;

    public bool Disposed { get; set; }
}

/// <summary>
/// Explicit resource management (ECMAScript 2026, #1470): SuppressedError, DisposableStack, AsyncDisposableStack,
/// %Iterator.prototype%[@@dispose] and %AsyncIteratorPrototype%[@@asyncDispose]; Symbol.dispose and Symbol.asyncDispose
/// are well-known symbols (<see cref="JsSymbol.WellKnown"/>).
/// </summary>
internal sealed partial class Realm
{
    /// <summary>The SuppressedError DisposeResources makes when a disposal throws after another error.</summary>
    public JsObject MakeSuppressedError(object error, object suppressed)
    {
        var result = new JsError(ErrorPrototypes["SuppressedError"]);
        result.SetHidden("error", error);
        result.SetHidden("suppressed", suppressed);
        return result;
    }

    private void SetUpDisposables()
    {
        SetUpSuppressedError();
        SetUpDisposableStack(async: false);
        SetUpDisposableStack(async: true);
        SymbolMethod(IteratorPrototype, JsSymbol.Dispose, "[Symbol.dispose]", 0, (t, _) =>
        {
            if (GetMethod(t, "return") is { } method)
            {
                method.Call(t, []);
            }

            return Undefined.Value;
        });
        SymbolMethod(AsyncIteratorPrototype, JsSymbol.AsyncDispose, "[Symbol.asyncDispose]", 0, (t, _) =>
        {
            var promise = new JsPromise(PromisePrototype);
            try
            {
                if (GetMethod(t, "return") is not { } method)
                {
                    ResolvePromise(promise, Undefined.Value);
                    return promise;
                }

                var wrapper = PromiseResolveIntrinsic(method.Call(t, [Undefined.Value]));
                PerformPromiseThen(wrapper, _ => ResolvePromise(promise, Undefined.Value), reason => RejectPromise(promise, reason));
            }
            catch (JsThrow thrown)
            {
                RejectPromise(promise, thrown.Value);
            }

            return promise;
        });
    }

    private void SetUpSuppressedError()
    {
        var prototype = new JsObject(ErrorPrototype);
        ErrorPrototypes["SuppressedError"] = prototype;
        prototype.SetHidden("name", "SuppressedError");
        prototype.SetHidden("message", string.Empty);
        JsObject Make(JsObject proto, object[] a)
        {
            var error = new JsError(proto);
            if (A(a, 2) is not Undefined)
            {
                error.SetHidden("message", Operations.ToString(A(a, 2)));
            }

            error.SetHidden("error", A(a, 0));
            error.SetHidden("suppressed", A(a, 1));
            return error;
        }

        var ctor = Constructor("SuppressedError", 3, prototype, (_, a) => Make(prototype, a), (a, nt) => Make(PrototypeFrom(nt, prototype), a));
        ctor.Prototype = (JsObject)Get(GlobalObject, "Error");
    }

    private void SetUpDisposableStack(bool async)
    {
        var name = async ? "AsyncDisposableStack" : "DisposableStack";
        var prototype = new JsObject(ObjectPrototype);
        Constructor(name, 0, prototype,
            (_, _) => throw TypeError($"Constructor {name} requires 'new'"),
            (_, nt) => new JsDisposableStack(PrototypeFrom(nt, prototype), async, new DisposeCapability()));

        JsDisposableStack This(object t, string method) => t is JsDisposableStack stack && stack.Async == async
            ? stack
            : throw TypeError($"Method {name}.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        JsDisposableStack Pending(object t, string method)
        {
            var stack = This(t, method);
            return stack.Disposed ? throw ReferenceError($"{name} already disposed") : stack;
        }

        Getter(prototype, "disposed", "disposed", t => This(t, "disposed").Disposed);
        Method(prototype, "use", 1, (t, a) =>
        {
            var stack = Pending(t, "use");
            stack.Capability.Add(A(a, 0), async);
            return A(a, 0);
        });
        Method(prototype, "adopt", 2, (t, a) =>
        {
            var stack = Pending(t, "adopt");
            if (A(a, 1) is not JsFunction onDispose)
            {
                throw TypeError($"{ToDisplay(A(a, 1))} is not a function");
            }

            var value = A(a, 0);
            stack.Capability.AddMethod(new NativeFunction(this, string.Empty, 0, (_, _) => onDispose.Call(Undefined.Value, [value])), async);
            return value;
        });
        Method(prototype, "defer", 1, (t, a) =>
        {
            var stack = Pending(t, "defer");
            if (A(a, 0) is not JsFunction onDispose)
            {
                throw TypeError($"{ToDisplay(A(a, 0))} is not a function");
            }

            stack.Capability.AddMethod(onDispose, async);
            return Undefined.Value;
        });
        Method(prototype, "move", 0, (t, _) =>
        {
            var stack = Pending(t, "move");
            var moved = new JsDisposableStack(prototype, async, stack.Capability.Move());
            stack.Disposed = true;
            return moved;
        });
        prototype.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot(name, PropertyFlags.Configurable));
        if (!async)
        {
            var dispose = Method(prototype, "dispose", 0, (t, _) =>
            {
                var stack = This(t, "dispose");
                if (!stack.Disposed)
                {
                    stack.Disposed = true;
                    stack.Capability.DisposeSync(null);
                }

                return Undefined.Value;
            });
            prototype.DefineOwnKey(JsSymbol.Dispose, new PropertySlot(dispose, PropertyFlags.Writable | PropertyFlags.Configurable));
            return;
        }

        var disposeAsync = Method(prototype, "disposeAsync", 0, (t, _) =>
        {
            var promise = new JsPromise(PromisePrototype);
            if (t is not JsDisposableStack { Async: true } stack)
            {
                RejectPromise(promise, MakeError("TypeError", $"Method {name}.prototype.disposeAsync called on incompatible receiver {ToDisplay(t)}"));
                return promise;
            }

            if (stack.Disposed)
            {
                ResolvePromise(promise, Undefined.Value);
                return promise;
            }

            stack.Disposed = true;
            var capability = stack.Capability;
            capability.Begin(null);
            DisposeAsyncSteps(capability, promise);
            return promise;
        });
        prototype.DefineOwnKey(JsSymbol.AsyncDispose, new PropertySlot(disposeAsync, PropertyFlags.Writable | PropertyFlags.Configurable));
    }

    /// <summary>The asynchronous DisposeResources of AsyncDisposableStack.prototype.disposeAsync: each value awaited in turn.</summary>
    private void DisposeAsyncSteps(DisposeCapability capability, JsPromise promise)
    {
        while (true)
        {
            var next = capability.Next();
            if (next == DisposeCapability.Done)
            {
                try
                {
                    capability.End();
                    ResolvePromise(promise, Undefined.Value);
                }
                catch (JsThrow thrown)
                {
                    RejectPromise(promise, thrown.Value);
                }

                return;
            }

            JsPromise awaited;
            try
            {
                awaited = PromiseResolveIntrinsic(next);
            }
            catch (JsThrow thrown)
            {
                capability.Fail(thrown.Value);
                continue;
            }

            PerformPromiseThen(awaited, _ => DisposeAsyncSteps(capability, promise), reason =>
            {
                capability.Fail(reason);
                DisposeAsyncSteps(capability, promise);
            });
            return;
        }
    }
}
