namespace ManagedWebEngine.Soak.Tests;

/// <summary>
/// A short whole run on the local test pages (no network): two pages out of process, the renderer of the first killed, and
/// the samples of every process. The run's length is wall time by design (it is a soak run, shortened); the checks are on
/// what happened (the crash check's verdict, which processes were sampled), never on timings or memory figures.
/// </summary>
public sealed class SoakRunTests
{
    [Fact]
    public async Task A_killed_renderer_crashes_only_its_page_and_every_process_is_sampled()
    {
        await using var local = new LocalPages();
        var options = SoakOptions.Default with
        {
            Tabs = 2, Duration = TimeSpan.FromSeconds(40), Interval = TimeSpan.FromSeconds(3), Dwell = TimeSpan.FromSeconds(6),
            LoadTimeout = TimeSpan.FromSeconds(30), Warmup = TimeSpan.Zero, KillAt = TimeSpan.FromSeconds(12),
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
        // The first page's renderer before and after the kill: two series.
        Assert.Equal(2, result.Samples.Where(s => s.Process == "tab-1").Select(s => s.Pid).Distinct().Count());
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
}
