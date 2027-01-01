using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>
/// The testharness.js step: runs every vendored testharness.js page (not a reftest) and the generated window pages of the
/// .any.js and .window.js tests in the headless engine from the local
/// static server, reads its result line from the console and writes the results and the report section: passed subtests
/// out of all subtests. Never fails on a failing test.
/// </summary>
internal static partial class Testharness
{
    private static readonly string[] TestExtensions = [".html", ".htm", ".xht", ".xhtml"];

    public static async Task<int> RunAsync(string wptFolder, string resultsFolder, string baselineFile, IReadOnlyList<string> directories,
        int width, int height, TimeSpan pageTimeout, TimeSpan? budget = null, GateOptions? gateOptions = null)
    {
        gateOptions ??= GateOptions.None;
        wptFolder = Path.GetFullPath(wptFolder);
        Directory.CreateDirectory(resultsFolder);
        using var server = new StaticFileServer(wptFolder);
        var stopwatch = Stopwatch.StartNew();
        var tests = Directory.EnumerateFiles(wptFolder, "*", SearchOption.AllDirectories)
            .Where(path => TestExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(wptFolder, path).Replace('\\', '/'))
            .Where(relative => directories.Count == 0 || directories.Any(directory =>
                relative.StartsWith(directory, StringComparison.Ordinal) || directory.StartsWith(relative + "?", StringComparison.Ordinal)))
            .Where(relative => !WptFiles.IsSupportFile(relative) && !WptFiles.IsLeftOut(relative))
            .Select(relative => (Page: relative, Html: File.ReadAllText(Path.Combine(wptFolder, relative))))
            .Where(test => IsTestharnessTest(test.Html))
            .SelectMany(test => Variants(test.Html) is { Count: > 0 } variants ? variants.Select(variant => test.Page + variant) : [test.Page])
            .Where(test => directories.Count == 0 || directories.Any(directory => test.StartsWith(directory, StringComparison.Ordinal)))
            .Concat(ScriptTestPages(wptFolder, directories))
            .Where(gateOptions.Runs)
            .Order(StringComparer.Ordinal)
            .ToList();

        var workers = System.Threading.Channels.Channel.CreateUnbounded<RenderWorker>();
        for (var i = 0; i < Environment.ProcessorCount; i++)
        {
            workers.Writer.TryWrite(new RenderWorker(string.Empty, pageTimeout, testharness: true));
        }

        var outcomes = new ConcurrentDictionary<string, TestharnessResult>(StringComparer.Ordinal);
        var notReached = new ConcurrentBag<string>();
        var done = 0;
        await Parallel.ForEachAsync(tests, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (test, _) =>
        {
            // The time budget (#1433): no page starts once it is used up.
            if (budget is { } limit && stopwatch.Elapsed >= limit)
            {
                notReached.Add(test);
                return;
            }

            var worker = await workers.Reader.ReadAsync();
            try
            {
                outcomes[test] = await worker.RunTestharnessAsync(server.BaseUrl + test);
            }
            finally
            {
                workers.Writer.TryWrite(worker);
            }

            if (Interlocked.Increment(ref done) % 250 == 0)
            {
                Console.WriteLine($"{done} of {tests.Count} testharness pages, {stopwatch.Elapsed.TotalSeconds:0} s");
            }
        });

        while (workers.Reader.TryRead(out var worker))
        {
            worker.Dispose();
        }

        tests = tests.Where(outcomes.ContainsKey).ToList();
        var results = new StringBuilder("test\tharness\tpassed\ttotal\tnote\n");
        var perDirectory = new SortedDictionary<string, (int Pages, int Passed, int Total)>(StringComparer.Ordinal);
        var perFolder = new SortedDictionary<string, (int Passed, int Total)>(StringComparer.Ordinal);
        int passed = 0, total = 0, timedOut = 0, errors = 0;
        var resultPerSubtest = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var test in tests)
        {
            var result = outcomes[test];
            foreach (var (id, subtestResult) in PerSubtest(test, result))
            {
                // Two subtests of one name: the first that did not pass decides.
                resultPerSubtest[id] = resultPerSubtest.TryGetValue(id, out var earlier) && earlier != BaselineGate.Pass ? earlier : subtestResult;
            }

            var note = result.Message ?? string.Join("; ", result.Subtests
                .Where(subtest => subtest.Status != SubtestStatus.Pass)
                .Take(3)
                .Select(subtest => $"{subtest.Name}: {subtest.Status} {subtest.Message}"));
            results.Append(test).Append('\t').Append(result.Status.ToString().ToUpperInvariant()).Append('\t')
                .Append(result.Passed).Append('\t').Append(result.Total).Append('\t')
                .Append(note.ReplaceLineEndings(" ").Replace('\t', ' ')).Append('\n');
            passed += result.Passed;
            total += result.Total;
            timedOut += result.Status == HarnessStatus.Timeout ? 1 : 0;
            errors += result.Status == HarnessStatus.Error ? 1 : 0;
            var directory = WptFiles.Area(test);
            var counts = perDirectory.GetValueOrDefault(directory);
            perDirectory[directory] = (counts.Pages + 1, counts.Passed + result.Passed, counts.Total + result.Total);
            foreach (var folder in Folders(test))
            {
                var folderCounts = perFolder.GetValueOrDefault(folder);
                perFolder[folder] = (folderCounts.Passed + result.Passed, folderCounts.Total + result.Total);
            }
        }

