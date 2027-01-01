using System.Globalization;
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
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using ManagedWebEngine.Wasm.Compiler;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Host.Headless;

/// <summary>
/// The composition root of the headless host (design section 6, rule 5): the only place that names implementations.
/// </summary>
public static class HeadlessEngine
{
    /// <summary>
    /// How the headless host's engines name themselves (#1274): the engine's own identity without a host product, in process,
    /// in the renderer and network processes and in the CDP server's /json/version.
    /// </summary>
    public static UserAgentOptions UserAgent { get; } = new();

    /// <summary>
    /// Starts an in-process engine with the first implementations of every contract. By default only the embedded fonts
    /// are used, so a page renders the same on every machine (CLAUDE.md, test rules); <paramref name="useSystemFonts"/>
    /// adds the system fonts, with the embedded ones as fallback (the MCP server's option). <paramref name="timings"/>, if
    /// given, receives the phase timings of each page before its frames (see <see cref="EngineServices.Timings"/>).
    /// <paramref name="animationTime"/> fixes the animation time (see <see cref="EngineServices.AnimationTime"/>).
    /// <paramref name="scriptLimits"/> replaces the default script limits (see <see cref="EngineServices.ScriptLimits"/>).
    /// <paramref name="userAgent"/> replaces <see cref="UserAgent"/>, e.g. to name the languages (#1295).
    /// <paramref name="httpCache"/> replaces the in-memory HTTP cache, e.g. with a <see cref="FileHttpCache"/> the caller opens
    /// and disposes (#1431).
    /// <paramref name="ownScriptEngine"/> runs the pages on the own JavaScript engine (Script.IL), the default since #1498; false
    /// runs them on Jint (#1473).
    /// <paramref name="fakeCaptureDevices"/> gives getUserMedia the test camera and microphone (#1506, GStreamer's test device on
    /// Linux); without it the engine has no capture devices.
    /// </summary>
    public static IEngineConnection Start(bool useSystemFonts = false, Action<PageId, RenderTimings>? timings = null,
        TimeSpan? animationTime = null, Script.ScriptLimits? scriptLimits = null, UserAgentOptions? userAgent = null,
        IHttpCache? httpCache = null, bool ownScriptEngine = true, bool fakeCaptureDevices = false)
    {
        userAgent ??= UserAgent;
        var fonts = new HarfBuzzFontSystem(useSystemFonts);
        var paint = new SkiaPaintBackend();
        // The certificate exceptions of the warning page (#1300), in memory, shared by both transports.
        var certificates = new CertificateExceptionList();
        var block = new BlockFormattingContext();
        var inline = new InlineFormattingContext();
        return InProcessEngine.Start(new EngineServices
        {
            Http = new HttpClientTransport
            {
                UserAgent = UserAgents.Own(userAgent).UserAgent, AcceptLanguage = UserAgents.AcceptLanguage(UserAgents.Languages(userAgent), false),
                CertificateExceptions = certificates,
            },
            WebSockets = new ClientWebSocketTransport
            {
                UserAgent = UserAgents.Own(userAgent).UserAgent, AcceptLanguage = UserAgents.AcceptLanguage(UserAgents.Languages(userAgent), false),
                CertificateExceptions = certificates,
            },
            CertificateExceptions = certificates,
            UserAgent = userAgent,
            Cookies = new InMemoryCookieStore(),
            Storage = new MemoryStorageBackend(),
            IndexedDb = new MemoryIndexedDbBackend(),
            HttpCache = httpCache ?? new MemoryHttpCache(),
            CacheStore = new MemoryCacheStore(),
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
            // WebGPU on wgpu-native (#1219): the wgpu instance starts with the first requestAdapter(); without a Vulkan or GL
            // driver requestAdapter() resolves to null.
            Gpu = new WgpuGpu(),
            WebGl = WebGlBackend.TryCreate(),
            // WebAssembly (#1253): the own compiler to IL.
            Wasm = new WasmCompilerEngine(),
            Images = new SkiaImageDecoder(),
            VectorImages = new SvgImageDecoder(),
            // GStreamer on Linux where it is installed (#1203); otherwise none, and the media elements say "Media not available".
            Media = GStreamerMediaBackend.TryCreate(),
            // Web Audio (#1510): the managed renderer; a real-time context plays through the media backend's audio output.
            WebAudio = new ManagedWebEngine.WebAudio.ManagedWebAudioEngine(),
            Capture = fakeCaptureDevices ? GStreamerCaptureBackend.Create(testDevice: true) : null,
            KeySystems = [new ManagedWebEngine.Drm.ClearKey.ClearKeySystem()],
            Script = ownScriptEngine ? new ILScriptEngine() : new JintScriptEngine(),
            Timings = timings,
            // Frames of the headless host are screenshots: the caret of a focused field stays on.
            CaretBlinkInterval = null,
            AnimationTime = animationTime,
            ScriptLimits = scriptLimits ?? Script.ScriptLimits.Default,
        });
    }

    /// <summary>
    /// Starts the same engine in its own process (the renderer program next to this assembly) and returns the host's end of
    /// the connection to it; see <see cref="IpcEngineConnection"/>. With <paramref name="timings"/> the renderer sends each
    /// page's phase timings before its frames (<see cref="NavigationTimingsReported"/>, #1487). As in
    /// <see cref="Start"/>, the caret of a focused field stays on and <paramref name="animationTime"/> fixes the animation time.
    /// With <paramref name="cacheFolder"/> the network process keeps the HTTP cache on disk in that folder (#1431).
    /// <paramref name="ownScriptEngine"/> runs the renderer's pages on the own JavaScript engine (#1473; the default since #1498), false on Jint.
    /// <paramref name="fakeCaptureDevices"/> gives the media process the test camera and microphone instead of the system's (#1505).
    /// </summary>
    public static IEngineConnection StartOutOfProcess(bool useSystemFonts = false, TimeSpan? animationTime = null, UserAgentOptions? userAgent = null,
        string? cacheFolder = null, bool timings = false, bool ownScriptEngine = true, bool fakeCaptureDevices = false)
    {
        List<string> arguments = ["--no-caret-blink"];
        if (timings)
        {
            arguments.Add("--timings");
        }

        if (useSystemFonts)
        {
            arguments.Add("--system-fonts");
        }

        if (animationTime is { } time)
        {
            arguments.AddRange(["--animation-time", time.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)]);
        }

        return IpcEngineConnection.Start(RendererPath, arguments, options: new RendererProcessOptions
        {
            UserAgent = userAgent ?? UserAgent, CacheFolder = cacheFolder, OwnScriptEngine = ownScriptEngine,
            FakeCaptureDevices = fakeCaptureDevices,
        });
    }

    /// <summary>The renderer program, copied next to the headless host by the build.</summary>
    public static string RendererPath => Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Renderer.dll");
}
