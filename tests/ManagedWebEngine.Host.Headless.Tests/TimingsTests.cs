using ManagedWebEngine.Core;

namespace ManagedWebEngine.Host.Headless.Tests;

public sealed class TimingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-timings-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // Out of process the renderer sends them before each frame (NavigationTimingsReported, #1487).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_render_reports_the_phase_timings_of_its_navigation(bool outOfProcess)
    {
        var page = Path.Combine(_folder, "page.html");
        await File.WriteAllTextAsync(page, "<p style=\"color: green\">Hello</p>", TestContext.Current.CancellationToken);

        var result = await HeadlessRenderer.RenderToPngAsync(new Uri(page).AbsoluteUri, 320, 240, 1, fullPage: true,
            Path.Combine(_folder, "page.png"), TestContext.Current.CancellationToken, outOfProcess: outOfProcess);

        Assert.True(result.Succeeded, result.Error);
        var timings = Assert.IsType<RenderTimings>(result.Timings);
        Assert.True(timings.Parse > TimeSpan.Zero && timings.Style > TimeSpan.Zero && timings.Layout > TimeSpan.Zero
            && timings.Paint > TimeSpan.Zero && timings.Raster > TimeSpan.Zero, timings.ToString());
        Assert.True(timings.Total >= timings.Parse + timings.Style + timings.Layout + timings.Paint + timings.Raster, timings.ToString());
    }

    [Fact]
    public void The_timings_line_names_every_phase_in_milliseconds()
    {
        var timings = new RenderTimings(TimeSpan.FromMilliseconds(1.24), TimeSpan.FromMilliseconds(3.4), TimeSpan.FromMilliseconds(5.6),
            TimeSpan.FromMilliseconds(0.7), TimeSpan.FromMilliseconds(2.1), TimeSpan.FromMilliseconds(40.33));

        Assert.Equal("timings parse=1.2 style=3.4 layout=5.6 paint=0.7 raster=2.1 total=40.3", HeadlessRenderer.FormatTimings(timings));
    }
}
