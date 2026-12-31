using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ManagedWebEngine.Benchmarks.Speedometer;
using ManagedWebEngine.Conformance.Gate;
using ManagedWebEngine.Conformance.Wpt;

// Speedometer 3 in ManagedWebEngine and in Playwright's Chromium.
// Usage: <speedometer-folder> <results-folder> [--total-minutes 45] [--workload-seconds 120]
//        [--gate] [--update-baseline] [--baseline <file>]   (the baseline of the workloads that finish, #1500)
//        [--workload <name>]... [--script-timeout <seconds>|off] [--step-log <seconds>] [--trace]   (profiling, #1476)
//        [--engine jint|il]                 the engine's script engine (#1583): Jint (the default) or the own engine Script.IL
//        [--steps]                          the engine's finished step parts of each workload into results.json (#1583)
//        --compare-engines <jint-results-folder> <il-results-folder> <markdown-file>
//                                           the times of the steps both engines finished, from both results.json (#1583)
//        --engine-worker <url> <workload> <seconds> [--script-timeout <s>|off] [--step-log <file> <seconds>] [--engine jint|il] [--steps]
//                                           (the child process of one ManagedWebEngine workload)
const string usage = "Usage: <speedometer-folder> <results-folder> [--total-minutes 45] [--workload-seconds 120] "
    + "[--gate] [--update-baseline] [--baseline <file>] [--workload <name>]... [--script-timeout <seconds>|off] [--step-log <seconds>] [--trace] [--engine jint|il] [--steps]\n"
    + "   or: --compare-engines <jint-results-folder> <il-results-folder> <markdown-file>";
if (args is ["--compare-engines", var jintFolder, var ilFolder, var comparisonFile])
{
    var comparisons = EngineComparison.CompareFolders(jintFolder, ilFolder);
    await File.WriteAllTextAsync(comparisonFile, EngineComparison.Section(comparisons));
    Console.WriteLine($"Speedometer 3, Jint and Script.IL: {comparisons.Sum(c => c.Both.Count)} steps both finished, " +
        $"{comparisons.Sum(c => c.OnlyJint.Count)} only Jint, {comparisons.Sum(c => c.OnlyIl.Count)} only Script.IL");
    return 0;
}

if (args is ["--engine-worker", var workerUrl, var workerWorkload, var workerSeconds, .. var workerOptions])
{
    string? workerScriptTimeout = null;
    StepLogOptions? workerStepLog = null;
    var workerOwnEngine = false;
    var workerSteps = false;
    for (var i = 0; i < workerOptions.Length; i++)
    {
        switch (workerOptions[i])
        {
            case "--engine" when i + 1 < workerOptions.Length:
                workerOwnEngine = EngineRunOptions.ParseEngine(workerOptions[++i]) ?? throw new ArgumentException($"Unknown engine '{workerOptions[i]}'");
                break;
            case "--steps":
                workerSteps = true;
                break;
            case "--script-timeout" when i + 1 < workerOptions.Length:
                workerScriptTimeout = workerOptions[++i];
                break;
            case "--step-log" when i + 2 < workerOptions.Length:
                workerStepLog = new StepLogOptions(workerOptions[i + 1], double.Parse(workerOptions[i + 2], CultureInfo.InvariantCulture));
                i += 2;
                break;
        }
    }

    return await EngineRunner.RunWorkerAsync(workerUrl, workerWorkload,
        TimeSpan.FromSeconds(double.Parse(workerSeconds, CultureInfo.InvariantCulture)), workerScriptTimeout, workerStepLog, workerOwnEngine, workerSteps);
}

var positional = new List<string>();
var totalLimit = TimeSpan.FromMinutes(45);
var workloadTimeout = TimeSpan.FromSeconds(120);
var onlyWorkloads = new List<string>();
string? scriptTimeout = null;
double? stepLogSeconds = null;
var trace = false;
var ownEngine = false;
var steps = false;
var gate = false;
var updateBaseline = false;
var baselineFile = "tests/ManagedWebEngine.Benchmarks.Speedometer/baseline.txt";
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--workload" when i + 1 < args.Length:
            onlyWorkloads.Add(args[++i]);
            break;
        case "--script-timeout" when i + 1 < args.Length:
            scriptTimeout = args[++i];
            break;
        case "--step-log" when i + 1 < args.Length:
            stepLogSeconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--engine" when i + 1 < args.Length:
            if (EngineRunOptions.ParseEngine(args[++i]) is not { } own)
            {
                Console.Error.WriteLine($"Unknown engine '{args[i]}': use jint or il.");
                return 2;
            }

            ownEngine = own;
            break;
        case "--steps":
            steps = true;
            break;
        case "--gate":
            gate = true;
            break;
        case "--update-baseline":
            updateBaseline = true;
            break;
        case "--baseline" when i + 1 < args.Length:
            baselineFile = args[++i];
            break;
        case "--trace":
            trace = true;
            break;
        case "--total-minutes" when i + 1 < args.Length:
            totalLimit = TimeSpan.FromMinutes(double.Parse(args[++i], CultureInfo.InvariantCulture));
            break;
        case "--workload-seconds" when i + 1 < args.Length:
            workloadTimeout = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture));
            break;
        default:
            positional.Add(args[i]);
            break;
    }
}

