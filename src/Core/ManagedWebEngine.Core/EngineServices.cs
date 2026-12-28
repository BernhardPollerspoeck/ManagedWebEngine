using ManagedWebEngine.Css;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Script;
using ManagedWebEngine.Text;
using ManagedWebEngine.UrlCheck;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Core;

/// <summary>Composition root input: the host picks the implementation of every contract. No DI container.</summary>
public sealed record EngineServices
{
    public required IHttpTransport Http { get; init; }

    /// <summary>The cookie jar, shared by all pages of the engine; a host can supply its own (e.g. a persistent one).</summary>
    public required ICookieStore Cookies { get; init; }

    /// <summary>
    /// The WebSocket transport of the pages' scripts (<c>new WebSocket</c>); without one every connection fails (an error
    /// event, then close with 1006).
    /// </summary>
    public IWebSocketTransport? WebSockets { get; init; }

    /// <summary>
    /// The <c>localStorage</c> of the engine's pages, one area per origin (#1195): in memory, a folder, or the host's own
    /// persistence. Null: <c>localStorage</c> throws a SecurityError. <c>sessionStorage</c> always lives in memory, per page.
    /// </summary>
    public IStorageBackend? Storage { get; init; }

    /// <summary>
    /// The IndexedDB databases of the engine's pages, per origin like <see cref="Storage"/> (#1196): in memory, a folder, or the
    /// host's own persistence. Null: <c>indexedDB.open</c> throws a SecurityError.
    /// </summary>
    public IIndexedDbBackend? IndexedDb { get; init; }

    /// <summary>The HTTP cache shared by the engine's pages; without one every request goes to the network.</summary>
    public IHttpCache? HttpCache { get; init; }

    /// <summary>
    /// The known HTTP credentials (#1299), per origin and realm, shared by the engine's pages; a renderer gets the network
    /// process's, so all renderers of an engine share them. Null: the engine keeps its own in memory.
    /// </summary>
    public IHttpCredentialStore? HttpCredentials { get; init; }

    /// <summary>
    /// The storage of the Cache API (<c>caches</c>, #1199), shared by the engine's pages and service workers; without one the
    /// <c>caches</c> global is missing.
    /// </summary>
    public ICacheStore? CacheStore { get; init; }

    /// <summary>
    /// file: URLs go to <see cref="Http"/> instead of being read here: a sandboxed renderer sees no user files, and its network
    /// process reads them for it, only below the folders the host opened (#1217). Default false: read from the file system.
    /// </summary>
    public bool LoadFilesThroughHttp { get; init; }

    public required IHtmlParser Html { get; init; }
    public required ICssParser CssParser { get; init; }
    public required Func<ICssParser, IStyleEngine> StyleEngine { get; init; }
    public required IFontSystem Fonts { get; init; }
    /// <summary>The shaper of one page, over the page's fonts (its web fonts on top of <see cref="Fonts"/>).</summary>
    public required Func<IFontSystem, ITextShaper> Shaper { get; init; }
    public required ILineBreaker LineBreaker { get; init; }
    public IBidiResolver? BidiResolver { get; init; }
    public required Func<LayoutServices, ILayoutEngine> Layout { get; init; }
    public required FormattingContextSet FormattingContexts { get; init; }
    public required IPaintPhase PaintPhase { get; init; }
    public required IPaintBackend Paint { get; init; }

    /// <summary>Composes the frames from the display list's layers and external surfaces, rasterized by <see cref="Paint"/> (#1201).</summary>
    public required ICompositor Compositor { get; init; }
    public required IImageDecoder Images { get; init; }

    /// <summary>The 2D canvas backend (#1200); without it, getContext('2d') returns null and a canvas stays transparent.</summary>
    public ICanvas2DBackend? Canvas { get; init; }

    /// <summary>The WebGL 1 backend (#1220); without it (no EGL or GLES on the machine), getContext('webgl') returns null.</summary>
    public Gpu.IWebGlBackend? WebGl { get; init; }

