using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;
using ManagedWebEngine.Conformance.Html5Lib;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

// Runs every html5lib tree-construction test against IHtmlParser and writes the results; never fails on a failing test.
// Usage: ManagedWebEngine.Conformance.Html5Lib <tree-construction folder> <results folder> <baseline file>
// Anywhere in the arguments (#1499): --gate compares each test with the baseline's list of passed tests (baseline-passed.txt)
// and exits with 3 on a regression; --update-baseline writes that list and the count line; --only <file> runs only the listed tests.
(var gateOptions, args) = GateOptions.Take(args);
if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Conformance.Html5Lib <tree-construction folder> <results folder> <baseline file>");
    return 2;
}

var (dataFolder, resultsFolder, baselineFile) = (args[0], args[1], args[2]);
Directory.CreateDirectory(resultsFolder);
IHtmlParser parser = new AngleSharpHtmlParser();
Url.TryParse("about:blank", null, out var documentUrl);

var results = new StringBuilder("test\tresult\tnote\n");
var resultPerTest = new Dictionary<string, string>(StringComparer.Ordinal);
var failures = new StringBuilder();
var perFile = new SortedDictionary<string, (int Passed, int Failed)>(StringComparer.Ordinal);
int passed = 0, failed = 0;

foreach (var path in Directory.EnumerateFiles(dataFolder, "*.dat").Order(StringComparer.Ordinal))
{
    foreach (var test in TreeConstructionTest.Load(path).Where(test => gateOptions.Runs(test.Id)))
    {
        var counts = perFile.GetValueOrDefault(test.File);
        string actual;
        try
        {
            actual = Run(test);
        }
        catch (Exception exception)
        {
            actual = $"exception: {exception.GetType().Name}: {exception.Message}";
        }

        if (actual == test.ExpectedTree)
        {
            passed++;
            perFile[test.File] = counts with { Passed = counts.Passed + 1 };
            resultPerTest[test.Id] = BaselineGate.Pass;
            results.Append(test.Id).Append("\tpass\t\n");
        }
        else
        {
            failed++;
            perFile[test.File] = counts with { Failed = counts.Failed + 1 };
            resultPerTest[test.Id] = BaselineGate.Fail;
            results.Append(test.Id).Append("\tfail\t\n");
            failures.Append("## ").Append(test.Id).Append('\n')
                .Append("#data\n").Append(test.Data).Append('\n')
                .Append(test.FragmentContext is null ? string.Empty : "#document-fragment\n" + test.FragmentContext + "\n")
                .Append("#expected\n").Append(test.ExpectedTree).Append('\n')
                .Append("#actual\n").Append(actual).Append("\n\n");
        }
    }
}

var run = passed + failed;
var percent = run == 0 ? 0 : 100.0 * passed / run;
var baseline = File.Exists(baselineFile) && int.TryParse(File.ReadAllText(baselineFile).Trim().Split(" of ")[0], CultureInfo.InvariantCulture, out var b) ? b : (int?)null;
var change = baseline switch
{
    _ when gateOptions.Only is not null => "only the tests of the --only list, no comparison with the baseline",
    null => "no baseline",
    var value when passed == value => $"no change against the baseline ({value} passed)",
    var value => $"{passed - value:+#;-#} against the baseline ({value} passed)",
};

var section = new StringBuilder()
    .Append("## html5lib\n\n")
    .Append(CultureInfo.InvariantCulture, $"html5lib tree-construction: {passed} of {run} passed ({percent.ToString("0.0", CultureInfo.InvariantCulture)} %), {change}.\n\n")
    .Append("| Passed | Failed |\n|---:|---:|\n")
    .Append(CultureInfo.InvariantCulture, $"| {passed} | {failed} |\n\n")
    .Append("The tests marked `#script-on` run with scripting enabled, all others with scripting disabled. ")
    .Append("Failing conformance tests do not fail the run. ")
    .Append("Per test: `html5lib/results.tsv`, failures with expected and actual tree: `html5lib/failures.txt`, per file: `html5lib/per-file.md`.\n");

var table = new StringBuilder("| File | Passed | Failed | % |\n|---|---:|---:|---:|\n");
foreach (var (file, counts) in perFile)
{
    var fileRun = counts.Passed + counts.Failed;
    var filePercent = fileRun == 0 ? "-" : (100.0 * counts.Passed / fileRun).ToString("0.0", CultureInfo.InvariantCulture);
    table.Append(CultureInfo.InvariantCulture, $"| {file} | {counts.Passed} | {counts.Failed} | {filePercent} |\n");
}

var (gateSection, exitCode) = BaselineGate.Finish(gateOptions, baselineFile, resultsFolder, resultPerTest, _ => true,
    complete: gateOptions.Only is null, passed, run);
section.Append(gateSection.Length == 0 ? string.Empty : "\n" + gateSection);
File.WriteAllText(Path.Combine(resultsFolder, "results.tsv"), results.ToString());
File.WriteAllText(Path.Combine(resultsFolder, "failures.txt"), failures.ToString());
File.WriteAllText(Path.Combine(resultsFolder, "per-file.md"), table.ToString());
File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
Console.WriteLine($"html5lib tree-construction: {passed} of {run} passed");
return exitCode;

string Run(TreeConstructionTest test)
{
    // #script-on runs with scripting enabled; #script-off and unmarked tests with scripting disabled.
    var options = new HtmlParseOptions(documentUrl!) { TransportEncoding = "utf-8", ScriptingEnabled = test.Scripting == true };
    if (test.FragmentContext is null)
    {
        var result = parser.ParseDocument(Encoding.UTF8.GetBytes(test.Data), options);
        return TreeFormat.Serialize(Children(result.Document));
    }

    var document = new Document(documentUrl!) { ScriptingEnabled = options.ScriptingEnabled };
    var parts = test.FragmentContext.Split(' ', 2);
    var context = parts.Length == 2
        ? document.CreateElementNS(parts[0] == "svg" ? Namespaces.Svg : Namespaces.MathML, parts[1])
        : document.CreateElement(parts[0]);
    return TreeFormat.Serialize(parser.ParseFragment(test.Data, context, options));
}

static List<Node> Children(Node parent)
{
    var children = new List<Node>();
    foreach (var child in parent.ChildNodes)
    {
        children.Add(child);
    }

    return children;
}
