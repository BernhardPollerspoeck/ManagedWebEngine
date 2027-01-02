using System.Diagnostics;
using System.Runtime;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The time the engine spent compiling on the current thread (#1650), in <see cref="Stopwatch"/> ticks: parsing a script,
/// building and compiling the expression trees of a script, a function (on its first call), eval code or a module, and the
/// runtime's JIT on this thread (RyuJIT turning the dynamic methods into machine code on their first call, and the engine's
/// own methods on theirs). A realm takes the difference of two readings around an outermost job, so the page's script time
/// splits into compiling and running.
/// </summary>
internal static class CompileTime
{
    [ThreadStatic]
    private static long t_sectionTicks;

    [ThreadStatic]
    private static long t_jitInSections;

    [ThreadStatic]
    private static int t_depth;

    [ThreadStatic]
    private static long t_sectionStart;

    [ThreadStatic]
    private static long t_jitAtSectionStart;

    /// <summary>
    /// The compile time of this thread so far: the wall time of the compile sections, and the JIT time outside them (the JIT
    /// inside a section is in its wall time already).
    /// </summary>
    public static long Now() => t_sectionTicks + (JitTicks() - t_jitInSections);

    /// <summary>Runs <paramref name="compile"/> as a compile section; a section inside another counts as part of the outer one.</summary>
    public static T Measure<T>(Func<T> compile)
    {
        if (t_depth++ == 0)
        {
            t_sectionStart = Stopwatch.GetTimestamp();
            t_jitAtSectionStart = JitTicks();
        }

        try
        {
            return compile();
        }
        finally
        {
            if (--t_depth == 0)
            {
                t_sectionTicks += Stopwatch.GetTimestamp() - t_sectionStart;
                t_jitInSections += JitTicks() - t_jitAtSectionStart;
            }
        }
    }

    /// <summary>Runs <paramref name="compile"/> as a compile section, as <see cref="Measure{T}"/>.</summary>
    public static void Measure(Action compile) => Measure(() =>
    {
        compile();
        return true;
    });

    private static long JitTicks() =>
        (long)(JitInfo.GetCompilationTime(currentThread: true).TotalSeconds * Stopwatch.Frequency);
}
