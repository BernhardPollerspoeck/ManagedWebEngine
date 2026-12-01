using ManagedWebEngine.Core;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images.Skia;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Host.Headless;

/// <summary>
/// The composition root of the headless host (design section 6, rule 5): the only place that names implementations.
/// </summary>
public static class HeadlessEngine
{
    /// <summary>
    /// Starts an in-process engine with the first implementations of every contract; <paramref name="timings"/>, if given,
    /// receives the phase timings of each page before its frames (see <see cref="EngineServices.Timings"/>).
    /// </summary>
    public static IEngineConnection Start(Action<PageId, RenderTimings>? timings = null)
    {
        // Only the embedded fonts, so a page renders the same on every machine (CLAUDE.md, test rules).
        var fonts = new HarfBuzzFontSystem(useSystemFonts: false);
        var block = new BlockFormattingContext();
        var inline = new InlineFormattingContext();
        return InProcessEngine.Start(new EngineServices
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = fonts,
            Shaper = new HarfBuzzTextShaper(fonts),
            LineBreaker = new UnicodeLineBreaker(),
            Layout = services => new LayoutEngine(services),
            FormattingContexts = new FormattingContextSet(block, inline, new FlexFormattingContext(), new TableFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = new SkiaPaintBackend(),
            Images = new SkiaImageDecoder(),
            Timings = timings,
        });
    }
}