if (positional.Count != 2 || stepLogSeconds is <= 0)
{
    Console.Error.WriteLine(usage);
    return 2;
}

try
{
    Workloads.ScriptLimits(scriptTimeout);
}
catch (FormatException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}

var folder = Path.GetFullPath(positional[0]);
var resultsFolder = positional[1];
Directory.CreateDirectory(resultsFolder);
// The workloads that finish in the engine (#1500); a missing list fails the gate, as in the conformance runners.
var baseline = TestList.Read(baselineFile);
var workloads = Workloads.DefaultSuites(folder);
if (onlyWorkloads.FirstOrDefault(name => !workloads.Contains(name)) is { } unknown)
{
    Console.Error.WriteLine($"Unknown workload '{unknown}'; the default workloads: {string.Join(", ", workloads)}");
    return 2;
}

if (onlyWorkloads.Count > 0)
{
    workloads = workloads.Where(onlyWorkloads.Contains).ToList();
}

// The profiling outputs of #1476 per workload, next to results.json: <workload>.nettrace and <workload>.steps.tsv.
EngineRunOptions EngineOptions(string workload) => new(scriptTimeout,
    trace ? Path.Combine(resultsFolder, workload + ".nettrace") : null,
    stepLogSeconds is { } seconds ? new StepLogOptions(Path.Combine(resultsFolder, workload + ".steps.tsv"), seconds) : null, ownEngine, steps);
// The name of the engine in the summary: the run on the own engine (#1583) has a heading of its own, so report.md can hold both.
var engineName = ownEngine ? "ManagedWebEngine (Script.IL)" : "ManagedWebEngine";
using var server = new StaticFileServer(folder);
var total = Stopwatch.StartNew();

// The time left of the total limit decides each workload's timeout; once it is spent, the rest is not run. Chromium runs
// first: it takes a few minutes at most, the rest of the limit is ManagedWebEngine's.
TimeSpan? TimeoutLeft()
{
    var left = totalLimit - total.Elapsed;
    return left < TimeSpan.FromSeconds(5) ? null : (left < workloadTimeout ? left : workloadTimeout);
}

WorkloadResult NotRun(string workload, string reason) => new(workload, WorkloadStatus.NotRun, null, 0, reason);

var chromiumResults = new List<WorkloadResult>();
var (chromium, chromiumError) = await ChromiumRunner.TryStartAsync();
string? chromiumVersion = null;
if (chromium is not null)
{
    await using (chromium)
    {
        chromiumVersion = chromium.Version;
        foreach (var workload in workloads)
        {
            var result = TimeoutLeft() is { } timeout
                ? await chromium.RunAsync(server.BaseUrl, workload, timeout)
                : NotRun(workload, "total time limit reached");
            chromiumResults.Add(result);
            Console.WriteLine($"Chromium {workload}: {Describe(result)}");
        }
    }
}
else
{
    Console.WriteLine($"Chromium not available: {chromiumError}");
}

var engineResults = new List<WorkloadResult>();
foreach (var workload in workloads)
{
    var result = TimeoutLeft() is { } timeout
        ? await EngineRunner.RunAsync(server.BaseUrl, workload, timeout, EngineOptions(workload))
        : NotRun(workload, "total time limit reached");
    if (gate && baseline is not null)
    {
        // One repetition of a workload of the baseline that did not pass guards against a random timeout.
        result = await SpeedometerGate.RunWithRetryAsync(result, baseline, async () =>
        {
            Console.WriteLine($"ManagedWebEngine {workload}: {Describe(result)}; it is in the baseline, running it once more");
            return TimeoutLeft() is { } retryTimeout
                ? await EngineRunner.RunAsync(server.BaseUrl, workload, retryTimeout, EngineOptions(workload))
                : null;
        });
    }

    engineResults.Add(result);
    Console.WriteLine($"{engineName} {workload}: {Describe(result)}");
}

