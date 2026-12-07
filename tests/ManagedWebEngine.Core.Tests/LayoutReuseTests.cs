using ManagedWebEngine.Host;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Frames without a dirty document reuse the last layout (#1341): a scroll or an animation frame callback that changes nothing
/// paints the last fragments; a changed style, viewport or device pixel ratio lays out again.
/// </summary>
public sealed class LayoutReuseTests
{
    private const int Width = 400;
    private static readonly PageId Id = TextSelectionTests.Page;

    // A red band at the top, a lime one below it: scrolled by 100 px, the lime band is at the viewport's top.
    private const string Html = """
        <!DOCTYPE html><style>body{margin:0}</style>
        <div id=box style="height:100px;background:red"></div><div style="height:1000px;background:lime"></div>
        """;

    [Fact]
    public async Task A_scroll_without_a_dom_change_paints_the_last_layout()
    {
        await using var session = await OpenIdleAsync(Html, scripts: false);
        var before = await MetricsAsync(session, 1);
        var skipped = session.LayoutsSkipped;

        await session.SendAsync(new ScrollTo(Id, 0, 100));
        var pixels = await session.FramePixelsAsync();
        var after = await MetricsAsync(session, 2);

        // BGRA: the lime band at the top of the scrolled viewport.
        Assert.Equal((byte[])[0, 255, 0, 255], pixels.AsSpan((10 * Width + 10) * 4, 4).ToArray());
        Assert.True(after.Counters.Frames > before.Counters.Frames);
        Assert.Equal(before.Counters.Layouts, after.Counters.Layouts);
        Assert.Equal(0, after.LastFrame.LayoutMs);
        Assert.True(session.LayoutsSkipped > skipped);
    }

    [Fact]
    public async Task An_animation_frame_lays_out_only_when_its_callback_changed_a_style()
    {
        await using var session = await OpenIdleAsync(Html, scripts: true);
        var start = await MetricsAsync(session, 1);
        var skipped = session.LayoutsSkipped;

        await session.SendAsync(new EvaluateScript(Id, 2, "requestAnimationFrame(() => { window.ran = true; }); 0", true, false, null));
        await session.ReadUntilAsync<FrameReady>();
        var idle = await MetricsAsync(session, 3);

        Assert.True(idle.Counters.Frames > start.Counters.Frames);
        Assert.Equal(start.Counters.Layouts, idle.Counters.Layouts);
        Assert.True(session.LayoutsSkipped > skipped);

        await session.SendAsync(new EvaluateScript(Id, 4,
            "requestAnimationFrame(() => { document.getElementById('box').style.height = '50px'; }); 0", true, false, null));
        await session.ReadUntilAsync<FrameReady>();
        var changed = await MetricsAsync(session, 5);

        Assert.True(changed.Counters.Layouts > idle.Counters.Layouts);
    }

    [Fact]
    public async Task A_changed_viewport_or_device_pixel_ratio_lays_out_again()
    {
        await using var session = await OpenIdleAsync(Html, scripts: false);
        var start = await MetricsAsync(session, 1);

        // The same CSS viewport (400 × 200) at device pixel ratio 2.
        await session.SendAsync(new Resize(Id, Width * 2, 400, 2));
        await session.ReadUntilAsync<FrameReady>();
        var scaled = await MetricsAsync(session, 2);

        Assert.Equal(start.Counters.Layouts + 1, scaled.Counters.Layouts);

        await session.SendAsync(new Resize(Id, Width * 2, 500, 2));
        await session.ReadUntilAsync<FrameReady>();
        var resized = await MetricsAsync(session, 3);

        Assert.Equal(scaled.Counters.Layouts + 1, resized.Counters.Layouts);
    }

    // The page loaded and its frame after load state Complete received: from here on the page is idle.
    private static async Task<Session> OpenIdleAsync(string html, bool scripts)
    {
        var session = await Session.OpenAsync(html, scripts: scripts);
        await session.ReadUntilAsync<FrameReady>();
        await session.SyncAsync();
        return session;
    }

    private static async Task<PerformanceMetricsReported> MetricsAsync(Session session, long request)
    {
        await session.SendAsync(new GetPerformanceMetrics(Id, request));
        return await session.ReadUntilAsync<PerformanceMetricsReported>(m => m.RequestId == request);
    }
}
