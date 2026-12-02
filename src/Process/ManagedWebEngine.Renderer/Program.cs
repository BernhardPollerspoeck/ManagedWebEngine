using System.Globalization;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Renderer;

// ManagedWebEngine.Renderer --endpoint <pipe-name-or-socket-path> --frames <directory> [--system-fonts] [--no-caret-blink]
//   [--animation-time <ms>] [--test-hooks]
// Started by the host (IpcEngineConnection.Start), not by people: connects to the host's endpoint, serves one connection
// and ends when the host closes it.
string? endpoint = null;
string? frames = null;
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
        case "--frames" when hasValue:
            frames = args[++i];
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

if (endpoint is null || frames is null || !Directory.Exists(frames))
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Renderer --endpoint <name> --frames <directory> [--system-fonts] [--no-caret-blink] [--animation-time <ms>] [--test-hooks]");
    return 2;
}

Stream stream;
try
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    stream = await IpcTransport.ConnectAsync(endpoint, timeout.Token);
}
catch (Exception exception) when (exception is IOException or OperationCanceledException or System.Net.Sockets.SocketException)
{
    Console.Error.WriteLine($"Failed to connect to the host: {exception.Message}");
    return 1;
}

await using (stream)
{
    await using var engine = RendererEngine.Start(systemFonts, caretBlinks, animationTime);
    await IpcEngineServer.ServeAsync(engine, stream, frames, testHooks: testHooks);
}

return 0;