// Scores: Speedometer's formula over the workloads that passed. The ratio compares both browsers on the workloads that
// passed in both, so a workload ManagedWebEngine cannot run yet does not skew it.
var engineScore = Workloads.Score(engineResults.Where(r => r.Status == WorkloadStatus.Passed).Select(r => r.TotalMs!.Value));
var chromiumScore = Workloads.Score(chromiumResults.Where(r => r.Status == WorkloadStatus.Passed).Select(r => r.TotalMs!.Value));
var common = engineResults.Where(r => r.Status == WorkloadStatus.Passed)
    .Select(r => (Engine: r, Chromium: chromiumResults.FirstOrDefault(c => c.Workload == r.Workload && c.Status == WorkloadStatus.Passed)))
    .Where(pair => pair.Chromium is not null)
    .ToList();
var commonEngine = Workloads.Score(common.Select(pair => pair.Engine.TotalMs!.Value));
var commonChromium = Workloads.Score(common.Select(pair => pair.Chromium!.TotalMs!.Value));
double? ratio = commonEngine is { } e && commonChromium is { } c ? e / c : null;
var date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

var json = new
{
    Speedometer = "3.1",
    Date = date,
    Iterations = 1,
    TotalLimitMinutes = totalLimit.TotalMinutes,
    WorkloadTimeoutSeconds = workloadTimeout.TotalSeconds,
    ScriptTimeout = scriptTimeout ?? "default",
    ScriptEngine = ownEngine ? "Script.IL" : "Jint",
    Trace = trace,
    StepLogSeconds = stepLogSeconds,
    DurationSeconds = Math.Round(total.Elapsed.TotalSeconds, 1),
    ManagedWebEngine = new { Score = engineScore, Workloads = engineResults },
    Chromium = new { Version = chromiumVersion, NotAvailable = chromiumError, Score = chromiumScore, Workloads = chromiumResults },
    Ratio = new { Workloads = common.Count, ManagedWebEngine = commonEngine, Chromium = commonChromium, Value = ratio },
};
await File.WriteAllTextAsync(Path.Combine(resultsFolder, "results.json"), JsonSerializer.Serialize(json, EngineComparison.ResultsJsonOptions));


// The gate and the baseline's update (#1500): only the passed workloads count, never their times or the score.
var exitCode = 0;
var gateSection = "";
var baselineDisplay = baselineFile.Replace('\\', '/');
if (gate)
{
    if (baseline is null)
    {
        gateSection = $"\n### Gate\n\nNo list of the workloads that finish (`{baselineDisplay}`); write it with `--update-baseline`. The gate fails.\n";
        Console.WriteLine($"Gate: no baseline ({baselineFile}), the gate fails");
        exitCode = GateOptions.RegressionExitCode;
    }
    else
    {
        var covered = onlyWorkloads.Count == 0 ? _ => true : (Func<string, bool>)onlyWorkloads.Contains;
        var comparison = SpeedometerGate.Compare(baseline, engineResults, covered);
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "regressions.txt"), string.Concat(comparison.Regressions.Select(r => r.Test + "\n")));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "newly-passed.txt"), string.Concat(comparison.NewlyPassed.Select(w => w + "\n")));
        gateSection = SpeedometerGate.Section(baselineDisplay, comparison, engineResults);
        Console.WriteLine($"Gate: {comparison.Regressions.Count} regressions, {comparison.NewlyPassed.Count} newly passed");
        if (comparison.Regressions.Count > 0)
        {
            exitCode = GateOptions.RegressionExitCode;
        }
    }
}

if (updateBaseline)
{
    if (onlyWorkloads.Count > 0 || engineResults.Any(r => r.Status == WorkloadStatus.NotRun))
    {
        Console.Error.WriteLine("--update-baseline: not written, the run did not run every workload (--workload or the time limit).");
        exitCode = exitCode == 0 ? 2 : exitCode;
    }
    else
    {
        TestList.Write(baselineFile, engineResults.Where(r => r.Status == WorkloadStatus.Passed).Select(r => r.Workload));
        Console.WriteLine($"Baseline updated: {baselineFile}");
    }
}

var passed = engineResults.Count(r => r.Status == WorkloadStatus.Passed);
var summary = new StringBuilder(ownEngine ? "## Speedometer 3 (Script.IL)\n\n" : "## Speedometer 3\n\n")
    .Append(CultureInfo.InvariantCulture, $"{engineName}: **{Number(engineScore)}** ({passed} of {workloads.Count} workloads passed). ")
    .Append(chromium is null
        ? $"Chromium: not run ({chromiumError}). "
        : $"Chromium {chromiumVersion}: **{Number(chromiumScore)}** ({chromiumResults.Count(r => r.Status == WorkloadStatus.Passed)} of {workloads.Count} workloads passed). ")
    .Append(ratio is { } value
        ? $"Ratio ManagedWebEngine / Chromium on the {common.Count} workloads both passed: **{value.ToString("0.0000", CultureInfo.InvariantCulture)}** ({Number(commonEngine)} against {Number(commonChromium)}).\n\n"
        : "Ratio: none (no workload passed in both).\n\n")
    .Append(CultureInfo.InvariantCulture, $"| Workload | {engineName} | ms | s | Chromium | ms | s | First error / reason |\n")
    .Append("|---|---|---:|---:|---|---:|---:|---|\n");