    /// <summary>
    /// The WebGPU backend (#1219); without it, navigator.gpu.requestAdapter() resolves to null and getContext('webgpu')
    /// returns null. Shared by every page of the engine.
    /// </summary>
    public IGpu? Gpu { get; init; }

    /// <summary>
    /// The WebAssembly engine of the pages' and workers' scripts (#1253): compiles, validates and instantiates modules for the
    /// <c>WebAssembly</c> global. Null: there is no <c>WebAssembly</c> global. Shared by every page and worker of the engine
    /// (a compiled module may be posted to a worker).
    /// </summary>
    public ManagedWebEngine.Wasm.IWasmEngine? Wasm { get; init; }

    /// <summary>
    /// The media backend of the video and audio elements (#1202, the operating system's player); without it every media
    /// element fails with "source not supported" and shows its poster and controls.
    /// </summary>
    public ManagedWebEngine.Media.IMediaBackend? Media { get; init; }

    /// <summary>
    /// The cameras and microphones of <c>getUserMedia</c> (#1506): the capture backend (#1505), in process or through the media
    /// process. Null: <c>enumerateDevices</c> lists nothing and <c>getUserMedia</c> rejects with NotFoundError.
    /// </summary>
    public ManagedWebEngine.Media.ICaptureBackend? Capture { get; init; }

