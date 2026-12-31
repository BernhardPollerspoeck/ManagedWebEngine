using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Core;

/// <summary>
/// The time the calling thread ran, for the microtask checkpoint's time limit (#1589): on Linux the thread's own CPU time
/// (clock_gettime with CLOCK_THREAD_CPUTIME_ID, nanoseconds), so a busy machine, on which the engine thread waits for a
/// core, does not use up the page's time; elsewhere, and where clock_gettime returns an error, the wall clock, as before.
/// Windows reports a thread's CPU time only in steps of the scheduler's quantum (about 15 ms), too coarse for a limit of a
/// few ticks.
/// </summary>
internal static class ThreadCpuTime
{
    private const int ClockThreadCpuTimeId = 3;

    /// <summary>Milliseconds on a clock of the calling thread; only differences on the same thread mean something.</summary>
    public static double Milliseconds()
    {
        if (OperatingSystem.IsLinux() && clock_gettime(ClockThreadCpuTimeId, out var time) == 0)
        {
            return time.Seconds * 1000.0 + time.Nanoseconds / 1_000_000.0;
        }

        return Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public long Seconds;
        public long Nanoseconds;
    }

#pragma warning disable SYSLIB1054 // A blittable signature: DllImport needs no unsafe code in this project.
    [DllImport("libc", SetLastError = false)]
    private static extern int clock_gettime(int clockId, out TimeSpec time);
#pragma warning restore SYSLIB1054
}
