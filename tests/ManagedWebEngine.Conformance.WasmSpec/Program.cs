using System.Diagnostics;
using ManagedWebEngine.Conformance.WasmSpec;
using ManagedWebEngine.Wasm.Compiler;

// Runs the WebAssembly spec test suite (every .wast file) against IWasmEngine (the own compiler) and writes the results;
// never fails on a failing assertion. Usage: ManagedWebEngine.Conformance.WasmSpec <suite folder> <results folder> <baseline file> [path prefix]
// The optional prefix (for example "core/simd_") runs only the files below it, for a quick look while working.
if (args.Length is not (3 or 4))
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Conformance.WasmSpec <suite folder> <results folder> <baseline file> [path prefix]");
    return 2;
}

var (suiteFolder, resultsFolder, baselineFile) = (args[0], args[1], args[2]);
var prefix = args.Length == 4 ? args[3] : string.Empty;
Directory.CreateDirectory(resultsFolder);
var runner = new WastRunner(new WasmCompilerEngine(), TimeSpan.FromSeconds(10));

var files = Directory.EnumerateFiles(suiteFolder, "*.wast", SearchOption.AllDirectories)
    .Select(path => Path.GetRelativePath(suiteFolder, path).Replace('\\', '/'))
    .Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
    .Order(StringComparer.Ordinal)
    .ToArray();

var results = new FileResult[files.Length];
var next = -1;
var clock = Stopwatch.StartNew();
var workers = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() =>
{
    int index;
    while ((index = Interlocked.Increment(ref next)) < files.Length)
    {
        var file = files[index];
        try
        {
            var outcome = runner.Run(File.ReadAllText(Path.Combine(suiteFolder, file)));
            results[index] = new FileResult(file, Features.Of(file), outcome.Passed, outcome.Total, outcome.TextFormatOnly, outcome.Note);
        }
        catch (Exception exception)
        {
            results[index] = new FileResult(file, Features.Of(file), 0, 0, 0, $"runner exception: {exception.GetType().Name}: {exception.Message}");
        }
    }
}, WastRunner.StackSize)).ToArray();
foreach (var worker in workers)
{
    worker.Start();
}

foreach (var worker in workers)
{
    worker.Join();
}

clock.Stop();

var baseline = File.Exists(baselineFile) ? Report.ParseBaseline(File.ReadAllText(baselineFile)) : null;
File.WriteAllText(Path.Combine(resultsFolder, "results.tsv"), Report.ResultsTsv(results));
File.WriteAllText(Path.Combine(resultsFolder, "per-dir.md"), Report.FeatureTable(results));
File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), Report.Section(results, baseline, prefix, clock.Elapsed, Environment.ProcessorCount));
Console.WriteLine($"{Report.Line(results.Sum(r => r.Passed), results.Sum(r => r.Total))}, {clock.Elapsed.TotalMinutes:0.0} min");
return 0;
