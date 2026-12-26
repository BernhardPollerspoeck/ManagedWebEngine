using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>A generator object (ECMAScript 2025, 27.5): its run is the resumable code of its generator function.</summary>
internal sealed class JsGenerator(JsObject prototype, GeneratorRun run) : JsObject(prototype)
{
    public GeneratorRun Run { get; } = run;
}

/// <summary>An async generator object (27.6): its run and the queue of its next/return/throw requests.</summary>
internal sealed class JsAsyncGenerator(JsObject prototype, GeneratorRun run) : JsObject(prototype)
{
    public GeneratorRun Run { get; } = run;
}

/// <summary>
/// One call of a generator or async generator function (#1414, contracts.md 9.102): its coroutine runs the function's state
/// machine; each next/return/throw resumes it and returns when it suspends again, so iterating never grows the stack.
/// </summary>
internal sealed class GeneratorRun : Coroutine
{
    private const int SuspendedStart = 0;
    private const int SuspendedYield = 1;
    private const int Executing = 2;
    private const int Completed = 3;

    /// <summary>An async generator awaits the value of a return() after it completed.</summary>
    private const int AwaitingReturn = 4;

    private readonly Realm _realm;
    private readonly ScriptFunctionObject _callee;
    private readonly object _thisValue;
    private readonly object[] _arguments;
    private readonly Queue<(int Mode, object Value, JsPromise Promise)> _queue = new();
    private int _status = SuspendedStart;

    private GeneratorRun(Realm realm, ScriptFunctionObject callee, object thisValue, object[] arguments)
    {
        _realm = realm;
        _callee = callee;
        _thisValue = thisValue;
        _arguments = arguments;
    }

    /// <summary>Calls a generator function: binds its parameters (their errors throw here) and returns its generator object.</summary>
    public static object Start(Realm realm, ScriptFunctionObject callee, object thisValue, object[] arguments)
    {
        var run = new GeneratorRun(realm, callee, thisValue, arguments);
        run.RunCode();
        var isAsync = callee.Template.IsAsyncGenerator;
        var prototype = Get(callee, "prototype") as JsObject ?? (isAsync ? realm.AsyncGeneratorPrototype : realm.GeneratorPrototype);
        return isAsync ? new JsAsyncGenerator(prototype, run) : new JsGenerator(prototype, run);
    }

    private object RunCode()
    {
        Suspending = false;
        _realm.EnterCall(_callee);
        _realm.DebugState?.Enter(_callee, _thisValue);
        try
        {
            return _callee.Template.Resumable(_callee, _thisValue, _arguments, Undefined.Value, this);
        }
        finally
        {
            _realm.DebugState?.Exit();
            _realm.ExitCall();
        }
    }

    // ----- Generators (27.5.3) -----

    /// <summary>GeneratorResume and GeneratorResumeAbrupt: next (<see cref="Coroutine.ModeNext"/>), throw or return.</summary>
    public object Resume(int mode, object value)
    {
        if (_status == Executing)
        {
            throw TypeError("Generator is already running");
        }

        if (_status == SuspendedStart && mode != ModeNext)
        {
            _status = Completed;
        }

        if (_status == Completed)
        {
            return mode switch
            {
                ModeThrow => throw new JsThrow(value),
                ModeReturn => _realm.IterResult(value, true),
                _ => _realm.IterResult(Undefined.Value, true),
            };
        }

        SetResume(value, mode);
        _status = Executing;
        object result;
        try
        {
            result = RunCode();
        }
        catch (GeneratorReturn returned)
        {
            _status = Completed;
            return _realm.IterResult(returned.Value, true);
        }
        catch
        {
            _status = Completed;
            throw;
        }

        if (ReferenceEquals(result, Suspended))
        {
            _status = SuspendedYield;
            // yield* hands the inner iterator's result on as it is (27.5.3.? GeneratorYield of the inner result).
            return SuspendKind == KindDelegate ? SuspendValue : _realm.IterResult(SuspendValue, false);
        }

        _status = Completed;
        return _realm.IterResult(result, true);
    }

    // ----- Async generators (27.6.3) -----

