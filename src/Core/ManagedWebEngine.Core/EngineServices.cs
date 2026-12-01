using ManagedWebEngine.Css;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>Composition root input: the host picks the implementation of every contract. No DI container.</summary>
public sealed record EngineServices
{
    public required IHttpTransport Http { get; init; }
    public required IHtmlParser Html { get; init; }
    public required ICssParser CssParser { get; init; }
    public required Func<ICssParser, IStyleEngine> StyleEngine { get; init; }
    public required IFontSystem Fonts { get; init; }
    public required ITextShaper Shaper { get; init; }
    public required ILineBreaker LineBreaker { get; init; }
    public required Func<LayoutServices, ILayoutEngine> Layout { get; init; }
    public required FormattingContextSet FormattingContexts { get; init; }
    public required IPaintPhase PaintPhase { get; init; }
    public required IPaintBackend Paint { get; init; }
    public required IImageDecoder Images { get; init; }

    /// <summary>
    /// Optional: receives the phase timings of a page's navigation, on the engine thread, right before each frame of the page
    /// goes out (so a host has them when it reads the frame). Measuring hosts (the headless host's --timings) set it.
    /// </summary>
    public Action<PageId, RenderTimings>? Timings { get; init; }
}
