using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The Iterator global and the iterator helpers (ECMAScript 2025, 27.1.3): Iterator.from, the lazy helpers map, filter,
/// take, drop and flatMap, which return an Iterator Helper object, and the eager reduce, toArray, forEach, some, every and
/// find on Iterator.prototype (#1418).
/// </summary>
internal sealed partial class Realm
{
    /// <summary>The value a helper's step returns when the helper is done (JavaScript's null is the CLR null).</summary>
    private static readonly object HelperFinished = new();

    private JsObject _iteratorHelperPrototype = null!, _wrapForValidIteratorPrototype = null!;

    private void SetUpIteratorHelpers()
    {
        var p = IteratorPrototype;
        NativeFunction ctor = null!;
        ctor = new NativeFunction(this, "Iterator", 0,
            (_, _) => throw TypeError("Constructor Iterator requires 'new'"),
            (_, nt) => ReferenceEquals(nt, ctor)
                ? throw TypeError("Abstract class Iterator not directly constructable")
                : new JsObject(PrototypeFrom(nt, p)));
        ctor.DefineOwn("prototype", new PropertySlot(p, PropertyFlags.None));
        GlobalObject.DefineOwn("Iterator", new PropertySlot(ctor, PropertyFlags.Writable | PropertyFlags.Configurable));

        // constructor and @@toStringTag are accessors whose setters ignore Iterator.prototype itself (web compatibility).
        IgnoringAccessor(p, "constructor", "constructor", ctor);
        IgnoringAccessor(p, JsSymbol.ToStringTag, "[Symbol.toStringTag]", "Iterator");

        var wrap = _wrapForValidIteratorPrototype = new JsObject(p);
        Method(wrap, "next", 0, (t, _) =>
        {
            var record = (t as WrappedIterator ?? throw TypeError("next method called on an incompatible receiver " + ToDisplay(t))).Iterated;
            return Call(record.NextMethod, record.Iterator, [], "next");
        });
        Method(wrap, "return", 0, (t, _) =>
        {
            var iterator = (t as WrappedIterator ?? throw TypeError("return method called on an incompatible receiver " + ToDisplay(t))).Iterated.Iterator;
            return GetMethod(iterator, "return") is { } returnMethod ? returnMethod.Call(iterator, []) : IterResult(Undefined.Value, true);
        });

        Method(ctor, "from", 1, (_, a) =>
        {
            var record = GetIteratorFlattenable(A(a, 0), true);
            return OrdinaryHasInstance(ctor, record.Iterator) ? record.Iterator : new WrappedIterator(wrap, record);
        });

        SetUpIteratorHelperPrototype(p);
        SetUpLazyHelpers(p);
        SetUpEagerHelpers(p);
    }

    private void IgnoringAccessor(JsObject home, object key, string name, object value)
    {
        var getter = new NativeFunction(this, "get " + name, 0, (_, _) => value);
        var setter = new NativeFunction(this, "set " + name, 1, (t, a) =>
        {
            // SetterThatIgnoresPrototypeProperties.
            if (t is not JsObject o)
            {
                throw TypeError($"{ToDisplay(t)} is not an object");
            }

            if (ReferenceEquals(o, home))
            {
                throw TypeError($"Cannot assign to read only property '{ToDisplay(key)}' of object");
            }

            if (o.GetOwnKey(key) is null)
            {
                CreateDataPropertyOrThrow(o, key, A(a, 0));
            }
            else
            {
                Set(o, key, A(a, 0), true);
            }

            return Undefined.Value;
        });
        home.DefineOwnKey(key, new PropertySlot(Undefined.Value, PropertyFlags.Accessor | PropertyFlags.Configurable) { Getter = getter, Setter = setter });
    }

