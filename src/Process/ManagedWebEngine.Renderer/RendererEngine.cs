using ManagedWebEngine.Compositor;
using ManagedWebEngine.Core;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGpu;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images.Skia;
using ManagedWebEngine.Images.Svg;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.Media.MediaFoundation;
using ManagedWebEngine.Wasm.Compiler;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Renderer;

/// <summary>
/// The composition root of the renderer (design section 6, rule 5): the same engine as the headless host's
/// (HeadlessEngine.cs) except the network, and the only place in the renderer that names implementations. The network
/// contracts are the proxies of the engine's network process, so the renderer itself needs no network access.
/// </summary>
internal static class RendererEngine
{
    /// <summary>
    /// Starts the engine with the first implementations of every contract. By default only the embedded fonts are used, as
    /// in the headless host; <paramref name="useSystemFonts"/> adds the system fonts, with the embedded ones as fallback.
    /// Without <paramref name="caretBlinks"/> the caret of a focused field stays on, and <paramref name="animationTime"/> fixes
    /// the animation time (both for the headless host's screenshots, as its own composition does). <paramref name="siteIsolation"/>
    /// makes cross-site iframes remote frames (the process manager runs them in renderers of their own).
    /// </summary>
    /// <param name="gpu">The proxies of the engine's GPU process (#1222); null keeps WebGPU and WebGL in this process.</param>
    /// <param name="userAgent">How the engine names itself (#1274); null takes the default options.</param>
    /// <param name="media">
    /// The proxies of the engine's media process (#1486); null keeps the media backend in this process (Media Foundation on
    /// Windows, GStreamer elsewhere), which a sandboxed renderer does not have.
    /// </param>
    /// <param name="urlCheck">The host's URL check, asked over the connection (#1487); null checks nothing.</param>
    /// <param name="broadcasts">The BroadcastChannels of the process manager's other renderers (#1487); null for none.</param>
    /// <param name="storageEvents">
    /// The storage events of the process manager's other renderers, which share this one's localStorage in the network process
    /// (#1565); null for none.
    /// </param>
    /// <param name="timings">Receives the pages' phase timings for the host (#1487); null measures nothing for it.</param>
    /// <param name="ownScriptEngine">The own JavaScript engine (Script.IL), the default since #1498; false runs Jint (#1473, <c>--script-engine jint</c>).</param>
    /// <param name="filesThroughNetwork">The sandboxed renderer: file: URLs are read by the network process, not here.</param>
    public static IEngineConnection Start(NetworkClient network, bool useSystemFonts, bool caretBlinks = true, TimeSpan? animationTime = null,
        bool filesThroughNetwork = false, bool siteIsolation = false, GpuClient? gpu = null, UserAgentOptions? userAgent = null,
        MediaClient? media = null, ManagedWebEngine.UrlCheck.IUrlCheck? urlCheck = null, BroadcastRelay? broadcasts = null,
        Action<NavigationTimingsReported>? timings = null, bool ownScriptEngine = true, string? captureIdSalt = null,
        StorageRelay? storageEvents = null)
    {
        var fonts = new HarfBuzzFontSystem(useSystemFonts);
        var paint = new SkiaPaintBackend();
        var block = new BlockFormattingContext();
        var inline = new InlineFormattingContext();
        var engine = new EngineServices
        {
            Http = network.Http,
            WebSockets = network.WebSockets,
            CertificateExceptions = network.CertificateExceptions,
            Cookies = network.Cookies,
            // The known HTTP credentials (#1299): the network process's, shared by every renderer of the engine.
            HttpCredentials = network.Credentials,
            // localStorage and IndexedDB in the network process (#1565), shared by every renderer of the engine and kept in the
            // host's folders there: the renderer writes no file.
            Storage = network.Storage,
            IndexedDb = network.IndexedDb,
            StorageRelay = storageEvents,
            HttpCache = network.Cache,
            // The Cache API in the renderer's memory: the sandbox gives it no folder to write to.
            CacheStore = new MemoryCacheStore(),
            LoadFilesThroughHttp = filesThroughNetwork,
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
            Paint = paint,
            Compositor = new LayerCompositor(paint),
            Canvas = new SkiaCanvas2DBackend(),
            WebGl = gpu is not null ? gpu : WebGlBackend.TryCreate(),
            // WebAssembly (#1253): compiled in the renderer's own process, as the scripts that use it run there.
            Wasm = new WasmCompilerEngine(),
            // A sandboxed renderer keeps no driver of its own: without the GPU process it has no WebGPU.
            Gpu = gpu is not null ? gpu : filesThroughNetwork ? null : new WgpuGpu(),
            // <video>, <audio> and Media Source Extensions (#1486): through the media process; a sandboxed renderer has no codecs
            // and no audio device of its own.
            Media = media is not null ? media
                : filesThroughNetwork ? null
                : OperatingSystem.IsWindows() ? new MediaFoundationBackend() : GStreamerMediaBackend.TryCreate(),
            // getUserMedia (#1506): the media process's capture devices (only its test device for now, contracts.md 9.138).
            Capture = media,
            Images = new SkiaImageDecoder(),
            // Web Audio (#1510): the managed renderer; a real-time context plays through the media backend's audio output.
            WebAudio = new ManagedWebEngine.WebAudio.ManagedWebAudioEngine(),
            VectorImages = new SvgImageDecoder(),
            // The own engine (#1498), or with --script-engine jint Jint (#1473).
            Script = ownScriptEngine ? new ILScriptEngine() : new JintScriptEngine(),
            AnimationTime = animationTime,
            SiteIsolation = siteIsolation,
            // One page per renderer process: a popup cannot reach its opener here (#1270).
            PopupsWithoutOpener = true,
            // The host's identity options (#1274), from --user-agent.
            UserAgent = userAgent ?? new UserAgentOptions(),
            // Out of memory on the engine thread (#1466): the process ends with the exit code its host reads as such.
            OutOfMemory = _ => IpcEngineServer.ExitOutOfMemory(),
            UrlCheck = urlCheck,
            BroadcastRelay = broadcasts,
            Timings = timings is null ? null : (page, phases) => timings(new NavigationTimingsReported(page, (float)phases.Parse.TotalMilliseconds,
                (float)phases.Style.TotalMilliseconds, (float)phases.Layout.TotalMilliseconds, (float)phases.Paint.TotalMilliseconds,
                (float)phases.Raster.TotalMilliseconds, (float)phases.Total.TotalMilliseconds, phases.CompositedFrames)),
        };
        if (captureIdSalt is not null)
        {
            engine = engine with { CaptureIdSalt = captureIdSalt };
        }

        return InProcessEngine.Start(caretBlinks ? engine : engine with { CaretBlinkInterval = null });
    }
}
