using System.Text.Json;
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
using ManagedWebEngine.Sandbox;
using ManagedWebEngine.Sandbox.Windows;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.IL;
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
    /// <summary>
    /// How the demo's engines name themselves (#1274): the engine's own identity, in process and out of process. No host
    /// product: the demo's name ("ManagedWebEngine Demo") is no product token, and the engine token names the engine already.
    /// </summary>
    public static UserAgentOptions UserAgent { get; } = new();

    /// <summary>
    /// The pages run on the own JavaScript engine (Script.IL) instead of Jint, the default: the demo's <c>--script-engine il</c>
    /// (#1473), in process and in the renderers. Set before the first engine starts.
    /// </summary>
    public static bool OwnScriptEngine { get; set; }

    /// <summary>
    /// The media process lists the test camera and the test microphone instead of the system's devices: the demo's
    /// <c>--fake-capture-devices</c> (#1505), out of process. Set before the first engine starts.
    /// </summary>
    public static bool FakeCaptureDevices { get; set; }

    // The transports' fallback Accept-Language (#1295): the engine sets one on every request itself, from the same languages.
    private static string FallbackAcceptLanguage => UserAgents.AcceptLanguage(UserAgents.Languages(UserAgent), false);

    /// <summary>The demo's mask list (#1275): the sites the person confirmed to get the Firefox identity, as a JSON array.</summary>
    public static string UserAgentMasksFile { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "UserAgentMasks.json");

    private static readonly Lock UserAgentMasksFileLock = new();

    /// <summary>
    /// Fills <paramref name="masks"/> from <paramref name="file"/> (if there is one) and writes the file on every change of the
    /// list, so a confirmed site stays masked after a restart. A file that cannot be read or written is logged; the list then
    /// stays in memory.
    /// </summary>
    public static void KeepUserAgentMasks(UserAgentMaskList masks, string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) is { } sites)
            {
                foreach (var site in sites)
                {
                    masks.Add(site);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            DemoLog.Error($"The mask list {file} could not be read.", exception);
        }

        masks.Changed += (_, _) =>
        {
            try
            {
                lock (UserAgentMasksFileLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, JsonSerializer.Serialize(masks.Sites));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DemoLog.Error($"The mask list {file} could not be written.", exception);
            }
        };
    }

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
        // The certificate exceptions of the warning page (#1300), in memory, shared by both transports.
        var certificates = new CertificateExceptionList();
        return new EngineServices
        {
            Http = new HttpClientTransport
            {
                UserAgent = UserAgents.Own(UserAgent).UserAgent, AcceptLanguage = FallbackAcceptLanguage, CertificateExceptions = certificates,
            },
            WebSockets = new ClientWebSocketTransport
            {
                UserAgent = UserAgents.Own(UserAgent).UserAgent, AcceptLanguage = FallbackAcceptLanguage, CertificateExceptions = certificates,
            },
            CertificateExceptions = certificates,
            UserAgent = UserAgent,
            Cookies = SharedCookies.Value,
            Storage = new FileStorageBackend(StorageFolder),
            IndexedDb = new FileIndexedDbBackend(IndexedDbFolder),
            HttpCache = SharedHttpCache.Value,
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
            // getUserMedia (#1506) in process: the system's cameras and microphones on Linux (the test device with
            // --fake-capture-devices), after the person's permission in the prompt; none on Windows yet.
            // The system's device monitor starts with the page's first use, not with every window.
            Capture = OperatingSystem.IsLinux() ? new LazyCaptureBackend(() => GStreamerCaptureBackend.Create(testDevice: FakeCaptureDevices)) : null,
            KeySystems = [new ManagedWebEngine.Drm.ClearKey.ClearKeySystem()],
            // Jint, or with --script-engine il the own engine (#1473).
            Script = OwnScriptEngine ? new ILScriptEngine() : new JintScriptEngine(),
            UrlCheck = urlCheck,
        };
    }

    /// <summary>
    /// The folder of the demo's stored site permissions (#1504): camera, microphone and screen per site, in one file under its
    /// app-data folder.
    /// </summary>
    public static string PermissionFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "Permissions");

    private static readonly Lazy<SitePermissionStore?> SharedPermissions = new(() =>
    {
        try
        {
            var store = new SitePermissionStore(PermissionFolder);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => store.Dispose();
            return store;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Also when another demo has the folder open: its windows ask every time.
            DemoLog.Error("The site permissions are not stored.", exception);
            return null;
        }
    });

    /// <summary>The stored site permissions (#1504), one store for every window of this process; null when the folder cannot be used.</summary>
    public static SitePermissionStore? Permissions => SharedPermissions.Value;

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

    /// <summary>
    /// The folder of the demo's HTTP cache (#1431): on disk under its app-data folder, so a second start loads sites from it (in
    /// process here, in the network process with <see cref="StartOutOfProcess"/>).
    /// </summary>
    public static string CacheFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "Cache");

    // One cache per folder, shared by every in-process engine of this process, as the cookies; its pending bodies and index are
    // written when the process ends. When another demo (or its network process) has the folder open, this one's is in memory.
    private static readonly Lazy<IHttpCache> SharedHttpCache = new(() =>
    {
        var cache = FileHttpCache.OpenOrInMemory(CacheFolder);
        if (cache is FileHttpCache file)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => file.Dispose();
        }

        return cache;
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
    /// The renderers run sandboxed (on Windows in the AppContainer, on Linux in the namespaces with the seccomp filter and
    /// Landlock) unless <paramref name="sandbox"/> is false (--no-sandbox, to debug them); that goes to the log.
    /// Throws <see cref="FileNotFoundException"/> when the renderer program is missing.
    /// </summary>
    public static RendererProcessManager StartOutOfProcess(bool sandbox = true) => StartOutOfProcess(sandbox, RendererPath);

    private static RendererProcessManager StartOutOfProcess(bool sandbox, string rendererPath)
    {
        if (!sandbox)
        {
            DemoLog.Info(NoSandboxLine);
        }

        return new(rendererPath, ["--system-fonts"], OutOfProcessOptions(sandbox));
    }

    /// <summary>The renderer program, which the build and the publish put next to the demo.</summary>
    private static string RendererPath => Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.Renderer.dll");

    /// <summary>
    /// The demo windows' arguments <c>[--in-process | --no-sandbox] [--script-engine il|jint] [--fake-capture-devices]
    /// [url-or-file]</c>: --in-process (#1488: the engine in the window's own process; renderer processes are the default, so
    /// --out-of-process, the old option, does nothing), --no-sandbox, --script-engine il|jint (#1473: il runs the pages on the own
    /// JavaScript engine; Jint stays the default), --fake-capture-devices (#1505: the media process's test camera and
    /// microphone) and the start address, the first other non-empty argument (null: the start page).
    /// </summary>
    internal static (bool InProcess, bool Sandbox, bool OwnScriptEngine, bool FakeCaptureDevices, string? StartUrl) ParseArguments(
        IReadOnlyList<string> args)
    {
        bool inProcess = false, sandbox = true, ownScriptEngine = false, fakeCaptureDevices = false;
        string? startUrl = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--in-process":
                    inProcess = true;
                    break;
                case "--out-of-process":
                    break;
                case "--no-sandbox":
                    sandbox = false;
                    break;
                case "--fake-capture-devices":
                    fakeCaptureDevices = true;
                    break;
                case "--script-engine":
                    // Its value is the next argument; anything but il (jint, an unknown value, none) keeps Jint.
                    ownScriptEngine = i + 1 < args.Count && args[++i] == "il";
                    break;
                case { Length: > 0 } address when startUrl is null:
                    startUrl = address;
                    break;
            }
        }

        return (inProcess, sandbox, ownScriptEngine, fakeCaptureDevices, startUrl);
    }

    /// <summary>The start URL of a demo window's arguments (<see cref="ParseArguments"/>), or <paramref name="startPageUrl"/>.</summary>
    public static string StartUrl(IReadOnlyList<string> args, string startPageUrl) => ParseArguments(args).StartUrl ?? startPageUrl;

    /// <summary>
    /// Starts the engine the way the demo windows do (#1488), from their arguments (<see cref="ParseArguments"/>, which also sets
    /// <see cref="OwnScriptEngine"/> and <see cref="FakeCaptureDevices"/>): out of process with a renderer per page and the sandbox (off with --no-sandbox), unless
    /// --in-process asks for the engine in this process. When the renderer does not
    /// start (the program is missing, the sandbox cannot be set up), the engine runs in this process after all, the reason goes
    /// to the log and <paramref name="startError"/> is the text of the window's red bar. <paramref name="rendererPath"/> is the
    /// renderer program next to the demo; the test of that way out passes one that does not exist.
    /// </summary>
    public static IEngineConnection StartForWindow(IReadOnlyList<string> args, out string? startError, string? rendererPath = null)
    {
        startError = null;
        var (inProcess, sandbox, ownScriptEngine, fakeCaptureDevices, _) = ParseArguments(args);
        OwnScriptEngine = ownScriptEngine;
        FakeCaptureDevices = fakeCaptureDevices;
        if (inProcess)
        {
            return Start();
        }

        try
        {
            return StartOutOfProcess(sandbox, rendererPath ?? RendererPath);
        }
        catch (IOException exception)
        {
            DemoLog.Error("The renderer process did not start.", exception);
            startError = $"The renderer process did not start ({exception.Message}); the engine runs in this process. Details in {DemoLog.FilePath}";
            return Start();
        }
    }

    /// <summary>The log line of --no-sandbox.</summary>
    internal const string NoSandboxLine =
        "Renderer-Sandbox abgeschaltet (--no-sandbox): die Renderer laufen ohne Sandbox (Windows ohne AppContainer, Linux ohne Namespaces, seccomp-Filter und Landlock).";

    /// <summary>
    /// The renderer process options of <see cref="StartOutOfProcess"/>: both sandboxes on or both off, and the recommended memory
    /// limit per renderer (<see cref="RendererProcessOptions.RecommendedMemoryLimitBytes"/>), so a page that takes too much
    /// memory crashes alone and shows the crash page. The renderers keep localStorage and IndexedDB in memory, per process: only
    /// <see cref="Start"/> (--in-process) keeps them in <see cref="StorageFolder"/> and <see cref="IndexedDbFolder"/> (#1488, a known gap).
    /// </summary>
    internal static RendererProcessOptions OutOfProcessOptions(bool sandbox) => new()
    {
        HeartbeatInterval = TimeSpan.FromSeconds(1),
        MemoryLimitBytes = RendererProcessOptions.RecommendedMemoryLimitBytes,
        UserAgent = UserAgent,
        Sandbox = sandbox && OperatingSystem.IsWindowsVersionAtLeast(10) ? new AppContainerSandbox() : null,
        LinuxSandbox = new SandboxOptions { Enabled = sandbox },
        CookieFolder = CookieFolder,
        CacheFolder = CacheFolder,
        OwnScriptEngine = OwnScriptEngine,
        FakeCaptureDevices = FakeCaptureDevices,
    };
}

