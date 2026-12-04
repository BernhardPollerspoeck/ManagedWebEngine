using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagedWebEngine.Benchmarks.Speedometer;
using ManagedWebEngine.Conformance.Wpt;

// Speedometer 3 in ManagedWebEngine and in Playwright's Chromium.
// Usage: <speedometer-folder> <results-folder> [--total-minutes 40] [--workload-seconds 180]
//        --engine-worker <url> <workload>   (the child process of one ManagedWebEngine workload)
if (args is ["--engine-worker", var workerUrl, var workerWorkload])
{
    return await EngineRunner.RunWorkerAsync(workerUrl, workerWorkload);
}

var positional = new List<string>();
var totalLimit = TimeSpan.FromMinutes(40);
var workloadTimeout = TimeSpan.FromSeconds(180);
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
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

if (positional.Count != 2)
{
    Console.Error.WriteLine("Usage: <speedometer-folder> <results-folder> [--total-minutes 40] [--workload-seconds 180]");
    return 2;
}

var folder = Path.GetFullPath(positional[0]);
var resultsFolder = positional[1];
Directory.CreateDirectory(resultsFolder);
var workloads = Workloads.DefaultSuites(folder);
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
        ? await EngineRunner.RunAsync(server.BaseUrl, workload, timeout)
        : NotRun(workload, "total time limit reached");
    engineResults.Add(result);
    Console.WriteLine($"ManagedWebEngine {workload}: {Describe(result)}");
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
    DurationSeconds = Math.Round(total.Elapsed.TotalSeconds, 1),
    ManagedWebEngine = new { Score = engineScore, Workloads = engineResults },
    Chromium = new { Version = chromiumVersion, NotAvailable = chromiumError, Score = chromiumScore, Workloads = chromiumResults },
    Ratio = new { Workloads = common.Count, ManagedWebEngine = commonEngine, Chromium = commonChromium, Value = ratio },
};
var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
await File.WriteAllTextAsync(Path.Combine(resultsFolder, "results.json"), JsonSerializer.Serialize(json, options));

var passed = engineResults.Count(r => r.Status == WorkloadStatus.Passed);
var summary = new StringBuilder("## Speedometer 3\n\n")
    .Append(CultureInfo.InvariantCulture, $"ManagedWebEngine: **{Number(engineScore)}** ({passed} of {workloads.Count} workloads passed). ")
    .Append(chromium is null
        ? $"Chromium: not run ({chromiumError}). "
        : $"Chromium {chromiumVersion}: **{Number(chromiumScore)}** ({chromiumResults.Count(r => r.Status == WorkloadStatus.Passed)} of {workloads.Count} workloads passed). ")
    .Append(ratio is { } value
        ? $"Ratio ManagedWebEngine / Chromium on the {common.Count} workloads both passed: **{value.ToString("0.0000", CultureInfo.InvariantCulture)}** ({Number(commonEngine)} against {Number(commonChromium)}).\n\n"
        : "Ratio: none (no workload passed in both).\n\n")
    .Append("| Workload | ManagedWebEngine | ms | s | Chromium | ms | s | First error / reason |\n")
    .Append("|---|---|---:|---:|---|---:|---:|---|\n");
foreach (var workload in workloads)
{
    var ours = engineResults.First(r => r.Workload == workload);
    var theirs = chromiumResults.FirstOrDefault(r => r.Workload == workload);
    var reason = ours.Reason ?? (theirs?.Reason is { } chromiumReason ? "Chromium: " + chromiumReason : "");
    summary.Append(CultureInfo.InvariantCulture,
        $"| {workload} | {Status(ours)} | {Ms(ours)} | {Seconds(ours)} | {(theirs is null ? "-" : Status(theirs))} | {(theirs is null ? "" : Ms(theirs))} | {(theirs is null ? "" : Seconds(theirs))} | {Cell(reason)} |\n");
}

summary.Append('\n')
    .Append(CultureInfo.InvariantCulture, $"Speedometer 3.1 (`tests/data/speedometer`), its {workloads.Count} default workloads, each in a fresh page with one iteration ")
    .Append("(`index.html?startAutomatically&iterationCount=1&suite=<workload>`), served from a local server without network access. ")
    .Append("ms: Speedometer's own time of the workload; s: the wall time of the page run. ")
    .Append("Score: Speedometer's formula, 1000 / geometric mean of the workload times, over the workloads that passed. ")
    .Append(CultureInfo.InvariantCulture, $"Per-workload timeout {workloadTimeout.TotalSeconds:0} s, total limit {totalLimit.TotalMinutes:0} min, took {total.Elapsed.TotalMinutes:0.0} min ({date}). ")
    .Append("It never changes the exit code. All numbers: `speedometer/results.json`.\n");
await File.WriteAllTextAsync(Path.Combine(resultsFolder, "summary.md"), summary.ToString());
Console.WriteLine($"Speedometer 3: ManagedWebEngine {Number(engineScore)} ({passed} of {workloads.Count} workloads), Chromium {Number(chromiumScore)}, ratio {(ratio is { } r2 ? r2.ToString("0.0000", CultureInfo.InvariantCulture) : "none")}");
return 0;

static string Number(double? value) => value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "none";

static string Status(WorkloadResult result) => result.Status switch
{
    WorkloadStatus.Passed => "passed",
    WorkloadStatus.Failed => "failed",
    WorkloadStatus.TimedOut => "timed out",
    _ => "not run",
};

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
