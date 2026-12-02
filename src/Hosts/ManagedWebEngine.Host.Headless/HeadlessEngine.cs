using ManagedWebEngine.Core;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images.Skia;
using ManagedWebEngine.Images.Svg;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Host.Headless;

/// <summary>
/// The composition root of the headless host (design section 6, rule 5): the only place that names implementations.
/// </summary>
public static class HeadlessEngine
{
    /// <summary>
    /// Starts an in-process engine with the first implementations of every contract. By default only the embedded fonts
    /// are used, so a page renders the same on every machine (CLAUDE.md, test rules); <paramref name="useSystemFonts"/>
    /// adds the system fonts, with the embedded ones as fallback (the MCP server's option). <paramref name="timings"/>, if
    /// given, receives the phase timings of each page before its frames (see <see cref="EngineServices.Timings"/>).
    /// <paramref name="animationTime"/> fixes the animation time (see <see cref="EngineServices.AnimationTime"/>).
    /// </summary>
    public static IEngineConnection Start(bool useSystemFonts = false, Action<PageId, RenderTimings>? timings = null,
        TimeSpan? animationTime = null)
    {
        var fonts = new HarfBuzzFontSystem(useSystemFonts);
        var block = new BlockFormattingContext();
        var inline = new InlineFormattingContext();
        return InProcessEngine.Start(new EngineServices
        {
            Http = new HttpClientTransport(),
            Cookies = new InMemoryCookieStore(),
            HttpCache = new MemoryHttpCache(),
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = fonts,
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            BidiResolver = new UnicodeBidiResolver(),
            Layout = services => new LayoutEngine(services),
            FormattingContexts = new FormattingContextSet(block, inline, new FlexFormattingContext(), new TableFormattingContext(),
                new GridFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = new SkiaPaintBackend(),
            Images = new SkiaImageDecoder(),
            VectorImages = new SvgImageDecoder(),
            Script = new JintScriptEngine(),
            Timings = timings,
            // Frames of the headless host are screenshots: the caret of a focused field stays on.
            CaretBlinkInterval = null,
            AnimationTime = animationTime,
        });
    }
}
