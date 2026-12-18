using System.Runtime.InteropServices;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Host.Web;

// The test browser: ManagedWebEngine.Host.Web [--port 5080] [--bind 127.0.0.1] [--system-fonts]
// Runs until Ctrl+C (SIGINT) or SIGTERM, both end it with exit code 0; wrong arguments exit with 2.
var options = WebHostOptions.Parse(args, out var error);
if (options is null)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine(WebHostOptions.Usage);
    return 2;
}

// A blocked SIGINT or SIGTERM inherited from the starting thread would never reach the handler below (#1440).
SignalMask.UnblockInterruptAndTerminate();
using var stop = new CancellationTokenSource();
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

void Stop(PosixSignalContext context)
{
    context.Cancel = true;
    stop.Cancel();
}

WebHostServer server;
try
{
    server = await WebHostServer.StartAsync(options, stop.Token);
}
catch (IOException exception)
{
    Console.Error.WriteLine($"Failed to listen on {options.Address}:{options.Port}: {exception.Message}");
    return 1;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 0;
}

await using (server)
{
    Console.WriteLine($"Testbrowser listening on {server.Url}");
    try
    {
        await Task.Delay(Timeout.Infinite, stop.Token);
    }
    catch (OperationCanceledException)
    {
    }
}

return 0;
