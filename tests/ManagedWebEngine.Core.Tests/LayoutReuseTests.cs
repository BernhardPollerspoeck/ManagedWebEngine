using ManagedWebEngine.Host;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Frames without a dirty document reuse the last layout (#1341): a scroll or an animation frame callback that changes nothing
/// paints the last fragments (a scroll composites the last display list since #1343); a changed style, viewport or device
/// pixel ratio lays out again.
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
        await session.ReadUntilAsync<FrameReady>();
        var scrolled = await MetricsAsync(session, 2);
        var pixels = await session.FramePixelsAsync();
        var after = await MetricsAsync(session, 3);

        // The scroll frame is composited from the last display list (#1343): no paint time.
        Assert.True(scrolled.Counters.CompositedFrames > before.Counters.CompositedFrames);
        Assert.Equal(0, scrolled.LastFrame.PaintMs);
        Assert.Equal(before.Counters.PaintMs, scrolled.Counters.PaintMs);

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

    [Fact]
    public async Task A_scrolled_frame_without_layout_matches_the_frame_after_a_layout()
    {
        // A page without a background of its own (transparent canvas), a flex row and a scroll container beside the text.
        var paragraphs = string.Concat(Enumerable.Range(0, 40).Select(i => $"<p>Paragraph {i}: text that wraps over a line or two in the article.</p>"));
        var notes = string.Concat(Enumerable.Range(0, 12).Select(i => $"<div class=note>Note {i}</div>"));
        await using var session = await OpenIdleAsync($$"""
            <!DOCTYPE html><style>
              body { margin: 0; padding: 20px; } .layout { display: flex; gap: 24px; align-items: flex-start; }
              article { width: 200px; } aside { width: 120px; height: 150px; overflow: auto; border: 1px solid #99a; }
              .note { margin: 8px; padding: 8px; border: 1px solid #dde; }
            </style>
            <div class=layout><article>{{paragraphs}}</article><aside>{{notes}}</aside></div>
            """, scripts: true);

        // Two scrolls on the same layout, then a change that lays the page out again at the same scroll position.
        await session.SendAsync(new ScrollTo(Id, 0, 130));
        await session.FramePixelsAsync();
        await session.SendAsync(new ScrollTo(Id, 0, 270));
        var reused = await session.FramePixelsAsync();
        await session.SendAsync(new EvaluateScript(Id, 1, "document.body.dataset.relayout = '1'; 0", true, false, null));
        await session.ReadUntilAsync<ScriptEvaluated>();
        var laidOut = await session.FramePixelsAsync();

        Assert.Equal(laidOut, reused);
    }

    [Fact]
    public async Task Get_computed_style_lays_out_only_for_values_that_depend_on_layout()
    {
        // #1620: getComputedStyle styles the page; only a resolved value that is the used value (width and height other than
        // a length, a percentage inset of a positioned box) lays it out, as in Chrome.
        await using var session = await OpenIdleAsync(Html, scripts: true);
        var layouts = session.Engine.LayoutsForScripts(Id);

        var color = await EvaluateAsync(session, 1,
            "const box = document.getElementById('box'); box.style.color = 'rgb(1, 2, 3)'; box.style.height = '50px'; getComputedStyle(box).color");
        var height = await EvaluateAsync(session, 2, "getComputedStyle(box).height");
        Assert.Equal("\"rgb(1, 2, 3)\"", color);
        Assert.Equal("\"50px\"", height);
        Assert.Equal(layouts, session.Engine.LayoutsForScripts(Id));

        var width = await EvaluateAsync(session, 3, "box.style.width = '50%'; getComputedStyle(box).width");
        Assert.Equal($"\"{Width / 2}px\"", width);
        Assert.Equal(layouts + 1, session.Engine.LayoutsForScripts(Id));

        var left = await EvaluateAsync(session, 4, "box.style.position = 'relative'; box.style.left = '25%'; getComputedStyle(box).left");
        Assert.Equal($"\"{Width / 4}px\"", left);
        Assert.Equal(layouts + 2, session.Engine.LayoutsForScripts(Id));

        var fixedWidth = await EvaluateAsync(session, 5, "box.style.width = '30px'; getComputedStyle(box).width + ' ' + getComputedStyle(box).position");
        Assert.Equal("\"30px relative\"", fixedWidth);
        Assert.Equal(layouts + 2, session.Engine.LayoutsForScripts(Id));
    }

    private static async Task<string> EvaluateAsync(Session session, long request, string expression)
    {
        await session.SendAsync(new EvaluateScript(Id, request, expression, true, false, null));
        var answer = await session.ReadUntilAsync<ScriptEvaluated>(m => m.RequestId == request);
        Assert.Null(answer.Exception);
        return answer.Result!.Value.Json!;
    }

    // The page loaded and its frame after load state Complete received: from here on the page is idle.
    internal static async Task<Session> OpenIdleAsync(string html, bool scripts)
    {
        var session = await Session.OpenAsync(html, scripts: scripts);
        await session.ReadUntilAsync<FrameReady>();
        await session.SyncAsync();
        return session;
    }

    internal static async Task<PerformanceMetricsReported> MetricsAsync(Session session, long request)
    {
        await session.SendAsync(new GetPerformanceMetrics(Id, request));
        return await session.ReadUntilAsync<PerformanceMetricsReported>(m => m.RequestId == request);
    }
}
