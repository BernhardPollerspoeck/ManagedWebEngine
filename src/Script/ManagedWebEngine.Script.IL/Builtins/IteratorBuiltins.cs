using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The Iterator global and the iterator helpers (ECMAScript 2025, 27.1.3): Iterator.from, the lazy helpers map, filter,
/// take, drop and flatMap, which return an Iterator Helper object, and the eager reduce, toArray, forEach, some, every and
/// find on Iterator.prototype (#1418); the proposals' lazy chunks and windows and eager includes and join (#1584), and
/// Iterator.concat, zip and zipKeyed (#1468).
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
        SetUpChunking(p);
        SetUpIteratorSequencing(ctor);
    }

    /// <summary>Iterator.concat (iterator sequencing) and Iterator.zip and zipKeyed (joint iteration), TC39 proposals at stage 3 and later.</summary>
    private void SetUpIteratorSequencing(JsFunction ctor)
    {
        Method(ctor, "concat", 0, (_, a) =>
        {
            var iterables = new List<(object Iterable, JsFunction Open)>();
            foreach (var item in a)
            {
                if (item is not JsObject)
                {
                    throw TypeError($"{ToDisplay(item)} is not an object");
                }

                iterables.Add((item, GetMethod(item, JsSymbol.Iterator) ?? throw TypeError($"{ToDisplay(item)} is not iterable")));
            }

            // The helper's open iterators: none before the first value, then the one it reads from.
            var open = new List<IteratorRecord>();
            var index = 0;
            return NewSequenceHelper(open, _ =>
            {
                while (true)
                {
                    Tick();
                    if (open.Count == 1)
                    {
                        if (Iteration.Step(open[0]))
                        {
                            return open[0].Value;
                        }

                        open.Clear();
                    }

                    if (index == iterables.Count)
                    {
                        return HelperFinished;
                    }

                    var (iterable, method) = iterables[index++];
                    open.Add(method.Call(iterable, []) is JsObject iterator
                        ? GetIteratorDirect(iterator)
                        : throw TypeError("Result of the Symbol.iterator method is not an object"));
                }
            });
        });
        Method(ctor, "zip", 1, (_, a) =>
        {
            if (A(a, 0) is not JsObject iterables)
            {
                throw TypeError($"{ToDisplay(A(a, 0))} is not an object");
            }

            var (mode, paddingOption) = ZipOptions(A(a, 1));
            var iters = new List<IteratorRecord>();
            var input = Iteration.GetIterator(iterables);
            while (true)
            {
                bool stepped;
                try
                {
                    stepped = Iteration.Step(input);
                }
                catch (JsThrow)
                {
                    CloseAllOnThrow(iters);
                    throw;
                }

                if (!stepped)
                {
                    break;
                }

                try
                {
                    iters.Add(GetIteratorFlattenable(input.Value, false));
                }
                catch (JsThrow)
                {
                    CloseAllOnThrow(iters);
                    Iteration.CloseOnThrow(input);
                    throw;
                }
            }

            var padding = new List<object>();
            if (mode == "longest")
            {
                if (paddingOption is Undefined)
                {
                    padding.AddRange(iters.Select(_ => (object)Undefined.Value));
                }
                else
                {
                    try
                    {
                        var paddingIter = Iteration.GetIterator(paddingOption);
                        var usingIterator = true;
                        for (var i = 0; i < iters.Count; i++)
                        {
                            if (usingIterator && !Iteration.Step(paddingIter))
                            {
                                usingIterator = false;
                            }

                            padding.Add(usingIterator ? paddingIter.Value : Undefined.Value);
                        }

                        if (usingIterator)
                        {
                            Iteration.Close(paddingIter);
                        }
                    }
                    catch (JsThrow)
                    {
                        CloseAllOnThrow(iters);
                        throw;
                    }
                }
            }

            return IteratorZip(iters, mode, padding, results => MakeArray(results));
        });
        Method(ctor, "zipKeyed", 1, (_, a) =>
        {
            if (A(a, 0) is not JsObject iterables)
            {
                throw TypeError($"{ToDisplay(A(a, 0))} is not an object");
            }

            var (mode, paddingOption) = ZipOptions(A(a, 1));
            var iters = new List<IteratorRecord>();
            var keys = new List<object>();
            var padding = new List<object>();
            try
            {
                foreach (var key in iterables.OwnPropertyKeys())
                {
                    if (iterables.GetOwnProperty(key) is not { } slot || (slot.Flags & PropertyFlags.Enumerable) == 0)
                    {
                        continue;
                    }

                    var value = Get(iterables, key);
                    if (value is not Undefined)
                    {
                        iters.Add(GetIteratorFlattenable(value, false));
                        keys.Add(key);
                    }
                }

                if (mode == "longest")
                {
                    foreach (var key in keys)
                    {
                        padding.Add(paddingOption is Undefined ? Undefined.Value : Get(paddingOption, key));
                    }
                }
            }
            catch (JsThrow)
            {
                CloseAllOnThrow(iters);
                throw;
            }

            return IteratorZip(iters, mode, padding, results =>
            {
                var result = new JsObject(null);
                for (var i = 0; i < results.Count; i++)
                {
                    CreateDataPropertyOrThrow(result, keys[i], results[i]);
                }

                return result;
            });
        });
    }

    /// <summary>The options of zip and zipKeyed: the mode ("shortest" by default) and, for "longest", the padding.</summary>
    private static (string Mode, object Padding) ZipOptions(object options)
    {
        if (options is Undefined)
        {
            return ("shortest", Undefined.Value);
        }

        if (options is not JsObject o)
        {
            throw TypeError($"{ToDisplay(options)} is not an object");
        }

        var mode = Get(o, "mode") switch
        {
            Undefined => "shortest",
            "shortest" => "shortest",
            "longest" => "longest",
            "strict" => "strict",
            var other => throw TypeError($"{ToDisplay(other)} is not a valid mode"),
        };
        if (mode != "longest")
        {
            return (mode, Undefined.Value);
        }

        var padding = Get(o, "padding");
        return padding is Undefined or JsObject ? (mode, padding) : throw TypeError($"{ToDisplay(padding)} is not an object");
    }

    /// <summary>IteratorZip: the helper that steps every open iterator once per value and finishes the results.</summary>
    private IteratorHelper IteratorZip(List<IteratorRecord> iters, string mode, List<object> padding, Func<List<object>, object> finish)
    {
        var slots = new List<IteratorRecord?>(iters);
        var open = new List<IteratorRecord>(iters);
        return NewSequenceHelper(open, _ =>
        {
            if (slots.Count == 0)
            {
                return HelperFinished;
            }

            var results = new List<object>(slots.Count);
            for (var i = 0; i < slots.Count; i++)
            {
                if (slots[i] is not { } iter)
                {
                    results.Add(padding[i]);
                    continue;
                }

                bool stepped;
                try
                {
                    stepped = Iteration.Step(iter);
                }
                catch (JsThrow)
                {
                    open.Remove(iter);
                    CloseAllOnThrow(open);
                    throw;
                }

                if (stepped)
                {
                    results.Add(iter.Value);
                    continue;
                }

                open.Remove(iter);
                switch (mode)
                {
                    case "shortest":
                        CloseAll(open);
                        return HelperFinished;
                    case "strict":
                        if (i != 0)
                        {
                            CloseAllOnThrow(open);
                            throw TypeError("Iterators passed to Iterator.zip with mode 'strict' have different lengths");
                        }

                        for (var k = 1; k < slots.Count; k++)
                        {
                            var other = slots[k]!;
                            bool otherStepped;
                            try
                            {
                                otherStepped = Iteration.StepWithoutValue(other);
                            }
                            catch (JsThrow)
                            {
                                open.Remove(other);
                                CloseAllOnThrow(open);
                                throw;
                            }

                            if (otherStepped)
                            {
                                CloseAllOnThrow(open);
                                throw TypeError("Iterators passed to Iterator.zip with mode 'strict' have different lengths");
                            }

                            open.Remove(other);
                        }

                        return HelperFinished;
                    default:
                        if (open.Count == 0)
                        {
                            return HelperFinished;
                        }

                        slots[i] = null;
                        results.Add(padding[i]);
                        break;
                }
            }

            return finish(results);
        });
    }

    /// <summary>A helper of concat or zip: its return() closes the open iterators of the list (IteratorCloseAll), last first.</summary>
    private IteratorHelper NewSequenceHelper(List<IteratorRecord> open, Func<IteratorHelper, object> step) =>
        new(_iteratorHelperPrototype, new IteratorRecord(new JsObject(null), Undefined.Value) { Done = true }) { Step = step, OpenIterators = open };

    /// <summary>IteratorCloseAll with a normal (return) completion: the first error of a return() wins, the others still close.</summary>
    private static void CloseAll(List<IteratorRecord> iterators)
    {
        JsThrow? error = null;
        for (var i = iterators.Count - 1; i >= 0; i--)
        {
            if (error is not null)
            {
                Iteration.CloseOnThrow(iterators[i]);
                continue;
            }

            try
            {
                Iteration.Close(iterators[i]);
            }
            catch (JsThrow thrown)
            {
                error = thrown;
            }
        }

        iterators.Clear();
        if (error is not null)
        {
            throw error;
        }
    }

    /// <summary>IteratorCloseAll with a throw completion: errors of return() are dropped.</summary>
    private static void CloseAllOnThrow(List<IteratorRecord> iterators)
    {
        for (var i = iterators.Count - 1; i >= 0; i--)
        {
            Iteration.CloseOnThrow(iterators[i]);
        }

        iterators.Clear();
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
                    if (helper.OpenIterators is { } startOpen)
                    {
                        CloseAll(startOpen);
                    }
                    else
                    {
                        Iteration.Close(helper.Underlying);
                    }

                    return IterResult(Undefined.Value, true);
            }

            if (helper.OpenIterators is { } open)
            {
                helper.State = HelperState.Running;
                try
                {
                    CloseAll(open);
                }
                finally
                {
                    helper.State = HelperState.Done;
                }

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

    /// <summary>
    /// Iterator.prototype.chunks and windows (iterator chunking, a TC39 proposal at stage 3 and later, #1584): lazy helpers
    /// over a buffer of the underlying values; a bad size or undersized closes the receiver before next is read.
    /// </summary>
    private void SetUpChunking(JsObject p)
    {
        Method(p, "chunks", 1, (t, a) =>
        {
            var o = HelperThis(t, "chunks");
            var size = (int)ChunkSize(o, A(a, 0));
            var buffer = new List<object>();
            return NewHelper(GetIteratorDirect(o), helper =>
            {
                while (buffer.Count < size)
                {
                    Tick();
                    if (!Iteration.Step(helper.Underlying))
                    {
                        // The last chunk may be shorter; the exhausted iterator is not stepped again.
                        return buffer.Count == 0 ? HelperFinished : TakeBuffer(buffer, false);
                    }

                    buffer.Add(helper.Underlying.Value);
                }

                return TakeBuffer(buffer, false);
            });
        });
        Method(p, "windows", 1, (t, a) =>
        {
            var o = HelperThis(t, "windows");
            var size = (int)ChunkSize(o, A(a, 0));
            var allowPartial = false;
            switch (A(a, 1))
            {
                case Undefined:
                case "only-full":
                    break;
                case "allow-partial":
                    allowPartial = true;
                    break;
                default:
                    Iteration.CloseOnThrow(new IteratorRecord(o, Undefined.Value));
                    throw TypeError($"{ToDisplay(A(a, 1))} is not a valid value for undersized");
            }

            var buffer = new List<object>();
            var yielded = false;
            return NewHelper(GetIteratorDirect(o), helper =>
            {
                while (true)
                {
                    Tick();
                    if (!Iteration.Step(helper.Underlying))
                    {
                        // An iterator shorter than the window yields its elements once with allow-partial.
                        return allowPartial && !yielded && buffer.Count > 0 ? TakeBuffer(buffer, false) : HelperFinished;
                    }

                    buffer.Add(helper.Underlying.Value);
                    if (buffer.Count == size)
                    {
                        yielded = true;
                        return TakeBuffer(buffer, true);
                    }
                }
            });
        });
    }

    /// <summary>The size of chunks and windows: an integral Number from 1 to 2^32 - 1; a bad one closes the receiver first.</summary>
    private static double ChunkSize(JsObject receiver, object value)
    {
        if (value is not double d || !double.IsFinite(d) || d != Math.Truncate(d))
        {
            Iteration.CloseOnThrow(new IteratorRecord(receiver, Undefined.Value));
            throw TypeError($"{ToDisplay(value)} is not an integral number");
        }

        if (d < 1 || d > 4294967295)
        {
            Iteration.CloseOnThrow(new IteratorRecord(receiver, Undefined.Value));
            throw RangeError($"{ToDisplay(value)} must be between 1 and 4294967295");
        }

        return d;
    }

    /// <summary>The array of a chunk or window: the buffer's elements; the buffer is emptied, or slides by one element.</summary>
    private JsArray TakeBuffer(List<object> buffer, bool slide)
    {
        var array = MakeArray(buffer.ToArray());
        if (slide)
        {
            buffer.RemoveAt(0);
        }
        else
        {
            buffer.Clear();
        }

        return array;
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

        // includes (iterator includes) and join (Iterator.prototype.join), TC39 proposals at stage 3 and later (#1584).
        Method(p, "includes", 1, (t, a) =>
        {
            var o = HelperThis(t, "includes");
            var toSkip = 0.0;
            if (A(a, 1) is not Undefined)
            {
                var number = A(a, 1);
                if (number is not double d || double.IsNaN(d) || (double.IsFinite(d) && d != Math.Truncate(d)))
                {
                    Iteration.CloseOnThrow(new IteratorRecord(o, Undefined.Value));
                    throw TypeError($"{ToDisplay(number)} is not an integral number");
                }

                if (d < 0 || (double.IsFinite(d) && d > 9007199254740991))
                {
                    Iteration.CloseOnThrow(new IteratorRecord(o, Undefined.Value));
                    throw RangeError($"{ToDisplay(number)} is out of range");
                }

                toSkip = d;
            }

            var record = GetIteratorDirect(o);
            while (Iteration.Step(record))
            {
                Tick();
                if (toSkip > 0)
                {
                    if (!double.IsPositiveInfinity(toSkip))
                    {
                        toSkip--;
                    }
                }
                else if (SameValueZero(record.Value, A(a, 0)))
                {
                    Iteration.Close(record);
                    return true;
                }
            }

            return false;
        });
        Method(p, "join", 1, (t, a) =>
        {
            var o = HelperThis(t, "join");
            var separator = ",";
            if (A(a, 0) is not Undefined)
            {
                try
                {
                    separator = Operations.ToString(A(a, 0));
                }
                catch (JsThrow)
                {
                    Iteration.CloseOnThrow(new IteratorRecord(o, Undefined.Value));
                    throw;
                }
            }

            var record = GetIteratorDirect(o);
            var result = new System.Text.StringBuilder();
            var first = true;
            while (Iteration.Step(record))
            {
                Tick();
                if (!first)
                {
                    result.Append(separator);
                }

                first = false;
                if (record.Value is not (null or Undefined))
                {
                    try
                    {
                        result.Append(Operations.ToString(record.Value));
                    }
                    catch (JsThrow)
                    {
                        Iteration.CloseOnThrow(record);
                        throw;
                    }
                }
            }

            return result.ToString();
        });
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

        /// <summary>The open iterators of a helper of Iterator.concat or zip, which its return() closes; null for the others.</summary>
        public List<IteratorRecord>? OpenIterators;
    }

    /// <summary>An object of %WrapForValidIteratorPrototype%: Iterator.from's wrapper of an iterator that does not inherit from Iterator.prototype.</summary>
    private sealed class WrappedIterator(JsObject prototype, IteratorRecord iterated) : JsObject(prototype)
    {
        public IteratorRecord Iterated { get; } = iterated;
    }
}