        var percent = total == 0 ? 0 : 100.0 * passed / total;
        var baseline = File.Exists(baselineFile) && int.TryParse(File.ReadAllText(baselineFile).Trim().Split(" of ")[0], CultureInfo.InvariantCulture, out var b) ? b : (int?)null;
        var change = baseline switch
        {
            _ when !notReached.IsEmpty => WptBudget.NotComparedNote(notReached.Count),
            _ when gateOptions.Only is not null => "not compared with a baseline (only the pages of the --only list ran)",
            _ when !WholeScope(baselineFile, directories) => "not compared with a baseline (only some directories ran)",
            null => "no baseline",
            var value when passed == value => $"no change against the baseline ({value} passed)",
            var value => $"{passed - value:+#;-#} against the baseline ({value} passed)",
        };

        var table = new StringBuilder("| Directory | Pages | Subtests passed | Subtests | % |\n|---|---:|---:|---:|---:|\n");
        foreach (var (directory, counts) in perDirectory)
        {
            var share = counts.Total == 0 ? 0 : 100.0 * counts.Passed / counts.Total;
            table.Append(CultureInfo.InvariantCulture,
                $"| {directory} | {counts.Pages} | {counts.Passed} | {counts.Total} | {share.ToString("0.0", CultureInfo.InvariantCulture)} |\n");
        }

        table.Append(CultureInfo.InvariantCulture,
            $"| **Total** | {tests.Count} | {passed} | {total} | {percent.ToString("0.0", CultureInfo.InvariantCulture)} |\n");

