using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;
using ManagedWebEngine.Conformance.Test262;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;

// Runs test262 (test/language and test/built-ins) against IScriptEngine (Jint) and writes the results; never fails on a
// failing test. Usage: ManagedWebEngine.Conformance.Test262 <test262 folder> <results folder> <baseline file> [path prefix]
// The optional prefix (for example "built-ins/Array/") runs only the tests below it, for a quick look while working.
// With --parser first, it runs the parse-only mode of the own parser instead (ParserConformance, #1390).
// With --engine il (before the folders) it runs against the own engine Script.IL (#1391) with its own skip list; the default
// is --engine jint. With --intl402 after it, it runs test/intl402 instead (the own engine's Intl row, #1410); every other
// run leaves test/intl402 out.
// Anywhere in the arguments (#1499): --gate compares each test with the baseline's list of passed tests (<baseline>-passed.txt)
// and exits with 3 on a regression; --update-baseline writes that list and the count line; --only <file> runs only the listed tests.
(var gateOptions, args) = GateOptions.Take(args);
var parserMode = args.Length > 0 && args[0] == "--parser";
if (parserMode)
{
    args = args[1..];
}

var engineName = "jint";
if (args.Length > 1 && args[0] == "--engine")
{
    engineName = args[1];
    args = args[2..];
}

var intl402 = args.Length > 0 && args[0] == "--intl402";
if (intl402)
{
    args = args[1..];
}

if (engineName is not ("jint" or "il"))
{
    Console.Error.WriteLine($"Unknown engine '{engineName}': use jint or il.");
    return 2;
}

if (args.Length is not (3 or 4))
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Conformance.Test262 [--parser] [--engine jint|il] <test262 folder> <results folder> <baseline file> [path prefix]");
    return 2;
}

var (dataFolder, resultsFolder, baselineFile) = (args[0], args[1], args[2]);
var prefix = args.Length == 4 ? args[3] : string.Empty;
var testFolder = Path.Combine(dataFolder, "test");
Directory.CreateDirectory(resultsFolder);
IScriptEngine engine = engineName == "il" ? new ILScriptEngine() : new JintScriptEngine();
var runner = new Test262Runner(engine, Path.Combine(dataFolder, "harness"), FeatureSkipList.For(engineName), sharedMemory: engineName == "il");
var ownEngine = engineName == "il";

var tests = Directory.EnumerateFiles(testFolder, "*.js", SearchOption.AllDirectories)
    .Select(path => Path.GetRelativePath(testFolder, path).Replace('\\', '/'))
    .Where(path => !path.Contains("_FIXTURE", StringComparison.Ordinal) && path.StartsWith(prefix, StringComparison.Ordinal)
        && path.StartsWith("intl402/", StringComparison.Ordinal) == intl402 && gateOptions.Runs(path))
    .Order(StringComparer.Ordinal)
    .ToArray();

var outcomes = new TestOutcome[tests.Length];
var nextTest = -1;
var clock = Stopwatch.StartNew();
// What each worker runs since when: a test that runs longer than a minute is named on stderr, so a hang can be found.
var running = new ConcurrentDictionary<int, (string Test, TimeSpan Since)>();
using var watchdog = new Timer(_ =>
{
    foreach (var (_, (test, since)) in running)
    {
        if (clock.Elapsed - since > TimeSpan.FromMinutes(1))
        {
            Console.Error.WriteLine($"still running after {(clock.Elapsed - since).TotalMinutes:0} min: {test}");
        }
    }
}, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
// Worker threads with a large stack: Jint recurses on the CLR stack, and the runner allows a call depth of 2000.
var workers = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() =>
{
    int index;
    while ((index = Interlocked.Increment(ref nextTest)) < tests.Length)
    {
        running[Environment.CurrentManagedThreadId] = (tests[index], clock.Elapsed);
        try
        {
            var path = Path.GetFullPath(Path.Combine(testFolder, tests[index]));
            outcomes[index] = parserMode ? ParserConformance.Run(File.ReadAllText(path)) : runner.Run(File.ReadAllText(path), new Uri(path).AbsoluteUri);
        }
        catch (Exception exception)
        {
            outcomes[index] = new TestOutcome(TestResult.Fail, $"runner exception: {exception.GetType().Name}: {exception.Message}");
        }
    }

    running.TryRemove(Environment.CurrentManagedThreadId, out var _);
}, 256 * 1024 * 1024)).ToArray();
foreach (var worker in workers)
{
    worker.Start();
}

foreach (var worker in workers)
{
    worker.Join();
}

clock.Stop();

