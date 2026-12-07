using System.Text;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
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

/// <summary>
/// Scroll frames composited from the last display list (#1343): a frame that only scrolls (the page or a scroll container)
/// moves the scroll layers of the last list, without the paint phase, and draws the same pixels as a freshly painted frame.
/// </summary>
public sealed class ScrollLayerTests
{
    private const int Width = 400;
    private const int Height = 300;

    // A scroll container inside a scrolled page, with a nested scroll container, a positioned box, a sticky box and a float
    // outside them.
    private const string NestedScrollers = """
        <!DOCTYPE html>
        <style>
          body { margin: 0 }
          .top { height: 120px; background: rgb(220, 220, 240) }
          .outer { position: relative; width: 300px; height: 200px; overflow: auto; border: 3px solid rgb(40, 40, 40); background: white }
          .outer .head { position: sticky; top: 0; height: 30px; background: rgb(0, 90, 160) }
          .outer .item { height: 70px; margin: 6px; background: rgb(240, 200, 120) }
          .outer .badge { position: absolute; left: 200px; top: 150px; width: 40px; height: 40px; background: rgb(200, 0, 0) }
          .inner { width: 200px; height: 90px; overflow: scroll; margin: 6px; background: rgb(230, 250, 230) }
          .inner div { height: 50px; margin: 4px; background: rgb(0, 150, 80) }
          .fl { float: right; width: 60px; height: 60px; background: rgb(120, 0, 160) }
          .rest { height: 900px; background: linear-gradient(rgb(255, 255, 255), rgb(100, 100, 100)) }
        </style>
        <div class="top"><div class="fl"></div></div>
        <div class="outer" id="outer">
          <div class="head"></div>
          <div class="item"></div>
          <div class="inner" id="inner"><div></div><div></div><div></div><div></div></div>
          <div class="item"></div><div class="item"></div><div class="item"></div>
          <div class="badge"></div>
        </div>
        <div class="rest"></div>
        """;

    public static TheoryData<string> Pages =>
    [
        "scroll/chat-pane.html", "scroll/code-block.html", "scroll/fixed-height-table.html", "scroll/long-article.html",
        "sticky/page-header.html", "sticky/sidebar.html", "sticky/table-head.html", "position/fixed-header.html",
        "scroll-snap/snap.html", "nested",
    ];

    [Theory]
    [MemberData(nameof(Pages))]
    public void A_scroll_frame_composited_from_the_last_list_draws_the_same_pixels_as_a_fresh_paint(string page)
    {
        var html = page == "nested" ? NestedScrollers : File.ReadAllText(Path.Combine(ReferencePages(), page));
        var (document, pipeline, fragments, containers) = LayOut(html, new Layout.Paint.PaintPhase());
        var (_, reference, _, _) = LayOut(html, new NoScrollLayersPaintPhase(new Layout.Paint.PaintPhase()));
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(Width, Height));
        using var referenceSurface = new SkiaPaintBackend().CreateSurface(new PixelSize(Width, Height));
        var pixels = new byte[Width * 4 * Height];
        var referencePixels = new byte[Width * 4 * Height];
        var viewport = new Size(Width, Height);
        var maxScroll = new Point(Math.Max(0, fragments.DocumentSize.Width - Width), Math.Max(0, fragments.DocumentSize.Height - Height));