    /// <summary>AsyncGeneratorEnqueue: queues a request and returns its promise; runs it now unless the generator is busy.</summary>
    public JsPromise Enqueue(int mode, object value)
    {
        var promise = new JsPromise(_realm.PromisePrototype);
        _queue.Enqueue((mode, value, promise));
        if (_status is not (Executing or AwaitingReturn))
        {
            ResumeNext();
        }

        return promise;
    }

    private void ResumeNext()
    {
        while (_queue.Count > 0 && _status is not (Executing or AwaitingReturn))
        {
            var (mode, value, promise) = _queue.Peek();
            if (_status == SuspendedStart && mode != ModeNext)
            {
                _status = Completed;
            }

            if (_status == Completed)
            {
                if (mode == ModeNext)
                {
                    _queue.Dequeue();
                    _realm.ResolvePromise(promise, _realm.IterResult(Undefined.Value, true));
                    continue;
                }

                if (mode == ModeThrow)
                {
                    _queue.Dequeue();
                    _realm.RejectPromise(promise, value);
                    continue;
                }

                // AsyncGeneratorAwaitReturn.
                _status = AwaitingReturn;
                Await(value, v =>
                {
                    _status = Completed;
                    CompleteStep(v, done: true, rejected: false);
                    ResumeNext();
                }, e =>
                {
                    _status = Completed;
                    CompleteStep(e, done: true, rejected: true);
                    ResumeNext();
                });
                return;
            }

            _status = Executing;
            if (mode == ModeReturn)
            {
                // A return at a yield awaits its value first; a rejection throws at the yield.
                Await(value, v => Step(ModeReturn, v), e => Step(ModeThrow, e));
                return;
            }

            Step(mode, value);
            return;
        }
    }

    private void Step(int mode, object value)
    {
        SetResume(value, mode);
        while (true)
        {
            object result;
            try
            {
                result = RunCode();
            }
            catch (GeneratorReturn returned)
            {
                _status = Completed;
                CompleteStep(returned.Value, done: true, rejected: false);
                ResumeNext();
                return;
            }
            catch (JsThrow thrown)
            {
                _status = Completed;
                CompleteStep(thrown.Value, done: true, rejected: true);
                ResumeNext();
                return;
            }

            if (!ReferenceEquals(result, Suspended))
            {
                // The body's return value is awaited (27.6.3.? AsyncGeneratorStart's return).
                Await(result, v =>
                {
                    _status = Completed;
                    CompleteStep(v, done: true, rejected: false);
                    ResumeNext();
                }, e =>
                {
                    _status = Completed;
                    CompleteStep(e, done: true, rejected: true);
                    ResumeNext();
                });
                return;
            }

            if (SuspendKind == KindAwait)
            {
                JsPromise awaited;
                try
                {
                    awaited = _realm.PromiseResolveIntrinsic(SuspendValue);
                }
                catch (JsThrow thrown)
                {
                    SetResume(thrown.Value, ModeThrow);
                    continue;
                }

                _realm.PerformPromiseThen(awaited, v => Step(ModeNext, v), e => Step(ModeThrow, e));
                return;
            }

            // yield (and a step of yield*): the request at the front settles with the value.
            _status = SuspendedYield;
            CompleteStep(SuspendValue, done: false, rejected: false);
            ResumeNext();
            return;
        }
    }

    private void CompleteStep(object value, bool done, bool rejected)
    {
        var (_, _, promise) = _queue.Dequeue();
        if (rejected)
        {
            _realm.RejectPromise(promise, value);
        }
        else
        {
            _realm.ResolvePromise(promise, _realm.IterResult(value, done));
        }
    }

    private void Await(object value, Action<object> onFulfilled, Action<object> onRejected)
    {
        JsPromise awaited;
        try
        {
            awaited = _realm.PromiseResolveIntrinsic(value);
        }
        catch (JsThrow thrown)
        {
            onRejected(thrown.Value);
            return;
        }

        _realm.PerformPromiseThen(awaited, onFulfilled, onRejected);
    }
}

