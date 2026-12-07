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

/// <summary>The pipeline with the real layout and paint phase: a fixed header stays put while the page scrolls (design 9.6).</summary>
public sealed class FixedPositionScrollTests
{
    private static readonly Color HeaderColor = new(20, 40, 60, 255);
    private static readonly Color ContentColor = new(200, 210, 220, 255);
    private static readonly ComputedStyle Block = ComputedStyle.Initial with { Display = new(DisplayOutside.Block, DisplayInside.Flow, false) };

    [Fact]
    public void Fixed_header_keeps_its_device_position_after_scrolling()
    {
        var document = new Document(Fakes.Url("https://example.test/"));
        var html = Add(document, document, "html", Block);
        var body = Add(document, html, "body", Block);
        Add(document, body, "header", Block with
        {
            Position = Position.Fixed, Top = Px(0), Left = Px(0), Right = Px(0), Height = Px(40), BackgroundColor = HeaderColor,
        });
        Add(document, body, "main", Block with { MarginTop = Px(100), Height = Px(2000), BackgroundColor = ContentColor });

        var backend = new CapturingBackend();
        var fonts = new FixedAdvanceFontSystem();
        var images = new TestImages(fonts);
        var contexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
            new TableFormattingContext(), new GridFormattingContext());
        var layout = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), images, contexts));
        var pipeline = new RenderingPipeline(new Fakes.StyleEngine([]), layout, new Layout.Paint.PaintPhase(), new LayerCompositor(backend), images);
        var surface = new Fakes.Surface(new PixelSize(400, 300), []);
        var pixels = new byte[400 * 4 * 300];

        var top = pipeline.Update(document, surface, devicePixelRatio: 2, pixels, 400 * 4, new Point(0, 0));
        var headerAtTop = Device(backend.Fill(HeaderColor), 2);
        var contentAtTop = Device(backend.Fill(ContentColor), 2);
        var scrolled = pipeline.Update(document, surface, devicePixelRatio: 2, pixels, 400 * 4, new Point(0, 500));
        var headerScrolled = Device(backend.Fill(HeaderColor), 2);
        var contentScrolled = Device(backend.Fill(ContentColor), 2);

        Assert.Equal(new Point(0, 500), scrolled.Scroll);
        Assert.Equal(new Rect(0, 0, 400, 80), headerAtTop);
        Assert.Equal(headerAtTop, headerScrolled);
        Assert.Equal(contentAtTop.Y - 1000, contentScrolled.Y);
        // The header is painted after the in-flow content, so it covers it.
        Assert.True(backend.IndexOf(HeaderColor) > backend.IndexOf(ContentColor));
        // And it is hit where it is painted.
        var header = document.DocumentElement!.LastChild!.FirstChild;
        Assert.Same(header, pipeline.HitTest(scrolled.Fragments, new Point(10, 510), scrolled.Scroll));
        Assert.Same(header, pipeline.HitTest(top.Fragments, new Point(10, 10), top.Scroll));
    }

    private static LengthPercentageAuto Px(float value) => new(value, LengthKind.Length);

    private static Rect Device(Rect rect, float scale) => new(rect.X * scale, rect.Y * scale, rect.Width * scale, rect.Height * scale);

    private static Element Add(Document document, Node parent, string tag, ComputedStyle style)
    {
        var element = document.CreateElement(tag);
        element.StyleData = new ElementStyle(style);
        parent.AppendChild(element);
        return element;
    }

    // Where the only fill of a colour in the list is drawn: moved by the translations around it (the scroll layers' offsets,
    // #1343). Shared with ScrollContainerOffsetTests.
    internal static Rect DrawnFill(DisplayList list, Color color)
    {
        var offsets = new Stack<Point>([default]);
        var fills = new List<Rect>();
        foreach (var item in list.Items)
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

    private sealed class CapturingBackend : IPaintBackend
    {
        private DisplayList? _last;

        public Rect Fill(Color color) => DrawnFill(_last!, color);

        public int IndexOf(Color color) => _last!.Items.ToList().FindIndex(i => i is FillRect f && f.Color == color);

        public IRenderSurface CreateSurface(PixelSize size) => throw new NotSupportedException();

        public void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources) => _last = list;
    }
}
