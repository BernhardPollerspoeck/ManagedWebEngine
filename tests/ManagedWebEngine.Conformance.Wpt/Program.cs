using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;
using ManagedWebEngine.Conformance.Wpt;

// Runs every vendored WPT reftest (with or without scripts) through the headless host and writes the results; never
// fails on a failing test.
// Usage: ManagedWebEngine.Conformance.Wpt [--budget <seconds>] <wpt folder> <results folder> <baseline file> [directory prefix...]
//    or: ManagedWebEngine.Conformance.Wpt [--budget <seconds>] --testharness <wpt folder> <results folder> <baseline file> [directory prefix...]
//    or: ManagedWebEngine.Conformance.Wpt --acid1 <acid1 folder> <results folder> <screenshots folder> [baseline file]
//    or: ManagedWebEngine.Conformance.Wpt --acid2 <acid2 folder> <results folder> <screenshots folder> [baseline file]
//    or: ManagedWebEngine.Conformance.Wpt --acid3 <acid3 folder> <results folder> <screenshots folder> [baseline file]
// Directory prefixes (e.g. css/css-masking/) run only the tests below them; the baseline file "-" compares with none.
// --budget: once the step has run that many seconds it starts no further page (WptBudget, #1433).
// Anywhere in the arguments (#1499): --gate compares each test (testharness: each subtest) with the baseline's list of passed
// tests (<baseline>-passed.txt) and exits with 3 on a regression; --update-baseline writes that list and the count line;
// --only <file> runs only the listed tests (pages). --engine il, first after these options, runs the pages on the own JavaScript engine. Acid1, Acid2 and Acid3 (#1603, per subtest) take --gate and --update-baseline with their baseline file.
const int Width = 800, Height = 600;
(var gateOptions, args) = GateOptions.Take(args);
(var budget, args) = WptBudget.Take(args);
// --engine il (#1473): the pages run on the own JavaScript engine (Script.IL), against its own baseline (baseline-testharness-il.txt).
if (args is ["--engine", var engineName, .. var rest])
{
    RenderWorker.OwnScriptEngine = engineName == "il";
    args = rest;
}

if (args is ["--worker", var workerFolder])
{
    return await RenderWorker.RunAsync(workerFolder, Width, Height);
}

if (args is ["--testharness-worker"])
{
    return await RenderWorker.RunTestharnessAsync(Width, Height);
}

if (args is ["--testharness", var harnessFolder, var harnessResults, var harnessBaseline, .. var directories])
{
    return await Testharness.RunAsync(harnessFolder, harnessResults, harnessBaseline, directories, Width, Height, TimeSpan.FromSeconds(10), budget,
        gateOptions);
}

if (args is [("--acid1" or "--acid2") and var acidMode, var acidFolder, var acidResults, var acidScreenshots, .. var acidBaseline]
    && acidBaseline.Length <= 1)
{
    return await Acid.RunAsync(acidMode == "--acid1" ? AcidTest.Acid1 : AcidTest.Acid2, acidFolder, acidResults, acidScreenshots, Width, Height,
        TimeSpan.FromSeconds(30), acidBaseline.Length == 1 ? acidBaseline[0] : "-", gateOptions);
}

if (args is ["--acid3", var acid3Folder, var acid3Results, var acid3Screenshots, .. var acid3Baseline] && acid3Baseline.Length <= 1)
{
    return await Acid3.RunAsync(acid3Folder, acid3Results, acid3Screenshots, Width, Height,
        acid3Baseline.Length == 1 ? acid3Baseline[0] : "-", gateOptions);
}

if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Conformance.Wpt <wpt folder> <results folder> <baseline file> [directory prefix...]");
    Console.Error.WriteLine("   or: ManagedWebEngine.Conformance.Wpt --testharness <wpt folder> <results folder> <baseline file> [directory prefix...]");
    Console.Error.WriteLine("   or: ManagedWebEngine.Conformance.Wpt --acid1 <acid1 folder> <results folder> <screenshots folder> [baseline file]");
    Console.Error.WriteLine("   or: ManagedWebEngine.Conformance.Wpt --acid2 <acid2 folder> <results folder> <screenshots folder> [baseline file]");
    Console.Error.WriteLine("   or: ManagedWebEngine.Conformance.Wpt --acid3 <acid3 folder> <results folder> <screenshots folder> [baseline file]");
    return 2;
}

var renderTimeout = TimeSpan.FromSeconds(5);
string[] testExtensions = [".html", ".htm", ".xht", ".xhtml"];

