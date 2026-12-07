using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The scroll offsets of scroll containers, kept per element by Core: they survive a relayout (fragments are rebuilt), are
/// clamped when the content shrinks, move the painted content and are used by hit testing.
/// </summary>
public sealed class ScrollContainerOffsetTests
{
    private static readonly Color Second = new(10, 20, 30, 255);
    private static readonly ComputedStyle Block = ComputedStyle.Initial with { Display = new(DisplayOutside.Block, DisplayInside.Flow, false) };

    [Fact]
    public void Offset_survives_relayout_and_is_clamped_when_the_content_shrinks()
    {
        var (document, scroller, first, second, pipeline, backend) = Build();
        var surface = new Fakes.Surface(new PixelSize(400, 300), []);
        var pixels = new byte[400 * 4 * 300];
        var offsets = new Dictionary<Node, Point> { [scroller] = new Point(0, 150) };

        var frame = pipeline.Update(document, surface, 1, pixels, 400 * 4, default, null, offsets);
        Assert.Equal(new Point(0, 150), offsets[scroller]);
        Assert.Equal(100 - 150, backend.Fill(Second).Y);
        Assert.Same(second, pipeline.HitTest(frame.Fragments, new Point(20, 20), frame.Scroll, offsets));
        Assert.Same(scroller, Assert.Single(frame.ScrollContainers).Element);

        // A new layout (the fragments are rebuilt): the offset stays.
        pipeline.Update(document, surface, 1, pixels, 400 * 4, default, null, offsets);
        Assert.Equal(new Point(0, 150), offsets[scroller]);

        // The content shrinks to 250 px in a 100 px box: the offset is clamped to 150 at most, then to 50.
        first.StyleData = new ElementStyle(Block with { Height = Px(150) });
        second.StyleData = new ElementStyle(Block with { Height = Px(0), BackgroundColor = Second });
        frame = pipeline.Update(document, surface, 1, pixels, 400 * 4, default, null, offsets);
        Assert.Equal(new Point(0, 50), offsets[scroller]);
        Assert.Same(first, pipeline.HitTest(frame.Fragments, new Point(20, 20), frame.Scroll, offsets));
    }

    [Fact]
    public void Offset_of_an_element_that_is_no_scroll_container_any_more_is_dropped()
    {
        var (document, scroller, _, _, pipeline, _) = Build();
        var surface = new Fakes.Surface(new PixelSize(400, 300), []);
        var offsets = new Dictionary<Node, Point> { [scroller] = new Point(0, 40) };

        scroller.StyleData = new ElementStyle(Block with { Height = Px(100) });
        pipeline.Update(document, surface, 1, new byte[400 * 4 * 300], 400 * 4, default, null, offsets);

        Assert.Empty(offsets);
    }

    private static (Document Document, Element Scroller, Element First, Element Second, RenderingPipeline Pipeline, CapturingBackend Backend) Build()
    {
        var document = new Document(Fakes.Url("https://example.test/"));
        var html = Add(document, document, "html", Block);
        var body = Add(document, html, "body", Block);
        var scroller = Add(document, body, "div", Block with
        {
            Width = Px(200), Height = Px(100), OverflowX = Overflow.Hidden, OverflowY = Overflow.Auto,
        });
        var first = Add(document, scroller, "p", Block with { Height = Px(100) });
        var second = Add(document, scroller, "p", Block with { Height = Px(200), BackgroundColor = Second });

        var backend = new CapturingBackend();
        var fonts = new FixedAdvanceFontSystem();
        var images = new TestImages(fonts);
        var contexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
            new TableFormattingContext(), new GridFormattingContext());
        var layout = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), images, contexts));
        var pipeline = new RenderingPipeline(new Fakes.StyleEngine([]), layout, new Layout.Paint.PaintPhase(), new LayerCompositor(backend), images);
        return (document, scroller, first, second, pipeline, backend);
    }

    private static LengthPercentageAuto Px(float value) => new(value, LengthKind.Length);

    private static Element Add(Document document, Node parent, string tag, ComputedStyle style)
    {
        var element = document.CreateElement(tag);
        element.StyleData = new ElementStyle(style);
        parent.AppendChild(element);
        return element;
    }

    private sealed class CapturingBackend : IPaintBackend
    {
        private DisplayList? _last;

        // Where the fill is drawn: moved by the translations around it (the scroll layers' offsets, #1343).
        public Rect Fill(Color color)
        {
            var offsets = new Stack<Point>([default]);
            var fills = new List<Rect>();
            foreach (var item in _last!.Items)
            {
                switch (item)
                {
                    case PushTransform push:
                        offsets.Push(new Point(offsets.Peek().X + push.Matrix.E, offsets.Peek().Y + push.Matrix.F));
                        break;
                    case PopTransform:
                        offsets.Pop();
                        break;
                    case FillRect fill when fill.Color == color:
                        fills.Add(new Rect(fill.Rect.X + offsets.Peek().X, fill.Rect.Y + offsets.Peek().Y, fill.Rect.Width, fill.Rect.Height));
                        break;
                }
            }

            return Assert.Single(fills);
        }

        public IRenderSurface CreateSurface(PixelSize size) => throw new NotSupportedException();

        public void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources) => _last = list;
    }
}
