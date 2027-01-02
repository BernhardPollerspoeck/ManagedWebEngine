using System.Text;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Core;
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
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// Style on a generated page built like the CSS of real sites (#1613), no copy of one: a design system of 1000 custom
/// properties on :root (colours, spacings, radii, some of them var() of others), rules that use var() for nearly every value,
/// :has() and :nth-child() selectors, and 300 cards in a grid, each with a style attribute that sets custom properties.
/// FullStyle: the full cascade (the sheets set again). SheetInsert: a small sheet added and removed again (what a style
/// element inserted by a script does), then style and layout. BodyAppend: a card appended to the body and removed again by
/// the next operation, then style and layout (<c>RenderingPipeline.LayOut</c> at 1024 × 768, as before a frame).
/// </summary>
[MemoryDiagnoser]
public class DesignTokenBenchmarks
{
    private const int Tokens = 1000;
    private const int Cards = 300;

    private static readonly Size Viewport = new(1024, 768);

    private readonly AngleSharpHtmlParser _html = new();
    private readonly AngleSharpCssParser _css = new();
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private readonly SkiaPaintBackend _paintBackend = new();
    private readonly Dictionary<Node, Point> _scrollOffsets = [];
    private Document _document = null!;
    private AngleSharpStyleEngine _styleEngine = null!;
    private RenderingPipeline _pipeline = null!;
    private StyleSheet[] _sheets = [];
    private StyleSheet[] _withInserted = [];
    private bool _inserted;
    private Element _appended = null!;

    [Params("FullStyle", "SheetInsert", "BodyAppend")]
    public string Operation { get; set; } = "";

    /// <summary>The design system's sheet: the tokens, then the components that use them.</summary>
    internal static string Css()
    {
        var css = new StringBuilder(":root {");
        for (var i = 0; i < Tokens; i++)
        {
            // A fifth of the tokens refer to others, as aliases of a design system do.
            css.Append(i % 5 == 4 ? $" --token-{i}: var(--token-{i - 4}, #123456);" : $" --token-{i}: #{i * 2654435761u % 0xFFFFFF:x6};");
        }

        css.Append(" --space-1: 4px; --space-2: calc(var(--space-1) * 2); --space-3: calc(var(--space-2) * 2); --radius: 6px; --font: sans-serif; }")
            .Append(" body { font-family: var(--font); color: var(--token-1); background: var(--token-2); margin: var(--space-3); }")
            .Append(" .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: var(--space-2); }")
            .Append(" .card { padding: var(--space-2); border: 1px solid var(--token-3); border-radius: var(--radius); background: var(--card-bg, var(--token-4)); color: var(--card-fg, var(--token-5)); }")
            .Append(" .card:nth-child(odd) { background: var(--token-6); }")
            .Append(" .card:nth-child(3n+1) > h3 { color: var(--token-7); }")
            .Append(" .card:has(img) { border-color: var(--token-8); }")
            .Append(" .card:has(> .badge) h3 { font-weight: bold; }")
            .Append(" .card h3 { margin: 0 0 var(--space-1); font-size: calc(1rem + var(--level, 0) * 1px); }")
            .Append(" .card p { margin: 0; line-height: 1.4; color: var(--token-9); }")
            .Append(" .badge { display: inline-block; padding: 0 var(--space-1); background: var(--token-10); border-radius: var(--radius); }")
            .Append(" ul > li:nth-child(even) { color: var(--token-11); }");
        for (var i = 0; i < 100; i++)
        {
            // Utility classes on the tokens, most of which match nothing, as on real sites.
            css.Append(Utility(i));
        }

        return css.ToString();

        static string Utility(int i) => $" .u-{i} {{ color: var(--token-{i * 7 % Tokens}); margin-top: var(--space-{i % 3 + 1}); }}";
    }

    /// <summary>The page: 300 cards in a grid, each with a style attribute; every fifth has a badge, every seventh an image.</summary>
    internal static string Html()
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><title>Design tokens</title></head><body><main class=grid>");
        for (var i = 0; i < Cards; i++)
        {
            html.Append($"<div class=\"card u-{i % 100}\" style=\"--card-bg: var(--token-{i % Tokens}); --level: {i % 4}\">")
                .Append($"<h3>Card {i}</h3>")
                .Append(i % 5 == 0 ? "<span class=badge>new</span>" : "")
                .Append(i % 7 == 0 ? "<img width=16 height=16 alt=\"\">" : "")
                .Append($"<p>Some text of card {i} with <b>bold</b> words.</p><ul><li>one</li><li>two</li><li>three</li></ul></div>");
        }

        return html.Append("</main></body></html>").ToString();
    }

    [GlobalSetup]
    public void Setup()
    {
        Url.TryParse("about:blank", null, out var url);
        _document = _html.ParseDocument(Encoding.UTF8.GetBytes(Html()), new HtmlParseOptions(url!)).Document;
        var options = new CssParseOptions(url!, CssOrigin.Author) { Mode = _document.Mode };
        _sheets = [_css.ParseStyleSheet(Css(), options)];
        _withInserted = [.. _sheets, _css.ParseStyleSheet(".card.highlight { outline: 2px solid var(--token-12); }", options)];
        _styleEngine = new AngleSharpStyleEngine(_css);
        _styleEngine.SetStyleSheets(_document, _sheets);

        var resources = new PipelineBenchmarks.NoImages(_fonts);
        var layoutEngine = new LayoutEngine(new LayoutServices(_fonts, new HarfBuzzTextShaper(_fonts), new UnicodeLineBreaker(), resources,
            new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
                new TableFormattingContext(), new GridFormattingContext())));
        _pipeline = new RenderingPipeline(_styleEngine, layoutEngine, new PaintPhase(), new LayerCompositor(_paintBackend), resources);
        _appended = _document.CreateElement("div");
        _appended.SetAttribute("class", "card");
        _appended.SetAttribute("style", "--card-bg: var(--token-42)");
        _appended.AppendChild(_document.CreateTextNode("Appended card"));
        _pipeline.LayOut(_document, Viewport, 1, _scrollOffsets);
    }

    [GlobalCleanup]
    public void Cleanup() => _paintBackend.Dispose();

    [Benchmark]
    public int Update()
    {
        switch (Operation)
        {
            case "FullStyle":
                _styleEngine.SetStyleSheets(_document, _sheets);
                _styleEngine.UpdateStyles(_document, new StyleEnvironment(Viewport, 1));
                return _styleEngine.LastUpdate.RestyledElements;
            case "SheetInsert":
                _inserted = !_inserted;
                _styleEngine.SetStyleSheets(_document, _inserted ? _withInserted : _sheets);
                break;
            default:
                if (_appended.ParentNode is null)
                {
                    _document.Body!.AppendChild(_appended);
                }
                else
                {
                    _document.Body!.RemoveChild(_appended);
                }

                break;
        }

        _pipeline.LayOut(_document, Viewport, 1, _scrollOffsets);
        return _styleEngine.LastUpdate.RestyledElements;
    }
}
