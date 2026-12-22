using ManagedWebEngine.Gpu.WebGl;
using ManagedWebEngine.Gpu.WebGpu;
using ManagedWebEngine.Ipc;

// ManagedWebEngine.GpuProcess --endpoint <pipe-name-or-socket-path> [--allow <sid>]
// Started by the host (GpuProcess, on the first use of WebGPU or WebGL), not by people, and the composition root of the GPU
// process: one WebGPU backend and one WebGL backend for every renderer of the engine. Prints "listening" once renderers can
// connect and ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox
// identity (their AppContainer SID on Windows) may connect to the pipe too. With --sandbox (Linux, #1464; the host starts it
// through the sandbox launcher where it can) it installs its seccomp filter first, before any driver is loaded.
string? endpoint = null;
string? allowed = null;
var sandboxed = false;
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

    if (args[i] == "--sandbox" && i + 1 < args.Length && args[i + 1] is "full" or "filter")
    {
        sandboxed = true;
        i++;
        continue;
    }

    Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
    return 2;
}

if (endpoint is null)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.GpuProcess --endpoint <name> [--allow <sid>] [--sandbox full|filter]");
    return 2;
}

if (sandboxed)
{
    ManagedWebEngine.Sandbox.Linux.SeccompFilter.Install(ManagedWebEngine.Sandbox.Linux.SandboxProfile.Gpu);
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
