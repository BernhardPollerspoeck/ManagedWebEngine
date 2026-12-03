using ManagedWebEngine.Compositor;
using ManagedWebEngine.Core.Tests.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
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
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>Frames composited from layers (#1201): a change of layer properties alone needs no paint phase.</summary>
public sealed class CompositingTests
{
    private const string Css = """
        @keyframes k { from { opacity: 0.8; transform: translateX(0px) } to { opacity: 0.2; transform: translateX(100px) } }
        body { margin: 0 }
        #box { width: 100px; height: 50px; background-color: rgb(0, 128, 255); animation: k 1s linear }
        #extra { width: 50px; height: 20px; background-color: rgb(200, 0, 0) }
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
    public void A_layout_between_two_frames_that_changes_the_document_makes_the_next_frame_paint()
    {
        var page = new TimelinePage(Css);
        var pipeline = Pipeline(page.StyleEngine, new Layout.Paint.PaintPhase());
        var reference = new TimelinePage(Css);
        var referencePipeline = Pipeline(reference.StyleEngine, new NoLayersPaintPhase(new Layout.Paint.PaintPhase()));
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        using var referenceSurface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        var pixels = new byte[300 * 4 * 100];
        var referencePixels = new byte[300 * 4 * 100];
        RenderedFrame Frame(double now)
        {
            page.Now = reference.Now = now;
            referencePipeline.Update(reference.Document, referenceSurface, 1, referencePixels, 300 * 4, animations: reference.Timeline);
            return pipeline.Update(page.Document, surface, 1, pixels, 300 * 4, animations: page.Timeline);
        }

        Frame(0);
        Frame(100);
        Assert.True(Frame(200).Composited);

        // A script adds an element and reads layout (UpdateLayoutNow): the document is laid out without a frame.
        foreach (var each in (TimelinePage[])[page, reference])
        {
            var extra = each.Document.CreateElement("div");
            extra.SetAttribute("id", "extra");
            each.Box.ParentNode!.AppendChild(extra);
        }

        pipeline.LayOut(page.Document, new Size(300, 100), 1, [], page.Timeline);

        // The next tick changes only the layer's opacity and transform, but the element added since the last frame must show.
        var next = Frame(300);
        Assert.False(next.Composited);
        Assert.Equal(referencePixels, pixels);
        Assert.Equal(200, pixels[(60 * 300 + 10) * 4 + 2]);
        // Then the ticks composite again.
        Assert.True(Frame(400).Composited);
        Assert.Equal(referencePixels, pixels);
    }

    [Fact]
    public async Task A_page_counts_its_composited_frames_in_the_render_timings()
    {
        var timings = await RenderFramesAsync("<div id=box></div>");

        Assert.True(timings.CompositedFrames > 0, $"{timings.CompositedFrames} composited frames");
    }

    [Fact]
    public async Task A_page_with_an_iframe_paints_every_frame()
    {
        var timings = await RenderFramesAsync("<div id=box></div><iframe srcdoc=\"<p>Inside</p>\"></iframe>");

        Assert.Equal(0, timings.CompositedFrames);
    }

    // Opens the page with a running opacity and transform animation in a real engine, acknowledges ten frames after the load
    // and returns the timings sent with the last one.
    private static async Task<RenderTimings> RenderFramesAsync(string body)
    {
        RenderTimings? last = null;
        var services = Fakes.Services() with
        {
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            Layout = layout => new LayoutEngine(layout),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new FlexFormattingContext(), new TableFormattingContext(), new GridFormattingContext()),
            PaintPhase = new Layout.Paint.PaintPhase(),
            Paint = new SkiaPaintBackend(),
            Compositor = new LayerCompositor(new SkiaPaintBackend()),
            Timings = (_, timings) => Volatile.Write(ref last, timings),
        };
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        var html = "<style>@keyframes k { from { opacity: 0.8; transform: translateX(0px) } to { opacity: 0.2; transform: translateX(100px) } }"
            + " #box { width: 50px; height: 50px; background-color: blue; animation: k 60s linear infinite }</style>" + body;
        await connection.SendAsync(new CreatePage(page, 300, 200, 1), cancellation);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)), cancellation);
        var complete = false;
        var framesAfterComplete = 0;
        await foreach (var message in connection.ReadMessagesAsync(cancellation))
        {
            if (message is LoadStateChanged { State: LoadState.Complete })
            {
                complete = true;
            }
            else if (message is FrameReady frame)
            {
                if (complete && ++framesAfterComplete == 10)
                {
                    break;
                }

                await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
            }
        }

        return Volatile.Read(ref last) ?? throw new InvalidOperationException("No timings.");
    }

    [Fact]
    public void An_animated_table_whose_wrapper_and_grid_are_both_stacking_contexts_paints_every_frame_without_failing()
    {
        // A table's wrapper and grid share the element and its transform: one layer cannot move both, so the table is painted.
        const string TableCss = """
            @keyframes k { from { opacity: 0.8; transform: translateX(0px) } to { opacity: 0.2; transform: translateX(100px) } }
            body { margin: 0 }
            #box { width: 100px; height: 50px; background-color: rgb(0, 128, 255); animation: k 1s linear }
            """;
        var page = new TimelinePage(TableCss, boxTag: "table");
        var paintPhase = new CountingPaintPhase(new Layout.Paint.PaintPhase());
        var pipeline = Pipeline(page.StyleEngine, paintPhase);
        var reference = new TimelinePage(TableCss, boxTag: "table");
        var referencePipeline = Pipeline(reference.StyleEngine, new NoLayersPaintPhase(new Layout.Paint.PaintPhase()));
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        using var referenceSurface = new SkiaPaintBackend().CreateSurface(new PixelSize(300, 100));
        var pixels = new byte[300 * 4 * 100];
        var referencePixels = new byte[300 * 4 * 100];

        foreach (var now in Times)
        {
            page.Now = reference.Now = now;
            var frame = pipeline.Update(page.Document, surface, 1, pixels, 300 * 4, animations: page.Timeline);
            referencePipeline.Update(reference.Document, referenceSurface, 1, referencePixels, 300 * 4, animations: reference.Timeline);

            Assert.False(frame.Composited);
            Assert.Equal(referencePixels, pixels);
        }

        Assert.Equal(Times.Length, paintPhase.DisplayLists);
        Assert.Contains(pixels.Chunk(4), pixel => pixel[3] != 0);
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
