using ManagedWebEngine.Compositor;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

public sealed class RenderingPipelineTests
{
    [Fact]
    public void Update_runs_style_layout_paint_phase_and_backend_in_order()
    {
        var log = new List<string>();
        var document = new Document(Fakes.Url("https://example.test/"));
        document.MarkLayoutDirty();
        var surface = new Fakes.Surface(new PixelSize(200, 100), log);
        var pipeline = new RenderingPipeline(new Fakes.StyleEngine(log), new Fakes.LayoutEngine(log), new Fakes.PaintPhase(log),
            new LayerCompositor(new Fakes.PaintBackend(log)), new Fakes.Resources());
        var pixels = new byte[200 * 4 * 100];

        Assert.True(RenderingPipeline.NeedsUpdate(document));
        pipeline.Update(document, surface, devicePixelRatio: 2, pixels, stride: 200 * 4);

        Assert.Equal(["styles 100x50", "layout 100x50", "display list 100x50", "render dpr 2", "read pixels"], log);
        Assert.False(RenderingPipeline.NeedsUpdate(document));
    }
}
