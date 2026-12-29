namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The compiled code of a resumable function (contracts.md 9.102): the same parameters as <see cref="FunctionCode"/> and its
/// <see cref="Coroutine"/>. It returns the function's result, or <see cref="Coroutine.Suspended"/> at a suspension point.
/// </summary>
internal delegate object ResumableCode(ScriptFunctionObject? callee, object thisValue, object[] arguments, object newTarget, Coroutine coroutine);

/// <summary>
/// The state of one run of a resumable function: the resume point to continue at (0 at the start), its locals (every
/// variable of the compiled code lives here, boxed, so they survive a suspension), and the value it suspended with and is
/// resumed with. An async function suspends at each <c>await</c>; a generator at each <c>yield</c> (#1414).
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

    /// <summary>
    /// Marks a suspension point in the expression tree before it is lowered to the state machine
    /// (<see cref="ResumableLowering"/>); never called.
    /// </summary>
    public static object AwaitMarker(object value) => throw new InvalidOperationException("await outside a resumable function");

    /// <summary>Marks a <c>yield</c> (Compiler.Generators.cs); never called.</summary>
    public static object YieldMarker(object value) => throw new InvalidOperationException("yield outside a generator");

    /// <summary>
    /// Marks one step of <c>yield*</c>: it yields the inner iterator's result and resumes with a <see cref="ResumeRecord"/>
    /// instead of throwing; never called.
    /// </summary>
    public static object YieldDelegateMarker(object value) => throw new InvalidOperationException("yield* outside a generator");

    /// <summary>Marks the start of a generator's body, after its parameters: a generator call runs up to it; never called.</summary>
    public static object StartMarker(object value) => throw new InvalidOperationException("generator start outside a generator");

    /// <summary>What the code suspended at: <see cref="KindAwait"/>, <see cref="KindYield"/>, <see cref="KindDelegate"/> or <see cref="KindStart"/>.</summary>
    public int SuspendKind;

    public const int KindAwait = 0;
    public const int KindYield = 1;
    public const int KindDelegate = 2;
    public const int KindStart = 3;

    /// <summary>How a generator resumes: with a value (next), a thrown value (throw) or a return (return).</summary>
    public const int ModeNext = 0;
    public const int ModeThrow = 1;
    public const int ModeReturn = 2;

    private int _resumeMode;

    /// <summary>Called by the compiled code at a suspension point: remembers where to resume and with what it suspends.</summary>
    public object Suspend(object value, int state, int kind)
    {
        SuspendKind = kind;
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
        var mode = _resumeMode;
        _resumeValue = Undefined.Value;
        _resumeMode = ModeNext;
        if (mode == ModeThrow)
        {
            throw new JsThrow(value);
        }

        if (mode == ModeReturn)
        {
            throw new GeneratorReturn(value);
        }

        return value;
    }

    /// <summary>Called right after a <c>yield*</c> step resumed: how and with what, for the next step of the delegation.</summary>
    public object ResumedRaw()
    {
        State = 0;
        var record = new ResumeRecord(_resumeMode, _resumeValue);
        _resumeValue = Undefined.Value;
        _resumeMode = ModeNext;
        return record;
    }

    /// <summary>Sets what the next run resumes with: a value, or a reason thrown at the suspension point.</summary>
    public void SetResume(object value, bool throws) => SetResume(value, throws ? ModeThrow : ModeNext);

    /// <summary>Sets what the next run resumes with: <see cref="ModeNext"/>, <see cref="ModeThrow"/> or <see cref="ModeReturn"/>.</summary>
    public void SetResume(object value, int mode)
    {
        _resumeValue = value;
        _resumeMode = mode;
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
            _realm.EnterCall(_callee);
            _realm.DebugState?.Enter(_callee, _thisValue);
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
                _realm.DebugState?.Exit();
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

/// <summary>
/// A generator resumed with return(): unwinds the generator's code through its finally blocks (a JavaScript catch does not
/// catch it) up to the generator's runner, which completes with the value.
/// </summary>
internal sealed class GeneratorReturn(object value) : Exception("generator return")
{
    public object Value { get; } = value;
}

/// <summary>How a <c>yield*</c> step was resumed (<see cref="Coroutine.ResumedRaw"/>).</summary>
internal sealed record ResumeRecord(int Mode, object Value)
{
    public static readonly ResumeRecord Start = new(Coroutine.ModeNext, Undefined.Value);
}
