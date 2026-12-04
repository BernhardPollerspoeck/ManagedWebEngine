using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

public sealed class RenderTimingsTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(15);

    [Fact]
    public async Task Every_phase_of_a_navigation_is_reported_before_the_frame_and_the_total_is_at_least_their_sum()
    {
        var reported = new List<(PageId Page, RenderTimings Timings)>();
        var log = new List<string>();
        var services = Fakes.Services() with
        {
            Html = new SlowParser(),
            StyleEngine = _ => new SlowStyleEngine(log),
            Layout = _ => new SlowLayoutEngine(log),
            PaintPhase = new SlowPaintPhase(log),
            Paint = new SlowPaintBackend(log),
            Compositor = new LayerCompositor(new SlowPaintBackend(log)),
            Timings = (page, timings) => { lock (reported) { reported.Add((page, timings)); } },
        };
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(3);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html,<p>hi"), TestContext.Current.CancellationToken);

        await foreach (var message in connection.ReadMessagesAsync(TestContext.Current.CancellationToken))
        {
            if (message is FrameReady)
            {
                break;
            }
        }

        (PageId Page, RenderTimings Timings) first;
        lock (reported)
        {
            first = Assert.Single(reported);
        }

        var timings = first.Timings;
        Assert.Equal(page, first.Page);
        Assert.All([timings.Parse, timings.Style, timings.Layout, timings.Paint, timings.Raster],
            phase => Assert.True(phase >= Delay, $"phase {phase} shorter than the fake's {Delay}"));
        Assert.True(timings.Total >= timings.Parse + timings.Style + timings.Layout + timings.Paint + timings.Raster,
            $"total {timings.Total} below the sum of the phases");
    }

    [Fact]
    public void A_rendering_update_reports_the_duration_of_each_phase()
    {
        var log = new List<string>();
        var document = new Document(Fakes.Url("https://example.test/"));
        var pipeline = new RenderingPipeline(new SlowStyleEngine(log), new SlowLayoutEngine(log), new SlowPaintPhase(log),
            new LayerCompositor(new SlowPaintBackend(log)), new Fakes.Resources());

        var frame = pipeline.Update(document, new Fakes.Surface(new PixelSize(20, 10), log), 1, new byte[20 * 4 * 10], 20 * 4);

        Assert.All([frame.Style, frame.Layout, frame.Paint, frame.Raster], phase => Assert.True(phase >= Delay, phase.ToString()));
    }

    private sealed class SlowParser : IHtmlParser
    {
        public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
        {
            Thread.Sleep(Delay);
            return new HtmlParseResult(new Document(options.DocumentUrl), "UTF-8", EncodingConfidence.Irrelevant);
        }

        public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options) =>
            throw new NotSupportedException();
    }

    private sealed class SlowStyleEngine(List<string> log) : IStyleEngine
    {
        private readonly Fakes.StyleEngine _inner = new(log);

        public void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets) => _inner.SetStyleSheets(document, sheets);

        public void SetShadowStyleSheets(ShadowRoot root, IReadOnlyList<StyleSheet> sheets) => _inner.SetShadowStyleSheets(root, sheets);

        public void UpdateStyles(Document document, in StyleEnvironment environment)
        {
            Thread.Sleep(Delay);
            _inner.UpdateStyles(document, environment);
        }

        public bool Matches(SelectorList selectors, Element element) => _inner.Matches(selectors, element);

        public IReadOnlyList<MatchedStyleRule> GetMatchedRules(Element element) => _inner.GetMatchedRules(element);
    }

    private sealed class SlowLayoutEngine(List<string> log) : ILayoutEngine
    {
        private readonly Fakes.LayoutEngine _inner = new(log);

        public FragmentTree Layout(Document document, in LayoutEnvironment environment)
        {
            Thread.Sleep(Delay);
            return _inner.Layout(document, environment);
        }

        public Node? HitTest(FragmentTree fragments, Point pointCssPx) => null;

        public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => null;

        public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range) => [];
    }

    private sealed class SlowPaintPhase(List<string> log) : IPaintPhase
    {
        private readonly Fakes.PaintPhase _inner = new(log);

        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null)
        {
            Thread.Sleep(Delay);
            return _inner.BuildDisplayList(fragments, viewportCssPx, selection);
        }
    }

    private sealed class SlowPaintBackend(List<string> log) : IPaintBackend
    {
        public IRenderSurface CreateSurface(PixelSize size) => new Fakes.Surface(size, log);

        public void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources) =>
            Thread.Sleep(Delay);
    }
}
