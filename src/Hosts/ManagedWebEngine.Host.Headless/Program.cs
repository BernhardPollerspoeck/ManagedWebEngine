using System.Globalization;
using ManagedWebEngine.Host.Headless;

// render <url-or-file> --out <file.png> [--width 1024] [--height 768] [--scale 1] [--full-page] [--timings]
const string Usage = "Usage: render <url-or-file> --out <file.png> [--width 1024] [--height 768] [--scale 1] [--full-page] [--timings]";

if (args.Length < 2 || args[0] != "render")
{
    Console.Error.WriteLine(Usage);
    return 2;
}

string? target = null;
string? output = null;
var width = 1024;
var height = 768;
var scale = 1f;
var fullPage = false;
var printTimings = false;
for (var i = 1; i < args.Length; i++)
{
    var arg = args[i];
    var hasValue = i + 1 < args.Length;
    switch (arg)
    {
        case "--out" when hasValue:
            output = args[++i];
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
        case "--timings":
            printTimings = true;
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

if (target is null || output is null)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

// A path to an existing file becomes a file: URL; everything else is passed on as a URL.
var url = File.Exists(target) ? new Uri(Path.GetFullPath(target)).AbsoluteUri : target;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
try
{
    var result = await HeadlessRenderer.RenderToPngAsync(url, width, height, scale, fullPage, output, timeout.Token);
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

    Console.WriteLine($"Rendered {url} to {output}.");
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
