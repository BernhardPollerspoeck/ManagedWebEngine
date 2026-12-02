using ManagedWebEngine.Ipc;
using ManagedWebEngine.Renderer;

// ManagedWebEngine.Renderer --endpoint <pipe-name-or-socket-path> --frames <directory> [--system-fonts]
// Started by the host (IpcEngineConnection.Start), not by people: connects to the host's endpoint, serves one connection
// and ends when the host closes it.
string? endpoint = null;
string? frames = null;
var systemFonts = false;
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
        default:
            Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
            return 2;
    }
}

if (endpoint is null || frames is null || !Directory.Exists(frames))
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Renderer --endpoint <name> --frames <directory> [--system-fonts]");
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
    await using var engine = RendererEngine.Start(systemFonts);
    await IpcEngineServer.ServeAsync(engine, stream, frames);
}

return 0;
