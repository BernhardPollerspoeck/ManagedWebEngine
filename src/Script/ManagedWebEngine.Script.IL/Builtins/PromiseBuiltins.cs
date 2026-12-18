using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

internal enum PromiseState
{
    Pending,
    Fulfilled,
    Rejected,
}

/// <summary>A promise (ECMAScript 2025, 27.2): its state, result and the reactions waiting for it.</summary>
internal sealed class JsPromise(JsObject? prototype) : JsObject(prototype)
{
    public PromiseState State;
    public object Result = Undefined.Value;
    public List<PromiseReaction>? Reactions = [];

    /// <summary>[[PromiseIsHandled]]: a reaction was added (or it was reported as unhandled once).</summary>
    public bool IsHandled;
}

/// <summary>
/// A reaction: the derived promise's capability (null for await, whose reactions resume the function) and the handlers,
/// script functions (or undefined) or the engine's own (<see cref="NativeFulfill"/>, <see cref="NativeReject"/>).
/// </summary>
internal sealed record PromiseReaction(PromiseCapability? Capability, object OnFulfilled, object OnRejected,
    Action<object>? NativeFulfill = null, Action<object>? NativeReject = null);

internal sealed record PromiseCapability(JsObject Promise, JsFunction Resolve, JsFunction Reject);

/// <summary>A promise job: run by the host as a microtask (IScriptHost.QueueMicrotask), the engine never runs it itself.</summary>
internal sealed class PromiseJob(Realm realm, Action job) : JsFunction(realm.FunctionPrototype)
{
    public override bool IsConstructor => false;

    public override object Call(object thisValue, object[] arguments)
    {
        job();
        return Undefined.Value;
    }
}

/// <summary>Promise (ECMAScript 2025, 27.2), its jobs through the host and the report of unhandled rejections.</summary>
internal sealed partial class Realm
{
    private readonly List<JsPromise> _unhandledRejections = [];
    private bool _rejectionCheckQueued;

    public JsObject PromisePrototype { get; private set; } = null!;

    public JsObject AsyncFunctionPrototype { get; private set; } = null!;

    private NativeFunction _promiseConstructor = null!;

    private void QueueJob(Action job) => Host.QueueMicrotask(new Callback(new PromiseJob(this, job)));

