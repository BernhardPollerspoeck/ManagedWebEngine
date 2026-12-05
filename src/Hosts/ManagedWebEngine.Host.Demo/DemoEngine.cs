using ManagedWebEngine.Compositor;
using ManagedWebEngine.Core;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGpu;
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
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.Media.MediaFoundation;
using ManagedWebEngine.Sandbox.Windows;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using ManagedWebEngine.UrlCheck;
using ManagedWebEngine.Wasm.Compiler;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The composition root of the demo host (design section 6, rule 5): the only place in it that names implementations.
/// </summary>
internal static class DemoEngine
{
    /// <summary>How the demo's engines name themselves (#1274): the engine's own identity, in process and out of process.</summary>
    public static UserAgentOptions UserAgent { get; } = new();

    /// <summary>
    /// Starts an in-process engine with the first implementations of every contract and the system fonts. <paramref name="urlCheck"/>
    /// is the host's URL check (a web view's <c>UrlCheck</c>); the repository has none, so the demo starts without one.
    /// </summary>
    public static IEngineConnection Start(IUrlCheck? urlCheck = null) => InProcessEngine.Start(Services(urlCheck));

    /// <summary>The services of <see cref="Start"/>; the screenshot tests swap single ones (e.g. the media backend).</summary>
    internal static EngineServices Services(IUrlCheck? urlCheck = null)
    {
        var fonts = new HarfBuzzFontSystem();
        var paint = new SkiaPaintBackend();
        return new EngineServices
        {
            Http = new HttpClientTransport { UserAgent = UserAgents.Own(UserAgent).UserAgent },
            WebSockets = new ClientWebSocketTransport { UserAgent = UserAgents.Own(UserAgent).UserAgent },
            UserAgent = UserAgent,
            Cookies = SharedCookies.Value,
            Storage = new FileStorageBackend(StorageFolder),
            IndexedDb = new FileIndexedDbBackend(IndexedDbFolder),
            HttpCache = new MemoryHttpCache(),
            CacheStore = new MemoryCacheStore(),
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = fonts,
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            BidiResolver = new UnicodeBidiResolver(),
            Layout = services => new LayoutEngine(services),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new FlexFormattingContext(), new TableFormattingContext(), new GridFormattingContext()),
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
            // The video and audio elements play through Media Foundation on Windows (#1204) and through GStreamer on Linux where
            // it is installed (#1203); otherwise none, and the media elements say "Media not available".
            Media = OperatingSystem.IsWindows() ? new MediaFoundationBackend() : GStreamerMediaBackend.TryCreate(),
            KeySystems = [new ManagedWebEngine.Drm.ClearKey.ClearKeySystem()],
            Script = new JintScriptEngine(),
            UrlCheck = urlCheck,
        };
    }

    /// <summary>
    /// The folder of the demo's cookies: the persistent ones in one file under its app-data folder (in process here, in the
    /// network process with <see cref="StartOutOfProcess"/>).
    /// </summary>
    public static string CookieFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "Cookies");

    // One cookie store per folder, so every in-process engine of this process shares it; written once more when the process
    // ends. When another demo (or its network process) has the folder open, this one's cookies stay in memory.
    private static readonly Lazy<ICookieStore> SharedCookies = new(() =>
    {
        try
        {
            var store = new FileCookieStore(CookieFolder);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => store.Dispose();
            return store;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DemoLog.Error("The cookies are kept in memory only.", exception);
            return new InMemoryCookieStore();
        }
    });

    /// <summary>The folder of the demo's localStorage: one JSON file per origin under its app-data folder.</summary>
    public static string StorageFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "Storage");

    /// <summary>The folder of the demo's IndexedDB databases: one append-only log per database under its app-data folder.</summary>
    public static string IndexedDbFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "IndexedDB");

    /// <summary>
    /// Starts the engine out of process: a renderer program (next to the demo, with the system fonts like <see cref="Start"/>)
    /// per page, so a crashed page shows its crash page and the others keep running; see <see cref="RendererProcessManager"/>.
    /// On Windows the renderers run in the AppContainer sandbox unless <paramref name="sandbox"/> is false (to debug them).
    /// Throws <see cref="FileNotFoundException"/> when the renderer program is missing.
    /// </summary>
    public static RendererProcessManager StartOutOfProcess(bool sandbox = true) =>
        new(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Renderer.dll"), ["--system-fonts"], new RendererProcessOptions
        {
            HeartbeatInterval = TimeSpan.FromSeconds(1),
            UserAgent = UserAgent,
            Sandbox = sandbox && OperatingSystem.IsWindowsVersionAtLeast(10) ? new AppContainerSandbox() : null,
            CookieFolder = CookieFolder,
        });
}