        var first = pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, default, null, new Dictionary<Node, Point>(), null);
        Assert.False(first.Composited);

        var composited = 0;
        foreach (var fraction in (float[])[0.25f, 0.5f, 1, 0.1f])
        {
            // The page and every scroll container scrolled to a fraction of their range, whole CSS px.
            var scroll = RenderingPipeline.ClampScroll(new Point(MathF.Round(maxScroll.X * fraction), MathF.Round(maxScroll.Y * fraction)),
                fragments.DocumentSize, viewport);
            var offsets = new Dictionary<Node, Point>();
            foreach (var container in containers)
            {
                var max = container.Fragment.MaxScrollOffset;
                offsets[container.Element] = new Point(MathF.Round(max.X * fraction), MathF.Round(max.Y * (1 - fraction)));
            }

            var frame = pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, scroll, null, offsets, null);
            reference.PaintFrame(fragments, referenceSurface, 1, referencePixels, Width * 4, scroll, null, offsets, null);

            Assert.True(referencePixels.AsSpan().SequenceEqual(pixels), $"{page} at {scroll}: the pixels differ");
            if (frame.Composited)
            {
                composited++;
                Assert.Equal(TimeSpan.Zero, frame.Paint);
            }
        }

        // Every page of the set can scroll without a paint.
        Assert.Equal(4, composited);
        GC.KeepAlive(document);
    }

    [Fact]
    public void The_sticky_header_sticks_and_the_fixed_header_stays_put_in_composited_frames()
    {
        var sticky = File.ReadAllText(Path.Combine(ReferencePages(), "sticky/page-header.html"));
        var (_, pipeline, fragments, _) = LayOut(sticky, new Layout.Paint.PaintPhase());
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(Width, Height));
        var pixels = new byte[Width * 4 * Height];

        pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, default, null, null, null);
        // The banner is 112 px high; at scroll 300 the header (#234) sticks at the top of the viewport.
        Assert.NotEqual(Header, Pixel(pixels, 10, 5));
        var frame = pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, new Point(0, 300), null, null, null);
        Assert.True(frame.Composited);
        Assert.Equal(Header, Pixel(pixels, 10, 5));
        Assert.Equal(Header, Pixel(pixels, 10, 40));
    }

    [Fact]
    public void The_scrollbar_thumb_of_a_scroll_container_moves_in_a_composited_frame()
    {
        var (_, pipeline, fragments, containers) = LayOut(NestedScrollers, new Layout.Paint.PaintPhase());
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(Width, Height));
        var pixels = new byte[Width * 4 * Height];
        var outer = containers.Single(container => container.Element.GetAttribute("id") == "outer");
        var track = Scrollbars.VerticalTrack(outer.Fragment)!.Value;
        // The outer box's border box starts at y 120, the page is scrolled by 100; the track's middle column.
        var page = new Point(0, 100);
        var x = (int)(track.X + track.Width / 2);
        var top = 20 + (int)track.Y + 6;
        var bottom = 20 + (int)(track.Y + track.Height) - 6;

        pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, page, null, new Dictionary<Node, Point>(), null);
        Assert.Equal(Thumb, Pixel(pixels, x, top));
        Assert.NotEqual(Thumb, Pixel(pixels, x, bottom));

        var frame = pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, page, null,
            new Dictionary<Node, Point> { [outer.Element] = outer.Fragment.MaxScrollOffset }, null);
        Assert.True(frame.Composited);
        Assert.NotEqual(Thumb, Pixel(pixels, x, top));
        Assert.Equal(Thumb, Pixel(pixels, x, bottom));
    }

    [Fact]
    public void A_page_with_a_fixed_background_paints_every_scroll_frame()
    {
        var html = "<style>body { margin: 0; height: 2000px; background: linear-gradient(red, blue) fixed }</style>";
        var (_, pipeline, fragments, _) = LayOut(html, new Layout.Paint.PaintPhase());
        using var surface = new SkiaPaintBackend().CreateSurface(new PixelSize(Width, Height));
        var pixels = new byte[Width * 4 * Height];

        pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, default, null, null, null);
        Assert.False(pipeline.PaintFrame(fragments, surface, 1, pixels, Width * 4, new Point(0, 100), null, null, null).Composited);
    }

    private static readonly Color Header = new(0x22, 0x33, 0x44, 0xFF);

    // The thumb colour of the scrollbars of scroll containers (the paint phase's own).
    private static readonly Color Thumb = new(0x8A, 0x8A, 0x8A, 0xFF);

    private static Color Pixel(byte[] pixels, int x, int y)
    {
        var i = (y * Width + x) * 4;
        return new Color(pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]);
    }

    private static string ReferencePages()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "tests", "reference-pages")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("tests/reference-pages"), "tests", "reference-pages");
    }

    private static (Document Document, RenderingPipeline Pipeline, FragmentTree Fragments, IReadOnlyList<ScrollContainer> Containers) LayOut(
        string html, IPaintPhase paintPhase)
    {
        var url = Fakes.Url("https://example.test/");
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(html), new HtmlParseOptions(url)).Document;
        var parser = new AngleSharpCssParser();
        var styles = new AngleSharpStyleEngine(parser);
        var css = string.Concat(Descendants(document).OfType<Element>().Where(element => element.LocalName == "style").Select(style => style.TextContent));
        styles.SetStyleSheets(document, [parser.ParseStyleSheet(css, new CssParseOptions(url, CssOrigin.Author))]);
        var fonts = new FixedAdvanceFontSystem();
        var images = new TestImages(fonts);
        var contexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
            new TableFormattingContext(), new GridFormattingContext());
        var layout = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), images, contexts));
        var pipeline = new RenderingPipeline(styles, layout, paintPhase, new LayerCompositor(new SkiaPaintBackend()), images);
        var laidOut = pipeline.LayOut(document, new Size(Width, Height), 1, []);
        return (document, pipeline, laidOut.Fragments, laidOut.ScrollContainers);
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (var child in node.ChildNodes)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    // The paint phase without scroll layers: every frame painted as before #1343.
    private sealed class NoScrollLayersPaintPhase(IPaintPhase inner) : IPaintPhase
    {
        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null) =>
            inner.BuildDisplayList(fragments, viewportCssPx, selection);

        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
            IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers,
            IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights) =>
            inner.BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights);
    }
}
