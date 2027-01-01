using System.Globalization;
using ManagedWebEngine.Core;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Renderer;

// ManagedWebEngine.Renderer (--endpoint <pipe-name-or-socket-path> | --endpoint-handle <handle>) --frames <directory>
//   --network <pipe-name-or-socket-path> [--broker <socket-path> --frames-socket <socket-path> --sandbox full|filter]
//   [--process-broker <socket-path-or-pipe-name> | --process-broker-handle <handle>] [--gpu-in-process] [--media-process] [--system-fonts] [--no-caret-blink] [--animation-time <ms>] [--site-isolation] [--url-check] [--timings] [--test-hooks]
//   [--user-agent <json>]
// Started by the host (IpcEngineConnection.Start), not by people: connects to the host's endpoint, serves one connection
// and ends when the host closes it. It has no network of its own: requests, cookies and cache go to the engine's network
// process at --network. In the Windows sandbox it may not open the host's pipe by name: it inherits the connected pipe and
// gets its handle with --endpoint-handle instead. Sandboxed on Linux (--sandbox): it connects to the host and its broker first,
// then installs its seccomp filter and creates no socket after that; each connection to the network process comes from the
// host over the broker, and the frames' shared memory goes to the host as descriptors over the frames socket. With --process-broker
// (or, in the Windows sandbox, the inherited pipe of --process-broker-handle) WebGPU and WebGL run in the engine's GPU process
// (#1222), reached through the host; without it, or with --gpu-in-process, in this process. With --media-process the same broker
// also reaches the engine's media process (#1486), where <video> and <audio> play; without it the media backend runs in this
// process (none when sandboxed).
// An allocation that fails under the memory limit ends the renderer with the exit code the host reads as out of memory (#1466).
IpcEngineServer.EndOnOutOfMemory();

string? endpoint = null;
long? endpointHandle = null;
string? frames = null;
string? network = null;
string? broker = null;
string? framesSocket = null;
string? sandbox = null;
string? processBroker = null;
long? processBrokerHandle = null;
var gpuInProcess = false;
var mediaProcess = false;
var systemFonts = false;
var caretBlinks = true;
TimeSpan? animationTime = null;
var siteIsolation = false;
var testHooks = false;
var ownScriptEngine = true;
var urlCheck = false;
var timings = false;
string? captureIdSalt = null;
ManagedWebEngine.Host.UserAgentOptions? userAgent = null;
for (var i = 0; i < args.Length; i++)
{
    var hasValue = i + 1 < args.Length;
    switch (args[i])
    {
        case "--endpoint" when hasValue:
            endpoint = args[++i];
            break;
        case "--endpoint-handle" when hasValue && OperatingSystem.IsWindows() && long.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var handle):
            endpointHandle = handle;
            i++;
            break;
        case "--frames" when hasValue:
            frames = args[++i];
            break;
        case "--network" when hasValue:
            network = args[++i];
            break;
        case "--broker" when hasValue:
            broker = args[++i];
            break;
        case "--frames-socket" when hasValue:
            framesSocket = args[++i];
            break;
        case "--sandbox" when hasValue && args[i + 1] is "full" or "filter":
            sandbox = args[++i];
            break;
        case "--process-broker" when hasValue:
            processBroker = args[++i];
            break;
        case "--process-broker-handle" when hasValue && OperatingSystem.IsWindows() && long.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var brokerHandle):
            processBrokerHandle = brokerHandle;
            i++;
            break;
        case "--gpu-in-process":
            gpuInProcess = true;
            break;
        case "--media-process":
            mediaProcess = true;
            break;
        case "--script-engine" when hasValue && args[i + 1] is "il" or "jint":
            // The script engine of the pages (#1473): the own engine (Script.IL), the default since #1498, or Jint.
            ownScriptEngine = args[++i] == "il";
            break;
        case "--system-fonts":
            systemFonts = true;
            break;
        case "--no-caret-blink":
            // The headless host's screenshots: the caret of a focused field stays on.
            caretBlinks = false;
            break;
        case "--animation-time" when hasValue && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms >= 0:
            animationTime = TimeSpan.FromMilliseconds(ms);
            i++;
            break;
        case "--site-isolation":
            // The process manager's renderers: cross-site iframes become remote frames in renderers of their own (#1218).
            siteIsolation = true;
            break;
        case "--user-agent" when hasValue:
            // The host's identity options (#1274, RendererProcessOptions.UserAgent).
            userAgent = IpcSerializer.DeserializeUserAgent(args[++i]);
            break;
        case "--capture-id-salt" when hasValue:
            // The host's secret of the device ids (#1506, RendererProcessOptions.CaptureIdSalt), the same in every renderer.
            captureIdSalt = args[++i];
            break;
        case "--timings":
            // The host wants the pages' phase timings (#1487): they go to it before each frame (NavigationTimingsReported).
            timings = true;
            break;
        case "--url-check":
            // The host has a URL check (#1487, RendererProcessOptions.UrlCheck): this engine asks it over the connection.
            urlCheck = true;
            break;
        case "--test-hooks":
            // Tests only: the host may make this renderer hang (IpcEngineServer).
            testHooks = true;
            break;
        default:
            Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
            return 2;
    }
}