    private void SetUpPromise()
    {
        var p = PromisePrototype = new JsObject(ObjectPrototype);
        var ctor = _promiseConstructor = Constructor("Promise", 1, p,
            (_, _) => throw TypeError("Promise constructor cannot be invoked without 'new'"),
            (a, nt) =>
            {
                if (A(a, 0) is not JsFunction executor)
                {
                    throw TypeError($"Promise resolver {Display(A(a, 0))} is not a function");
                }

                var promise = new JsPromise(PrototypeFrom(nt, PromisePrototype));
                var (resolve, reject) = CreateResolvingFunctions(promise);
                try
                {
                    executor.Call(Undefined.Value, [resolve, reject]);
                }
                catch (JsThrow thrown)
                {
                    reject.Call(Undefined.Value, [thrown.Value]);
                }

                return promise;
            });
        Getter(ctor, JsSymbol.Species, "[Symbol.species]", t => t);
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Promise", PropertyFlags.Configurable));

        Method(p, "then", 2, (t, a) =>
        {
            if (t is not JsPromise promise)
            {
                throw TypeError($"Method Promise.prototype.then called on incompatible receiver {Display(t)}");
            }

            var capability = NewPromiseCapability(SpeciesConstructor(promise, ctor));
            PerformPromiseThen(promise, new PromiseReaction(capability, A(a, 0), A(a, 1)));
            return capability.Promise;
        });
        Method(p, "catch", 1, (t, a) => Invoke(t, "then", [Undefined.Value, A(a, 0)]));
        Method(p, "finally", 1, (t, a) =>
        {
            if (t is not JsObject promise)
            {
                throw TypeError($"Method Promise.prototype.finally called on incompatible receiver {Display(t)}");
            }

            var c = SpeciesConstructor(promise, ctor);
            if (A(a, 0) is not JsFunction onFinally)
            {
                return Invoke(promise, "then", [A(a, 0), A(a, 0)]);
            }

            var thenFinally = new NativeFunction(this, string.Empty, 1, (_, args) =>
            {
                var value = A(args, 0);
                var result = onFinally.Call(Undefined.Value, []);
                var awaited = PromiseResolve(c, result);
                return Invoke(awaited, "then", [new NativeFunction(this, string.Empty, 0, (_, _) => value)]);
            });
            var catchFinally = new NativeFunction(this, string.Empty, 1, (_, args) =>
            {
                var reason = A(args, 0);
                var result = onFinally.Call(Undefined.Value, []);
                var awaited = PromiseResolve(c, result);
                return Invoke(awaited, "then", [new NativeFunction(this, string.Empty, 0, (_, _) => throw new JsThrow(reason))]);
            });
            return Invoke(promise, "then", [thenFinally, catchFinally]);
        });

        Method(ctor, "resolve", 1, (t, a) => t is JsObject c ? PromiseResolve(c, A(a, 0)) : throw TypeError("PromiseResolve called on non-object"));
        Method(ctor, "reject", 1, (t, a) =>
        {
            var capability = NewPromiseCapability(t);
            capability.Reject.Call(Undefined.Value, [A(a, 0)]);
            return capability.Promise;
        });
        Method(ctor, "withResolvers", 0, (t, _) =>
        {
            var capability = NewPromiseCapability(t);
            var result = new JsObject(ObjectPrototype);
            CreateDataProperty(result, "promise", capability.Promise);
            CreateDataProperty(result, "resolve", capability.Resolve);
            CreateDataProperty(result, "reject", capability.Reject);
            return result;
        });
        Method(ctor, "try", 1, (t, a) =>
        {
            if (t is not JsObject)
            {
                throw TypeError("Promise.try called on non-object");
            }

            var capability = NewPromiseCapability(t);
            try
            {
                var result = Call(A(a, 0), Undefined.Value, a.Length > 1 ? a[1..] : [], "callback");
                capability.Resolve.Call(Undefined.Value, [result]);
            }
            catch (JsThrow thrown)
            {
                capability.Reject.Call(Undefined.Value, [thrown.Value]);
            }

            return capability.Promise;
        });
        Method(ctor, "all", 1, (t, a) => Combinator(t, A(a, 0), "all"));
        Method(ctor, "allSettled", 1, (t, a) => Combinator(t, A(a, 0), "allSettled"));
        Method(ctor, "any", 1, (t, a) => Combinator(t, A(a, 0), "any"));
        Method(ctor, "race", 1, (t, a) => Combinator(t, A(a, 0), "race"));

        // %AsyncFunction.prototype% (27.7.3): the prototype of async functions.
        AsyncFunctionPrototype = new JsObject(FunctionPrototype);
        AsyncFunctionPrototype.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("AsyncFunction", PropertyFlags.Configurable));
    }

    private static object Invoke(object target, string name, object[] arguments) => Call(Get(target, name), target, arguments, name);

    private static void CreateDataProperty(JsObject target, string key, object value) =>
        target.DefineOwn(key, new PropertySlot(value, PropertyFlags.Writable | PropertyFlags.Enumerable | PropertyFlags.Configurable));

    private static string Display(object value) => value switch
    {
        JsFunction => "function",
        JsObject => "#<Object>",
        string s => s,
        _ => Operations.ToString(value),
    };

    /// <summary>SpeciesConstructor (7.3.22).</summary>
    private JsObject SpeciesConstructor(JsObject target, JsObject fallback)
    {
        var c = Get(target, "constructor");
        if (c is Undefined)
        {
            return fallback;
        }

        if (c is not JsObject constructor)
        {
            throw TypeError("The .constructor property is not an object");
        }

        var species = Get(constructor, JsSymbol.Species);
        if (species is Undefined or null)
        {
            return fallback;
        }

        return species is JsFunction { IsConstructor: true } s ? s : throw TypeError("object.constructor[Symbol.species] is not a constructor");
    }

    /// <summary>NewPromiseCapability (27.2.1.5).</summary>
    private PromiseCapability NewPromiseCapability(object c)
    {
        if (c is not JsFunction { IsConstructor: true } constructor)
        {
            throw TypeError($"{Display(c)} is not a constructor");
        }

        if (ReferenceEquals(constructor, _promiseConstructor))
        {
            var promise = new JsPromise(PromisePrototype);
            var (res, rej) = CreateResolvingFunctions(promise);
            return new PromiseCapability(promise, res, rej);
        }

        object resolve = Undefined.Value;
        object reject = Undefined.Value;
        var executor = new NativeFunction(this, string.Empty, 2, (_, a) =>
        {
            if (resolve is not Undefined || reject is not Undefined)
            {
                throw TypeError("Promise executor has already been invoked with non-undefined arguments");
            }

            resolve = A(a, 0);
            reject = A(a, 1);
            return Undefined.Value;
        });
        var created = constructor.Construct([executor], constructor);
        if (resolve is not JsFunction resolveFunction)
        {
            throw TypeError("Promise resolve function is not callable");
        }

        if (reject is not JsFunction rejectFunction)
        {
            throw TypeError("Promise reject function is not callable");
        }

        return new PromiseCapability((JsObject)created, resolveFunction, rejectFunction);
    }

    /// <summary>CreateResolvingFunctions (27.2.1.3).</summary>
    private (JsFunction Resolve, JsFunction Reject) CreateResolvingFunctions(JsPromise promise)
    {
        var alreadyResolved = false;
        var resolve = new NativeFunction(this, string.Empty, 1, (_, a) =>
        {
            if (!alreadyResolved)
            {
                alreadyResolved = true;
                ResolvePromise(promise, A(a, 0));
            }

            return Undefined.Value;
        });
        var reject = new NativeFunction(this, string.Empty, 1, (_, a) =>
        {
            if (!alreadyResolved)
            {
                alreadyResolved = true;
                RejectPromise(promise, A(a, 0));
            }

            return Undefined.Value;
        });
        return (resolve, reject);
    }

    /// <summary>The steps of a promise resolve function (27.2.1.3.2) once it is not already resolved.</summary>
    public void ResolvePromise(JsPromise promise, object resolution)
    {
        if (ReferenceEquals(resolution, promise))
        {
            RejectPromise(promise, MakeError("TypeError", "Chaining cycle detected for promise #<Promise>"));
            return;
        }

        if (resolution is not JsObject thenable)
        {
            SettlePromise(promise, PromiseState.Fulfilled, resolution);
            return;
        }

        object then;
        try
        {
            then = Get(thenable, "then");
        }
        catch (JsThrow thrown)
        {
            RejectPromise(promise, thrown.Value);
            return;
        }

        if (then is not JsFunction thenFunction)
        {
            SettlePromise(promise, PromiseState.Fulfilled, resolution);
            return;
        }

        // NewPromiseResolveThenableJob (27.2.2.2).
        QueueJob(() =>
        {
            var (resolve, reject) = CreateResolvingFunctions(promise);
            try
            {
                thenFunction.Call(thenable, [resolve, reject]);
            }
            catch (JsThrow thrown)
            {
                reject.Call(Undefined.Value, [thrown.Value]);
            }
        });
    }

    public void RejectPromise(JsPromise promise, object reason)
    {
        if (!promise.IsHandled)
        {
            TrackRejection(promise);
        }

        SettlePromise(promise, PromiseState.Rejected, reason);
    }

    private void SettlePromise(JsPromise promise, PromiseState state, object result)
    {
        if (promise.State != PromiseState.Pending)
        {
            return;
        }

        var reactions = promise.Reactions!;
        promise.State = state;
        promise.Result = result;
        promise.Reactions = null;
        foreach (var reaction in reactions)
        {
            QueueReaction(reaction, state, result);
        }
    }

    /// <summary>PromiseResolve(%Promise%, value): the promise itself when it is one of this realm's with the intrinsic constructor.</summary>
    public JsPromise PromiseResolveIntrinsic(object value) => (JsPromise)PromiseResolve(_promiseConstructor, value);

    /// <summary>PromiseResolve (27.2.4.7.1).</summary>
    private JsObject PromiseResolve(JsObject c, object value)
    {
        if (value is JsPromise promise && ReferenceEquals(Get(promise, "constructor"), c))
        {
            return promise;
        }

        var capability = NewPromiseCapability(c);
        capability.Resolve.Call(Undefined.Value, [value]);
        return capability.Promise;
    }

    /// <summary>PerformPromiseThen with the engine's own handlers (Await): no derived promise.</summary>
    public void PerformPromiseThen(JsPromise promise, Action<object> onFulfilled, Action<object> onRejected) =>
        PerformPromiseThen(promise, new PromiseReaction(null, Undefined.Value, Undefined.Value, onFulfilled, onRejected));

    private void PerformPromiseThen(JsPromise promise, PromiseReaction reaction)
    {
        switch (promise.State)
        {
            case PromiseState.Pending:
                promise.Reactions!.Add(reaction);
                break;
            case PromiseState.Fulfilled:
                QueueReaction(reaction, PromiseState.Fulfilled, promise.Result);
                break;
            default:
                QueueReaction(reaction, PromiseState.Rejected, promise.Result);
                break;
        }

        promise.IsHandled = true;
    }

    /// <summary>NewPromiseReactionJob (27.2.2.1).</summary>
    private void QueueReaction(PromiseReaction reaction, PromiseState state, object argument) => QueueJob(() =>
    {
        var fulfilled = state == PromiseState.Fulfilled;
        var native = fulfilled ? reaction.NativeFulfill : reaction.NativeReject;
        if (native is not null)
        {
            native(argument);
            return;
        }

        var handler = fulfilled ? reaction.OnFulfilled : reaction.OnRejected;
        object result;
        var threw = false;
        if (handler is JsFunction function)
        {
            try
            {
                result = function.Call(Undefined.Value, [argument]);
            }
            catch (JsThrow thrown)
            {
                result = thrown.Value;
                threw = true;
            }
        }
        else
        {
            result = argument;
            threw = !fulfilled;
        }

        if (reaction.Capability is { } capability)
        {
            (threw ? capability.Reject : capability.Resolve).Call(Undefined.Value, [result]);
        }
    });

    /// <summary>
    /// HostPromiseRejectionTracker: a promise rejected without a handler is reported to the host once ("Uncaught (in
    /// promise) ...", through <see cref="IScriptHost.ReportError"/>) unless a handler is added before the next task: the
    /// check runs as a timer of delay 0, after the microtask checkpoint, as HTML's "notify about rejected promises".
    /// </summary>
    private void TrackRejection(JsPromise promise)
    {
        _unhandledRejections.Add(promise);
        if (_rejectionCheckQueued)
        {
            return;
        }

        _rejectionCheckQueued = true;
        Host.SetTimer(new Callback(new PromiseJob(this, () =>
        {
            _rejectionCheckQueued = false;
            var rejected = _unhandledRejections.ToList();
            _unhandledRejections.Clear();
            foreach (var promise in rejected.Where(p => !p.IsHandled))
            {
                promise.IsHandled = true;
                var error = ErrorOf(promise.Result, _options.DocumentUrl);
                var message = error.Message.StartsWith("Uncaught ", StringComparison.Ordinal) ? error.Message["Uncaught ".Length..] : error.Message;
                Host.ReportError(error with { Message = "(in promise) " + message });
            }
        })), 0, false);
    }

    /// <summary>Promise.all, allSettled, any and race (27.2.4.1-27.2.4.5).</summary>
    private object Combinator(object c, object iterable, string kind)
    {
        var capability = NewPromiseCapability(c);
        var constructor = (JsObject)c;
        IteratorRecord? record = null;
        try
        {
            var resolve = Get(constructor, "resolve") as JsFunction ?? throw TypeError("Promise resolve or reject function is not callable");
            record = Iteration.GetIterator(iterable);
            var values = new List<object>();
            var remaining = 1;
            var index = 0;
            void Finish()
            {
                if (--remaining != 0)
                {
                    return;
                }

                if (kind == "any")
                {
                    var error = MakeError("AggregateError", "All promises were rejected");
                    error.SetHidden("errors", MakeArray(values));
                    capability.Reject.Call(Undefined.Value, [error]);
                }
                else
                {
                    capability.Resolve.Call(Undefined.Value, [MakeArray(values)]);
                }
            }

            while (true)
            {
                bool more;
                try
                {
                    more = Iteration.Step(record);
                }
                catch (JsThrow)
                {
                    record.Done = true;
                    throw;
                }

                if (!more)
                {
                    record.Done = true;
                    if (kind != "race")
                    {
                        Finish();
                    }

                    return capability.Promise;
                }

                var next = Call(resolve, constructor, [record.Value], "resolve");
                if (kind == "race")
                {
                    Invoke(next, "then", [capability.Resolve, capability.Reject]);
                    continue;
                }

                var i = index++;
                values.Add(Undefined.Value);
                remaining++;
                var called = false;
                JsFunction Element(Func<object, object> store) => new NativeFunction(this, string.Empty, 1, (_, a) =>
                {
                    if (called)
                    {
                        return Undefined.Value;
                    }

                    called = true;
                    values[i] = store(A(a, 0));
                    Finish();
                    return Undefined.Value;
                });
                JsObject Settled(string status, string key, object value)
                {
                    var o = new JsObject(ObjectPrototype);
                    CreateDataProperty(o, "status", status);
                    CreateDataProperty(o, key, value);
                    return o;
                }

                switch (kind)
                {
                    case "all":
                        Invoke(next, "then", [Element(v => v), capability.Reject]);
                        break;
                    case "allSettled":
                        Invoke(next, "then", [Element(v => Settled("fulfilled", "value", v)), Element(r => Settled("rejected", "reason", r))]);
                        break;
                    default:
                        Invoke(next, "then", [capability.Resolve, Element(r => r)]);
                        break;
                }
            }
        }
        catch (JsThrow thrown)
        {
            if (record is { Done: false })
            {
                Iteration.CloseOnThrow(record);
            }

            capability.Reject.Call(Undefined.Value, [thrown.Value]);
            return capability.Promise;
        }
    }
}
