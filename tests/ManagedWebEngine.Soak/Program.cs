using System.Globalization;
using ManagedWebEngine.RealSites;
using ManagedWebEngine.Soak;

// The soak run (#1465): N pages out of process for hours through the sites of the list and the local test pages, the memory
// of every process sampled, report.md with the growth per process, crashes and hangs.
// Usage: <site-list or -> <results-folder> [--tabs 8] [--minutes 120] [--interval-seconds 30] [--dwell-seconds 60]
//        [--load-seconds 60] [--warmup-minutes 15] [--threshold-mb-per-hour 50] [--kill-at-minutes <half the run>] [--no-kill]
//        [--engine jint|il]   the renderers' script engine (#1583): Jint (the default) or the own engine Script.IL
//        A site list of "-" runs only the local test pages (no network).
// Exit code: 0; 1 when a process grew faster than the threshold after the warm-up (a leak suspect); 3 when the crash check
// failed (the kill of the first page's renderer hit another page too, or the page did not load again); 2 for wrong arguments.
// verdict.txt: the verdict for the nightly report (#1502), "passed" or "failed", a tab and the reason.
// Ctrl+C ends the run early and still writes the report of what it measured.
var positional = new List<string>();
var options = SoakOptions.Default;
var noKill = false;
double? killAtMinutes = null;
double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
int Usage()
{
    Console.Error.WriteLine("Usage: <site-list or -> <results-folder> [--tabs 8] [--minutes 120] [--interval-seconds 30] [--dwell-seconds 60]");
    Console.Error.WriteLine("       [--load-seconds 60] [--warmup-minutes 15] [--threshold-mb-per-hour 50] [--kill-at-minutes <half the run>] [--no-kill] [--engine jint|il]");
    Console.Error.WriteLine("       counts and times above 0, warm-up, threshold and kill time at least 0");
    return 2;
}

try
{
    ParseArguments();
}
catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException)
{
    return Usage();
}

if (positional.Count != 2 || options.Tabs < 1 || options.Duration <= TimeSpan.Zero || options.Interval <= TimeSpan.Zero
    || options.Dwell <= TimeSpan.Zero || options.LoadTimeout <= TimeSpan.Zero || options.Warmup < TimeSpan.Zero
    || options.ThresholdMbPerHour < 0 || killAtMinutes < 0)
{
    return Usage();
}

options = options with
{
    KillAt = noKill ? null : killAtMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : SoakOptions.HalfTime(options.Duration),
};
await using var local = new LocalPages();
IReadOnlyList<Site> sites = [.. local.Sites, .. positional[0] == "-" ? [] : SiteList.Load(positional[0])];
Console.WriteLine($"Soak: {options.Tabs} pages on {options.ScriptEngineLabel}, {options.Duration.TotalMinutes:0} min, {sites.Count} sites");
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
var result = await new SoakRun(options, sites).RunAsync(cancel.Token);
var growth = GrowthRating.Rate(result.Samples, options.Warmup, options.ThresholdMbPerHour);
Report.Write(positional[1], options, result, growth);
var suspects = growth.Count(g => g.Suspect);
Console.WriteLine($"Soak: {result.Samples.Count} samples, {result.Events.Count(e => e.Kind == "crash")} crashes, " +
    $"{result.Events.Count(e => e.Kind == "hang")} hangs, {suspects} leak suspects, crash check " +
    $"{(result.Kill.Done ? result.Kill.Passed ? "passed" : "failed" : "not done")}; {Path.Combine(positional[1], "report.md")}");
return result.Kill.Done && !result.Kill.Passed ? 3 : suspects > 0 ? 1 : 0;

void ParseArguments()
{
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--tabs" when i + 1 < args.Length:
                options = options with { Tabs = int.Parse(args[++i], CultureInfo.InvariantCulture) };
                break;
            case "--minutes" when i + 1 < args.Length:
                options = options with { Duration = TimeSpan.FromMinutes(Number(args[++i])) };
                break;
            case "--interval-seconds" when i + 1 < args.Length:
                options = options with { Interval = TimeSpan.FromSeconds(Number(args[++i])) };
                break;
            case "--dwell-seconds" when i + 1 < args.Length:
                options = options with { Dwell = TimeSpan.FromSeconds(Number(args[++i])) };
                break;
            case "--load-seconds" when i + 1 < args.Length:
                options = options with { LoadTimeout = TimeSpan.FromSeconds(Number(args[++i])) };
                break;
            case "--warmup-minutes" when i + 1 < args.Length:
                options = options with { Warmup = TimeSpan.FromMinutes(Number(args[++i])) };
                break;
            case "--threshold-mb-per-hour" when i + 1 < args.Length:
                options = options with { ThresholdMbPerHour = Number(args[++i]) };
                break;
            case "--kill-at-minutes" when i + 1 < args.Length:
                killAtMinutes = Number(args[++i]);
                break;
            case "--engine" when i + 1 < args.Length:
                options = options with { OwnScriptEngine = SoakOptions.ParseEngine(args[++i]) };
                break;
            case "--no-kill":
                noKill = true;
                break;
            default:
                positional.Add(args[i]);
                break;
        }
    }
}