if ((endpoint is null && endpointHandle is null) || frames is null || network is null || !Directory.Exists(frames)
    || (sandbox is null) != (broker is null) || (broker is null) != (framesSocket is null))
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Renderer (--endpoint <name> | --endpoint-handle <handle>) --frames <directory> --network <name> [--broker <path> --frames-socket <path> --sandbox full|filter] [--system-fonts] [--no-caret-blink] [--animation-time <ms>] [--site-isolation] [--test-hooks]");
    return 2;
}

Stream stream;
Stream? brokerStream = null;
Stream? framesStream = null;
Stream? processBrokerStream = null;
try
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    stream = endpointHandle is { } inherited && OperatingSystem.IsWindows()
        ? IpcTransport.FromInheritedHandle((nint)inherited)
        : await IpcTransport.ConnectAsync(endpoint!, timeout.Token);
    if (broker is not null)
    {
        brokerStream = await IpcTransport.ConnectAsync(broker, timeout.Token);
        framesStream = await IpcTransport.ConnectAsync(framesSocket!, timeout.Token);
    }

    if (processBrokerHandle is { } inheritedBroker && OperatingSystem.IsWindows())
    {
        processBrokerStream = IpcTransport.FromInheritedHandle((nint)inheritedBroker);
    }
    else if (processBroker is not null)
    {
        processBrokerStream = await IpcTransport.ConnectAsync(processBroker, timeout.Token);
    }
}
catch (Exception exception) when (exception is IOException or OperationCanceledException or System.Net.Sockets.SocketException
    or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Failed to connect to the host: {exception.Message}");
    return 1;
}

await using (stream)
await using (brokerStream)
await using (framesStream)
await using (processBrokerStream)
{
    using var gpuClient = processBrokerStream is null || gpuInProcess ? null : new GpuClient(() => ProcessBroker.ConnectGpu(processBrokerStream), frames);
    using var mediaClient = processBrokerStream is null || !mediaProcess ? null : new MediaClient(() => ProcessBroker.ConnectMedia(processBrokerStream), frames);
    await using var networkClient = brokerStream is not null
        ? new NetworkClient(cancellationToken => NetworkBroker.ConnectAsync(brokerStream, cancellationToken))
        : new NetworkClient(network);
    // What the host's engine has directly (#1487): the host's URL check, and the process manager's other renderers for the
    // BroadcastChannels (only the manager's renderers run with site isolation).
    var bridge = new HostBridge();
    var broadcasts = siteIsolation ? new BroadcastRelay(bridge.PostBroadcast) : null;
    if (broadcasts is not null)
    {
        bridge.BroadcastReceived += broadcasts.Deliver;
    }

    // The storage events of the manager's other renderers (#1565): their localStorage is this one's, in the network process.
    var storageEvents = siteIsolation ? new StorageRelay(bridge.PostStorageChange) : null;
    if (storageEvents is not null)
    {
        bridge.StorageChanged += storageEvents.Deliver;
    }

    await using var engine = RendererEngine.Start(networkClient, systemFonts, caretBlinks, animationTime, filesThroughNetwork: sandbox is not null,
        siteIsolation: siteIsolation, gpu: gpuClient, userAgent: userAgent, media: mediaClient, urlCheck: urlCheck ? bridge : null,
        broadcasts: broadcasts, timings: timings ? bridge.ReportTimings : null, ownScriptEngine: ownScriptEngine, captureIdSalt: captureIdSalt,
        storageEvents: storageEvents);
    if (sandbox is not null)
    {
        // From here on: no new socket, no program, no ptrace, no mount (and in the full sandbox no network, no other files).
        ManagedWebEngine.Sandbox.Linux.SeccompFilter.Install();
    }

    await IpcEngineServer.ServeAsync(engine, stream, frames, testHooks: testHooks, frameDescriptors: framesStream, bridge: bridge);
}

return 0;
