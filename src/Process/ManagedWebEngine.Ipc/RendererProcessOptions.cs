using ManagedWebEngine.Host;
using ManagedWebEngine.Sandbox;

namespace ManagedWebEngine.Ipc;

/// <summary>How a renderer process is watched and limited (see <see cref="IpcEngineConnection.Start"/> and <see cref="RendererProcessManager"/>).</summary>
public sealed record RendererProcessOptions
{
    /// <summary>How often the host asks the renderer whether it still answers; null sends no heartbeat.</summary>
    public TimeSpan? HeartbeatInterval { get; init; }

    /// <summary>
    /// A renderer that has not answered for this long counts as unresponsive and is ended (default 10 s). Until its first
    /// message (while it builds its engine) it has at least 30 s.
    /// </summary>
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The memory limit of the renderer process in bytes, or null for none: a job object on Windows (per-process memory),
    /// RLIMIT_DATA on Linux. A renderer that needs more fails its allocation and ends, which the host sees as a crash.
    /// </summary>
    public long? MemoryLimitBytes { get; init; }

    /// <summary>
    /// The memory limit hosts are recommended to set (#1488): 4 GiB per renderer. It is no default of <see cref="MemoryLimitBytes"/>
    /// (null stays "none"); the demo windows set it, and a host that starts renderers takes it as its starting point. Why this
    /// much: one page's heap, its decoded images (128 MiB per page), the compiled scripts and, for a WebAssembly app, a linear
    /// memory of just under 2 GiB (the largest one the engine makes) fit in it with room to spare, so no ordinary page, not even
    /// a Blazor or game page, reaches it; and it is far below the memory of the machines the engine targets, so a page that
    /// grows without end (a leak, a script that allocates in a loop) is ended by its limit long before the system starts to swap
    /// and slows every other tab and the host with it. The limit is on committed memory (RLIMIT_DATA on Linux, the job object's
    /// per-process limit on Windows): the process is ended, the page shows the out-of-memory crash page, the other pages run on.
    /// </summary>
    public const long RecommendedMemoryLimitBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// The operating system sandbox the renderer runs in on Windows, or null for none (to debug a renderer, or where no sandbox exists).
    /// With a sandbox the memory limit is the sandbox's (its job object on Windows), and the renderer can reach only its
    /// connection to the host (an inherited handle on Windows), its session folder (the frames), its program and runtime
    /// folders and the network process's pipe; a <c>file:</c> page outside the program folder cannot be read.
    /// </summary>
    public IProcessSandbox? Sandbox { get; init; }

    /// <summary>
    /// The renderer's sandbox on Linux (default: on, with a warning when the full sandbox is not available). The renderer runs
    /// in its own user, network, PID, mount and IPC namespaces with a seccomp filter; where unprivileged user namespaces are
    /// disabled, <see cref="SandboxOptions.Fallback"/> decides: run with the filter only (warn) or do not start (refuse).
    /// </summary>
    public SandboxOptions LinuxSandbox { get; init; } = new();

    /// <summary>
    /// The folder the engine's network process keeps the persistent cookies in (its <c>--cookies</c>, see
    /// <see cref="NetworkProcess.Start"/>), or null for a cookie jar in memory. Used where the network process is started for
    /// the renderers (<see cref="RendererProcessManager"/>, or <see cref="IpcEngineConnection.Start"/> without a network process).
    /// </summary>
    public string? CookieFolder { get; init; }

    /// <summary>
    /// The folder the engine's network process keeps the HTTP cache in (its <c>--cache</c>, #1431), or null for a cache in
    /// memory; one engine per folder, a second one falls back to memory. Used where <see cref="CookieFolder"/> is.
    /// </summary>
    public string? CacheFolder { get; init; }

    /// <summary>The size limit of the cache in <see cref="CacheFolder"/> (its <c>--cache-size</c>); null takes 256 MB.</summary>
    public long? CacheMaxBytes { get; init; }

    /// <summary>
    /// The folder the engine's network process keeps the renderers' localStorage in (its <c>--storage</c>, #1565: one JSON file
    /// per origin), or null for localStorage in its memory. Either way every renderer of the engine sees the same items and the
    /// storage events of the others; the renderers themselves write no file. Used where <see cref="CookieFolder"/> is.
    /// </summary>
    public string? StorageFolder { get; init; }

    /// <summary>
    /// The folder the engine's network process keeps the renderers' IndexedDB databases in (its <c>--indexeddb</c>, #1565: one
    /// log per database), or null for databases in its memory, shared by every renderer like <see cref="StorageFolder"/>.
    /// </summary>
    public string? IndexedDbFolder { get; init; }

    /// <summary>
    /// Keeps WebGPU and WebGL in each renderer's own process instead of the engine's GPU process (#1222): for debugging, and
    /// where a GPU process is not wanted. Off by default: the renderers reach the GPU only through the GPU process.
    /// </summary>
    public bool GpuInProcess { get; init; }

    /// <summary>
    /// The script engine of the renderers (#1473): true (the default since #1498) runs pages on the own JavaScript engine
    /// (Script.IL); false runs them on Jint. Passed to each renderer as <c>--script-engine il</c> or <c>--script-engine jint</c>.
    /// </summary>
    public bool OwnScriptEngine { get; init; } = true;

    /// <summary>
    /// Keeps the media backend (GStreamer, Media Foundation) in each renderer's own process instead of the engine's media
    /// process (#1486): for debugging, and where a media process is not wanted. A sandboxed renderer has no media backend of its
    /// own, so its media elements do not play then. Off by default: the renderers play media only through the media process.
    /// </summary>
    public bool MediaInProcess { get; init; }

    /// <summary>
    /// The media process's capture backend lists a test camera (a test picture) and a test microphone (a test tone) instead of
    /// the system's cameras and microphones (#1505), as Chrome's fake devices: for tests in a container and WPT without
    /// hardware. Passed to the media process as <c>--fake-capture-devices</c>. Off by default.
    /// </summary>
    public bool FakeCaptureDevices { get; init; }

    /// <summary>
    /// The secret every renderer hashes the device ids of getUserMedia with (#1506, <c>EngineServices.CaptureIdSalt</c>), so the
    /// pages of one origin see the same ids in every renderer and no page can compute them itself. Random per options by
    /// default; a host that keeps the ids across starts passes its own, stored with the site data. Passed as
    /// <c>--capture-id-salt</c>.
    /// </summary>
    public string CaptureIdSalt { get; init; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// How the engine names itself (#1274): the renderer gets it as its engine's identity (<c>--user-agent</c>), and the network
    /// process the connection starts as its transports' fallback.
    /// </summary>
    public UserAgentOptions UserAgent { get; init; } = new();

    /// <summary>
    /// The host's URL check (#1487), or null for none: every renderer, also the one of a cross-site frame, asks it over its
    /// connection before it loads a document, as an engine in the host's process asks <c>EngineServices.UrlCheck</c>. A
    /// check that throws answers Unknown (the engine loads the document, fail open).
    /// </summary>
    public ManagedWebEngine.UrlCheck.IUrlCheck? UrlCheck { get; init; }
}