foreach (var workload in workloads)
{
    var ours = engineResults.First(r => r.Workload == workload);
    var theirs = chromiumResults.FirstOrDefault(r => r.Workload == workload);
    var reason = ours.Reason ?? (theirs?.Reason is { } chromiumReason ? "Chromium: " + chromiumReason : "");
    summary.Append(CultureInfo.InvariantCulture,
        $"| {workload} | {Status(ours)} | {Ms(ours)} | {Seconds(ours)} | {(theirs is null ? "-" : Status(theirs))} | {(theirs is null ? "" : Ms(theirs))} | {(theirs is null ? "" : Seconds(theirs))} | {Cell(reason)} |\n");
}

// The comparison per step: Speedometer's time of each step part in both browsers, where either has one.
var stepRows = workloads.SelectMany(workload =>
{
    var ours = engineResults.First(r => r.Workload == workload).Steps;
    var theirs = chromiumResults.FirstOrDefault(r => r.Workload == workload)?.Steps ?? [];
    return ours.Select(s => s.Key).Union(theirs.Select(s => s.Key)).Select(step =>
        $"| {workload} | {step} | {StepMs(ours, step)} | {StepMs(theirs, step)} |\n");
}).ToList();
if (stepRows.Count > 0)
{
    summary.Append(CultureInfo.InvariantCulture, $"\n| Workload | Step | {engineName} ms | Chromium ms |\n|---|---|---:|---:|\n");
    stepRows.ForEach(row => summary.Append(row));
}

summary.Append('\n')
    .Append(CultureInfo.InvariantCulture, $"Speedometer 3.1 (`tests/data/speedometer`), its {workloads.Count} default workloads, each in a fresh page with one iteration ")
    .Append("(`index.html?startAutomatically&iterationCount=1&suite=<workload>`), served from a local server without network access. ")
    .Append("ms: Speedometer's own time of the workload; s: the wall time of the page run. ")
    .Append("Score: Speedometer's formula, 1000 / geometric mean of the workload times, over the workloads that passed. ")
    .Append(CultureInfo.InvariantCulture, $"Per-workload timeout {workloadTimeout.TotalSeconds:0} s, total limit {totalLimit.TotalMinutes:0} min, took {total.Elapsed.TotalMinutes:0.0} min ({date}). ")
    .Append(gate ? "Only with `--gate` does it change the exit code (3): a workload of the baseline that does not pass. " : "It never changes the exit code. ")
    .Append("All numbers: `speedometer/results.json`.\n")
    .Append(gateSection);
await File.WriteAllTextAsync(Path.Combine(resultsFolder, "summary.md"), summary.ToString());
Console.WriteLine($"Speedometer 3: {engineName} {Number(engineScore)} ({passed} of {workloads.Count} workloads), Chromium {Number(chromiumScore)}, ratio {(ratio is { } r2 ? r2.ToString("0.0000", CultureInfo.InvariantCulture) : "none")}");
return exitCode;

static string Number(double? value) => value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "none";

static string Status(WorkloadResult result) => SpeedometerGate.StatusText(result.Status);

static string StepMs(IReadOnlyList<KeyValuePair<string, double>> steps, string step) =>
    steps.FirstOrDefault(s => s.Key == step) is { Key: not null } found ? found.Value.ToString("0.0", CultureInfo.InvariantCulture) : "";

static string Ms(WorkloadResult result) => result.TotalMs?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";

static string Seconds(WorkloadResult result) =>
    result.Status == WorkloadStatus.NotRun ? "" : result.WallSeconds.ToString("0.0", CultureInfo.InvariantCulture);

static string Cell(string text)
{
    var cell = text.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
    return cell.Length > 200 ? cell[..200] + "…" : cell;
}

static string Describe(WorkloadResult result) =>
    $"{Status(result)}{(result.TotalMs is { } ms ? $" {ms.ToString("0.0", CultureInfo.InvariantCulture)} ms" : "")}" +
    $" in {result.WallSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s{(result.Reason is null ? "" : $" ({result.Reason})")}";