        var seconds = stopwatch.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);
        var scope = directories.Count == 0 ? "every vendored testharness.js page" : "the testharness.js pages of " + string.Join(", ", directories.Select(d => $"`{d}`"));
        // The own engine's run (--engine il, #1473) has its own heading and line, as test262's "(own engine)".
        var title = RenderWorker.OwnScriptEngine ? "WPT testharness (own engine)" : "WPT testharness";
        var resultsName = Path.GetFileName(Path.TrimEndingDirectorySeparator(resultsFolder));
        var all = IsAllPagesBaseline(baselineFile);
        var section = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"## {title}\n\n")
            .Append(CultureInfo.InvariantCulture, $"{title}: {passed} of {total} subtests passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
            .Append(table)
            .Append('\n')
            .Append(all ? FolderTable(perFolder) + "\n" : string.Empty)
            .Append(CultureInfo.InvariantCulture, $"Ran {scope} ({tests.Count} pages) at {width}x{height} in {seconds} s. ")
            .Append(CultureInfo.InvariantCulture, $"Pages without a result within {pageTimeout.TotalSeconds:0} s or with a harness timeout: {timedOut}; with a harness error: {errors}. ")
            .Append("A page whose harness failed before it reported a subtest counts as one failed subtest. ")
            .Append($"Failing conformance tests do not fail the run. Per page: `{resultsName}/results.tsv`, per directory: `{resultsName}/per-dir.md`.\n")
            .Append(budget is { } given ? WptBudget.NotReachedSection(notReached.ToList(), given) : string.Empty);

        var (gateSection, exitCode) = BaselineGate.Finish(gateOptions, baselineFile, resultsFolder, resultPerSubtest,
            id => directories.Count == 0 || directories.Any(directory => TestId.Unit(id).StartsWith(directory, StringComparison.Ordinal)),
            complete: WholeScope(baselineFile, directories) && gateOptions.Only is null && notReached.IsEmpty, passed, total, partial: all);
        section.Append(gateSection.Length == 0 ? string.Empty : "\n" + gateSection);
        File.WriteAllText(Path.Combine(resultsFolder, "results.tsv"), results.ToString());
        File.WriteAllText(Path.Combine(resultsFolder, "per-dir.md"), table.ToString());
        File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
        Console.WriteLine($"{title}: {passed} of {total} subtests passed, {tests.Count} pages, {timedOut} timed out, {errors} harness errors, {notReached.Count} not reached within the budget, {seconds} s");
        return exitCode;
    }

    /// <summary>
    /// Whether the directories are the whole scope of the baseline, so that <c>--update-baseline</c> may write it:
    /// <c>baseline-testharness.txt</c> and the own engine's <c>baseline-testharness-il.txt</c> (#1473) count exactly the
    /// <c>dom/events/</c> pages, every other baseline the whole suite.
    /// </summary>
    internal static bool WholeScope(string baselineFile, IReadOnlyList<string> directories) =>
        Path.GetFileName(baselineFile) is "baseline-testharness.txt" or "baseline-testharness-il.txt" ? directories is ["dom/events/"] : directories.Count == 0;

    /// <summary>
    /// The baseline of every vendored page (<c>baseline-testharness-all.txt</c>, #1608): its list of passed subtests may be
    /// written folder by folder (a run with directories or <c>--only</c> updates only the pages it ran), and its report
    /// section has the table per folder.
    /// </summary>
    internal static bool IsAllPagesBaseline(string baselineFile) => Path.GetFileName(baselineFile) == "baseline-testharness-all.txt";

    /// <summary>
    /// The folders a page counts in for the table per folder (#1608): its first and second level (<c>dom</c>,
    /// <c>css/cssom</c>), and below <c>html/semantics</c> the third too (<c>html/semantics/forms</c>), the chapters of the
    /// HTML standard as <c>css/CSS2</c>'s are in <see cref="WptFiles.Area"/>. A page directly in a folder counts only there.
    /// </summary>
    internal static IEnumerable<string> Folders(string page)
    {
        var parts = page.Split('?', '#')[0].Split('/')[..^1];
        var depth = parts is ["html", "semantics", _, ..] ? 3 : 2;
        for (var level = 1; level <= Math.Min(depth, parts.Length); level++)
        {
            yield return string.Join('/', parts[..level]);
        }
    }

    /// <summary>The table per folder of the run of every page (#1608): subtests passed of all, per folder of <see cref="Folders"/>.</summary>
    internal static string FolderTable(IReadOnlyDictionary<string, (int Passed, int Total)> perFolder)
    {
        var table = new StringBuilder("Per folder (first and second level, below `html/semantics` the third; a folder counts the pages below it):\n\n")
            .Append("| Folder | Subtests passed | Subtests | % |\n|---|---:|---:|---:|\n");
        foreach (var (folder, counts) in perFolder.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var share = counts.Total == 0 ? 0 : 100.0 * counts.Passed / counts.Total;
            table.Append(CultureInfo.InvariantCulture,
                $"| {folder} | {counts.Passed} | {counts.Total} | {share.ToString("0.0", CultureInfo.InvariantCulture)} |\n");
        }

        return table.ToString();
    }

    /// <summary>
    /// The gate's ids of a page's subtests (#1499): the page, a tab and the subtest's name, with "pass" or the subtest's
    /// status; a page whose harness failed before it reported a subtest is the page alone with its harness status.
    /// </summary>
    internal static IEnumerable<(string Id, string Result)> PerSubtest(string page, TestharnessResult result) =>
        result.Subtests.Count == 0
            ? [(page, result.Status.ToString().ToLowerInvariant())]
            : result.Subtests.Select(subtest => (TestId.Of(page, subtest.Name),
                subtest.Status == SubtestStatus.Pass ? BaselineGate.Pass : subtest.Status.ToString().ToLowerInvariant()));

    /// <summary>
    /// The window test pages of the vendored .any.js and .window.js tests (<c>name.any.html</c>, <c>name.window.html</c>, one
    /// per variant), which the static server generates.
    /// </summary>
    private static IEnumerable<string> ScriptTestPages(string wptFolder, IReadOnlyList<string> directories) =>
        Directory.EnumerateFiles(wptFolder, "*.js", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(wptFolder, path).Replace('\\', '/'))
            .Where(ScriptTest.IsScriptTest)
            .Where(relative => !WptFiles.IsSupportFile(relative) && !WptFiles.IsLeftOut(relative))
            .SelectMany(relative => ScriptTest.TestPages(relative, ScriptTest.ParseMetadata(File.ReadAllText(Path.Combine(wptFolder, relative)))))
            .Where(page => directories.Count == 0 || directories.Any(directory => page.StartsWith(directory, StringComparison.Ordinal)));

    /// <summary>
    /// The variants a testharness.js page declares (<c>&lt;meta name="variant" content="?1-1000"&gt;</c>, as the editing/run
    /// pages split their cases): the page runs once per variant, as wptserve's runner does; empty without any.
    /// </summary>
    internal static List<string> Variants(string html) =>
        [.. VariantMeta().Matches(html).Select(match => match.Groups[1].Value).Where(variant => variant.Length > 0 && variant[0] is '?' or '#')];

    [System.Text.RegularExpressions.GeneratedRegex("""<meta\s+name\s*=\s*["']?variant["']?\s+content\s*=\s*["']([^"']*)["']""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex VariantMeta();

    /// <summary>A page that loads testharness.js and is not a reftest (a reftest with a script is judged by pixels).</summary>
    internal static bool IsTestharnessTest(string html) =>
        html.Contains("testharness.js", StringComparison.Ordinal) && !ReftestPage.Parse(html).IsReftest;
}
