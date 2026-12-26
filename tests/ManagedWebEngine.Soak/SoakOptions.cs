namespace ManagedWebEngine.Soak;

/// <summary>
/// The settings of a soak run: how many pages (<paramref name="Tabs"/>), how long, how often the memory is sampled, how long a
/// page stays on a site before it goes to the next, how long a navigation may take to its load event before it counts as a
/// hang, the warm-up whose samples the growth rating leaves out, the growth per hour above which a process is a leak suspect,
/// and when the renderer of the first page is killed for the crash check (null: no kill).
/// </summary>
internal sealed record SoakOptions(int Tabs, TimeSpan Duration, TimeSpan Interval, TimeSpan Dwell, TimeSpan LoadTimeout,
    TimeSpan Warmup, double ThresholdMbPerHour, TimeSpan? KillAt)
{
    public const int Width = 1280;

    public const int Height = 800;

    public static SoakOptions Default { get; } = new(8, TimeSpan.FromHours(2), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60),
        TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(15), 50, KillAt: null);

    /// <summary>The kill of the crash check: the time given, or half the run.</summary>
    public static TimeSpan HalfTime(TimeSpan duration) => duration / 2;
}
