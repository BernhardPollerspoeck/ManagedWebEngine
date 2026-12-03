using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The canvas element through the real stack (#1200): its bitmap painted as an image, and frames without layout.</summary>
public sealed class CanvasTests
{
    private const int Width = 200;
    private const int Height = 100;
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task A_canvas_drawn_from_timers_renders_new_frames_without_layout()
    {
        var layout = new CountingLayout();
        await using var connection = InProcessEngine.Start(Services(layout));
        // A missing frame fails the test instead of hanging it.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;

        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), token);
        var html = """
            <!DOCTYPE html><style>body{margin:0}canvas{display:block}</style><canvas id="c" width="100" height="50">fallback text</canvas>
            <script>
              const ctx = document.getElementById('c').getContext('2d');
              ctx.fillStyle = 'red';
              ctx.fillRect(0, 0, 100, 50);
              const colors = ['lime', 'blue'];
              let step = 0;
              function tick() {
                ctx.fillStyle = colors[step];
                ctx.fillRect(0, 0, 100, 50);
                console.log('drawn ' + colors[step]);
                if (++step < colors.length) setTimeout(tick, 30);
              }
              setTimeout(tick, 300);
            </script>
            """;
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)), token);

        int? layoutsAtFirstDraw = null;
        byte[]? first = null;
        byte[]? last = null;
        var done = false;
        var complete = false;
        await foreach (var message in connection.ReadMessagesAsync(token))
        {
            switch (message)
            {
                case LoadStateChanged { State: LoadState.Complete }:
                    complete = true;
                    break;
                case ConsoleMessage { Text: "drawn lime" }:
                    // The page is complete and its frames out by now: from here on only the canvas changes.
                    Assert.True(complete);
                    layoutsAtFirstDraw = layout.Count;
                    break;
                case ConsoleMessage { Text: "drawn blue" }:
                    done = true;
                    break;
                case FrameReady frame:
                    var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                    first ??= pixels;
                    last = pixels;
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
                    if (done && Pixel(pixels, 50, 25) is [255, 0, 0, 255])
                    {
                        goto Checked;
                    }

                    break;
            }
        }

        Assert.Fail("No frame showed the last drawing.");

        Checked:
        // BGRA: the first frame shows the red bitmap, scaled 1:1 at the canvas's natural size, and no fallback content.
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(first!, 50, 25));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(first!, 150, 25));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(last!, 50, 25));
        Assert.NotNull(layoutsAtFirstDraw);
        Assert.Equal(layoutsAtFirstDraw, layout.Count);
    }

    private static byte[] Pixel(byte[] bgra, int x, int y) => bgra.AsSpan((y * Width + x) * 4, 4).ToArray();

    private static EngineServices Services(CountingLayout layout) => Fakes.Services() with
    {
        Html = new AngleSharpHtmlParser(),
        CssParser = new AngleSharpCssParser(),
        StyleEngine = parser => new AngleSharpStyleEngine(parser),
        Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
        Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
        LineBreaker = new UnicodeLineBreaker(),
        BidiResolver = new UnicodeBidiResolver(),
        Layout = services => layout.Wrap(new LayoutEngine(services)),
        FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
            new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
        PaintPhase = new PaintPhase(),
        Paint = new SkiaPaintBackend(),
        Canvas = new SkiaCanvas2DBackend(),
        Script = new JintScriptEngine(),
    };

    // Counts the layouts of the page's documents (the engine thread writes, the test reads after a message of that thread).
    private sealed class CountingLayout
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public ILayoutEngine Wrap(ILayoutEngine inner) => new Counting(this, inner);

        private sealed class Counting(CountingLayout owner, ILayoutEngine inner) : ILayoutEngine
        {
            public FragmentTree Layout(Document document, in LayoutEnvironment environment)
            {
                Interlocked.Increment(ref owner._count);
                return inner.Layout(document, environment);
            }

            public Node? HitTest(FragmentTree fragments, Point pointCssPx) => inner.HitTest(fragments, pointCssPx);

            public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx) => inner.HitTest(fragments, pointCssPx, scrollCssPx);

            public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx, IReadOnlyDictionary<Node, Point>? scrollOffsets) =>
                inner.HitTest(fragments, pointCssPx, scrollCssPx, scrollOffsets);

            public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => inner.HitTestText(fragments, pointCssPx);

            public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range) => inner.GetSelectionRects(fragments, range);
        }
    }
}
