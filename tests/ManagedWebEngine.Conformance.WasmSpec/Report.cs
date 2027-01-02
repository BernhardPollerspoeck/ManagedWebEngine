using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;

namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>The result of one suite file; <see cref="Assertions"/> each of its assertions, for the per-test baseline (#1499).</summary>
internal sealed record FileResult(string File, string Feature, int Passed, int Total, int TextFormatOnly, string Note)
{
    public IReadOnlyList<AssertionResult> Assertions { get; init; } = [];
}

/// <summary>The runner's output: results.tsv, the table per feature and the report.md section.</summary>
internal static class Report
{
    /// <summary>The passed count of a baseline file (<c>&lt;passed&gt; of &lt;total&gt;</c>), or null.</summary>
    public static int? ParseBaseline(string text) =>
        int.TryParse(text.Trim().Split(" of ")[0], NumberStyles.None, CultureInfo.InvariantCulture, out var passed) ? passed : null;

    /// <summary>The change against the baseline, as the other runners say it.</summary>
    public static string Change(int passed, int? baseline, string prefix, bool onlyList = false) => onlyList
        ? "only the files of the --only list, no comparison with the baseline"
        : prefix.Length > 0
        ? $"only the files below {prefix}, no comparison with the baseline"
        : baseline switch
        {
            null => "no baseline",
            var value when passed == value => $"no change against the baseline ({value} passed)",
            var value => string.Create(CultureInfo.InvariantCulture, $"{passed - value:+#;-#} against the baseline ({value} passed)"),
        };

    /// <summary>"WebAssembly spec: N of M assertions passed (x %)".</summary>
    public static string Line(int passed, int total) =>
        string.Create(CultureInfo.InvariantCulture, $"WebAssembly spec: {passed} of {total} assertions passed ({Percent(passed, total)} %)");

    /// <summary>
    /// Each assertion's id (the file, a tab and the assertion's line) and its result for the gate (#1499): pass, or fail when
    /// it failed (an assertion that ran more than once on one line, in a thread, passes only when it passed every time).
    /// </summary>
    public static Dictionary<string, string> PerAssertion(IEnumerable<FileResult> files)
    {
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var assertion in file.Assertions)
            {
                var id = TestId.Of(file.File, assertion.Line.ToString(CultureInfo.InvariantCulture));
                results[id] = assertion.Passed && results.GetValueOrDefault(id, BaselineGate.Pass) == BaselineGate.Pass ? BaselineGate.Pass : BaselineGate.Fail;
            }
        }

        return results;
    }

    public static string ResultsTsv(IEnumerable<FileResult> files)
    {
        var text = new StringBuilder("file\tfeature\tpassed\ttotal\tnote\n");
        foreach (var file in files)
        {
            var note = file.Note.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            text.Append(CultureInfo.InvariantCulture, $"{file.File}\t{file.Feature}\t{file.Passed}\t{file.Total}\t{note}\n");
        }

        return text.ToString();
    }

    /// <summary>The counts per feature, in the order of <see cref="Features.All"/>, with a total row.</summary>
    public static string FeatureTable(IReadOnlyList<FileResult> files)
    {
        var table = new StringBuilder("| Feature | Files | Passed | Failed | Assertions | % |\n|---|---:|---:|---:|---:|---:|\n");
        foreach (var feature in Features.All)
        {
            var of = files.Where(f => f.Feature == feature).ToArray();
            Row(feature, of.Length, of.Sum(f => f.Passed), of.Sum(f => f.Total));
        }

        Row("**all**", files.Count, files.Sum(f => f.Passed), files.Sum(f => f.Total));
        return table.ToString();

        void Row(string name, int count, int passed, int total) =>
            table.Append(CultureInfo.InvariantCulture, $"| {name} | {count} | {passed} | {total - passed} | {total} | {(total == 0 ? "-" : Percent(passed, total))} |\n");
    }

    public static string Section(IReadOnlyList<FileResult> files, int? baseline, string prefix, TimeSpan elapsed, int threads, bool onlyList = false)
    {
        int passed = files.Sum(f => f.Passed), total = files.Sum(f => f.Total);
        var minutes = elapsed.TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture);
        return new StringBuilder()
            .Append("## WebAssembly spec tests\n\n")
            .Append(CultureInfo.InvariantCulture, $"{Line(passed, total)}, {Change(passed, baseline, prefix, onlyList)}.\n\n")
            .Append("Engine: the own compiler (`Wasm.Compiler`) through `IWasmEngine`; every `.wast` file of `tests/data/wasm-spec`, ")
            .Append("an assertion is one `assert_*` command. Traps and errors are matched by kind, not by message; ")
            .Append("NaN results by the patterns `nan:canonical` and `nan:arithmetic`, v128 lane by lane. A call that runs longer ")
            .Append("than 10 s is stopped through the interrupt and fails. ")
            .Append(CultureInfo.InvariantCulture, $"Not counted: {files.Sum(f => f.TextFormatOnly)} `assert_malformed` of quoted modules that only the text format rejects. ")
            .Append(CultureInfo.InvariantCulture, $"Left out: {KnownDeviations.All.Count} assertions that contradict core 3.0 (see \"Left out\"). ")
            .Append("Failing assertions do not fail the run. ")
            .Append(CultureInfo.InvariantCulture, $"Run time: {minutes} min on {threads} threads. ")
            .Append("Per file: `wasm-spec/results.tsv`, per feature: `wasm-spec/per-dir.md`.\n\n")
            .Append(FeatureTable(files))
            .ToString();
    }

    private static string Percent(int passed, int total) =>
        (total == 0 ? 0 : 100.0 * passed / total).ToString("0.0", CultureInfo.InvariantCulture);
}