    /// <summary>GetIteratorFlattenable: an object's @@iterator (or the object itself as iterator); strings only when allowed.</summary>
    private static IteratorRecord GetIteratorFlattenable(object value, bool iterateStrings)
    {
        if (value is not JsObject && !(iterateStrings && value is string))
        {
            throw TypeError($"{ToDisplay(value)} is not an object");
        }

        var method = GetMethod(value, JsSymbol.Iterator);
        var iterator = method is null ? value : method.Call(value, []);
        return iterator is JsObject o ? GetIteratorDirect(o) : throw TypeError($"{ToDisplay(iterator)} is not an object");
    }

    private static IteratorRecord GetIteratorDirect(JsObject o) => new(o, Get(o, "next"));

    /// <summary>The receiver of a helper method: an object, else a TypeError.</summary>
    private static JsObject HelperThis(object thisValue, string method) =>
        thisValue as JsObject ?? throw TypeError($"Iterator.prototype.{method} called on non-object");

    /// <summary>A function argument of a helper; a non-callable closes the receiver first (the argument validation of test262).</summary>
    private static JsFunction HelperCallback(JsObject receiver, object value)
    {
        if (value is JsFunction function)
        {
            return function;
        }

        Iteration.CloseOnThrow(new IteratorRecord(receiver, Undefined.Value));
        throw TypeError($"{ToDisplay(value)} is not a function");
    }

    /// <summary>Calls a helper's callback; when it throws, the underlying iterator is closed (IfAbruptCloseIterator).</summary>
    private static object CallClosing(IteratorRecord record, JsFunction callback, object[] arguments)
    {
        try
        {
            return callback.Call(Undefined.Value, arguments);
        }
        catch (JsThrow)
        {
            Iteration.CloseOnThrow(record);
            throw;
        }
    }

    private void SetUpIteratorHelperPrototype(JsObject iteratorPrototype)
    {
        var h = _iteratorHelperPrototype = new JsObject(iteratorPrototype);
        IteratorHelper This(object t, string method) =>
            t as IteratorHelper ?? throw TypeError($"Method Iterator Helper.prototype.{method} called on incompatible receiver {ToDisplay(t)}");
        Method(h, "next", 0, (t, _) =>
        {
            var helper = This(t, "next");
            switch (helper.State)
            {
                case HelperState.Running:
                    throw TypeError("Generator is already running");
                case HelperState.Done:
                    return IterResult(Undefined.Value, true);
            }

            helper.State = HelperState.Running;
            object value;
            try
            {
                value = helper.Step(helper);
            }
            catch
            {
                helper.State = HelperState.Done;
                throw;
            }

            if (ReferenceEquals(value, HelperFinished))
            {
                helper.State = HelperState.Done;
                return IterResult(Undefined.Value, true);
            }

            helper.State = HelperState.Yielded;
            return IterResult(value, false);
        });
        Method(h, "return", 0, (t, _) =>
        {
            var helper = This(t, "return");
            switch (helper.State)
            {
                case HelperState.Running:
                    throw TypeError("Generator is already running");
                case HelperState.Done:
                    return IterResult(Undefined.Value, true);
                case HelperState.Start:
                    helper.State = HelperState.Done;
                    Iteration.Close(helper.Underlying);
                    return IterResult(Undefined.Value, true);
            }

            // Suspended at a yield: the return completion closes the inner iterator of flatMap first, then the underlying one.
            helper.State = HelperState.Running;
            try
            {
                if (helper.Inner is { } inner)
                {
                    helper.Inner = null;
                    try
                    {
                        Iteration.Close(inner);
                    }
                    catch (JsThrow)
                    {
                        Iteration.CloseOnThrow(helper.Underlying);
                        throw;
                    }
                }

                Iteration.Close(helper.Underlying);
            }
            finally
            {
                helper.State = HelperState.Done;
            }

            return IterResult(Undefined.Value, true);
        });
        h.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Iterator Helper", PropertyFlags.Configurable));
    }

