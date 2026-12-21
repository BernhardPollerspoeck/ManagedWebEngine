using System.Runtime.CompilerServices;
using Jint;
using Jint.Native.Error;
using Jint.Runtime;
using ManagedWebEngine.Wasm.Compiler;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The realm's stack check (#1450), a Jint constraint beside Jint's own stack guard (<c>MaxExecutionStackCount</c>): before
/// every statement, a script whose thread's stack is nearly used up gets the catchable RangeError "Maximum call stack size
/// exceeded", as in Chrome, so recursion through getters, <c>valueOf</c> or proxy traps, which Jint's guard of call
/// expressions does not see, ends in the page's catch too and never in a StackOverflowException of the process. The depth is
/// the thread's stack (the engine thread's is 16 MB), not a counted call depth.
/// </summary>
/// <remarks>
/// The error comes while <see cref="Reserve"/> of the stack is still free (at most an eighth of the thread's stack), measured
/// against the thread's stack bounds from the operating system: a statement that passes the check may start host work without
/// a stack check of its own (layout and style through <c>offsetWidth</c>, serialisation, Jint's JSON), which then still has
/// that much stack. Where the bounds are unknown, the runtime's own check (<c>TryEnsureSufficientExecutionStack</c>, about
/// 128 KB on 64 bit) decides alone, as it does for Jint's guard of call expressions.
/// </remarks>
internal sealed class ScriptStackLimit : Constraint
{
    private const nuint Reserve = 1024 * 1024;

    [ThreadStatic]
    private static bool t_queried;

    [ThreadStatic]
    private static nuint t_lowest;

    [ThreadStatic]
    private static nuint t_reserve;

    /// <summary>The realm's own RangeError constructor (not public in Jint's intrinsics), taken before any page script ran.</summary>
    public ErrorConstructor? RangeError { get; set; }

    public override unsafe void Check()
    {
        if (!t_queried)
        {
            t_lowest = StackBounds.QueryLowestAddress(out var size);
            t_reserve = Math.Min(Reserve, size / 8);
            t_queried = true;
        }

        byte local = 0;
        var pointer = (nuint)(&local);
        var low = t_lowest != 0 && pointer > t_lowest && pointer - t_lowest < t_reserve;
        if ((low || !RuntimeHelpers.TryEnsureSufficientExecutionStack()) && RangeError is { } rangeError)
        {
            throw new JavaScriptException(rangeError, "Maximum call stack size exceeded");
        }
    }

    public override void Reset()
    {
    }
}