var (wptFolder, resultsFolder, baselineFile) = (Path.GetFullPath(args[0]), args[1], args[2]);
var prefixes = args[3..];
Directory.CreateDirectory(resultsFolder);
var renderFolder = Directory.CreateTempSubdirectory("mwe-wpt-").FullName;
using var server = new StaticFileServer(wptFolder);
var stopwatch = Stopwatch.StartNew();
var workers = System.Threading.Channels.Channel.CreateUnbounded<RenderWorker>();
for (var i = 0; i < Environment.ProcessorCount; i++)
{
    workers.Writer.TryWrite(new RenderWorker(renderFolder, renderTimeout));
}

var pages = new ConcurrentDictionary<string, ReftestPage>(StringComparer.Ordinal);
var renders = new ConcurrentDictionary<string, Lazy<Task<Rendering>>>(StringComparer.Ordinal);

// The vendored test directories (README): css/, the JavaScript directories, the canvas subset, html/semantics (with dialog
// and popovers, #1236), inert (#1236), shadow-dom (#1243), the observers (#1245) and the inline SVG reftests of svg/ (#1267),
// whose reftests run here too.
string[] testDirectories = ["css", "dom/nodes", "dom/events", "html/dom", "html/canvas", "html/semantics", "inert", "shadow-dom",
    "intersection-observer", "resize-observer", "svg"];
