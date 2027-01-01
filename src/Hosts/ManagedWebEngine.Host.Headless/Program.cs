using System.Globalization;
using System.Runtime.InteropServices;
using ManagedWebEngine.Cdp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Net.HttpClient;

// render <url-or-file> --out <file.png> | --pdf <file.pdf> [--width 1024] [--height 768] [--scale 1] [--full-page] [--console] [--timings] [--animation-time <ms>] [--out-of-process] [--script-engine il|jint]
// serve --cdp-port <port> [--width 1024] [--height 768] [--out-of-process] [--script-engine il|jint]
const string Usage = "Usage: render <url-or-file> [--out <file.png>] [--pdf <file.pdf>] [--width 1024] [--height 768] [--scale 1] [--full-page] [--console] [--timings] [--animation-time <ms>] [--out-of-process] [--script-engine il|jint]\n"
    + "       serve --cdp-port <port> [--width 1024] [--height 768] [--out-of-process] [--script-engine il|jint]";

if (args.Length >= 1 && args[0] == "serve")
{
    return await ServeAsync(args);
}

if (args.Length < 2 || args[0] != "render")
{
    Console.Error.WriteLine(Usage);
    return 2;
}

string? target = null;
string? output = null;
string? pdf = null;
var width = 1024;
var height = 768;
var scale = 1f;
var fullPage = false;
var printConsole = false;
var printTimings = false;
TimeSpan? animationTime = null;
var outOfProcess = false;
var ownScriptEngine = true;
for (var i = 1; i < args.Length; i++)
{
    var arg = args[i];
    var hasValue = i + 1 < args.Length;
    switch (arg)
    {
        case "--out" when hasValue:
            output = args[++i];
            break;
        case "--pdf" when hasValue:
            pdf = args[++i];
            break;
        case "--width" when hasValue && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out var w) && w > 0:
            width = w;
            i++;
            break;
        case "--height" when hasValue && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out var h) && h > 0:
            height = h;
            i++;
            break;
        case "--scale" when hasValue && float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0:
            scale = s;
            i++;
            break;
        case "--full-page":
            fullPage = true;
            break;
        case "--console":
            printConsole = true;
            break;
        case "--timings":
            printTimings = true;
            break;
        case "--animation-time" when hasValue && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms >= 0:
            animationTime = TimeSpan.FromMilliseconds(ms);
            i++;
            break;
        case "--out-of-process":
            outOfProcess = true;
            break;
        case "--script-engine" when hasValue && args[i + 1] is "il" or "jint":
            // Jint instead of the own JavaScript engine (Script.IL), the default since #1498 (#1473).
            ownScriptEngine = args[++i] == "il";
            break;
        default:
            if (target is null && !arg.StartsWith("--", StringComparison.Ordinal))
            {
                target = arg;
                break;
            }

            Console.Error.WriteLine($"Invalid argument \"{arg}\".");
            Console.Error.WriteLine(Usage);
            return 2;
    }
}

if (target is null || output is null && pdf is null)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

// A path to an existing file becomes a file: URL; everything else is passed on as a URL.
var url = File.Exists(target) ? new Uri(Path.GetFullPath(target)).AbsoluteUri : target;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
try
{
    var result = await HeadlessRenderer.RenderToPngAsync(url, width, height, scale, fullPage && pdf is null, output ?? string.Empty, timeout.Token,
        printConsole ? message => Console.WriteLine(ConsoleLine.Format(message)) : null, animationTime, outOfProcess,
        printConsole ? request => Console.WriteLine(ConsoleLine.Format(request)) : null, pdf, ownScriptEngine);
    if (printTimings && result.Timings is { } timings)
    {
        Console.WriteLine(HeadlessRenderer.FormatTimings(timings));
    }

    if (!result.Succeeded)
    {
        Console.Error.WriteLine($"Failed to render {url}: {result.Error}");
        if (result.PngWritten)
        {
            Console.Error.WriteLine($"The error page was written to {output}.");
        }

        return 1;
    }

    if (pdf is not null)
    {
        Console.WriteLine($"Printed {url} to {pdf} ({result.PdfPages} pages).");
    }

    if (output is not null)
    {
        Console.WriteLine($"Rendered {url} to {output}.");
    }

    return 0;
}
catch (OperationCanceledException) when (timeout.IsCancellationRequested)
{
    Console.Error.WriteLine($"Failed to render {url}: no frame within 60 seconds.");
    return 1;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Failed to write {output}: {exception.Message}");
    return 1;
}

// Runs the CDP server on 127.0.0.1 until Ctrl+C, SIGTERM or the client's Browser.close; exit code 0 in all three cases.
static async Task<int> ServeAsync(string[] args)
{
    int? port = null;
    var width = 1024;
    var height = 768;
    var outOfProcess = false;
    var ownScriptEngine = true;
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--out-of-process")
        {
            outOfProcess = true;
            continue;
        }

        if (args[i] == "--script-engine" && i + 1 < args.Length && args[i + 1] is "il" or "jint")
        {
            // Jint instead of the own JavaScript engine (Script.IL), the default since #1498 (#1473).
            ownScriptEngine = args[++i] == "il";
            continue;
        }

        var hasValue = i + 1 < args.Length;
        var value = hasValue && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out var parsed) ? parsed : -1;
        switch (args[i])
        {
            case "--cdp-port" when value is >= 0 and <= 65535:
                port = value;
                i++;
                break;
            case "--width" when value > 0:
                width = value;
                i++;
                break;
            case "--height" when value > 0:
                height = value;
                i++;
                break;
            default:
                Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    if (port is null)
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    // Ctrl+C (SIGINT) and SIGTERM end the wait below; the server itself does not touch the process's signals. A blocked
    // signal inherited from the starting thread would never reach the handler (#1440).
    SignalMask.UnblockInterruptAndTerminate();
    using var stop = new CancellationTokenSource();
    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

    void Stop(PosixSignalContext context)
    {
        context.Cancel = true;
        stop.Cancel();
    }

    IEngineConnection engine;
    try
    {
        engine = outOfProcess ? HeadlessEngine.StartOutOfProcess(ownScriptEngine: ownScriptEngine) : HeadlessEngine.Start(ownScriptEngine: ownScriptEngine);
    }
    catch (IOException exception) when (outOfProcess)
    {
        Console.Error.WriteLine($"Failed to start the renderer: {exception.Message}");
        return 1;
    }

    await using var _ = engine;
    CdpServer server;
    try
    {
        server = await CdpServer.StartAsync(engine, new CdpServerOptions
        {
            Port = port.Value, Width = width, Height = height,
            // One user agent: Browser.getVersion reports the one the HTTP transport sends.
            UserAgent = UserAgents.Own(HeadlessEngine.UserAgent).UserAgent,
        }, stop.Token);
    }
    catch (IOException exception)
    {
        Console.Error.WriteLine($"Failed to listen on 127.0.0.1:{port}: {exception.Message}");
        return 1;
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        return 0;
    }

    await using (server)
    {
        Console.WriteLine($"DevTools listening on {server.BrowserWebSocketUrl}");
        try
        {
            await server.Closed.WaitAsync(stop.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    return 0;
}
