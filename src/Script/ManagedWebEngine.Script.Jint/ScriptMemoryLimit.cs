using Jint;
using Jint.Runtime;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The realm's memory limit (#1450), in place of Jint's <c>LimitMemory</c>, which counts every byte the thread allocated since
/// the evaluation began, garbage included, and so stopped big pages (Google's sign-in) that only churn. This one estimates the
/// memory the script holds: how much the managed heap grew since the evaluation began (<c>GC.GetTotalMemory(false)</c>, which
/// counts large blocks at once), never more than the script's thread allocated itself (another thread's growth is not the
/// realm's). Over the budget, a full collection confirms it before the script stops with
/// <see cref="MemoryLimitExceededException"/>. Jint resets it, as its other constraints, at every evaluation and host call
/// into script.
/// </summary>
/// <remarks>
/// Script.IL estimates the same figure differently (<c>Realm.CheckMemory</c>, <c>Realm.Recount</c>: the heap figure of the
/// last collection); a change of the rule belongs in both. The heap figure of a collection is not used here: a background
/// collection's figure may describe the heap from before large blocks the script allocated while it ran, which wiped them from
/// the estimate (an endless allocation of 16 MB blocks ran to twice its budget).
/// </remarks>
internal sealed class ScriptMemoryLimit(long maxBytes) : Constraint
{
    private long _heapAtReset;
    private long _allocatedAtReset;
    private long _estimate;
    private long _allocatedAtEstimate;
    private long _nextForcedCollection;

    public override void Reset()
    {
        _heapAtReset = GC.GetTotalMemory(false);
        _allocatedAtReset = GC.GetAllocatedBytesForCurrentThread();
        _allocatedAtEstimate = _allocatedAtReset;
        _nextForcedCollection = _allocatedAtReset;
        _estimate = 0;
    }

    /// <summary>
    /// Before every statement, as Jint's own limit: the thread's allocation counter is cheap, and one statement may allocate a
    /// large block (an ArrayBuffer, a typed array), so a coarser check could let an endless allocation of large blocks run far
    /// past the budget. The heap is only read when the last estimate and the allocations since may exceed the budget.
    /// </summary>
    public override void Check()
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (_estimate + (allocated - _allocatedAtEstimate) <= maxBytes)
        {
            return;
        }

        Estimate(allocated);
        if (_estimate <= maxBytes || allocated < _nextForcedCollection)
        {
            return;
        }

        // Over the budget: dead objects of the older generations may still be counted. A full collection settles it, at most
        // once per eighth of the budget the script allocates, so a realm near its budget does not collect at every check.
        GC.Collect();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        Estimate(allocated);
        _nextForcedCollection = allocated + maxBytes / 8;
        if (_estimate > maxBytes)
        {
            throw new MemoryLimitExceededException($"The script holds about {_estimate} bytes but is limited to {maxBytes}.");
        }
    }

    private void Estimate(long allocated)
    {
        var growth = GC.GetTotalMemory(false) - _heapAtReset;
        _estimate = Math.Clamp(growth, 0, allocated - _allocatedAtReset);
        _allocatedAtEstimate = allocated;
    }
}
