using System.Globalization;
using ManagedWebEngine.RealSites;

// The real-site check: every site of the list in ManagedWebEngine and in Playwright's Chromium, side by side.
// Usage: <site-list> <results-folder> [--site-seconds 30] [--settle-seconds 2] [--firefox-mask]
//        [--firefox-mask]   each site once more in the engine with the Firefox mask for its site (tests/bot-checks.txt, #1389)
//        --engine-worker <url> <viewport-png> <full-page-png> <timeout-s> <settle-s> <mask-site or ->   (the child process of one site)
if (args is ["--engine-worker", var url, var viewportPng, var fullPagePng, var timeoutSeconds, var settleSeconds, var maskSite])
{
    return await EngineRunner.RunWorkerAsync(url, viewportPng, fullPagePng,
        TimeSpan.FromSeconds(double.Parse(timeoutSeconds, CultureInfo.InvariantCulture)),
        TimeSpan.FromSeconds(double.Parse(settleSeconds, CultureInfo.InvariantCulture)), maskSite);
}

var positional = new List<string>();
var options = RunOptions.Default;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--site-seconds" when i + 1 < args.Length:
            options = options with { SiteTimeout = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture)) };
            break;
        case "--settle-seconds" when i + 1 < args.Length:
            options = options with { Settle = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture)) };
            break;
        case "--firefox-mask":
            options = options with { FirefoxMask = true };
            break;
        default:
            positional.Add(args[i]);
            break;
    }
}

if (positional.Count != 2)
{
    Console.Error.WriteLine("Usage: <site-list> <results-folder> [--site-seconds 30] [--settle-seconds 2] [--firefox-mask]");
    return 2;
}

var results = await RealSiteRun.RunAsync(SiteList.Load(positional[0]), positional[1], options);
Console.WriteLine($"Real sites: {results.Count} sites, ManagedWebEngine loaded {results.Count(r => r.Engine.Status == PageStatus.Loaded)}, " +
    $"Chromium loaded {results.Count(r => r.Chromium.Status == PageStatus.Loaded)}");
return 0;
