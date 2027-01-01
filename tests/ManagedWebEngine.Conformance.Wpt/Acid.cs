using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>
/// A vendored Acid test of <c>tests/data/acid</c>: its name, the page it renders (also its id in the per-test baseline,
/// #1499: one test) and its reference page, both served from its folder.
/// </summary>
internal sealed record AcidTest(string Name, string TestPage, string ReferencePage)
{
    /// <summary>Acid1, the CSS1 test 5526c (#1602); its reference page shows the W3C's reference rendering.</summary>
    public static readonly AcidTest Acid1 = new("Acid1", "test5526c.htm", "reference.html");

    public static readonly AcidTest Acid2 = new("Acid2", "test.html#top", "reference.html");

    public string TestPng => $"{Name.ToLowerInvariant()}-test.png";

    public string ReferencePng => $"{Name.ToLowerInvariant()}-reference.png";
}

/// <summary>
/// The Acid steps (<c>--acid1</c>, <c>--acid2</c>): render the vendored test and its reference from the local static
/// server, compare them pixel by pixel and write both PNGs and the report section. Never fail on a failing Acid test.
/// </summary>
internal static class Acid
{
    public static async Task<int> RunAsync(AcidTest acid, string acidFolder, string resultsFolder, string screenshotsFolder, int width,
        int height, TimeSpan renderTimeout, string baselineFile = "-", GateOptions? gateOptions = null)
    {
        Directory.CreateDirectory(resultsFolder);
        Directory.CreateDirectory(screenshotsFolder);
        var renderFolder = Directory.CreateTempSubdirectory($"mwe-{acid.Name.ToLowerInvariant()}-").FullName;
        using var server = new StaticFileServer(acidFolder);
        Rendering test, reference;
        using (var worker = new RenderWorker(renderFolder, renderTimeout))
        {
            test = await worker.RenderAsync(server.BaseUrl + acid.TestPage);
            reference = await worker.RenderAsync(server.BaseUrl + acid.ReferencePage);
        }

        Directory.Delete(renderFolder, recursive: true);
        foreach (var (rendering, name) in new[] { (test, acid.TestPng), (reference, acid.ReferencePng) })
        {
            if (rendering.Png is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(screenshotsFolder, name), rendering.Png);
            }
        }

        PixelDifference? difference = test.Png is null || reference.Png is null ? null : PixelCompare.ComparePng(test.Png, reference.Png);
        var line = test.Png is null ? Line(acid, null, $"the test did not render: {test.Error}")
            : reference.Png is null ? Line(acid, null, $"the reference did not render: {reference.Error}")
            : Line(acid, difference, null);

        var section = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"## {acid.Name}\n\n")
            .Append(line).Append("\n\n")
            .Append(CultureInfo.InvariantCulture, $"`{acid.TestPage}` and `{acid.ReferencePage}` of `tests/data/acid/{acid.Name.ToLowerInvariant()}`, ")
            .Append(CultureInfo.InvariantCulture, $"rendered at {width}x{height}, scale 1, embedded fonts, compared pixel by pixel. ")
            .Append(CultureInfo.InvariantCulture, $"A failing {acid.Name} does not fail the run.\n\n");
        foreach (var (name, title) in new[] { (acid.TestPng, "Test"), (acid.ReferencePng, "Reference") })
        {
            section.Append(File.Exists(Path.Combine(screenshotsFolder, name))
                ? $"{title}: `screenshots/acid/{name}`\n\n![{acid.Name} {title.ToLowerInvariant()}](screenshots/acid/{name})\n\n"
                : $"{title}: `screenshots/acid/{name}` not written.\n\n");
        }

        var passed = difference is { Identical: true } ? 1 : 0;
        var (gateSection, exitCode) = BaselineGate.Finish(gateOptions ?? GateOptions.None, baselineFile, resultsFolder,
            new Dictionary<string, string> { [acid.TestPage] = passed == 1 ? BaselineGate.Pass : BaselineGate.Fail }, _ => true, complete: true,
            passed, 1);
        section.Append(gateSection);
        File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
        Console.WriteLine(line);
        return exitCode;
    }

    /// <summary>
    /// The report line: "Acid2: passed." for identical renderings, "Acid2: failed (N differing pixels)." otherwise, and
    /// "Acid2: failed (reason)." when a page did not render (<paramref name="difference"/> null); Acid1's alike.
    /// </summary>
    public static string Line(AcidTest acid, PixelDifference? difference, string? notRendered) => difference switch
    {
        null => $"{acid.Name}: failed ({notRendered}).",
        { Identical: true } => $"{acid.Name}: passed.",
        { Pixels: int.MaxValue } => $"{acid.Name}: failed (the test and the reference differ in size).",
        { Pixels: var pixels } => string.Create(CultureInfo.InvariantCulture, $"{acid.Name}: failed ({pixels} differing pixels)."),
    };
}
