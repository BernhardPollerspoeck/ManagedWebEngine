using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// A run over a site list: each site in ManagedWebEngine and in Chromium (when it starts), the similarity of both first screens,
/// then <c>results.json</c>, <c>summary.md</c> and <c>report-section.md</c> (the summary with its links one folder up) in the
/// results folder.
/// </summary>
internal static class RealSiteRun
{
    public static async Task<IReadOnlyList<SiteResult>> RunAsync(IReadOnlyList<Site> sites, string resultsFolder, RunOptions options)
    {
        Directory.CreateDirectory(resultsFolder);
        var total = Stopwatch.StartNew();
        var (chromium, chromiumError) = await ChromiumRunner.TryStartAsync();
        if (chromium is null)
        {
            Console.WriteLine($"Chromium not available: {chromiumError}");
        }

        var chromiumVersion = chromium?.Version;
        var results = new List<SiteResult>();
        try
        {
            foreach (var site in sites)
            {
                var engine = await EngineRunner.RunAsync(site, resultsFolder, options);
                Console.WriteLine($"ManagedWebEngine {site.Name}: {Describe(engine)}");
                BrowserResult? masked = null;
                if (options.FirefoxMask)
                {
                    masked = await EngineRunner.RunAsync(site, resultsFolder, options, masked: true);
                    Console.WriteLine($"ManagedWebEngine (Firefox mask) {site.Name}: {Describe(masked)}");
                }

                var other = chromium is null
                    ? BrowserResult.NotRun($"Chromium not available: {chromiumError}")
                    : await chromium.RunAsync(site, resultsFolder, options);
                if (chromium is not null)
                {
                    Console.WriteLine($"Chromium {site.Name}: {Describe(other)}");
                }

                var similarity = engine.Screenshot is { } ours && other.Screenshot is { } theirs
                    ? Similarity.ComparePngFiles(Path.Combine(resultsFolder, ours), Path.Combine(resultsFolder, theirs))
                    : null;
                results.Add(new SiteResult(site, engine, other, similarity, masked));
            }
        }
        finally
        {
            if (chromium is not null)
            {
                await chromium.DisposeAsync();
            }
        }

        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var json = new
        {
            Date = date,
            Width = RunOptions.Width,
            Height = RunOptions.Height,
            SiteTimeoutSeconds = options.SiteTimeout.TotalSeconds,
            SettleSeconds = options.Settle.TotalSeconds,
            options.FirefoxMask,
            ScriptEngine = options.ScriptEngineLabel,
            DurationSeconds = Math.Round(total.Elapsed.TotalSeconds, 1),
            Chromium = new { Version = chromiumVersion, NotAvailable = chromiumError },
            Sites = results.Select(result => new
            {
                result.Site.Name,
                result.Site.Url,
                NotReachable = Summary.NotReachable(result),
                result.Similarity,
                ManagedWebEngine = result.Engine,
                ManagedWebEngineFirefoxMask = result.EngineMasked,
                result.Chromium,
            }),
        };
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        jsonOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "results.json"), JsonSerializer.Serialize(json, jsonOptions));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "summary.md"),
            Summary.Build(results, chromiumVersion, chromiumError, options, date, total.Elapsed));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "report-section.md"),
            Summary.Build(results, chromiumVersion, chromiumError, options, date, total.Elapsed,
                imagePrefix: Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(resultsFolder)))));
        return results;
    }

    private static string Describe(BrowserResult result) =>
        Summary.Status(result)
        + (result.LoadSeconds is { } seconds ? $" in {seconds.ToString("0.0", CultureInfo.InvariantCulture)} s" : "")
        + $", {result.ErrorCount} errors, {result.FailedRequests.Count} failed requests"
        + (result.Reason is null ? "" : $" ({result.Reason})");
}
