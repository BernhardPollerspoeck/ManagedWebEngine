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
    private Dom.Text? _changingText;
    private bool _changed;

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
        var texts = new List<Dom.Text>();
        CollectTexts(_document.Body, texts);
        _changingText = texts.Count > 0 ? texts[texts.Count / 2] : null;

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

    /// <summary>Lays out the unchanged document again (since #1478 with the boxes the last layout built).</summary>
    [Benchmark]
    public FragmentTree Layout() => _layoutEngine.Layout(_document, new LayoutEnvironment(Viewport, 1));

    /// <summary>
    /// One text in the middle of the page changes (a character more, then less), then the page is laid out again (#1478):
    /// the box tree is built again only for the changed text's subtree and its ancestors.
    /// </summary>
    [Benchmark]
    public FragmentTree LayoutAfterTextChange()
    {
        if (_changingText is { } text)
        {
            _changed = !_changed;
            text.Data = _changed ? text.Data + "x" : text.Data[..^1];
        }

        return _layoutEngine.Layout(_document, new LayoutEnvironment(Viewport, 1));
    }

    private static void CollectTexts(Node? node, List<Dom.Text> texts)
    {
        for (var child = node?.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Dom.Text { Data.Length: > 0 } text && !string.IsNullOrWhiteSpace(text.Data))
            {
                texts.Add(text);
            }

            CollectTexts(child, texts);
        }
    }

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

/// <summary>
/// Skia raster of a long page (#1344): 2000 cards of 100 px, each an opacity group with a background, a border and a
/// nested opacity group, the 1024 × 768 viewport scrolled to the middle (the paint phase builds the whole document and only
/// offsets it by the scroll). Measures what the raster step costs for the items and groups outside the viewport.
/// </summary>
[MemoryDiagnoser]
public class RasterBenchmarks
{
    private static readonly Size Viewport = new(1024, 768);

    private readonly SkiaPaintBackend _paintBackend = new();
    private readonly NoResources _resources = new();
    private DisplayList _list = null!;
    private IRenderSurface _surface = null!;

    [GlobalSetup]
    public void Setup()
    {
        const int cards = 2000;
        const float height = 100;
        var scroll = cards * height / 2;
        var line = new BorderSide(new Color(200, 200, 200, 255), BorderLineStyle.Solid);
        var items = new List<DisplayItem> { new FillRect(new Rect(0, 0, Viewport.Width, Viewport.Height), new Color(255, 255, 255, 255)) };
        for (var i = 0; i < cards; i++)
        {
            var y = i * height - scroll;
            items.Add(new PushOpacity(0.9f));
            items.Add(new FillRect(new Rect(20, y + 10, 984, height - 20), new Color(240, 244, 250, 255)));
            items.Add(new DrawBorder(new Rect(20, y + 10, 984, height - 20), new Edges(1, 1, 1, 1), line, line, line, line, default));
            items.Add(new PushOpacity(0.5f));
            items.Add(new FillRect(new Rect(40, y + 30, 200, 40), new Color(30, 90, 200, 255)));
            items.Add(new PopOpacity());
            items.Add(new PopOpacity());
        }

        _list = new DisplayList(items, Viewport);
        _surface = _paintBackend.CreateSurface(new PixelSize((int)Viewport.Width, (int)Viewport.Height));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _surface.Dispose();
        _paintBackend.Dispose();
    }

    [Benchmark]
    public void RasterLongPageWithOpacityGroups() => _paintBackend.Render(_list, _surface, 1, _resources);

    private sealed class NoResources : IPaintResources
    {
        public FontFace GetFont(FontFaceId id) => throw new KeyNotFoundException();

        public Bitmap GetImage(ImageId id) => throw new KeyNotFoundException();
    }
}
