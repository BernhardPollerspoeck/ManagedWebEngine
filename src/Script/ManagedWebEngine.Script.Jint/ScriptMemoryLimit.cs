using Jint;
using Jint.Runtime;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The realm's memory limit (#1450), in place of Jint's <c>LimitMemory</c>, which counts every byte the thread allocated since
/// the evaluation began, garbage included, and so stopped big pages (Google's sign-in) that only churn. This one estimates the
/// memory the script holds, as Script.IL does (contracts.md 9.102 "limits"): what was left after the last garbage collection
/// plus what the script's thread allocated since; over the budget, a full collection confirms it before the script stops with
/// <see cref="MemoryLimitExceededException"/>. Jint resets it, as its other constraints, at every evaluation and host call
/// into script. The estimate is the same as <c>Realm.CheckMemory</c> and <c>Realm.Recount</c> of Script.IL (no shared project
/// between the two engines): a change to one belongs in the other too.
/// </summary>
internal sealed class ScriptMemoryLimit(long maxBytes) : Constraint
{
    // The thread's allocation counter is read every so many checks only: Jint checks before every statement.
    private const int CheckEvery = 64;
    private long _heapBaseline;
    private long _allocatedAtRecount;
    private long _retained;
    private int _collections;
    private long _nextForcedCollection;
    private int _checks;

    public override void Reset()
    {
        _heapBaseline = HeapSize();
        _collections = GC.CollectionCount(0);
        _allocatedAtRecount = GC.GetAllocatedBytesForCurrentThread();
        _nextForcedCollection = _allocatedAtRecount;
        _retained = 0;
        _checks = 0;
    }

    public override void Check()
    {
        if (++_checks % CheckEvery != 0)
        {
            return;
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (GC.CollectionCount(0) != _collections)
        {
            Recount(allocated);
        }

        if (_retained + (allocated - _allocatedAtRecount) <= maxBytes || allocated < _nextForcedCollection)
        {
            return;
        }

        // Over the budget: dead objects of the older generations may still be counted. A full collection settles it, at most
        // once per eighth of the budget the script allocates, so a realm near its budget does not collect at every check.
        GC.Collect();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        Recount(allocated);
        _nextForcedCollection = allocated + maxBytes / 8;
        if (_retained > maxBytes)
        {
            throw new MemoryLimitExceededException($"The script holds {_retained} bytes but is limited to {maxBytes}.");
        }
    }

    /// <summary>
    /// After a garbage collection: the realm keeps at most what the heap grew by since the evaluation began, and never more
    /// than it allocated itself (another thread's growth is not the realm's). A heap below the baseline means memory from
    /// before the evaluation was freed: the baseline goes down by it and the realm keeps what it held at the last recount.
    /// </summary>
    private void Recount(long allocated)
    {
        _collections = GC.CollectionCount(0);
        var heap = HeapSize();
        if (heap < _heapBaseline)
        {
            _heapBaseline = heap - Math.Min(_retained, heap);
        }

        _retained = Math.Min(_retained + (allocated - _allocatedAtRecount), heap - _heapBaseline);
        _allocatedAtRecount = allocated;
    }

    private static long HeapSize()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        return info.HeapSizeBytes - info.FragmentedBytes;
    }
}