var results = new StringBuilder("test\tresult\tnote\n");
var resultPerTest = new Dictionary<string, string>(StringComparer.Ordinal);
var perDirectory = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
var totals = new int[4];
for (var i = 0; i < tests.Length; i++)
{
    var outcome = outcomes[i];
    totals[(int)outcome.Result]++;
    var parts = tests[i].Split('/');
    var directory = parts.Length > 2 ? parts[0] + "/" + parts[1] : parts[0];
    if (!perDirectory.TryGetValue(directory, out var counts))
    {
        counts = new int[4];
        perDirectory[directory] = counts;
    }

    counts[(int)outcome.Result]++;
    var label = outcome.Result switch
    {
        TestResult.Pass => "pass",
        TestResult.Fail => "fail",
        _ => "skip",
    };
    resultPerTest[tests[i]] = label;
    results.Append(tests[i]).Append('\t').Append(label).Append('\t').Append(outcome.Note).Append('\n');
}

int passed = totals[(int)TestResult.Pass], failed = totals[(int)TestResult.Fail];
int skipFeature = totals[(int)TestResult.SkipFeature];
int skipAgent = totals[(int)TestResult.SkipAgent];
var run = passed + failed;
var percent = run == 0 ? 0 : 100.0 * passed / run;
var baseline = File.Exists(baselineFile) && int.TryParse(File.ReadAllText(baselineFile).Trim().Split(" of ")[0], CultureInfo.InvariantCulture, out var b) ? b : (int?)null;
var change = prefix.Length > 0 || gateOptions.Only is not null
    ? prefix.Length > 0 ? $"only the tests below {prefix}, no comparison with the baseline" : "only the tests of the --only list, no comparison with the baseline"
    : baseline switch
    {
        null => "no baseline",
        var value when passed == value => $"no change against the baseline ({value} passed)",
        var value => $"{passed - value:+#;-#} against the baseline ({value} passed)",
    };

var table = new StringBuilder("| Directory | Passed | Failed | Skipped | % |\n|---|---:|---:|---:|---:|\n");
foreach (var (directory, counts) in perDirectory)
{
    var directoryRun = counts[0] + counts[1];
    var directoryPercent = directoryRun == 0 ? "-" : (100.0 * counts[0] / directoryRun).ToString("0.0", CultureInfo.InvariantCulture);
    table.Append(CultureInfo.InvariantCulture, $"| {directory} | {counts[0]} | {counts[1]} | {counts[2] + counts[3]} | {directoryPercent} |\n");
}