/// <summary>A capture backend made on its first use (#1506), so a window that never records starts no device monitor.</summary>
internal sealed class LazyCaptureBackend : ManagedWebEngine.Media.ICaptureBackend
{
    private readonly Lazy<ManagedWebEngine.Media.ICaptureBackend> _backend;

    public LazyCaptureBackend(Func<ManagedWebEngine.Media.ICaptureBackend> create) => _backend = new(() =>
    {
        var backend = create();
        backend.DevicesChanged += (_, e) => DevicesChanged?.Invoke(this, e);
        return backend;
    });

    public IReadOnlyList<ManagedWebEngine.Media.CaptureDevice> Devices => _backend.Value.Devices;

    public string? UnavailableReason => _backend.Value.UnavailableReason;

    public event EventHandler? DevicesChanged;

    public ManagedWebEngine.Media.ICaptureStream OpenVideo(string deviceId, ManagedWebEngine.Media.VideoCaptureSettings settings,
        ManagedWebEngine.Media.IVideoFrameSink frames) => _backend.Value.OpenVideo(deviceId, settings, frames);

    public ManagedWebEngine.Media.ICaptureStream OpenAudio(string deviceId, ManagedWebEngine.Media.AudioCaptureSettings settings,
        ManagedWebEngine.Media.IAudioSampleSink samples) => _backend.Value.OpenAudio(deviceId, settings, samples);
}
