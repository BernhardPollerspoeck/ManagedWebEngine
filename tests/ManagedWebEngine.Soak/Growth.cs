namespace ManagedWebEngine.Soak;

/// <summary>
/// One memory sample of one process: the time since the start, the process's name in the report (host, network, gpu, media,
/// frames for the renderers of cross-site iframes, tab-&lt;n&gt; for the renderer of a page), its id, its resident set and, for
/// a page's renderer, the managed heap and the generation 2 collections the page's <c>GetPerformanceMetrics</c> reported, and
/// the site the page showed.
/// </summary>
internal sealed record Sample(TimeSpan Elapsed, string Process, int Pid, long RssBytes, long? ManagedHeapBytes = null,
    int? Gen2Collections = null, string? Site = null);

/// <summary>
/// The growth of one process (one name and id: a renderer started again after a crash is a series of its own) after its
/// warm-up: the least-squares slope of its resident set in MB per hour, the fit's R², the samples it rests on, and whether it is
/// a leak suspect (steady growth: slope above the threshold and R² at least <see cref="GrowthRating.MinRSquared"/>).
/// </summary>
internal sealed record Growth(string Process, int Pid, int Samples, double FirstMb, double LastMb, double MbPerHour, double RSquared,
    bool Suspect);

internal static class GrowthRating
{
    /// <summary>The fewest samples after the warm-up a slope is computed from; shorter series are not rated.</summary>
    public const int MinSamples = 3;

    /// <summary>
    /// The least R² of a leak suspect: below it the resident set goes up and down with the sites more than it grows, which is
    /// no steady growth.
    /// </summary>
    public const double MinRSquared = 0.5;

    /// <summary>
    /// The shortest time a series must cover after its warm-up to be rated (and at least the warm-up itself): a few minutes
    /// are only the loading of a site or two, which climbs steadily but is no leak.
    /// </summary>
    public static readonly TimeSpan MinSpan = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The growth of every series in <paramref name="samples"/> after its warm-up (<paramref name="warmup"/> from the series'
    /// first sample, so a renderer started again warms up too), in the order the series first appear; a series with fewer than
    /// <see cref="MinSamples"/> samples after its warm-up, or covering less than <see cref="MinSpan"/> and less than the warm-up
    /// after it, is left out.
    /// </summary>
    public static IReadOnlyList<Growth> Rate(IEnumerable<Sample> samples, TimeSpan warmup, double thresholdMbPerHour)
    {
        var result = new List<Growth>();
        foreach (var series in samples.GroupBy(sample => (sample.Process, sample.Pid)))
        {
            var start = series.Min(sample => sample.Elapsed);
            var points = series.Where(sample => sample.Elapsed >= start + warmup).OrderBy(sample => sample.Elapsed).ToList();
            if (points.Count < MinSamples || points[^1].Elapsed - points[0].Elapsed < (warmup > MinSpan ? warmup : MinSpan))
            {
                continue;
            }

            var (slope, r2) = Fit(points.Select(p => (p.Elapsed.TotalHours, Mb(p.RssBytes))).ToList());
            result.Add(new Growth(series.Key.Process, series.Key.Pid, points.Count, Mb(points[0].RssBytes), Mb(points[^1].RssBytes),
                slope, r2, slope > thresholdMbPerHour && r2 >= MinRSquared));
        }

        return result;
    }

    /// <summary>The least-squares slope of y over x and the fit's R² (0 when y does not vary or x has no spread).</summary>
    public static (double Slope, double RSquared) Fit(IReadOnlyList<(double X, double Y)> points)
    {
        var meanX = points.Average(p => p.X);
        var meanY = points.Average(p => p.Y);
        var sxx = points.Sum(p => (p.X - meanX) * (p.X - meanX));
        var sxy = points.Sum(p => (p.X - meanX) * (p.Y - meanY));
        var syy = points.Sum(p => (p.Y - meanY) * (p.Y - meanY));
        if (sxx == 0)
        {
            return (0, 0);
        }

        var slope = sxy / sxx;
        return (slope, syy == 0 ? 0 : sxy * sxy / (sxx * syy));
    }

    public static double Mb(long bytes) => bytes / (1024.0 * 1024.0);
}