var tests = testDirectories
    .Select(directory => Path.Combine(wptFolder, directory))
    .Where(Directory.Exists)
    .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
    .Where(path => testExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
    .Select(path => Path.GetRelativePath(wptFolder, path).Replace('\\', '/'))
    .Where(relative => !WptFiles.IsSupportFile(relative) && !WptFiles.IsLeftOut(relative))
    .Where(relative => prefixes.Length == 0 || prefixes.Any(prefix => relative.StartsWith(prefix, StringComparison.Ordinal)))
    .Where(gateOptions.Runs)
    .Where(relative => Load(server.BaseUrl + relative) is { IsReftest: true })
    .Order(StringComparer.Ordinal)
    .ToList();
var leftOutJavaScript = File.Exists(Path.Combine(wptFolder, "needs-javascript.txt"))
    ? File.ReadLines(Path.Combine(wptFolder, "needs-javascript.txt")).Count(line => line.Length > 0)
    : 0;

var done = 0;
var outcomes = new ConcurrentDictionary<string, (string Result, string Note)>(StringComparer.Ordinal);
var notReached = new ConcurrentBag<string>();
await Parallel.ForEachAsync(tests, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (test, _) =>
{
    if (budget is { } limit && stopwatch.Elapsed >= limit)
    {
        notReached.Add(test);
        return;
    }

    var url = server.BaseUrl + test;
    var needed = Closure(url);
    var failed = new List<(string Url, Rendering Rendering)>();
    foreach (var page in needed)
    {
        var rendering = await Render(page);
        if (rendering.Png is null)
        {
            failed.Add((page, rendering));
        }
    }

    if (failed.Count > 0)
    {
        var (page, rendering) = failed[0];
        outcomes[test] = (rendering.TimedOut ? "timeout" : "fail", $"{page[server.BaseUrl.Length..]}: {rendering.Error}");
        return;
    }

    try
    {
        var passes = ReftestJudge.Passes(url, Load, Resolve,
            (a, b) => PixelCompare.ComparePng(Render(a).Result.Png!, Render(b).Result.Png!));
        outcomes[test] = passes ? ("pass", string.Empty) : ("fail", string.Empty);
    }
    catch (Exception exception)
    {
        outcomes[test] = ("fail", $"exception: {exception.GetType().Name}: {exception.Message}");
    }

    if (Interlocked.Increment(ref done) % 500 == 0)
    {
        Console.WriteLine($"{done} of {tests.Count} tests, {stopwatch.Elapsed.TotalSeconds:0} s");
    }
});

while (workers.Reader.TryRead(out var worker))
{
    worker.Dispose();
}

Directory.Delete(renderFolder, recursive: true);
var reached = tests.Where(outcomes.ContainsKey).ToList();

var results = new StringBuilder("test\tresult\tnote\n");
var resultPerTest = new Dictionary<string, string>(StringComparer.Ordinal);
var perDirectory = new SortedDictionary<string, (int Passed, int Failed)>(StringComparer.Ordinal);
int passed = 0, timedOut = 0;
foreach (var test in reached)
{
    var (result, note) = outcomes[test];
    resultPerTest[test] = result;
    results.Append(test).Append('\t').Append(result).Append('\t').Append(note.ReplaceLineEndings(" ").Replace('\t', ' ')).Append('\n');
    var directory = WptFiles.Area(test);
    var counts = perDirectory.GetValueOrDefault(directory);
    if (result == "pass")
    {
        passed++;
        perDirectory[directory] = counts with { Passed = counts.Passed + 1 };
    }
    else
    {
        timedOut += result == "timeout" ? 1 : 0;
        perDirectory[directory] = counts with { Failed = counts.Failed + 1 };
    }
}

var run = reached.Count;
var percent = run == 0 ? 0 : 100.0 * passed / run;
var baseline = File.Exists(baselineFile) && int.TryParse(File.ReadAllText(baselineFile).Trim().Split(" of ")[0], CultureInfo.InvariantCulture, out var b) ? b : (int?)null;
var change = baseline switch
{
    _ when !notReached.IsEmpty => WptBudget.NotComparedNote(notReached.Count),
    _ when gateOptions.Only is not null => "not compared with a baseline (only the tests of the --only list ran)",
    null when baselineFile == "-" => "not compared with a baseline (only some directories ran)",
    null => "no baseline",
    var value when passed == value => $"no change against the baseline ({value} passed)",
    var value => $"{passed - value:+#;-#} against the baseline ({value} passed)",
};

var table = new StringBuilder("| Directory | Passed | Failed | % |\n|---|---:|---:|---:|\n");
foreach (var (directory, counts) in perDirectory)
{
    var total = counts.Passed + counts.Failed;
    table.Append(CultureInfo.InvariantCulture,
        $"| {directory} | {counts.Passed} | {counts.Failed} | {(100.0 * counts.Passed / total).ToString("0.0", CultureInfo.InvariantCulture)} |\n");
}

table.Append(CultureInfo.InvariantCulture,
    $"| **Total** | {passed} | {run - passed} | {percent.ToString("0.0", CultureInfo.InvariantCulture)} |\n");

var seconds = stopwatch.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);
var section = new StringBuilder()
    .Append("## WPT reftests\n\n")
    .Append(CultureInfo.InvariantCulture, $"WPT reftests: {passed} of {run} passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
    .Append(table)
    .Append('\n')
    .Append(prefixes.Length == 0 ? "" : "Ran only the reftests of " + string.Join(", ", prefixes.Select(prefix => $"`{prefix}`")) + ". ")
    .Append(CultureInfo.InvariantCulture, $"Rendered at {Width}x{Height}, scale 1, embedded fonts, in {seconds} s. ")
    .Append(CultureInfo.InvariantCulture, $"Timed out (more than {renderTimeout.TotalSeconds:0} s per page, counted as failed): {timedOut}. ")
    .Append(CultureInfo.InvariantCulture, $"JavaScript tests still left out (`needs-javascript.txt`, not counted here or in the testharness numbers): {leftOutJavaScript}. ")
    .Append("Failing conformance tests do not fail the run. Per test: `wpt/results.tsv`, per directory: `wpt/per-dir.md`.\n")
    .Append(budget is { } given ? WptBudget.NotReachedSection(notReached.ToList(), given) : string.Empty);

var (gateSection, exitCode) = BaselineGate.Finish(gateOptions, baselineFile, resultsFolder, resultPerTest,
    test => prefixes.Length == 0 || prefixes.Any(prefix => test.StartsWith(prefix, StringComparison.Ordinal)),
    complete: prefixes.Length == 0 && gateOptions.Only is null && notReached.IsEmpty, passed, run);
section.Append(gateSection.Length == 0 ? string.Empty : "\n" + gateSection);
File.WriteAllText(Path.Combine(resultsFolder, "results.tsv"), results.ToString());
File.WriteAllText(Path.Combine(resultsFolder, "per-dir.md"), table.ToString());
File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
Console.WriteLine($"WPT reftests: {passed} of {run} passed, {timedOut} timed out, {notReached.Count} not reached within the budget, {leftOutJavaScript} JavaScript tests left out, {seconds} s");
return exitCode;

ReftestPage Load(string url) => pages.GetOrAdd(url, key =>
{
    var path = Path.Combine(wptFolder, Uri.UnescapeDataString(new Uri(key).AbsolutePath).TrimStart('/'));
    return File.Exists(path) ? ReftestPage.Parse(File.ReadAllText(path)) : new ReftestPage([], [], NeedsJavaScript: false);
});

static string Resolve(string pageUrl, string href) => new Uri(new Uri(pageUrl), href).GetLeftPart(UriPartial.Query);

// The page and every reference it reaches through its chain.
List<string> Closure(string url)
{
    var seen = new List<string>();
    var stack = new Stack<string>([url]);
    while (stack.TryPop(out var current))
    {
        if (seen.Contains(current))
        {
            continue;
        }

        seen.Add(current);
        foreach (var link in Load(current).References)
        {
            stack.Push(Resolve(current, link.Href));
        }
    }

    return seen;
}

Task<Rendering> Render(string url) => renders.GetOrAdd(url, key => new Lazy<Task<Rendering>>(() => RenderNow(key))).Value;

async Task<Rendering> RenderNow(string url)
{
    var worker = await workers.Reader.ReadAsync();
    try
    {
        return await worker.RenderAsync(url);
    }
    finally
    {
        workers.Writer.TryWrite(worker);
    }
}
