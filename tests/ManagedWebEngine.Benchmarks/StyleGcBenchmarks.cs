using BenchmarkDotNet.Attributes;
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
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The style phase of a switched class with and without a laid-out document (#1613, the "about 50 ms more with the layout
/// cache" of docs/investigations/layout-baseline.md): the page of <see cref="DomChangeBenchmarks"/> (2000 list items, 200
/// paragraphs), the class of the middle item switched on and off, and only the style update measured. LaidOut: the document
/// was laid out once in the setup, so its nodes hold the box tree and the layout caches (#1478, #1479) while it is styled;
/// otherwise it never was. At the end the garbage collections of the run, by generation, their pause time per operation and
/// the heap after the last collection go to the log ("// Style GC ..." lines, which tests/run-benchmarks.sh copies into the
/// summary).
/// </summary>
[MemoryDiagnoser]
public class StyleGcBenchmarks
{
    private const int ListItems = 2000;

    private static readonly Size Viewport = new(1024, 768);

    private readonly AngleSharpCssParser _css = new();
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private Document _document = null!;
    private AngleSharpStyleEngine _styleEngine = null!;
    private Element _middle = null!;
    private FragmentTree? _fragments;
    private long _operations;
    private (int Gen0, int Gen1, int Gen2, TimeSpan Pause) _start;

    [Params(false, true)]
    public bool LaidOut { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        const string Css = "body { font-family: sans-serif; } li { padding: 2px 4px; border-bottom: 1px solid #ddd; } "
            + ".active { color: #c00; font-weight: bold; } input { width: 300px; }";
        var html = new System.Text.StringBuilder("<!DOCTYPE html><html><head><title>Style and GC</title></head><body><ul id=list>");
        for (var i = 0; i < ListItems; i++)
        {
            html.Append(i == ListItems / 2 ? "<li id=middle>" : "<li>").Append("Item ").Append(i).Append(" with a <b>few</b> words</li>");
        }

        html.Append("</ul>");
        for (var i = 0; i < 200; i++)
        {
            html.Append("<p>Paragraph ").Append(i).Append(" with some <b>bold</b> and <i>italic</i> words that wrap.</p>");
        }

        Url.TryParse("about:blank", null, out var url);
        _document = new AngleSharpHtmlParser().ParseDocument(System.Text.Encoding.UTF8.GetBytes(html.Append("</body></html>").ToString()),
            new HtmlParseOptions(url!)).Document;
        _styleEngine = new AngleSharpStyleEngine(_css);
        _styleEngine.SetStyleSheets(_document, [_css.ParseStyleSheet(Css, new CssParseOptions(url!, CssOrigin.Author) { Mode = _document.Mode })]);
        _styleEngine.UpdateStyles(_document, new StyleEnvironment(Viewport, 1));
        _middle = _document.GetElementById("middle")!;
        if (LaidOut)
        {
            var resources = new PipelineBenchmarks.NoImages(_fonts);
            var layoutEngine = new LayoutEngine(new LayoutServices(_fonts, new HarfBuzzTextShaper(_fonts), new UnicodeLineBreaker(), resources,
                new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
                    new TableFormattingContext(), new GridFormattingContext())));
            _fragments = layoutEngine.Layout(_document, new LayoutEnvironment(Viewport, 1));
        }

        GC.Collect();
        _start = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration());
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        var pause = GC.GetTotalPauseDuration() - _start.Pause;
        Console.WriteLine(FormattableString.Invariant(
            $"// Style GC (laid out: {LaidOut}, fragments kept: {_fragments is not null}): {_operations} style updates, GCs gen0 {GC.CollectionCount(0) - _start.Gen0}, gen1 {GC.CollectionCount(1) - _start.Gen1}, gen2 {GC.CollectionCount(2) - _start.Gen2}, pause {pause.TotalMilliseconds / Math.Max(1, _operations):0.00} ms per update, heap after the last GC {info.HeapSizeBytes / 1_048_576.0:0} MB, promoted {info.PromotedBytes / 1_048_576.0:0.0} MB"));
    }

    [Benchmark]
    public int Style()
    {
        _operations++;
        _middle.SetAttribute("class", _middle.GetAttribute("class") == "active" ? "" : "active");
        _styleEngine.UpdateStyles(_document, new StyleEnvironment(Viewport, 1));
        return _styleEngine.LastUpdate.RestyledElements;
    }
}