    private void SetUpLazyHelpers(JsObject p)
    {
        Method(p, "map", 1, (t, a) =>
        {
            var o = HelperThis(t, "map");
            var mapper = HelperCallback(o, A(a, 0));
            var counter = 0.0;
            return NewHelper(GetIteratorDirect(o), helper =>
                Iteration.Step(helper.Underlying) ? CallClosing(helper.Underlying, mapper, [helper.Underlying.Value, counter++]) : HelperFinished);
        });
        Method(p, "filter", 1, (t, a) =>
        {
            var o = HelperThis(t, "filter");
            var predicate = HelperCallback(o, A(a, 0));
            var counter = 0.0;
            return NewHelper(GetIteratorDirect(o), helper =>
            {
                while (Iteration.Step(helper.Underlying))
                {
                    Tick();
                    var value = helper.Underlying.Value;
                    if (ToBoolean(CallClosing(helper.Underlying, predicate, [value, counter++])))
                    {
                        return value;
                    }
                }

                return HelperFinished;
            });
        });
        Method(p, "take", 1, (t, a) =>
        {
            var o = HelperThis(t, "take");
            var remaining = HelperLimit(o, A(a, 0));
            return NewHelper(GetIteratorDirect(o), helper =>
            {
                if (remaining == 0)
                {
                    Iteration.Close(helper.Underlying);
                    return HelperFinished;
                }

                if (!double.IsPositiveInfinity(remaining))
                {
                    remaining--;
                }

                return Iteration.Step(helper.Underlying) ? helper.Underlying.Value : HelperFinished;
            });
        });
        Method(p, "drop", 1, (t, a) =>
        {
            var o = HelperThis(t, "drop");
            var remaining = HelperLimit(o, A(a, 0));
            return NewHelper(GetIteratorDirect(o), helper =>
            {
                while (remaining > 0)
                {
                    Tick();
                    if (!double.IsPositiveInfinity(remaining))
                    {
                        remaining--;
                    }

                    if (!Iteration.Step(helper.Underlying))
                    {
                        return HelperFinished;
                    }
                }

                return Iteration.Step(helper.Underlying) ? helper.Underlying.Value : HelperFinished;
            });
        });
        Method(p, "flatMap", 1, (t, a) =>
        {
            var o = HelperThis(t, "flatMap");
            var mapper = HelperCallback(o, A(a, 0));
            var counter = 0.0;
            return NewHelper(GetIteratorDirect(o), helper =>
            {
                while (true)
                {
                    Tick();
                    if (helper.Inner is { } inner)
                    {
                        bool stepped;
                        try
                        {
                            stepped = Iteration.Step(inner);
                        }
                        catch (JsThrow)
                        {
                            helper.Inner = null;
                            Iteration.CloseOnThrow(helper.Underlying);
                            throw;
                        }

                        if (stepped)
                        {
                            return inner.Value;
                        }

                        helper.Inner = null;
                    }

                    if (!Iteration.Step(helper.Underlying))
                    {
                        return HelperFinished;
                    }

                    var mapped = CallClosing(helper.Underlying, mapper, [helper.Underlying.Value, counter++]);
                    try
                    {
                        helper.Inner = GetIteratorFlattenable(mapped, false);
                    }
                    catch (JsThrow)
                    {
                        Iteration.CloseOnThrow(helper.Underlying);
                        throw;
                    }
                }
            });
        });
    }

    /// <summary>The limit of take and drop: a number, not NaN, not negative; a bad one closes the receiver first.</summary>
    private static double HelperLimit(JsObject receiver, object limit)
    {
        double number;
        try
        {
            number = ToNumber(limit);
        }
        catch (JsThrow)
        {
            Iteration.CloseOnThrow(new IteratorRecord(receiver, Undefined.Value));
            throw;
        }

        var integer = double.IsNaN(number) ? double.NaN : ToIntegerOrInfinity(number);
        if (double.IsNaN(integer) || integer < 0 || (double.IsFinite(integer) && integer > 9007199254740991))
        {
            Iteration.CloseOnThrow(new IteratorRecord(receiver, Undefined.Value));
            throw new JsThrow(Operations.CurrentRealm!.MakeError("RangeError", $"{ToDisplay(limit)} must be positive"));
        }

        return integer;
    }

