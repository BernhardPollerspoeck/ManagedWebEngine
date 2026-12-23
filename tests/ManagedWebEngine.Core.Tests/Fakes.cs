using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core.Tests;

// Minimal stand-ins for the contracts, enough for the skeleton's wiring.
internal static class Fakes
{
    public static Url Url(string href) => Primitives.Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);

    public static EngineServices Services() => new()
    {
        Http = new Unused(),
        Cookies = new InMemoryCookieStore(),
        Html = new Unused(),
        CssParser = new Unused(),
        StyleEngine = _ => new StyleEngine([]),
        Fonts = new Unused(),
        Shaper = _ => new Unused(),
        LineBreaker = new Unused(),
        Layout = _ => new LayoutEngine([]),
        FormattingContexts = new FormattingContextSet(new Unused(), new Unused(), new Unused(), new Unused(), new Unused()),
        PaintPhase = new PaintPhase([]),
        Paint = new PaintBackend([]),
        Compositor = new LayerCompositor(new PaintBackend([])),
        Images = new Unused(),
    };

    public sealed class StyleEngine(List<string> log) : IStyleEngine
    {
        public void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets) => log.Add("sheets");

        public void SetShadowStyleSheets(ShadowRoot root, IReadOnlyList<StyleSheet> sheets) => log.Add("shadow sheets");

        public void UpdateStyles(Document document, in StyleEnvironment environment) =>
            log.Add($"styles {environment.ViewportCssPx.Width}x{environment.ViewportCssPx.Height}");

        public bool Matches(SelectorList selectors, Element element) => false;

        public IReadOnlyList<MatchedStyleRule> GetMatchedRules(Element element) => [];
    }

    public sealed class LayoutEngine(List<string> log) : ILayoutEngine
    {
        public FragmentTree Layout(Document document, in LayoutEnvironment environment)
        {
            log.Add($"layout {environment.ViewportCssPx.Width}x{environment.ViewportCssPx.Height}");
            var box = new BlockContainerBox(document, ComputedStyle.Initial, childrenAreInline: false, establishesBfc: true);
            var root = new BoxFragment(default, environment.ViewportCssPx, box, box.Style, default, default, [], false, null);
            return new FragmentTree(root, environment.ViewportCssPx);
        }

        public Node? HitTest(FragmentTree fragments, Point pointCssPx) => null;

        public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => null;

        public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range) => [];
    }

    public sealed class PaintPhase(List<string> log) : IPaintPhase
    {
        public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null)
        {
            log.Add($"display list {viewportCssPx.Width}x{viewportCssPx.Height}");
            return new DisplayList([], new Size(viewportCssPx.Width, viewportCssPx.Height));
        }
    }

    public sealed class PaintBackend(List<string> log) : IPaintBackend
    {
        public IRenderSurface CreateSurface(PixelSize size) => new Surface(size, log);

        public void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources) =>
            log.Add($"render dpr {devicePixelRatio}");
    }

    public sealed class Surface(PixelSize size, List<string> log) : IRenderSurface
    {
        public PixelSize Size => size;

        public void ReadPixels(Span<byte> destination, int stride) => log.Add("read pixels");

        public void Dispose()
        {
        }
    }

    public sealed class Resources : IPaintResources
    {
        public FontFace GetFont(FontFaceId id) => throw new KeyNotFoundException();

        public Bitmap GetImage(ImageId id) => throw new KeyNotFoundException();
    }

    // Contracts the tests do not call; the HTML parser returns an empty document (for the error page), the font system an
    // empty page font system.
    private sealed class Unused : IHttpTransport, IHtmlParser, ICssParser, IPageFontSystem, ITextShaper, ILineBreaker, IFormattingContext, IImageDecoder
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options) =>
            new(new Document(options.DocumentUrl), "UTF-8", EncodingConfidence.Irrelevant);
        public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options) => throw new NotSupportedException();
        public StyleSheet ParseStyleSheet(string text, in CssParseOptions options) => throw new NotSupportedException();
        public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options) => throw new NotSupportedException();
        public SelectorList? ParseSelector(string text) => throw new NotSupportedException();
        public FontFace Match(in FontQuery query) => throw new NotSupportedException();
        public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language) => throw new NotSupportedException();
        public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0) => throw new NotSupportedException();
        public FontFace Get(FontFaceId id) => throw new NotSupportedException();
        public IPageFontSystem CreatePageFonts() => this;
        public FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor) => throw new NotSupportedException();
        public int Generation => 0;
        public void Clear()
        {
        }

        public void Dispose()
        {
        }

        public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options) => throw new NotSupportedException();
        public void FindBreakOpportunities(ReadOnlySpan<char> text, string? language, Span<LineBreakKind> result) => throw new NotSupportedException();
        public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context) => throw new NotSupportedException();
        public IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context) => throw new NotSupportedException();
        public ImageInfo? Probe(ReadOnlySpan<byte> data) => throw new NotSupportedException();
        public Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint) => throw new NotSupportedException();
    }
}
