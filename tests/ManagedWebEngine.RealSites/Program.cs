using System.Globalization;
using ManagedWebEngine.RealSites;

// The real-site check: every site of the list in ManagedWebEngine and in Playwright's Chromium, side by side.
// Usage: <site-list> <results-folder> [--site-seconds 30] [--settle-seconds 2] [--firefox-mask] [--cache <folder>] [--out-of-process] [--layout-metrics] [--engine jint|il]
//        <acceptance-list> <results-folder> --acceptance [--site-seconds 30] [--settle-seconds 2]
//                           the acceptance check (#1490): tests/acceptance-sites.txt, the steps of every site in both browsers,
//                           report.md with a verdict per site (passed, failed, or not measurable when the site did not load in both
//                           browsers because of the network, #1502) and verdict.txt; exit code 1 when a site fails
//        <corpus-folder> <results-folder> --mail-corpus [--site-seconds 30] [--settle-seconds 2]
//                           the mail corpus check (#1491): every .eml of tests/data/mail-corpus in mail mode, before and after
//                           the release, and in Chromium; report.md with a verdict per mail; exit code 1 when a mail fails
//        [--firefox-mask]   each site once more in the engine with the Firefox mask for its site (tests/bot-checks.txt, #1389)
//        [--cache <folder>] the engine's HTTP cache on disk in that folder, kept across sites and runs, as in the demo window
//                           (#1431); the summary counts the requests that went to the network and those served from the cache
//        [--out-of-process] the engine in its renderer and network processes, the renderer sandboxed (#1463)
//        [--layout-metrics] the summary's section "Style and layout": the engine's layouts, layout ms and long tasks of kind
//                           StyleLayout per site (#1477)
//        [--engine jint|il] the script engine of every mode (#1583): Jint (the default) or the own engine Script.IL, as the WPT
//                           and test262 runners take it
//        --engine-worker <url> <viewport-png> <full-page-png> <timeout-s> <settle-s> <mask-site or -> <cache-folder or -> <in-process|out-of-process> <jint|il>
//                           (the child process of one site)
if (args is ["--engine-worker", var url, var viewportPng, var fullPagePng, var timeoutSeconds, var settleSeconds, var maskSite, var cacheFolder, var mode, var workerEngine])
{
    return await EngineRunner.RunWorkerAsync(url, viewportPng, fullPagePng,
        TimeSpan.FromSeconds(double.Parse(timeoutSeconds, CultureInfo.InvariantCulture)),
        TimeSpan.FromSeconds(double.Parse(settleSeconds, CultureInfo.InvariantCulture)), maskSite, cacheFolder, mode == "out-of-process",
        RunOptions.ParseEngine(workerEngine) ?? false);
}

// The acceptance check's child process of one site (#1490): <url> <site-folder> <timeout-s> <settle-s> <jint|il> [<step kind> <value>]...
if (args is ["--acceptance-worker", var siteUrl, var siteFolder, var siteTimeout, var siteSettle, var siteEngine, .. var stepArgs] && stepArgs.Length % 2 == 0)
{
    return await EngineSteps.RunWorkerAsync(siteUrl, siteFolder,
        TimeSpan.FromSeconds(double.Parse(siteTimeout, CultureInfo.InvariantCulture)),
        TimeSpan.FromSeconds(double.Parse(siteSettle, CultureInfo.InvariantCulture)),
        [.. stepArgs.Chunk(2).Select(pair => new Step(Enum.Parse<StepKind>(pair[0]), pair[1]))], RunOptions.ParseEngine(siteEngine) ?? false);
}

var positional = new List<string>();
var acceptance = false;
var mailCorpus = false;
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
        case "--acceptance":
            acceptance = true;
            break;
        case "--mail-corpus":
            mailCorpus = true;
            break;
        case "--firefox-mask":
            options = options with { FirefoxMask = true };
            break;
        case "--out-of-process":
            options = options with { OutOfProcess = true };
            break;
        case "--layout-metrics":
            options = options with { LayoutMetrics = true };
            break;
        case "--engine" when i + 1 < args.Length:
            if (RunOptions.ParseEngine(args[++i]) is not { } ownScriptEngine)
            {
                Console.Error.WriteLine($"Unknown engine '{args[i]}': use jint or il.");
                return 2;
            }

            options = options with { OwnScriptEngine = ownScriptEngine };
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
    Console.Error.WriteLine("Usage: <site-list> <results-folder> [--site-seconds 30] [--settle-seconds 2] [--firefox-mask] [--cache <folder>] [--out-of-process] [--layout-metrics] [--engine jint|il]");
    Console.Error.WriteLine("       <acceptance-list> <results-folder> --acceptance [--site-seconds 30] [--settle-seconds 2] [--engine jint|il]");
    Console.Error.WriteLine("       <corpus-folder> <results-folder> --mail-corpus [--site-seconds 30] [--settle-seconds 2] [--engine jint|il]");
    return 2;
}

if (acceptance)
{
    var verdicts = await Acceptance.RunAsync(SiteList.LoadAcceptance(positional[0]), positional[1], options);
    var failed = verdicts.Count(verdict => verdict.Failed);
    var unmeasured = verdicts.Count(verdict => verdict.NotMeasurable);
    Console.WriteLine($"Acceptance ({options.ScriptEngineLabel}): {verdicts.Count} sites, {verdicts.Count(verdict => verdict.Passed)} passed, {failed} failed, {unmeasured} not measurable");
    return failed == 0 ? 0 : 1;
}

if (mailCorpus)
{
    var mails = await MailCorpus.RunAsync(positional[0], positional[1], options);
    var failedMails = mails.Count(mail => !mail.Passed);
    Console.WriteLine($"Mail corpus: {mails.Count} mails, {mails.Count - failedMails} passed, {failedMails} failed, " +
        $"{mails.Sum(mail => mail.Engine.RequestsBeforeRelease.Count)} requests before the release");
    return failedMails == 0 ? 0 : 1;
}

var results = await RealSiteRun.RunAsync(SiteList.Load(positional[0]), positional[1], options);
Console.WriteLine($"Real sites ({options.ScriptEngineLabel}): {results.Count} sites, ManagedWebEngine loaded {results.Count(r => r.Engine.Status == PageStatus.Loaded)}, " +
    $"Chromium loaded {results.Count(r => r.Chromium.Status == PageStatus.Loaded)}");
if (options.CacheFolder is not null)
{
    Console.WriteLine($"HTTP cache in {options.CacheFolder}: {results.Sum(r => r.Engine.NetworkRequests ?? 0)} requests to the network, " +
        $"{results.Sum(r => r.Engine.CacheHits ?? 0)} served from the cache");
}
return 0;