    private IteratorHelper NewHelper(IteratorRecord underlying, Func<IteratorHelper, object> step) =>
        new(_iteratorHelperPrototype, underlying) { Step = step };

    private void SetUpEagerHelpers(JsObject p)
    {
        Method(p, "reduce", 1, (t, a) =>
        {
            var o = HelperThis(t, "reduce");
            var reducer = HelperCallback(o, A(a, 0));
            var record = GetIteratorDirect(o);
            object accumulator;
            var counter = 0.0;
            if (a.Length < 2)
            {
                if (!Iteration.Step(record))
                {
                    throw TypeError("Reduce of empty iterator with no initial value");
                }

                accumulator = record.Value;
                counter = 1;
            }
            else
            {
                accumulator = a[1];
            }

            while (Iteration.Step(record))
            {
                Tick();
                accumulator = CallClosing(record, reducer, [accumulator, record.Value, counter++]);
            }

            return accumulator;
        });
        Method(p, "toArray", 0, (t, _) =>
        {
            var record = GetIteratorDirect(HelperThis(t, "toArray"));
            var array = new JsArray(ArrayPrototype);
            while (Iteration.Step(record))
            {
                Tick();
                array.Items.Add(record.Value);
            }

            return array;
        });
        Method(p, "forEach", 1, (t, a) =>
        {
            var o = HelperThis(t, "forEach");
            var callback = HelperCallback(o, A(a, 0));
            var record = GetIteratorDirect(o);
            var counter = 0.0;
            while (Iteration.Step(record))
            {
                Tick();
                CallClosing(record, callback, [record.Value, counter++]);
            }

            return Undefined.Value;
        });
        Method(p, "some", 1, (t, a) => FindLike(t, A(a, 0), "some", (_, found) => found, true, false));
        Method(p, "every", 1, (t, a) => FindLike(t, A(a, 0), "every", (_, found) => found, false, true));
        Method(p, "find", 1, (t, a) => FindLike(t, A(a, 0), "find", (value, _) => value, true, Undefined.Value));
    }

    /// <summary>
    /// some, every and find: calls the predicate per value until its result (as boolean) equals <paramref name="stopOn"/>,
    /// then closes the iterator and returns <paramref name="result"/> of that value; <paramref name="exhausted"/> otherwise.
    /// </summary>
    private object FindLike(object thisValue, object predicateValue, string method, Func<object, bool, object> result, bool stopOn, object exhausted)
    {
        var o = HelperThis(thisValue, method);
        var predicate = HelperCallback(o, predicateValue);
        var record = GetIteratorDirect(o);
        var counter = 0.0;
        while (Iteration.Step(record))
        {
            Tick();
            var value = record.Value;
            var found = ToBoolean(CallClosing(record, predicate, [value, counter++]));
            if (found == stopOn)
            {
                Iteration.Close(record);
                return result(value, found);
            }
        }

        return exhausted;
    }

    private enum HelperState
    {
        Start,
        Yielded,
        Running,
        Done,
    }

    /// <summary>
    /// An Iterator Helper: a generator-like object over the underlying iterator; its step computes the next value (or
    /// <see cref="HelperFinished"/>), flatMap keeps its inner iterator in <see cref="Inner"/>.
    /// </summary>
    private sealed class IteratorHelper(JsObject prototype, IteratorRecord underlying) : JsObject(prototype)
    {
        public IteratorRecord Underlying { get; } = underlying;

        public IteratorRecord? Inner;

        public HelperState State;

        public Func<IteratorHelper, object> Step = null!;
    }

    /// <summary>An object of %WrapForValidIteratorPrototype%: Iterator.from's wrapper of an iterator that does not inherit from Iterator.prototype.</summary>
    private sealed class WrappedIterator(JsObject prototype, IteratorRecord iterated) : JsObject(prototype)
    {
        public IteratorRecord Iterated { get; } = iterated;
    }
}
