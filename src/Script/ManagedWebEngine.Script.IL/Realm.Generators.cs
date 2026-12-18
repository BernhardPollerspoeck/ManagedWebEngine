using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>%GeneratorPrototype%, %AsyncGeneratorPrototype%, %AsyncFromSyncIteratorPrototype% and Array.fromAsync (#1414).</summary>
internal sealed partial class Realm
{
    public JsObject GeneratorFunctionPrototype { get; private set; } = null!;

    public JsObject GeneratorPrototype { get; private set; } = null!;

    public JsObject AsyncGeneratorFunctionPrototype { get; private set; } = null!;

    public JsObject AsyncGeneratorPrototype { get; private set; } = null!;

    public JsObject AsyncIteratorPrototype { get; private set; } = null!;

    public JsObject AsyncFromSyncIteratorPrototype { get; private set; } = null!;

    private void SetUpGenerators()
    {
        // %GeneratorFunction.prototype% and %GeneratorPrototype% (27.3, 27.5).
        var generatorFunction = GeneratorFunctionPrototype = new JsObject(FunctionPrototype);
        var generator = GeneratorPrototype = new JsObject(IteratorPrototype);
        generatorFunction.DefineOwn("prototype", new PropertySlot(generator, PropertyFlags.Configurable));
        generatorFunction.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("GeneratorFunction", PropertyFlags.Configurable));
        generator.DefineOwn("constructor", new PropertySlot(generatorFunction, PropertyFlags.Configurable));
        generator.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Generator", PropertyFlags.Configurable));
        GeneratorRun ThisGenerator(object t, string name) => t is JsGenerator g
            ? g.Run
            : throw TypeError($"{name} method called on incompatible receiver {ToDisplay(t)}");
        Method(generator, "next", 1, (t, a) => ThisGenerator(t, "next").Resume(Coroutine.ModeNext, A(a, 0)));
        Method(generator, "return", 1, (t, a) => ThisGenerator(t, "return").Resume(Coroutine.ModeReturn, A(a, 0)));
        Method(generator, "throw", 1, (t, a) => ThisGenerator(t, "throw").Resume(Coroutine.ModeThrow, A(a, 0)));

        // %AsyncIteratorPrototype% (27.1.3).
        var asyncIterator = AsyncIteratorPrototype = new JsObject(ObjectPrototype);
        SymbolMethod(asyncIterator, JsSymbol.AsyncIterator, "[Symbol.asyncIterator]", 0, (t, _) => t);

        // %AsyncGeneratorFunction.prototype% and %AsyncGeneratorPrototype% (27.4, 27.6).
        var asyncGeneratorFunction = AsyncGeneratorFunctionPrototype = new JsObject(FunctionPrototype);
        var asyncGenerator = AsyncGeneratorPrototype = new JsObject(asyncIterator);
        asyncGeneratorFunction.DefineOwn("prototype", new PropertySlot(asyncGenerator, PropertyFlags.Configurable));
        asyncGeneratorFunction.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("AsyncGeneratorFunction", PropertyFlags.Configurable));
        asyncGenerator.DefineOwn("constructor", new PropertySlot(asyncGeneratorFunction, PropertyFlags.Configurable));
        asyncGenerator.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("AsyncGenerator", PropertyFlags.Configurable));
        object AsyncRequest(object t, int mode, object value, string name)
        {
            if (t is JsAsyncGenerator g)
            {
                return g.Run.Enqueue(mode, value);
            }

            var rejected = new JsPromise(PromisePrototype);
            RejectPromise(rejected, TypeError($"{name} method called on incompatible receiver {ToDisplay(t)}").Value);
            return rejected;
        }

        Method(asyncGenerator, "next", 1, (t, a) => AsyncRequest(t, Coroutine.ModeNext, A(a, 0), "next"));
        Method(asyncGenerator, "return", 1, (t, a) => AsyncRequest(t, Coroutine.ModeReturn, A(a, 0), "return"));
        Method(asyncGenerator, "throw", 1, (t, a) => AsyncRequest(t, Coroutine.ModeThrow, A(a, 0), "throw"));

        // %AsyncFromSyncIteratorPrototype% (27.1.6.2): the sync iterator's results, their values awaited.
        var fromSync = AsyncFromSyncIteratorPrototype = new JsObject(asyncIterator);
        Method(fromSync, "next", 1, (t, a) =>
        {
            var sync = (IteratorRecord)((JsObject)t).Internal!;
            return FromSyncStep(sync, () => Call(sync.NextMethod, sync.Iterator, a.Length > 0 ? [a[0]] : [], "next"), true);
        });
        Method(fromSync, "return", 1, (t, a) =>
        {
            var sync = (IteratorRecord)((JsObject)t).Internal!;
            return FromSyncStep(sync, () =>
            {
                var method = GetMethod(sync.Iterator, "return");
                return method is null ? IterResult(A(a, 0), true) : method.Call(sync.Iterator, a.Length > 0 ? [a[0]] : []);
            }, false);
        });
        Method(fromSync, "throw", 1, (t, a) =>
        {
            var sync = (IteratorRecord)((JsObject)t).Internal!;
            return FromSyncStep(sync, () =>
            {
                var method = GetMethod(sync.Iterator, "throw");
                if (method is null)
                {
                    Iteration.Close(sync);
                    throw TypeError("The iterator does not provide a 'throw' method");
                }

                return method.Call(sync.Iterator, a.Length > 0 ? [a[0]] : []);
            }, true);
        });

        var arrayCtor = (JsObject)Get(GlobalObject, "Array");
        Method(arrayCtor, "fromAsync", 1, (t, a) => FromAsync(t, A(a, 0), A(a, 1), A(a, 2)));
    }

    /// <summary>AsyncFromSyncIteratorContinuation (27.1.6.4): a promise of the sync result with its value awaited.</summary>
    private JsPromise FromSyncStep(IteratorRecord sync, Func<object> call, bool closeOnRejection)
    {
        var promise = new JsPromise(PromisePrototype);
        try
        {
            if (call() is not JsObject result)
            {
                throw TypeError("Iterator result is not an object");
            }

            var done = ToBoolean(Get(result, "done"));
            JsPromise wrapper;
            try
            {
                wrapper = PromiseResolveIntrinsic(Get(result, "value"));
            }
            catch (JsThrow)
            {
                if (!done && closeOnRejection)
                {
                    Iteration.CloseOnThrow(sync);
                }

                throw;
            }

            PerformPromiseThen(wrapper, v => ResolvePromise(promise, IterResult(v, done)), e =>
            {
                if (!done && closeOnRejection)
                {
                    Iteration.CloseOnThrow(sync);
                }

                RejectPromise(promise, e);
            });
        }
        catch (JsThrow thrown)
        {
            RejectPromise(promise, thrown.Value);
        }

        return promise;
    }

    /// <summary>
    /// Array.fromAsync (proposal, ES2026): an async iterable, a sync iterable (its values awaited) or an array-like (its
    /// values awaited), each value mapped and the mapped value awaited, into a new array; returns a promise of it.
    /// </summary>
    private JsPromise FromAsync(object constructor, object items, object mapper, object thisArg)
    {
        var promise = new JsPromise(PromisePrototype);
        void Await(object value, Action<object> onFulfilled, Action<object> onRejected)
        {
            JsPromise awaited;
            try
            {
                awaited = PromiseResolveIntrinsic(value);
            }
            catch (JsThrow thrown)
            {
                onRejected(thrown.Value);
                return;
            }

            PerformPromiseThen(awaited, onFulfilled, onRejected);
        }

        void Reject(object reason) => RejectPromise(promise, reason);
        try
        {
            var mapFunction = mapper is Undefined ? null : mapper as JsFunction ?? throw TypeError($"{ToDisplay(mapper)} is not a function");
            var usingAsync = GetMethod(items, JsSymbol.AsyncIterator);
            var usingSync = usingAsync is null ? GetMethod(items, JsSymbol.Iterator) : null;
            if (usingAsync is not null || usingSync is not null)
            {
                var target = constructor is JsFunction { IsConstructor: true } c ? (JsObject)c.Construct([], c) : new JsArray(ArrayPrototype);
                var record = usingAsync is not null
                    ? GetAsyncIteratorFromMethod(items, usingAsync)
                    : GeneratorRuntime.CreateAsyncFromSyncIterator(Iteration.GetIteratorFromMethod(items, usingSync!));
                var k = 0.0;
                void Fail(object reason)
                {
                    try
                    {
                        GeneratorRuntime.CloseAsyncNoWait(record);
                    }
                    catch (JsThrow)
                    {
                    }

                    Reject(reason);
                }

                void Add(object value)
                {
                    try
                    {
                        CreateDataPropertyOrThrow(target, Index(k), value);
                        k++;
                    }
                    catch (JsThrow thrown)
                    {
                        Fail(thrown.Value);
                        return;
                    }

                    Next();
                }

                void Next()
                {
                    object next;
                    try
                    {
                        next = GeneratorRuntime.AsyncNext(record);
                    }
                    catch (JsThrow thrown)
                    {
                        Reject(thrown.Value);
                        return;
                    }

                    Await(next, result =>
                    {
                        object value;
                        try
                        {
                            if (!GeneratorRuntime.AsyncStepResult(record, result))
                            {
                                SetOrThrow(target, "length", k);
                                ResolvePromise(promise, target);
                                return;
                            }

                            value = record.Value;
                        }
                        catch (JsThrow thrown)
                        {
                            Reject(thrown.Value);
                            return;
                        }

                        if (mapFunction is null)
                        {
                            Add(value);
                            return;
                        }

                        object mapped;
                        try
                        {
                            mapped = mapFunction.Call(thisArg, [value, k]);
                        }
                        catch (JsThrow thrown)
                        {
                            Fail(thrown.Value);
                            return;
                        }

                        Await(mapped, Add, Fail);
                    }, Reject);
                }

                Next();
                return promise;
            }

            var arrayLike = ToObject(items);
            var length = LengthOf(arrayLike);
            var result = constructor is JsFunction { IsConstructor: true } ctor ? (JsObject)ctor.Construct([length], ctor) : new JsArray(ArrayPrototype);
            var i = 0.0;
            void Store(object value)
            {
                try
                {
                    CreateDataPropertyOrThrow(result, Index(i), value);
                    i++;
                }
                catch (JsThrow thrown)
                {
                    Reject(thrown.Value);
                    return;
                }

                Element();
            }

            void Element()
            {
                try
                {
                    if (i >= length)
                    {
                        SetOrThrow(result, "length", length);
                        ResolvePromise(promise, result);
                        return;
                    }

                    var value = Get(arrayLike, Index(i));
                    Await(value, v =>
                    {
                        if (mapFunction is null)
                        {
                            Store(v);
                            return;
                        }

                        object mapped;
                        try
                        {
                            mapped = mapFunction.Call(thisArg, [v, i]);
                        }
                        catch (JsThrow thrown)
                        {
                            Reject(thrown.Value);
                            return;
                        }

                        Await(mapped, Store, Reject);
                    }, Reject);
                }
                catch (JsThrow thrown)
                {
                    Reject(thrown.Value);
                }
            }

            Element();
        }
        catch (JsThrow thrown)
        {
            Reject(thrown.Value);
        }

        return promise;
    }

    private static IteratorRecord GetAsyncIteratorFromMethod(object items, JsFunction method)
    {
        if (method.Call(items, []) is not JsObject iterator)
        {
            throw TypeError("Result of the Symbol.asyncIterator method is not an object");
        }

        return new IteratorRecord(iterator, Get(iterator, "next"));
    }
}
