using System.Globalization;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Renderer;

// ManagedWebEngine.Renderer (--endpoint <pipe-name-or-socket-path> | --endpoint-handle <handle>) --frames <directory>
//   --network <pipe-name-or-socket-path> [--system-fonts] [--no-caret-blink] [--animation-time <ms>] [--test-hooks]
// Started by the host (IpcEngineConnection.Start), not by people: connects to the host's endpoint, serves one connection
// and ends when the host closes it. It has no network of its own: requests, cookies and cache go to the engine's network
// process at --network. In the Windows sandbox it may not open the host's pipe by name: it inherits the connected pipe and
// gets its handle with --endpoint-handle instead.
string? endpoint = null;
long? endpointHandle = null;
string? frames = null;
string? network = null;
var systemFonts = false;
var caretBlinks = true;
TimeSpan? animationTime = null;
var testHooks = false;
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
        case "--test-hooks":
            // Tests only: the host may make this renderer hang (IpcEngineServer).
            testHooks = true;
            break;
        default:
            Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
            return 2;
    }
}

if ((endpoint is null && endpointHandle is null) || frames is null || network is null || !Directory.Exists(frames))
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Renderer (--endpoint <name> | --endpoint-handle <handle>) --frames <directory> --network <name> [--system-fonts] [--no-caret-blink] [--animation-time <ms>] [--test-hooks]");
    return 2;
}

Stream stream;
try
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    stream = endpointHandle is { } inherited && OperatingSystem.IsWindows()
        ? IpcTransport.FromInheritedHandle((nint)inherited)
        : await IpcTransport.ConnectAsync(endpoint!, timeout.Token);
}
catch (Exception exception) when (exception is IOException or OperationCanceledException or System.Net.Sockets.SocketException)
{
    Console.Error.WriteLine($"Failed to connect to the host: {exception.Message}");
    return 1;
}

await using (stream)
{
    await using var networkClient = new NetworkClient(network);
    await using var engine = RendererEngine.Start(networkClient, systemFonts, caretBlinks, animationTime);
    await IpcEngineServer.ServeAsync(engine, stream, frames, testHooks: testHooks);
}

return 0;
