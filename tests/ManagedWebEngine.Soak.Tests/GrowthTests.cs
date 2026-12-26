namespace ManagedWebEngine.Soak.Tests;

/// <summary>The growth rating: the slope after the warm-up per process and id, and the threshold of a leak suspect.</summary>
public sealed class GrowthTests
{
    private const long Mb = 1024 * 1024;

    private static IEnumerable<Sample> Series(string process, int pid, double startMb, double mbPerHour, int minutes)
    {
        for (var minute = 0; minute <= minutes; minute += 5)
        {
            yield return new Sample(TimeSpan.FromMinutes(minute), process, pid, (long)((startMb + mbPerHour * minute / 60.0) * Mb));
        }
    }

    [Fact]
    public void A_process_that_grows_steadily_above_the_threshold_is_a_suspect_and_a_flat_one_is_not()
    {
        var growth = GrowthRating.Rate([.. Series("tab-1", 10, 200, 120, 120), .. Series("network", 11, 80, 0, 120)],
            TimeSpan.FromMinutes(15), 50);

        var tab = Assert.Single(growth, g => g.Process == "tab-1");
        Assert.Equal(120, tab.MbPerHour, 3);
        Assert.Equal(1, tab.RSquared, 3);
        Assert.True(tab.Suspect);
        var network = Assert.Single(growth, g => g.Process == "network");
        Assert.Equal(0, network.MbPerHour, 3);
        Assert.False(network.Suspect);
    }

    [Fact]
    public void The_warm_up_is_left_out_and_a_restarted_renderer_is_a_series_of_its_own()
    {
        // Steep growth only in the first 15 minutes (the warm-up), flat afterwards.
        var warm = Series("tab-1", 10, 100, 600, 15).Concat(Series("tab-1", 10, 250, 0, 120).Where(s => s.Elapsed > TimeSpan.FromMinutes(15)));
        // After a crash the page's new renderer starts lower: two series, neither of them growing.
        var restarted = Series("tab-2", 20, 300, 0, 60).Concat(Series("tab-2", 21, 150, 0, 120).Where(s => s.Elapsed > TimeSpan.FromMinutes(60)));

        var growth = GrowthRating.Rate([.. warm, .. restarted], TimeSpan.FromMinutes(15), 50);

        Assert.Equal(0, Assert.Single(growth, g => g.Process == "tab-1").MbPerHour, 3);
        Assert.Equal([20, 21], growth.Where(g => g.Process == "tab-2").Select(g => g.Pid));
        Assert.DoesNotContain(growth, g => g.Suspect);
    }

    [Fact]
    public void A_restarted_renderer_warms_up_from_its_own_start_and_ups_and_downs_are_no_steady_growth()
    {
        // A renderer started again at 60 min grows steeply in its first 15 minutes, then stays flat.
        var restarted = Series("tab-1", 40, 70, 800, 15).Select(s => s with { Elapsed = s.Elapsed + TimeSpan.FromMinutes(60) })
            .Concat(Series("tab-1", 40, 270, 0, 45).Where(s => s.Elapsed > TimeSpan.FromMinutes(15)).Select(s => s with { Elapsed = s.Elapsed + TimeSpan.FromMinutes(60) }));
        // A renderer that goes up and down by 300 MB between sites, upwards by about 100 MB/h overall.
        var noisy = Enumerable.Range(0, 25).Select(i => new Sample(TimeSpan.FromMinutes(i * 5), "tab-2", 41,
            (long)((i % 2 == 0 ? 100 : 400) + i * 10.0) * Mb));

        var growth = GrowthRating.Rate([.. restarted, .. noisy], TimeSpan.FromMinutes(15), 5);

        Assert.Equal(0, Assert.Single(growth, g => g.Process == "tab-1").MbPerHour, 3);
        var up = Assert.Single(growth, g => g.Process == "tab-2");
        Assert.True(up.MbPerHour > 5);
        Assert.True(up.RSquared < GrowthRating.MinRSquared);
        Assert.False(up.Suspect);
    }

    [Fact]
    public void A_series_with_too_few_samples_after_the_warm_up_is_not_rated()
    {
        var growth = GrowthRating.Rate(Series("gpu", 30, 50, 1000, 20), TimeSpan.FromMinutes(15), 50);

        Assert.Empty(growth);
    }

    [Fact]
    public void A_series_that_covers_only_a_few_minutes_after_the_warm_up_is_not_rated()
    {
        // A renderer started late in the run: 20 s samples, loading a site steeply for 3 minutes after its warm-up.
        var late = Enumerable.Range(0, 54).Select(i => new Sample(TimeSpan.FromSeconds(i * 20), "tab-8", 50, (100 + i * 5L) * Mb));

        Assert.Empty(GrowthRating.Rate(late, TimeSpan.FromMinutes(15), 50));
        // Without a warm-up the series still has to cover the shortest span.
        Assert.Empty(GrowthRating.Rate(late.Take(28), TimeSpan.Zero, 50));
        Assert.Single(GrowthRating.Rate(late, TimeSpan.Zero, 50));
    }

    [Fact]
    public void The_fit_of_points_without_spread_is_zero()
    {
        Assert.Equal((0, 0), GrowthRating.Fit([(1, 5), (1, 7)]));
        Assert.Equal((2, 1), GrowthRating.Fit([(0, 1), (1, 3), (2, 5)]));
    }
}