    /// <summary>
    /// The secret the device ids of <c>enumerateDevices</c> and the tracks are hashed with, besides the origin (#1506): without
    /// it a page could compute the id of a guessed device itself. Random per engine by default (the ids change with every
    /// start); a host that keeps them across starts passes its own, stored with the site data, and a new one when the person
    /// clears it. Every renderer of an out-of-process engine gets the host's (<c>RendererProcessOptions.CaptureIdSalt</c>).
    /// </summary>
    public string CaptureIdSalt { get; init; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// The Web Audio renderer (#1510): the graphs of AudioContext and OfflineAudioContext; a real-time context plays through
    /// <see cref="Media"/>'s audio output. Without it the page has no Web Audio.
    /// </summary>
    public ManagedWebEngine.WebAudio.IWebAudioEngine? WebAudio { get; init; }

    /// <summary>
    /// The key systems of Encrypted Media Extensions (#1206, e.g. Clear Key): <c>requestMediaKeySystemAccess</c> finds
    /// them by name, and the SourceBuffers of a media element with MediaKeys decrypt with their sessions. Empty: no EME.
    /// </summary>
    public IReadOnlyList<ManagedWebEngine.Drm.IKeySystem> KeySystems { get; init; } = [];

    /// <summary>SVG images; without it, an SVG image stays broken.</summary>
    public IVectorImageDecoder? VectorImages { get; init; }

    /// <summary>
    /// Optional (#1466): called on the engine thread when a task or a rendering update ran out of memory, before it is
    /// reported as an <see cref="EngineFault"/>. The renderer program ends its process there, so its host reports the page as
    /// crashed for lack of memory; without it the engine reports the fault and goes on.
    /// </summary>
    public Action<OutOfMemoryException>? OutOfMemory { get; init; }

    /// <summary>
    /// Optional: the host's URL check (#1194, e.g. Safe Browsing). Before the engine requests the document of a top-level or an
    /// iframe navigation to an http or https URL, and of each of its redirect targets, it waits for the check's verdict, at most two seconds (then it loads the
    /// document anyway: fail open, as for Unknown and for a check that throws). A dangerous verdict commits the engine's warning
    /// page instead of the document, with "Back to safety" and "Continue anyway" (<see cref="Host.UnsafeUrlContinueRequested"/>).
    /// Null: no check and no delay.
    /// </summary>
    public IUrlCheck? UrlCheck { get; init; }

    /// <summary>
    /// Optional: the engine's BroadcastChannels across processes (#1487). The process manager's renderers set it, so a message
    /// also reaches the channels of the same origin and name in the engine's other renderers. Null: only this engine's channels.
    /// </summary>
    public BroadcastRelay? BroadcastRelay { get; init; }

    /// <summary>
    /// Optional: the storage events of localStorage across processes (#1565). Renderers whose <see cref="Storage"/> is shared
    /// with the engine's other renderers set it, so a change also fires the storage events of the documents there. Null: only
    /// this engine's documents get them.
    /// </summary>
    public StorageRelay? StorageRelay { get; init; }

    /// <summary>
    /// The certificate exceptions of the engine's transports (#1300): when a document's server certificate is invalid, the
    /// engine shows its certificate warning page, and once the host agrees to "Continue" it adds the certificate here (host
    /// and SHA-256 fingerprint) and loads the page. In process the same <see cref="CertificateExceptionList"/> the transports
    /// check (which the host may fill before); out of process the network process keeps them, and the host's end of the process
    /// boundary adds each one there over its control connection (a renderer may not). Null: the warning page has no "Continue".
    /// </summary>
    public ICertificateExceptions? CertificateExceptions { get; init; }

    /// <summary>The script engine; without one the page's scripts do not run.</summary>
    public IScriptEngine? Script { get; init; }

    /// <summary>The limits of every script and script callback.</summary>
    public ScriptLimits ScriptLimits { get; init; } = ScriptLimits.Default;

    /// <summary>
    /// How long the caret of a focused text field stays on and off; null (or zero) keeps it on. Screenshot hosts (the
    /// headless host) turn blinking off, so a frame never depends on when it was taken.
    /// </summary>
    public TimeSpan? CaretBlinkInterval { get; init; } = TimeSpan.FromMilliseconds(530);

    /// <summary>
    /// Optional: receives the phase timings of a page's navigation, on the engine thread, right before each frame of the page
    /// goes out (so a host has them when it reads the frame). Measuring hosts (the headless host's --timings) set it.
    /// </summary>
    public Action<PageId, RenderTimings>? Timings { get; init; }

    /// <summary>
    /// Optional: a fixed animation time (#1184). Every CSS transition and animation is then shown this long after it started
    /// instead of running on the clock, and no animation frames follow, so screenshots are reproducible (the headless host's
    /// --animation-time). Null: animations run in real time.
    /// </summary>
    public TimeSpan? AnimationTime { get; init; }

    /// <summary>
    /// Site isolation (#1218): an iframe whose document is of another site (scheme and registrable domain) than the
    /// document around it becomes a remote frame: Core loads nothing for it, reports its place with
    /// <see cref="RemoteFrameChanged"/> and passes its input on with <see cref="RemoteFramePointer"/> and its siblings; the process manager
    /// runs its document in a renderer process of its own and composites its pixels into the page's frames. Only the
    /// renderer program behind the process manager turns it on; off, every iframe stays in the process.
    /// </summary>
    public bool SiteIsolation { get; init; }

    /// <summary>
    /// Popups without opener (#1270): every new window a page asks for opens as with <c>noopener</c> (<c>window.open</c> returns
    /// null, the new page has no <c>window.opener</c>). The renderer program turns it on: it holds one page, so a popup lives in
    /// another process and cannot reach its opener (a relay through the host is not built). Off, the pages of the engine reach
    /// each other.
    /// </summary>
    public bool PopupsWithoutOpener { get; init; }

    /// <summary>
    /// How the engine names itself (#1274): the own identity on every request and in <c>navigator</c>, the masked (Firefox)
    /// identity only for the sites of a page's mask list (<see cref="SetUserAgentMasks"/>) and on the mask test page
    /// (<see cref="SetUserAgentMaskTest"/>). Default: the engine's token alone and the current Firefox release.
    /// </summary>
    public UserAgentOptions UserAgent { get; init; } = new();
}
