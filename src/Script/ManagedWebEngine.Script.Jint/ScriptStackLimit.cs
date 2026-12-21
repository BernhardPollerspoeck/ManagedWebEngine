using System.Runtime.CompilerServices;
using Jint;
using Jint.Native.Error;
using Jint.Runtime;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The realm's stack check (#1450), a Jint constraint beside Jint's own stack guard (<c>MaxExecutionStackCount</c>): before
/// every statement, a script whose thread's stack is nearly used up gets the catchable RangeError "Maximum call stack size
/// exceeded", as in Chrome, so recursion through getters, <c>valueOf</c> or proxy traps, which Jint's guard of call
/// expressions does not see, ends in the page's catch too and never in a StackOverflowException of the process. The depth is
/// the thread's stack (the engine thread's is 16 MB), not a counted call depth.
/// </summary>
internal sealed class ScriptStackLimit : Constraint
{
    /// <summary>The realm's own RangeError constructor, taken before any page script ran.</summary>
    public ErrorConstructor? RangeError { get; set; }

    public override void Check()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack() && RangeError is { } rangeError)
        {
            throw new JavaScriptException(rangeError, "Maximum call stack size exceeded");
        }
    }

    public override void Reset()
    {
    }
}
