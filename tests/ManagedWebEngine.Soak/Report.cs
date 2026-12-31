using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Soak;

/// <summary>
/// The results of a soak run in its folder: <c>samples.csv</c> (every sample), <c>events.csv</c> (crashes, hangs, the kill),
/// <c>memory.svg</c> (the resident set of every process over time) and <c>report.md</c> (settings, crash check, growth per
/// process with the leak suspects, crashes and hangs with time and site, the chart).
/// </summary>
internal static class Report
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly string[] Colors =
        ["#1f77b4", "#ff7f0e", "#2ca02c", "#d62728", "#9467bd", "#8c564b", "#e377c2", "#7f7f7f", "#bcbd22", "#17becf", "#000000", "#aec7e8"];

    public static void Write(string folder, SoakOptions options, SoakResult result, IReadOnlyList<Growth> growth)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "samples.csv"), SamplesCsv(result.Samples));
        File.WriteAllText(Path.Combine(folder, "events.csv"), EventsCsv(result.Events));
        File.WriteAllText(Path.Combine(folder, "memory.svg"), Chart(result.Samples));
        File.WriteAllText(Path.Combine(folder, "report.md"), Markdown(options, result, growth));
        File.WriteAllText(Path.Combine(folder, "verdict.txt"), Verdict(result, growth));
    }

    /// <summary>
    /// The verdict of the run for the nightly report (#1502), <c>verdict.txt</c>: "passed" or "failed", a tab and the reason in
    /// one line. Failed with a leak suspect, a failed crash check or a run that stopped early (an exception: the figures stop
    /// where it did); a cancelled run is no verdict either way and counts as failed too, as it did not run to its end.
    /// </summary>
    public static string Verdict(SoakResult result, IReadOnlyList<Growth> growth)
    {
        var reasons = new List<string>();
        var suspects = growth.Where(g => g.Suspect).ToList();
        if (suspects.Count > 0)
        {
            reasons.Add($"{suspects.Count} leak suspect(s): {string.Join(", ", suspects.Select(g => $"{g.Process} {g.MbPerHour.ToString("0.0", Invariant)} MB/h"))}");
        }

        if (result.Kill.Done && !result.Kill.Passed)
        {
            reasons.Add($"crash check failed: {result.Kill.Detail}");
        }

        foreach (var stopped in result.Events.Where(e => e.Kind == "stopped"))
        {
            reasons.Add($"stopped after {stopped.Elapsed.TotalMinutes.ToString("0.0", Invariant)} min: {stopped.Detail}");
        }

        var crashes = result.Events.Count(e => e.Kind == "crash");
        var hangs = result.Events.Count(e => e.Kind == "hang");
        var ran = $"{result.Elapsed.TotalMinutes.ToString("0", Invariant)} min, {crashes} crashes, {hangs} hangs, {growth.Count} processes rated";
        var text = reasons.Count == 0 ? $"no leak suspect, crash check {(result.Kill.Done ? "passed" : "not done")} ({ran})" : $"{string.Join("; ", reasons)} ({ran})";
        return $"{(reasons.Count == 0 ? "passed" : "failed")}\t{text.Replace('\t', ' ').Replace('\n', ' ')}\n";
    }

    public static string SamplesCsv(IEnumerable<Sample> samples)
    {
        var csv = new StringBuilder("elapsed_s,process,pid,rss_mb,managed_heap_mb,gen2_collections,site\n");
        foreach (var s in samples)
        {
            csv.Append(Invariant, $"{s.Elapsed.TotalSeconds:0},{s.Process},{s.Pid},{GrowthRating.Mb(s.RssBytes):0.0},")
                .Append(s.ManagedHeapBytes is { } heap ? GrowthRating.Mb(heap).ToString("0.0", Invariant) : "").Append(',')
                .Append(s.Gen2Collections?.ToString(Invariant) ?? "").Append(',')
                .Append(s.Site ?? "").Append('\n');
        }

        return csv.ToString();
    }

    public static string EventsCsv(IEnumerable<SoakEvent> events)
    {
        var csv = new StringBuilder("elapsed_s,kind,tab,site,detail\n");
        foreach (var e in events)
        {
            csv.Append(Invariant, $"{e.Elapsed.TotalSeconds:0},{e.Kind},{e.Tab},{e.Site},\"{e.Detail.Replace("\"", "\"\"", StringComparison.Ordinal)}\"\n");
        }

        return csv.ToString();
    }

    public static string Markdown(SoakOptions options, SoakResult result, IReadOnlyList<Growth> growth)
    {
        // The run on the own JavaScript engine (#1583) has a heading of its own, so report.md can hold both runs.
        var md = new StringBuilder(options.OwnScriptEngine ? "# Soak run (Script.IL)\n\n" : "# Soak run\n\n");
        md.Append(Invariant, $"{options.Tabs} pages out of process on {options.ScriptEngineLabel}, {result.Elapsed.TotalMinutes:0.0} min of {options.Duration.TotalMinutes:0} min, ")
            .Append(Invariant, $"a sample every {options.Interval.TotalSeconds:0} s, {options.Dwell.TotalSeconds:0} s per site, ")
            .Append(Invariant, $"warm-up {options.Warmup.TotalMinutes:0.#} min per process, threshold {options.ThresholdMbPerHour:0.#} MB/h.\n\n");

        var suspects = growth.Where(g => g.Suspect).ToList();
        md.Append("## Verdict\n\n")
            .Append(suspects.Count == 0
                ? "No leak suspect: no process grew steadily faster than the threshold after its warm-up.\n"
                : $"{suspects.Count} leak suspect(s): {string.Join(", ", suspects.Select(g => $"{g.Process} ({g.MbPerHour.ToString("0.0", Invariant)} MB/h)"))}.\n")
            .Append(Invariant, $"\nCrash check: {(result.Kill.Done ? result.Kill.Passed ? "passed" : "FAILED" : "not done")}: {result.Kill.Detail}.\n");

        md.Append("\n## Growth per process after its warm-up\n\n")
            .Append(Invariant, $"A leak suspect grows faster than the threshold with R² of at least {GrowthRating.MinRSquared:0.0#} (steady growth).\n\n");
        if (growth.Count == 0)
        {
            md.Append(Invariant, $"No series has {GrowthRating.MinSamples} samples after the warm-up.\n");
        }
        else
        {
            md.Append("| Process | PID | Samples | First MB | Last MB | MB/h | R² | Leak suspect |\n|---|---:|---:|---:|---:|---:|---:|---|\n");
            foreach (var g in growth)
            {
                md.Append(Invariant, $"| {g.Process} | {(g.Pid == 0 ? "-" : g.Pid.ToString(Invariant))} | {g.Samples} | {g.FirstMb:0.0} | {g.LastMb:0.0} | {g.MbPerHour:0.0} | {g.RSquared:0.00} | {(g.Suspect ? "**yes**" : "no")} |\n");
            }
        }

        md.Append("\n## Crashes and hangs\n\n");
        if (result.Events.Count == 0)
        {
            md.Append("None.\n");
        }
        else
        {
            md.Append("| Time | Kind | Page | Site | Detail |\n|---|---|---:|---|---|\n");
            foreach (var e in result.Events)
            {
                md.Append(Invariant, $"| {e.Elapsed:hh\\:mm\\:ss} | {e.Kind} | {e.Tab} | {e.Site} | {e.Detail.Replace("|", "\\|", StringComparison.Ordinal)} |\n");
            }
        }

        md.Append("\n## Memory\n\n![Resident set per process](memory.svg)\n\nEvery sample: `samples.csv`; the events: `events.csv`.\n");
        return md.ToString();
    }

    /// <summary>The resident set of every process name over the minutes of the run, a line each, in MB.</summary>
    public static string Chart(IReadOnlyList<Sample> samples)
    {
        const int width = 900, height = 420, left = 60, right = 160, top = 20, bottom = 40;
        var series = samples.GroupBy(s => s.Process).ToList();
        var maxMinutes = Math.Max(1, samples.Count == 0 ? 1 : samples.Max(s => s.Elapsed.TotalMinutes));
        var maxMb = Math.Max(1, samples.Count == 0 ? 1 : samples.Max(s => GrowthRating.Mb(s.RssBytes))) * 1.1;
        double X(double minutes) => left + minutes / maxMinutes * (width - left - right);
        double Y(double mb) => height - bottom - mb / maxMb * (height - top - bottom);
        var svg = new StringBuilder();
        svg.Append(Invariant, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" font-family=\"sans-serif\" font-size=\"11\">\n")
            .Append(Invariant, $"<rect width=\"{width}\" height=\"{height}\" fill=\"#fff\"/>\n")
            .Append(Invariant, $"<line x1=\"{left}\" y1=\"{height - bottom}\" x2=\"{width - right}\" y2=\"{height - bottom}\" stroke=\"#000\"/>\n")
            .Append(Invariant, $"<line x1=\"{left}\" y1=\"{top}\" x2=\"{left}\" y2=\"{height - bottom}\" stroke=\"#000\"/>\n")
            .Append(Invariant, $"<text x=\"{(left + width - right) / 2}\" y=\"{height - 8}\" text-anchor=\"middle\">minutes</text>\n")
            .Append(Invariant, $"<text x=\"12\" y=\"{top + 10}\">RSS MB</text>\n");
        for (var i = 0; i <= 4; i++)
        {
            var mb = maxMb * i / 4;
            var minutes = maxMinutes * i / 4;
            svg.Append(Invariant, $"<text x=\"{left - 4}\" y=\"{Y(mb) + 4:0.0}\" text-anchor=\"end\">{mb:0}</text>\n")
                .Append(Invariant, $"<text x=\"{X(minutes):0.0}\" y=\"{height - bottom + 14}\" text-anchor=\"middle\">{minutes:0}</text>\n");
        }

        for (var i = 0; i < series.Count; i++)
        {
            var color = Colors[i % Colors.Length];
            var points = string.Join(' ', series[i].OrderBy(s => s.Elapsed)
                .Select(s => string.Create(Invariant, $"{X(s.Elapsed.TotalMinutes):0.0},{Y(GrowthRating.Mb(s.RssBytes)):0.0}")));
            svg.Append(Invariant, $"<polyline fill=\"none\" stroke=\"{color}\" stroke-width=\"1.5\" points=\"{points}\"/>\n")
                .Append(Invariant, $"<rect x=\"{width - right + 10}\" y=\"{top + i * 16}\" width=\"10\" height=\"10\" fill=\"{color}\"/>\n")
                .Append(Invariant, $"<text x=\"{width - right + 26}\" y=\"{top + i * 16 + 9}\">{series[i].Key}</text>\n");
        }

        return svg.Append("</svg>\n").ToString();
    }
}