var minutes = clock.Elapsed.TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture);
var section = parserMode ? ParserSection() : intl402 ? Intl402Section() : ownEngine ? OwnEngineSection() : new StringBuilder()
    .Append("## test262\n\n")
    .Append(CultureInfo.InvariantCulture, $"test262: {passed} of {run} passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
    .Append("| Passed | Failed | Skipped: feature | Skipped: Atomics/agent |\n|---:|---:|---:|---:|\n")
    .Append(CultureInfo.InvariantCulture, $"| {passed} | {failed} | {skipFeature} | {skipAgent} |\n\n")
    .Append("Engine: Jint through `IScriptEngine`; `test/language` and `test/built-ins`, a test passes when it passes in every mode it runs in. ")
    .Append("Module tests run with `EvaluateModule`, their imports load the files next to them. ")
    .Append("Skipped: tests that need a feature on the runner's skip list, ")
    .Append("Atomics/agent tests (CanBlock flag or `$262.agent`). Failing conformance tests do not fail the run. ")
    .Append(CultureInfo.InvariantCulture, $"Run time: {minutes} min on {Environment.ProcessorCount} threads. ")
    .Append("Per test: `test262/results.tsv`, per directory: `test262/per-dir.md`.\n\n")
    .Append(table);

var (gateSection, exitCode) = BaselineGate.Finish(gateOptions, baselineFile, resultsFolder, resultPerTest,
    test => test.StartsWith(prefix, StringComparison.Ordinal), complete: prefix.Length == 0 && gateOptions.Only is null, passed, run);
section.Append(gateSection.Length == 0 ? string.Empty : "\n" + gateSection);

// A note may quote a pattern with a lone surrogate (RegExp, #1412): written as U+FFFD, the file stays UTF-8.
File.WriteAllText(Path.Combine(resultsFolder, "results.tsv"), WellFormed(results.ToString()));
File.WriteAllText(Path.Combine(resultsFolder, "per-dir.md"), table.ToString());
File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
Console.WriteLine($"test262{(parserMode ? " syntax (own parser)" : intl402 ? " intl402" + (ownEngine ? " (own engine)" : string.Empty) : ownEngine ? " (own engine)" : string.Empty)}: {passed} of {run} passed, skipped {skipFeature} feature, {skipAgent} Atomics/agent, {minutes} min");
return exitCode;

StringBuilder ParserSection() => new StringBuilder()
    .Append("## test262 syntax (own parser)\n\n")
    .Append(CultureInfo.InvariantCulture, $"test262 syntax (own parser): {passed} of {run} passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
    .Append("| Passed | Failed | Skipped: syntax newer than ES2025 |\n|---:|---:|---:|\n")
    .Append(CultureInfo.InvariantCulture, $"| {passed} | {failed} | {skipFeature} |\n\n")
    .Append("Parser: `ManagedWebEngine.Script.Parser` in parse-only mode; `test/language` and `test/built-ins`, each file parsed with the goal its flags give ")
    .Append("(module, onlyStrict, noStrict, raw; otherwise sloppy and strict). A positive test passes when it parses, a test with `negative: phase: parse` ")
    .Append("when it is rejected with a SyntaxError. Skipped: stage-3 syntax beyond ECMAScript 2025 (decorators, `using`, import defer, source phase imports). ")
    .Append(CultureInfo.InvariantCulture, $"Run time: {minutes} min on {Environment.ProcessorCount} threads. ")
    .Append("Per test: `test262-parser/results.tsv`, per directory: `test262-parser/per-dir.md`.\n\n")
    .Append(table);

StringBuilder OwnEngineSection() => new StringBuilder()
    .Append("## test262 (own engine)\n\n")
    .Append(CultureInfo.InvariantCulture, $"test262 (own engine): {passed} of {run} passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
    .Append("| Passed | Failed | Skipped: feature | Skipped: Atomics/agent |\n|---:|---:|---:|---:|\n")
    .Append(CultureInfo.InvariantCulture, $"| {passed} | {failed} | {skipFeature} | {skipAgent} |\n\n")
    .Append("Engine: the own engine `ManagedWebEngine.Script.IL` (walking skeleton, #1391) through `IScriptEngine`, with the same runner as Jint; ")
    .Append("`test/language` and `test/built-ins`. Skipped: the features on the own engine's skip list (`FeatureSkipList.OwnEngine`: what the skeleton ")
    .Append("does not have yet, and what no runner of the contract can give) and the Atomics/agent tests (`$262.agent`, and CanBlockIsFalse: ")
    .Append("the runner's realms are cross-origin isolated and can block, so the CanBlockIsTrue tests run, #1469). ")
    .Append("Temporal runs only below `built-ins/Temporal/` without `ZonedDateTime/` and `Now/zonedDateTimeISO/` (part 1, #1471); its other tests stay skipped. ")
    .Append(CultureInfo.InvariantCulture, $"Run time: {minutes} min on {Environment.ProcessorCount} threads. ")
    .Append("Per test: `test262-il/results.tsv`, per directory: `test262-il/per-dir.md`.\n\n")
    .Append(table);

StringBuilder Intl402Section() => new StringBuilder()
    .Append("## test262 intl402 (own engine)\n\n")
    .Append(CultureInfo.InvariantCulture, $"test262 intl402 (own engine): {passed} of {run} passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
    .Append("| Passed | Failed | Skipped: feature | Skipped: Atomics/agent |\n|---:|---:|---:|---:|\n")
    .Append(CultureInfo.InvariantCulture, $"| {passed} | {failed} | {skipFeature} | {skipAgent} |\n\n")
    .Append("Engine: the own engine `ManagedWebEngine.Script.IL` with Intl on .NET globalization (#1410), through `IScriptEngine` with the same runner; ")
    .Append("`test/intl402` only. Skipped: the features on the own engine's skip list (`FeatureSkipList.OwnEngine`, among them Temporal, ")
    .Append("Intl.Segmenter, Intl.DurationFormat, Intl.supportedValuesOf and the Intl.Locale info methods). No threshold: small format differences to ")
    .Append("Chrome (CLDR versions) are accepted. ")
    .Append(CultureInfo.InvariantCulture, $"Run time: {minutes} min on {Environment.ProcessorCount} threads. ")
    .Append("Per test: `test262-intl402/results.tsv`, per directory: `test262-intl402/per-dir.md`.\n\n")
    .Append(table);

static string WellFormed(string text)
{
    var chars = text.ToCharArray();
    for (var i = 0; i < chars.Length; i++)
    {
        if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
        {
            i++;
        }
        else if (char.IsSurrogate(chars[i]))
        {
            chars[i] = '\uFFFD';
        }
    }

    return new string(chars);
}
