using System.Globalization;
using ManagedWebEngine.RealSites;

// The real-site check: every site of the list in ManagedWebEngine and in Playwright's Chromium, side by side.
// Usage: <site-list> <results-folder> [--site-seconds 30] [--settle-seconds 2] [--firefox-mask] [--cache <folder>]
//        [--firefox-mask]   each site once more in the engine with the Firefox mask for its site (tests/bot-checks.txt, #1389)
//        [--cache <folder>] the engine's HTTP cache on disk in that folder, kept across sites and runs, as in the demo window
//                           (#1431); the summary counts the requests that went to the network and those served from the cache
//        --engine-worker <url> <viewport-png> <full-page-png> <timeout-s> <settle-s> <mask-site or -> <cache-folder or ->
//                           (the child process of one site)
if (args is ["--engine-worker", var url, var viewportPng, var fullPagePng, var timeoutSeconds, var settleSeconds, var maskSite, var cacheFolder])
{
    return await EngineRunner.RunWorkerAsync(url, viewportPng, fullPagePng,
        TimeSpan.FromSeconds(double.Parse(timeoutSeconds, CultureInfo.InvariantCulture)),
        TimeSpan.FromSeconds(double.Parse(settleSeconds, CultureInfo.InvariantCulture)), maskSite, cacheFolder);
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
        case "--cache" when i + 1 < args.Length:
            options = options with { CacheFolder = Path.GetFullPath(args[++i]) };
            break;
        default:
            positional.Add(args[i]);
            break;
    }
}

if (positional.Count != 2)
{
    Console.Error.WriteLine("Usage: <site-list> <results-folder> [--site-seconds 30] [--settle-seconds 2] [--firefox-mask] [--cache <folder>]");
    return 2;
}

var results = await RealSiteRun.RunAsync(SiteList.Load(positional[0]), positional[1], options);
Console.WriteLine($"Real sites: {results.Count} sites, ManagedWebEngine loaded {results.Count(r => r.Engine.Status == PageStatus.Loaded)}, " +
    $"Chromium loaded {results.Count(r => r.Chromium.Status == PageStatus.Loaded)}");
if (options.CacheFolder is not null)
{
    Console.WriteLine($"HTTP cache in {options.CacheFolder}: {results.Sum(r => r.Engine.NetworkRequests ?? 0)} requests to the network, " +
        $"{results.Sum(r => r.Engine.CacheHits ?? 0)} served from the cache");
}
return 0;
