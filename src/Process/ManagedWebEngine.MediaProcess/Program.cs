using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.Media.MediaFoundation;

// ManagedWebEngine.MediaProcess --endpoint <pipe-name-or-socket-path> [--allow <sid>]
// Started by the host (MediaProcess, on the first use of a media element), not by people, and the composition root of the
// media process (#1486): one media backend for every renderer of the engine, Media Foundation on Windows, the system's
// GStreamer elsewhere (none when it is missing: every type is answered "" then). Prints "listening" once renderers can connect
// and ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox identity (their
// AppContainer SID on Windows) may connect to the pipe too.
string? endpoint = null;
string? allowed = null;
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

    Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
    return 2;
}

if (endpoint is null)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.MediaProcess --endpoint <name> [--allow <sid>]");
    return 2;
}

using var stop = new CancellationTokenSource();
IMediaBackend? backend = OperatingSystem.IsWindows() ? new MediaFoundationBackend() : GStreamerMediaBackend.TryCreate();
var serve = MediaServer.ServeAsync(backend, endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed);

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