/// <summary>The helpers the compiled code of yield*, for await and the async iteration built-ins call (#1414).</summary>
internal static class GeneratorRuntime
{
    /// <summary>GetIterator(value, async): @@asyncIterator, else the sync iterator wrapped (CreateAsyncFromSyncIterator).</summary>
    public static IteratorRecord GetAsyncIterator(object value)
    {
        var method = GetMethod(value, JsSymbol.AsyncIterator);
        if (method is null)
        {
            return CreateAsyncFromSyncIterator(Iteration.GetIterator(value));
        }

        if (method.Call(value, []) is not JsObject iterator)
        {
            throw TypeError("Result of the Symbol.asyncIterator method is not an object");
        }

        return new IteratorRecord(iterator, Get(iterator, "next"));
    }

    /// <summary>CreateAsyncFromSyncIterator (27.1.6.1).</summary>
    public static IteratorRecord CreateAsyncFromSyncIterator(IteratorRecord sync)
    {
        var realm = CurrentRealm!;
        var iterator = new JsObject(realm.AsyncFromSyncIteratorPrototype) { Internal = sync };
        return new IteratorRecord(iterator, Get(iterator, "next"));
    }

    /// <summary>One step of yield*: the inner iterator's next, throw or return with what the generator was resumed with.</summary>
    public static object DelegateCall(IteratorRecord record, object received, bool isAsync)
    {
        var (mode, value) = (ResumeRecord)received;
        var iterator = record.Iterator;
        switch (mode)
        {
            case Coroutine.ModeThrow:
            {
                var throwMethod = GetMethod(iterator, "throw");
                if (throwMethod is null)
                {
                    // The delegation protocol is violated: the inner iterator closes, then a TypeError.
                    if (isAsync)
                    {
                        CloseAsyncNoWait(record);
                    }
                    else
                    {
                        Iteration.Close(record);
                    }

                    throw TypeError("The iterator does not provide a 'throw' method");
                }

                return throwMethod.Call(iterator, [value]);
            }

            case Coroutine.ModeReturn:
            {
                var returnMethod = GetMethod(iterator, "return");
                if (returnMethod is null)
                {
                    throw new GeneratorReturn(value);
                }

                return returnMethod.Call(iterator, [value]);
            }

            default:
                return Call(record.NextMethod, iterator, [value], "next");
        }
    }

    /// <summary>Whether the inner result is done; a done result of a return() returns from the generator with its value.</summary>
    public static bool DelegateDone(object inner, object received)
    {
        if (inner is not JsObject result)
        {
            throw TypeError($"Iterator result {ToDisplay(inner)} is not an object");
        }

        if (!ToBoolean(Get(result, "done")))
        {
            return false;
        }

        if (((ResumeRecord)received).Mode == Coroutine.ModeReturn)
        {
            throw new GeneratorReturn(Get(result, "value"));
        }

        return true;
    }

    public static object IteratorValue(object inner) => Get(inner, "value");

    /// <summary>The next() call of a for await step; its result is awaited by the compiled code.</summary>
    public static object AsyncNext(IteratorRecord record)
    {
        try
        {
            return Call(record.NextMethod, record.Iterator, [], "next");
        }
        catch
        {
            record.Done = true;
            throw;
        }
    }

    /// <summary>The awaited result of a for await step: false when done, else its value is in <see cref="IteratorRecord.Value"/>.</summary>
    public static bool AsyncStepResult(IteratorRecord record, object inner)
    {
        try
        {
            if (inner is not JsObject result)
            {
                throw TypeError($"Iterator result {ToDisplay(inner)} is not an object");
            }

            if (ToBoolean(Get(result, "done")))
            {
                record.Done = true;
                return false;
            }

            record.Value = Get(result, "value");
            return true;
        }
        catch
        {
            record.Done = true;
            throw;
        }
    }

    /// <summary>
    /// AsyncIteratorClose of a for await left early: calls return(); its promise is not awaited (an await cannot stand in a
    /// finally of the state machine yet).
    /// </summary>
    public static void CloseAsyncNoWait(IteratorRecord record)
    {
        if (record.Done)
        {
            return;
        }

        record.Done = true;
        GetMethod(record.Iterator, "return")?.Call(record.Iterator, []);
    }
}
