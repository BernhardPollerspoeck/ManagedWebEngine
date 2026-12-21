using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>
/// The Acid2 step: renders the vendored test (<c>test.html#top</c>) and its reference (<c>reference.html</c>) from the
/// local static server, compares them pixel by pixel and writes both PNGs and the report section. Never fails on a
/// failing Acid2.
/// </summary>
internal static class Acid2
{
    public const string TestPng = "acid2-test.png";
    public const string ReferencePng = "acid2-reference.png";

    /// <summary>The page Acid2 renders, and its id in the per-test baseline (#1499): one test.</summary>
    public const string GateId = "test.html#top";

    public static async Task<int> RunAsync(string acid2Folder, string resultsFolder, string screenshotsFolder, int width, int height,
        TimeSpan renderTimeout, string baselineFile = "-", GateOptions? gateOptions = null)
    {
        Directory.CreateDirectory(resultsFolder);
        Directory.CreateDirectory(screenshotsFolder);
        var renderFolder = Directory.CreateTempSubdirectory("mwe-acid2-").FullName;
        using var server = new StaticFileServer(acid2Folder);
        Rendering test, reference;
        using (var worker = new RenderWorker(renderFolder, renderTimeout))
        {
            test = await worker.RenderAsync(server.BaseUrl + GateId);
            reference = await worker.RenderAsync(server.BaseUrl + "reference.html");
        }

        Directory.Delete(renderFolder, recursive: true);
        foreach (var (rendering, name) in new[] { (test, TestPng), (reference, ReferencePng) })
        {
            if (rendering.Png is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(screenshotsFolder, name), rendering.Png);
            }
        }

        PixelDifference? difference = test.Png is null || reference.Png is null ? null : PixelCompare.ComparePng(test.Png, reference.Png);
        var line = test.Png is null ? Line(null, $"the test did not render: {test.Error}")
            : reference.Png is null ? Line(null, $"the reference did not render: {reference.Error}")
            : Line(difference, null);

        var section = new StringBuilder()
            .Append("## Acid2\n\n")
            .Append(line).Append("\n\n")
            .Append(CultureInfo.InvariantCulture, $"`test.html#top` and `reference.html` of `tests/data/acid/acid2`, rendered at {width}x{height}, scale 1, ")
            .Append("embedded fonts, compared pixel by pixel. A failing Acid2 does not fail the run.\n\n");
        foreach (var (name, title) in new[] { (TestPng, "Test"), (ReferencePng, "Reference") })
        {
            section.Append(File.Exists(Path.Combine(screenshotsFolder, name))
                ? $"{title}: `screenshots/acid/{name}`\n\n![Acid2 {title.ToLowerInvariant()}](screenshots/acid/{name})\n\n"
                : $"{title}: `screenshots/acid/{name}` not written.\n\n");
        }

        var passed = difference is { Identical: true } ? 1 : 0;
        var (gateSection, exitCode) = BaselineGate.Finish(gateOptions ?? GateOptions.None, baselineFile, resultsFolder,
            new Dictionary<string, string> { [GateId] = passed == 1 ? BaselineGate.Pass : BaselineGate.Fail }, _ => true, complete: true, passed, 1);
        section.Append(gateSection);
        File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
        Console.WriteLine(line);
        return exitCode;
    }

    /// <summary>
    /// The report line: "Acid2: passed." for identical renderings, "Acid2: failed (N differing pixels)." otherwise, and
    /// "Acid2: failed (reason)." when a page did not render (<paramref name="difference"/> null).
    /// </summary>
    public static string Line(PixelDifference? difference, string? notRendered) => difference switch
    {
        null => $"Acid2: failed ({notRendered}).",
        { Identical: true } => "Acid2: passed.",
        { Pixels: int.MaxValue } => "Acid2: failed (the test and the reference differ in size).",
        { Pixels: var pixels } => string.Create(CultureInfo.InvariantCulture, $"Acid2: failed ({pixels} differing pixels)."),
    };
}
