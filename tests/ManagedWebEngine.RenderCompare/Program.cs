using System.Globalization;
using System.Text;
using ManagedWebEngine.RenderCompare;

// Compares every rendered reference page with its committed reference image and writes report-section.md.
// Usage: ManagedWebEngine.RenderCompare <reference pages folder> <screenshots folder> <diff folder> <results folder>
// Exit code 0: no page changed (new and not rendered pages do not count); 1: at least one page changed; 2: usage.
if (args.Length != 4)
{
    Console.Error.WriteLine(
        "Usage: ManagedWebEngine.RenderCompare <reference pages folder> <screenshots folder> <diff folder> <results folder>");
    return 2;
}

var (pagesFolder, screenshotsFolder, diffFolder, resultsFolder) = (args[0], args[1], args[2], args[3]);
// The machine's variant (tests/webgpu-probe.sh sets "no-adapter" where wgpu finds no WebGPU adapter): pages with a
// <page>.<variant>.png reference are compared with that one.
var variant = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_REFERENCE_VARIANT");
Directory.CreateDirectory(resultsFolder);

// The pages of the render step: tests/reference-pages/<feature>/<page>.html.
var results = Directory.EnumerateDirectories(pagesFolder)
    .SelectMany(feature => Directory.EnumerateFiles(feature, "*.html"))
    .Select(html =>
    {
        var feature = Path.GetFileName(Path.GetDirectoryName(html)!);
        var name = Path.GetFileNameWithoutExtension(html);
        var page = $"{feature}/{name}";
        return RenderComparison.ComparePage(page, File.ReadAllText(html),
            Path.Combine(screenshotsFolder, feature, name + ".png"),
            RenderComparison.ReferenceFor(html, variant),
            Path.Combine(diffFolder, feature, name + ".png"));
    })
    .OrderBy(result => result.Page, StringComparer.Ordinal)
    .ToList();

var changed = results.Where(r => r.Outcome == PageOutcome.Changed).ToList();
var added = results.Where(r => r.Outcome == PageOutcome.New).ToList();
var notRendered = results.Where(r => r.Outcome == PageOutcome.NotRendered).ToList();
var unchanged = results.Count(r => r.Outcome == PageOutcome.Unchanged);
var tolerance = RenderComparison.DefaultTolerance;

var section = new StringBuilder()
    .Append("## Render comparison\n\n")
    .Append("Every rendered reference page compared with its committed reference `tests/reference-pages/<feature>/<page>.png`, ")
    .Append(CultureInfo.InvariantCulture,
        $"with a tolerance of a channel difference up to {tolerance.MaxDifference} on up to {tolerance.MaxPixels} pixels ")
    .Append("unless the page sets its own with `<meta name=fuzzy>`. A changed page fails the run; ")
    .Append("if the change is intended, run `tests/update-references.sh` and commit the new references.\n\n")
    .Append(string.IsNullOrEmpty(variant)
        ? string.Empty
        : $"Variant of this machine: `{variant}`; pages with a `<page>.{variant}.png` reference are compared with that one.\n\n")
    .Append(CultureInfo.InvariantCulture, $"{unchanged} of {results.Count} pages match their reference.\n\n");

section.Append("### Changed\n\n");
if (changed.Count == 0)
{
    section.Append("No page changed.\n");
}

foreach (var result in changed)
{
    var detail = result.Size == result.ReferenceSize
        ? $"channel difference up to {result.Difference.MaxDifference} on {result.Difference.Pixels} pixels"
        : $"size {Size(result.Size)} instead of {Size(result.ReferenceSize)}";
    var diff = result.DiffImage is null ? string.Empty : $", diff `screenshots/diff/{result.Page}.png`";
    section.Append(CultureInfo.InvariantCulture, $"- `{result.Page}`: {detail}{diff}\n");
}

section.Append("\n### New\n\n");
section.Append(added.Count == 0
    ? "Every page has a reference.\n"
    : "No reference yet (does not fail the run; `tests/update-references.sh` adds it):\n\n");
foreach (var result in added)
{
    section.Append(CultureInfo.InvariantCulture, $"- `{result.Page}`\n");
}

if (notRendered.Count > 0)
{
    section.Append("\n### Not rendered\n\n")
        .Append("No screenshot to compare (see \"Failed to render\"; does not fail the run):\n\n");
    foreach (var result in notRendered)
    {
        section.Append(CultureInfo.InvariantCulture, $"- `{result.Page}`\n");
    }
}

File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
Console.WriteLine(
    $"Render comparison: {unchanged} of {results.Count} unchanged, {changed.Count} changed, {added.Count} new, {notRendered.Count} not rendered");
return changed.Count == 0 ? 0 : 1;

static string Size((int Width, int Height)? size) => size is { } s ? $"{s.Width}x{s.Height}" : "unreadable";
