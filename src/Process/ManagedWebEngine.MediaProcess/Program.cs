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
// ManagedWebEngine.MediaProcess --screen-check <seconds> x11 [window-id in hex] | portal | pipewire <node-id> | test is the
// manual check of screen capture (#1514, CLAUDE.md): it opens the X11 screen (or window), the PipeWire stream of the screen
// cast portal (portal: this program asks the portal itself, the desktop shows its dialog; pipewire: the remote's descriptor
// inherited as descriptor 3 from another program) or the test source at 1920×1080, 30 fps, and prints every second the
// frames that came and the processor time used.
if (args.Length > 0 && args[0] == "--screen-check")
{
    const string screenUsage = "Usage: ManagedWebEngine.MediaProcess --screen-check <seconds> x11 [window-id in hex] | portal | pipewire <node-id> | test";
    if (args.Length < 3 || !int.TryParse(args[1], out var seconds) || seconds <= 0)
    {
        Console.Error.WriteLine(screenUsage);
        return 2;
    }

    switch (args[2])
    {
        case "x11" when args.Length == 3:
            return CaptureCheck.RunScreen(new X11ScreenSource(null, 0), false, seconds);
        // The window's id as xwininfo prints it, in hex with or without 0x.
        case "x11" when args.Length == 4 && ulong.TryParse(args[3].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? args[3][2..] : args[3],
            System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var window):
            return CaptureCheck.RunScreen(new X11ScreenSource(null, window), false, seconds);
        case "pipewire" when args.Length == 4 && uint.TryParse(args[3], out var node):
            return CaptureCheck.RunScreen(new PipeWireScreenSource(3, node), false, seconds);
        case "portal" when args.Length == 3:
            var (portal, error) = await ScreenCastPortal.StartAsync();
            if (portal is null)
            {
                Console.Error.WriteLine(error);
                return 1;
            }

            using (portal)
            {
                return CaptureCheck.RunScreen(new PipeWireScreenSource((int)portal.Remote.DangerousGetHandle(), portal.NodeId), false, seconds);
            }
        case "test" when args.Length == 3:
            return CaptureCheck.RunScreen(new TestScreenSource(1920, 1080, 30), true, seconds);
        default:
            Console.Error.WriteLine(screenUsage);
            return 2;
    }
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
// Cameras and microphones (#1506, Linux): the test device with --fake-capture-devices, open to every renderer; otherwise the
// system's devices, which a renderer opens only after the host granted its capture token the device's kind (standard input).
using var capture = !OperatingSystem.IsLinux() ? null : GStreamerCaptureBackend.Create(testDevice: fakeCaptureDevices);
var grants = fakeCaptureDevices ? null : new CaptureGrants();
var serve = MediaServer.ServeAsync(backend, endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed, capture, grants);

// The host's end of standard input closes when it disposes the media process or ends in any way.
// It also carries the host's capture grants, one line each.
var hostGone = Task.Run(async () =>
{
    while (await Console.In.ReadLineAsync() is { } line)
    {
        grants?.Apply(line);
    }
});
await Task.WhenAny(serve, hostGone);
await stop.CancelAsync();
await serve;
return 0;
