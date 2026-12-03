using ManagedWebEngine.Compositor;
using ManagedWebEngine.Core.Tests.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>Frames composited from layers (#1201): a change of layer properties alone needs no paint phase.</summary>
public sealed class CompositingTests
{
    private const string Css = """
        @keyframes k { from { opacity: 0.8; transform: translateX(0px) } to { opacity: 0.2; transform: translateX(100px) } }
        body { margin: 0 }
        #box { width: 100px; height: 50px; background-color: rgb(0, 128, 255); animation: k 1s linear }
        """;

    private static readonly double[] Times = [0, 100, 200, 300, 400];

    [Fact]
    public void An_opacity_and_transform_animation_is_composited_without_the_paint_phase_and_draws_the_same_pixels()
    {
        var page = new TimelinePage(Css);
        var paintPhase = new CountingPaintPhase(new Layout.Paint.PaintPhase());
        var pipeline = Pipeline(page.StyleEngine, paintPhase);
        var reference = new TimelinePage(Css);
        var referencePipeline = Pipeline(reference.StyleEngine, new NoLayersPaintPhase(new Layout.Paint.PaintPhase()));
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        using var referenceSurface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        var pixels = new byte[300 * 4 * 100];
        var referencePixels = new byte[300 * 4 * 100];

        var frames = new List<RenderedFrame>();
        foreach (var now in Times)
        {
            page.Now = reference.Now = now;
            frames.Add(pipeline.Update(page.Document, surface, 1, pixels, 300 * 4, animations: page.Timeline));
            var painted = referencePipeline.Update(reference.Document, referenceSurface, 1, referencePixels, 300 * 4, animations: reference.Timeline);

            Assert.False(painted.Composited);
            Assert.Equal(referencePixels, pixels);
        }

        // The first frames paint (the second one puts the box into a layer of its own), the later ones only composite.
        Assert.False(frames[0].Composited);
        Assert.All(frames.Skip(2), frame => Assert.True(frame.Composited));
        Assert.All(frames.Skip(2), frame => Assert.Equal(TimeSpan.Zero, frame.Paint));
        Assert.Equal(frames.Count(frame => !frame.Composited), paintPhase.DisplayLists);
        // The box moved: at 400 ms it is 40 px to the right, so its first column is the page's (transparent) background.
        Assert.Equal(0, pixels[(10 * 300 + 20) * 4 + 3]);
        Assert.NotEqual(0, pixels[(10 * 300 + 60) * 4 + 3]);
    }

    [Fact]
    public void A_change_of_more_than_the_layer_properties_paints_again()
    {
        var page = new TimelinePage("""
            @keyframes k { from { opacity: 0.8; background-color: red } to { opacity: 0.2; background-color: blue } }
            #box { width: 100px; height: 50px; animation: k 1s linear }
            """);
        var paintPhase = new CountingPaintPhase(new Layout.Paint.PaintPhase());
        var pipeline = Pipeline(page.StyleEngine, paintPhase);
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        var pixels = new byte[300 * 4 * 100];

        foreach (var now in Times)
        {
            page.Now = now;
            Assert.False(pipeline.Update(page.Document, surface, 1, pixels, 300 * 4, animations: page.Timeline).Composited);
        }

        Assert.Equal(Times.Length, paintPhase.DisplayLists);
    }

    private static RenderingPipeline Pipeline(IStyleEngine styleEngine, IPaintPhase paintPhase)
    {
        var fonts = new FixedAdvanceFontSystem();
        var images = new TestImages(fonts);
        var contexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
            new TableFormattingContext(), new GridFormattingContext());
        var layout = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), images, contexts));
        return new RenderingPipeline(styleEngine, layout, paintPhase, new LayerCompositor(new SkiaPaintBackend()), images);
    }

    private sealed class CountingPaintPhase(IPaintPhase inner) : IPaintPhase
    {
        public int DisplayLists { get; private set; }

        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null) =>
            BuildDisplayList(fragments, viewportCssPx, selection, null, null);

        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
            IReadOnlyDictionary<Node, Point>? scrollOffsets) => BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, null);

        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
            IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers)
        {
            DisplayLists++;
            return inner.BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, layers);
        }

        public DisplayList? UpdateLayers(DisplayList previous, IReadOnlyDictionary<LayerId, ComputedStyle> styles) =>
            inner.UpdateLayers(previous, styles);
    }

    // A paint phase without layers: every frame painted as before #1201.
    private sealed class NoLayersPaintPhase(IPaintPhase inner) : IPaintPhase
    {
        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null) =>
            inner.BuildDisplayList(fragments, viewportCssPx, selection);

        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
            IReadOnlyDictionary<Node, Point>? scrollOffsets) => inner.BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets);
    }
}
