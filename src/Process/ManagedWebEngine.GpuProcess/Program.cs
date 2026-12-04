using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGpu;
using ManagedWebEngine.Ipc;

// ManagedWebEngine.GpuProcess --endpoint <pipe-name-or-socket-path> [--allow <sid>]
// Started by the host (GpuProcess, on the first use of WebGPU or WebGL), not by people, and the composition root of the GPU
// process: one WebGPU backend and one WebGL backend for every renderer of the engine. Prints "listening" once renderers can
// connect and ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox
// identity (their AppContainer SID on Windows) may connect to the pipe too.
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
    Console.Error.WriteLine("Usage: ManagedWebEngine.GpuProcess --endpoint <name> [--allow <sid>]");
    return 2;
}

using var stop = new CancellationTokenSource();
using var gpu = new WgpuGpu();
var serve = GpuServer.ServeAsync(gpu, WebGlBackend.TryCreate(), endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed);

// The host's end of standard input closes when it disposes the GPU process or ends in any way.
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
