namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The compiled code of a resumable function (contracts.md 9.102): the same parameters as <see cref="FunctionCode"/> and its
/// <see cref="Coroutine"/>. It returns the function's result, or <see cref="Coroutine.Suspended"/> at a suspension point.
/// </summary>
internal delegate object ResumableCode(ScriptFunctionObject? callee, object thisValue, object[] arguments, object newTarget, Coroutine coroutine);

/// <summary>
/// The state of one run of a resumable function: the resume point to continue at (0 at the start), its locals (every
/// variable of the compiled code lives here, boxed, so they survive a suspension), and the value it suspended with and is
/// resumed with. An async function suspends at each <c>await</c>; generators (round 3) will suspend at each <c>yield</c>.
/// </summary>
internal class Coroutine
{
    /// <summary>What the compiled code returns when it suspends.</summary>
    public static readonly object Suspended = new();

    /// <summary>The resume point to continue at; 0 while running or before the start.</summary>
    public int State;

    /// <summary>True while the code unwinds to suspend: a .NET finally of the compiled code (iterator close) must not run then.</summary>
    public bool Suspending;

    /// <summary>The boxes of the compiled code's locals; null before the first run.</summary>
    public object[]? Locals;

    /// <summary>The value the code suspended with (the operand of <c>await</c>).</summary>
    public object SuspendValue = Undefined.Value;

    private object _resumeValue = Undefined.Value;
    private bool _resumeThrows;

    /// <summary>
    /// Marks a suspension point in the expression tree before it is lowered to the state machine
    /// (<see cref="ResumableLowering"/>); never called.
    /// </summary>
    public static object AwaitMarker(object value) => throw new InvalidOperationException("await outside a resumable function");

    /// <summary>Called by the compiled code at a suspension point: remembers where to resume and with what it suspends.</summary>
    public object Suspend(object value, int state)
    {
        SuspendValue = value;
        State = state;
        Suspending = true;
        return Suspended;
    }

    /// <summary>Called by the compiled code right after it resumed: the value it is resumed with, or the thrown reason.</summary>
    public object Resumed()
    {
        State = 0;
        var value = _resumeValue;
        _resumeValue = Undefined.Value;
        if (_resumeThrows)
        {
            _resumeThrows = false;
            throw new JsThrow(value);
        }

        return value;
    }

    /// <summary>Sets what the next run resumes with: a value, or a reason thrown at the suspension point.</summary>
    public void SetResume(object value, bool throws)
    {
        _resumeValue = value;
        _resumeThrows = throws;
        SuspendValue = Undefined.Value;
    }
}

/// <summary>
/// One call of an async function: its coroutine and its promise. Every step after the first runs from a promise job, which
/// the host runs as a microtask, so a long chain of awaits never grows the stack.
/// </summary>
internal sealed class AsyncFunctionRun : Coroutine
{
    private readonly Realm _realm;
    private readonly ScriptFunctionObject _callee;
    private readonly object _thisValue;
    private readonly object[] _arguments;
    private readonly JsPromise _promise;

    private AsyncFunctionRun(Realm realm, ScriptFunctionObject callee, object thisValue, object[] arguments)
    {
        _realm = realm;
        _callee = callee;
        _thisValue = thisValue;
        _arguments = arguments;
        _promise = new JsPromise(realm.PromisePrototype);
    }

    /// <summary>Calls an async function: runs it up to its first await and returns its promise.</summary>
    public static object Start(Realm realm, ScriptFunctionObject callee, object thisValue, object[] arguments)
    {
        var run = new AsyncFunctionRun(realm, callee, thisValue, arguments);
        run.Step();
        return run._promise;
    }

    private void Step()
    {
        while (true)
        {
            object result;
            Suspending = false;
            _realm.EnterCall();
            try
            {
                result = _callee.Template.Resumable(_callee, _thisValue, _arguments, Undefined.Value, this);
            }
            catch (JsThrow thrown)
            {
                _realm.RejectPromise(_promise, thrown.Value);
                return;
            }
            finally
            {
                _realm.ExitCall();
            }

            if (!ReferenceEquals(result, Suspended))
            {
                _realm.ResolvePromise(_promise, result);
                return;
            }

            // Await (ECMAScript 2025, 27.7.5.3): PromiseResolve(%Promise%, value), then its reactions resume the function.
            JsPromise awaited;
            try
            {
                awaited = _realm.PromiseResolveIntrinsic(SuspendValue);
            }
            catch (JsThrow thrown)
            {
                SetResume(thrown.Value, throws: true);
                continue;
            }

            _realm.PerformPromiseThen(awaited, v =>
            {
                SetResume(v, throws: false);
                Step();
            }, e =>
            {
                SetResume(e, throws: true);
                Step();
            });
            return;
        }
    }
}
