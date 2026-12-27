using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.Media.MediaFoundation;

// ManagedWebEngine.MediaProcess --endpoint <pipe-name-or-socket-path> [--allow <sid>] [--fake-capture-devices]
// Started by the host (MediaProcess, on the first use of a media element), not by people, and the composition root of the
// media process (#1486): one media backend for every renderer of the engine, Media Foundation on Windows, the system's
// GStreamer elsewhere (none when it is missing: every type is answered "" then). Prints "listening" once renderers can connect
// and ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox identity (their
// AppContainer SID on Windows) may connect to the pipe too. The capture backend (#1505) is GStreamer's on Linux (none on
// Windows yet); the renderers get its test camera and test microphone with --fake-capture-devices, and no device without it
// (the system's devices need the host's permission, which does not exist yet).
// ManagedWebEngine.MediaProcess --capture-check [--fake-capture-devices] [seconds] is the manual check of the capture backend
// (#1505, CLAUDE.md), run by people: it lists the cameras and microphones, opens the first of each and prints what they
// deliver every second, and the devices plugged in or out, for the given seconds (20 by default).
// ManagedWebEngine.MediaProcess --screen-check <seconds> x11 [window-id in hex] | pipewire <node-id> | test is the manual
// check of screen capture (#1514, CLAUDE.md): it opens the X11 screen (or window), the portal's PipeWire stream (its
// descriptor inherited as descriptor 3 from the program that asked the portal) or the test source at 1920×1080, 30 fps, and
// prints every second the frames that came and the processor time used.
if (args.Length > 2 && args[0] == "--screen-check")
{
    ScreenSource source = args[2] switch
    {
        "x11" => new X11ScreenSource(null, args.Length > 3 ? Convert.ToUInt64(args[3], 16) : 0),
        "pipewire" when args.Length > 3 => new PipeWireScreenSource(3, uint.Parse(args[3])),
        _ => new TestScreenSource(1920, 1080, 30),
    };
    return CaptureCheck.RunScreen(source, source is TestScreenSource, int.Parse(args[1]));
}

if (args.Length > 0 && args[0] == "--capture-check")
{
    return CaptureCheck.Run(args.Contains("--fake-capture-devices"),
        args.Skip(1).Where(arg => arg != "--fake-capture-devices").Select(int.Parse).FirstOrDefault(20));
}

string? endpoint = null;
string? allowed = null;
var fakeCaptureDevices = false;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--endpoint" && i + 1 < args.Length)
    {
        endpoint = args[++i];
        continue;
    }

    if (args[i] == "--allow" && i + 1 < args.Length)
    {
        allowed = args[++i];
        continue;
    }

    if (args[i] == "--fake-capture-devices")
    {
        fakeCaptureDevices = true;
        continue;
    }

    Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
    return 2;
}

if (endpoint is null)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.MediaProcess --endpoint <name> [--allow <sid>] [--fake-capture-devices]");
    return 2;
}

using var stop = new CancellationTokenSource();
IMediaBackend? backend = OperatingSystem.IsWindows() ? new MediaFoundationBackend() : GStreamerMediaBackend.TryCreate();
// The renderers get only the test devices for now: a real camera or microphone needs the host's permission (getUserMedia and
// its prompt come later), and a renderer, sandboxed or compromised, must not switch one on unasked. The capture check above
// opens the real devices in this process, for people.
using var capture = OperatingSystem.IsLinux() && fakeCaptureDevices ? GStreamerCaptureBackend.Create(testDevice: true) : null;
var serve = MediaServer.ServeAsync(backend, endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed, capture);

// The host's end of standard input closes when it disposes the media process or ends in any way.
var hostGone = Task.Run(async () =>
{
    while (await Console.In.ReadLineAsync() is not null)
    {
    }
});
await Task.WhenAny(serve, hostGone);
await stop.CancelAsync();
await serve;
return 0;
