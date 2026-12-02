using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The pipeline phases on every page, with the headless host's implementations and a 1024 × 768 viewport: HTML parse,
/// style (the cascade of the whole page), layout, paint phase plus Skia raster of the viewport, and the full headless render
/// (navigation to PNG, full page). Each phase starts from the output of the previous one, prepared in the setup.
/// </summary>
[MemoryDiagnoser]
public class PipelineBenchmarks
{
    private static readonly Size Viewport = new(1024, 768);

    private readonly AngleSharpHtmlParser _html = new();
    private readonly AngleSharpCssParser _css = new();
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private readonly PaintPhase _paintPhase = new();
    private readonly SkiaPaintBackend _paintBackend = new();
    private readonly string _output = Path.Combine(Path.GetTempPath(), "mwe-benchmarks", "render.png");

    private byte[] _bytes = [];
    private HtmlParseOptions _parseOptions;
    private Document _document = null!;
    private IReadOnlyList<StyleSheet> _sheets = [];
    private AngleSharpStyleEngine _styleEngine = null!;
    private LayoutEngine _layoutEngine = null!;
    private FragmentTree _fragments = null!;
    private IRenderSurface _surface = null!;
    private byte[] _pixels = [];
    private NoImages _resources = null!;

    public static IEnumerable<string> PageNames => Pages.Names;

    [ParamsSource(nameof(PageNames))]
    public string Page { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var path = Pages.PathOf(Page);
        _bytes = File.ReadAllBytes(path);
        Url.TryParse(new Uri(path).AbsoluteUri, null, out var url);
        _parseOptions = new HtmlParseOptions(url!);
        _document = _html.ParseDocument(_bytes, _parseOptions).Document;
        _sheets = StyleSheetsOf(_document, Path.GetDirectoryName(path)!, url!);
        _styleEngine = new AngleSharpStyleEngine(_css);
        _styleEngine.SetStyleSheets(_document, _sheets);
        _styleEngine.UpdateStyles(_document, new StyleEnvironment(Viewport, 1));

        _resources = new NoImages(_fonts);
        var block = new BlockFormattingContext();
        var inline = new InlineFormattingContext();
        _layoutEngine = new LayoutEngine(new LayoutServices(_fonts, new HarfBuzzTextShaper(_fonts), new UnicodeLineBreaker(), _resources,
            new FormattingContextSet(block, inline, new FlexFormattingContext(), new TableFormattingContext(), new GridFormattingContext())));
        _fragments = _layoutEngine.Layout(_document, new LayoutEnvironment(Viewport, 1));

        var size = new PixelSize((int)Viewport.Width, (int)Viewport.Height);
        _surface = _paintBackend.CreateSurface(size);
        _pixels = new byte[size.Width * 4 * size.Height];
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _surface.Dispose();
        _paintBackend.Dispose();
    }

    [Benchmark]
    public Document Parse() => _html.ParseDocument(_bytes, _parseOptions).Document;

    /// <summary>Setting the sheets drops the rule set and marks the whole document dirty, so this is a full cascade.</summary>
    [Benchmark]
    public void Style()
    {
        _styleEngine.SetStyleSheets(_document, _sheets);
        _styleEngine.UpdateStyles(_document, new StyleEnvironment(Viewport, 1));
    }

    [Benchmark]
    public FragmentTree Layout() => _layoutEngine.Layout(_document, new LayoutEnvironment(Viewport, 1));

    [Benchmark]
    public void PaintAndRaster()
    {
        var list = _paintPhase.BuildDisplayList(_fragments, new Rect(0, 0, Viewport.Width, Viewport.Height));
        _paintBackend.Render(list, _surface, 1, _resources);
        _surface.ReadPixels(_pixels, (int)Viewport.Width * 4);
    }

    [Benchmark]
    public async Task<bool> FullRender()
    {
        var result = await HeadlessRenderer.RenderToPngAsync(new Uri(Pages.PathOf(Page)).AbsoluteUri, (int)Viewport.Width,
            (int)Viewport.Height, 1, fullPage: true, _output);
        return result.Succeeded;
    }

    /// <summary>The page's &lt;style&gt; elements and linked local style sheets, in document order (no @import).</summary>
    private List<StyleSheet> StyleSheetsOf(Document document, string folder, Url baseUrl)
    {
        var sheets = new List<StyleSheet>();
        foreach (var element in Elements(document))
        {
            string? text = null;
            var sheetUrl = baseUrl;
            if (element.LocalName == "style")
            {
                text = element.TextContent ?? "";
            }
            else if (element.LocalName == "link" && element.GetAttribute("rel") is "stylesheet"
                && element.GetAttribute("href") is { Length: > 0 } href && File.Exists(Path.Combine(folder, href)))
            {
                text = File.ReadAllText(Path.Combine(folder, href));
                Url.TryParse(href, baseUrl, out sheetUrl);
            }

            if (text is not null)
            {
                sheets.Add(_css.ParseStyleSheet(text, new CssParseOptions(sheetUrl!, CssOrigin.Author) { Mode = document.Mode }));
            }
        }

        return sheets;
    }

    private static IEnumerable<Element> Elements(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                yield return element;
                foreach (var descendant in Elements(element))
                {
                    yield return descendant;
                }
            }
        }
    }

    /// <summary>The phases run without decoded images (the full render has them): every image counts as still loading.</summary>
    private sealed class NoImages(IFontSystem fonts) : IImageLookup, IPaintResources
    {
        public bool TryGetImage(Element element, out Size naturalSize, out ImageId image) => Missing(out naturalSize, out image);

        public bool TryGetImage(Url url, out Size naturalSize, out ImageId image) => Missing(out naturalSize, out image);

        public float? GetNaturalRatio(ImageId image) => null;

        public FontFace GetFont(FontFaceId id) => fonts.Get(id);

        public Bitmap GetImage(ImageId id) => throw new KeyNotFoundException();

        private static bool Missing(out Size naturalSize, out ImageId image)
        {
            naturalSize = default;
            image = default;
            return false;
        }
    }
}
