namespace ManagedWebEngine.Soak.Tests;

/// <summary>
/// A short whole run on the local test pages (no network): two pages out of process, the renderer of the first killed, and
/// the samples of every process. The run's length is wall time by design (a soak run, shortened), but the run waits for the
/// crash check's verdict, the killed page's new load, so the test waits for a state; the checks are on what happened (the
/// verdict, which processes were sampled), never on timings or memory figures. Also the crash check's verdict rules and the
/// local test pages.
/// </summary>
public sealed class SoakRunTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    [Fact]
    public async Task A_killed_renderer_crashes_only_its_page_and_every_process_is_sampled()
    {
        await using var local = new LocalPages();
        var options = SoakOptions.Default with
        {
            Tabs = 2, Duration = TimeSpan.FromSeconds(15), Interval = TimeSpan.FromSeconds(3), Dwell = TimeSpan.FromSeconds(6),
            LoadTimeout = TimeSpan.FromSeconds(30), Warmup = TimeSpan.Zero, KillAt = TimeSpan.FromSeconds(5),
        };

        var result = await new SoakRun(options, local.Sites).RunAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Kill.Done, result.Kill.Detail);
        Assert.True(result.Kill.Passed, result.Kill.Detail);
        Assert.Contains(result.Events, e => e.Kind == "kill" && e.Tab == 1);
        Assert.DoesNotContain(result.Events, e => e.Kind == "crash");
        Assert.Contains(result.Samples, s => s.Process == "tab-1");
        Assert.Contains(result.Samples, s => s.Process == "tab-2" && s.ManagedHeapBytes > 0);
        Assert.Contains(result.Samples, s => s.Process == "network" && s.RssBytes > 0);
        Assert.Contains(result.Samples, s => s.Process == "host");
    }

    [Fact]
    public async Task The_local_pages_answer_with_their_html_and_images()
    {
        await using var pages = new LocalPages();

        Assert.Contains("history.pushState", pages.Html("/spa.html"), StringComparison.Ordinal);
        Assert.Contains("<iframe", pages.Html("/iframes.html"), StringComparison.Ordinal);
        Assert.Null(pages.Html("/missing.html"));
        Assert.Contains(">7</text>", LocalPages.Image(7), StringComparison.Ordinal);
        Assert.Equal(["local-animations", "local-images", "local-spa", "local-iframes"], pages.Sites.Select(site => site.Name));
    }

    [Fact]
    public void The_crash_check_passes_only_when_the_killed_page_alone_crashed_and_loaded_again()
    {
        var before = new Dictionary<int, int?> { [1] = 21, [2] = 22 };

        Assert.True(SoakRun.Judge(20, true, false, TimeSpan.FromMinutes(31), before, before, Limit).Passed);
        var other = SoakRun.Judge(20, true, true, TimeSpan.FromMinutes(31), before, new Dictionary<int, int?> { [1] = 21, [2] = null }, Limit);
        Assert.False(other.Passed);
        Assert.Contains("another page crashed as well", other.Detail, StringComparison.Ordinal);
        Assert.Contains("the renderer of page 3 changed", other.Detail, StringComparison.Ordinal);
        Assert.Contains("did not load again within 120 s", SoakRun.Judge(20, true, false, null, before, before, Limit).Detail, StringComparison.Ordinal);
        Assert.False(SoakRun.Judge(null, false, false, null, before, before, Limit).Passed);
        // Page 3 had no renderer at the kill (it crashed before); its new one is no sign of the kill.
        Assert.True(SoakRun.Judge(20, true, false, TimeSpan.FromMinutes(31), new Dictionary<int, int?> { [1] = 21, [2] = null },
            new Dictionary<int, int?> { [1] = 21, [2] = 30 }, Limit).Passed);
    }
}
