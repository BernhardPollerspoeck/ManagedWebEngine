using System.Globalization;
using System.Text;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// The Markdown summary of a run (the section "Real sites"): a table of every site in both browsers, then per site both first
/// screens side by side, links to the full pages and the first errors and failed requests.
/// </summary>
internal static class Summary
{
    /// <summary>How many errors, failed requests and fonts each site's section lists per browser.</summary>
    public const int FirstFew = 3;

    /// <summary>
    /// The summary. <paramref name="imagePrefix"/> goes before every link to a screenshot: empty for the summary next to the
    /// screenshots, the results folder's name for a report one folder up.
    /// </summary>
    public static string Build(IReadOnlyList<SiteResult> results, string? chromiumVersion, string? chromiumError, RunOptions options,
        string date, TimeSpan duration, string imagePrefix = "")
    {
        // The run on the own JavaScript engine (#1583) has a heading of its own, so report.md can hold both runs.
        var text = new StringBuilder(options.OwnScriptEngine ? "## Real sites (Script.IL)\n\n" : "## Real sites\n\n");
        var engineLoaded = results.Count(r => r.Engine.Status == PageStatus.Loaded);
        var chromiumLoaded = results.Count(r => r.Chromium.Status == PageStatus.Loaded);
        var unreachable = results.Count(NotReachable);
        text.Append(CultureInfo.InvariantCulture, $"{results.Count} sites. ManagedWebEngine loaded **{engineLoaded}**. ")
            .Append(chromiumError is null
                ? $"Chromium {chromiumVersion} loaded **{chromiumLoaded}**. "
                : $"Chromium: not run ({chromiumError}). ")
            .Append(unreachable > 0 ? $"Not reachable from either browser: {unreachable}." : "")
            .Append("\n\n");
        var masked = results.Any(r => r.EngineMasked is not null);
        if (masked)
        {
            text.Append("| Site | ManagedWebEngine | s | Errors | Failed requests | Firefox mask | s | Errors | Failed requests | Chromium | s | Errors | Failed requests | Similarity |\n")
                .Append("|---|---|---:|---:|---:|---|---:|---:|---:|---|---:|---:|---:|---:|\n");
        }
        else
        {
            text.Append("| Site | ManagedWebEngine | s | Errors | Failed requests | Chromium | s | Errors | Failed requests | Similarity |\n")
                .Append("|---|---|---:|---:|---:|---|---:|---:|---:|---:|\n");
        }

        foreach (var result in results)
        {
            text.Append(CultureInfo.InvariantCulture, $"| [{result.Site.Name}]({result.Site.Url}) | {Row(result.Engine)} | ")
                .Append(masked ? Row(result.EngineMasked ?? BrowserResult.NotRun("")) + " | " : "")
                .Append(CultureInfo.InvariantCulture, $"{Row(result.Chromium)} | {Percent(result.Similarity)} |\n");
        }

        text.Append('\n')
            .Append(CultureInfo.InvariantCulture, $"Each site in a fresh headless ManagedWebEngine (its own identity{(masked ? "; Firefox mask: once more with the Firefox identity for the site" : ", no mask")}) and a fresh Chromium page at {RunOptions.Width}×{RunOptions.Height}, scale 1, no cookies kept between sites, no cookie banner clicked. ")
            .Append(CultureInfo.InvariantCulture, $"s: seconds to the load event (timeout {options.SiteTimeout.TotalSeconds:0} s), then {options.Settle.TotalSeconds:0.#} s to settle before the screenshots. ")
            .Append("Errors: console messages at error level and uncaught script errors. Failed requests: failed, blocked or cancelled requests and HTTP status 400 and up. ")
            .Append(CultureInfo.InvariantCulture, $"Similarity: a rough indicator, not a pass or fail: the share of {Similarity.BlockSize}×{Similarity.BlockSize} px blocks of both first screens whose mean colours differ by at most {Similarity.Tolerance} of 255. ")
            .Append(options.CacheFolder is null
                ? ""
                : string.Create(CultureInfo.InvariantCulture,
                    $"HTTP cache on disk (#1431, kept across sites and runs, as in the demo window): {results.Sum(r => r.Engine.NetworkRequests ?? 0)} GET requests went to the network, {results.Sum(r => r.Engine.CacheHits ?? 0)} were served from the cache. "))
            .Append(CultureInfo.InvariantCulture, $"Took {duration.TotalMinutes:0.0} min ({date}). It never changes the exit code. All numbers: `results.json`.\n");

        if (options.LayoutMetrics)
        {
            StyleAndLayout(text, results);
        }

        foreach (var result in results)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n### {result.Site.Name}\n\n{result.Site.Url}\n\n");
            if (NotReachable(result))
            {
                text.Append("Not reachable: ").Append(Cell(result.Engine.Reason ?? "")).Append('\n');
                continue;
            }

            if (result.EngineMasked is { } firefox)
            {
                text.Append("| ManagedWebEngine | Firefox mask | Chromium |\n|---|---|---|\n")
                    .Append(CultureInfo.InvariantCulture, $"| {Image(result.Site, "ManagedWebEngine", result.Engine.Screenshot, imagePrefix)} | {Image(result.Site, "ManagedWebEngine with the Firefox mask", firefox.Screenshot, imagePrefix)} | {Image(result.Site, "Chromium", result.Chromium.Screenshot, imagePrefix)} |\n")
                    .Append(CultureInfo.InvariantCulture, $"| {FullPage(result.Engine.FullPageScreenshot, imagePrefix)} | {FullPage(firefox.FullPageScreenshot, imagePrefix)} | {FullPage(result.Chromium.FullPageScreenshot, imagePrefix)} |\n\n");
            }
            else
            {
                text.Append("| ManagedWebEngine | Chromium |\n|---|---|\n")
                    .Append(CultureInfo.InvariantCulture, $"| {Image(result.Site, "ManagedWebEngine", result.Engine.Screenshot, imagePrefix)} | {Image(result.Site, "Chromium", result.Chromium.Screenshot, imagePrefix)} |\n")
                    .Append(CultureInfo.InvariantCulture, $"| {FullPage(result.Engine.FullPageScreenshot, imagePrefix)} | {FullPage(result.Chromium.FullPageScreenshot, imagePrefix)} |\n\n");
            }

            Findings(text, "ManagedWebEngine", result.Engine);
            if (result.EngineMasked is { } firefoxResult)
            {
                Findings(text, "ManagedWebEngine (Firefox mask)", firefoxResult);
            }

            Findings(text, "Chromium", result.Chromium);
        }

        return text.ToString();
    }

    /// <summary>A site neither browser could reach (Chromium not reachable or not run).</summary>
    public static bool NotReachable(SiteResult result) =>
        result.Engine.Status == PageStatus.NotReachable && result.Chromium.Status is PageStatus.NotReachable or PageStatus.NotRun;

    public static string Status(BrowserResult result) => result.Status switch
    {
        PageStatus.Loaded => result.HttpStatus is >= 400 and var code ? $"loaded (HTTP {code})" : "loaded",
        PageStatus.TimedOut => "timed out",
        PageStatus.NotReachable => "not reachable",
        PageStatus.Failed => "failed",
        _ => "not run",
    };

    public static string Percent(double? similarity) =>
        similarity is { } value ? "~" + (value * 100).ToString("0", CultureInfo.InvariantCulture) + " %" : "-";

    /// <summary>A table cell's text: one line, pipes escaped, at most 200 characters.</summary>
    public static string Cell(string text)
    {
        var cell = text.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
        return cell.Length > 200 ? cell[..200] + "…" : cell;
    }

    private static string Row(BrowserResult result) => result.Status is PageStatus.NotRun or PageStatus.NotReachable
        ? $"{Status(result)} | | |"
        : string.Create(CultureInfo.InvariantCulture,
            $"{Status(result)} | {(result.LoadSeconds is { } seconds ? seconds.ToString("0.0", CultureInfo.InvariantCulture) : "-")} | {result.ErrorCount} | {result.FailedRequests.Count}");

    private static string Image(Site site, string browser, string? path, string prefix) =>
        path is null ? "no screenshot" : $"![{site.Name} in {browser}]({Link(prefix, path)})";

    private static string FullPage(string? path, string prefix) => path is null ? "" : $"[full page]({Link(prefix, path)})";

    private static string Link(string prefix, string path)
    {
        var relative = path.Replace('\\', '/');
        return prefix.Length == 0 ? relative : prefix.TrimEnd('/') + "/" + relative;
    }

    private static void Findings(StringBuilder text, string browser, BrowserResult result)
    {
        text.Append(CultureInfo.InvariantCulture,
            $"**{browser}**: {Status(result)}{(result.Reason is null ? "" : " (" + Cell(result.Reason) + ")")}, {result.ConsoleErrors.Count} console errors, {result.ScriptErrors.Count} uncaught script errors, {result.FailedRequests.Count} failed requests, {result.FailedFonts.Count} web fonts failed.\n");
        if (result.Evidence is { } evidence)
        {
            text.Append(CultureInfo.InvariantCulture, $"- page: {Cell(evidence.FinalUrl ?? "unknown URL")}, title \"{Cell(evidence.Title ?? "")}\", {(evidence.Iframes is { } iframes ? iframes.ToString(CultureInfo.InvariantCulture) : "?")} iframes, {evidence.Documents} documents committed\n")
                .Append(CultureInfo.InvariantCulture, $"- script {Ms(evidence.ScriptMs)}, tasks {Ms(evidence.TaskMs)}, long tasks {(evidence.LongTasks is { } count ? count.ToString(CultureInfo.InvariantCulture) : "?")} ({Ms(evidence.LongTaskMs)})")
                .Append(evidence.LongestTasks.Count > 0 ? ", longest: " + Cell(string.Join("; ", evidence.LongestTasks)) : "")
                .Append('\n');
            if (!string.IsNullOrEmpty(evidence.Text))
            {
                text.Append("- text: `").Append(Code(evidence.Text)).Append("`\n");
            }
        }

        foreach (var error in result.ScriptErrors.Take(FirstFew))
        {
            // The first line is the message; the first frames of its stack (#1449) follow as a nested list.
            var lines = error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            text.Append("- script: `").Append(Code(lines.Length > 0 ? lines[0] : error)).Append("`\n");
            foreach (var frame in lines.Skip(1).Take(FirstFew))
            {
                text.Append("  - `").Append(Code(frame)).Append("`\n");
            }
        }

        foreach (var error in result.ConsoleErrors.Take(FirstFew))
        {
            text.Append("- console: `").Append(Code(error)).Append("`\n");
        }

        foreach (var request in result.FailedRequests.Take(FirstFew))
        {
            text.Append("- request: ").Append(Cell(request.Reason)).Append(" `").Append(Code(request.Url)).Append("`\n");
        }

        foreach (var font in result.FailedFonts.Take(FirstFew))
        {
            text.Append("- font: ").Append(Cell(font.Reason)).Append(" `").Append(Code(font.Url)).Append("`\n");
        }

        text.Append('\n');
    }

    /// <summary>The section "Style and layout" (#1477): the engine's figures per site, with the Firefox mask a row of its own.</summary>
    private static void StyleAndLayout(StringBuilder text, IReadOnlyList<SiteResult> results)
    {
        text.Append("\n### Style and layout\n\n")
            .Append("| Site | Run | Style recalcs | Style ms | Layouts | Layout ms | Long tasks StyleLayout | their ms | longest ms | Restyled elements | Full style recalcs |\n")
            .Append("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---|\n");
        foreach (var result in results)
        {
            LayoutRow(text, result.Site, "ManagedWebEngine", result.Engine);
            if (result.EngineMasked is { } firefox)
            {
                LayoutRow(text, result.Site, "Firefox mask", firefox);
            }
        }

        text.Append("\nThe engine's performance counters at the end of the settle time, before the screenshots (the page's whole lifetime, ")
            .Append("forced layouts of scripts included); long tasks StyleLayout: the tasks over 50 ms that went mostly to style and layout, ")
            .Append("among the latest 50 long tasks the engine keeps. Restyled elements: the elements the style engine computed again; ")
            .Append("full style recalcs: the style updates that styled the whole document (or its root's or body's subtree) again, by reason ")
            .Append("(Initial, StyleSheets, Viewport, Insertion under the document, its root or body, Attribute of the root or body, Other). ")
            .Append("`-`: the engine did not answer.\n");

        text.Append("\n#### Longest tasks\n\n")
            .Append("| Site | Run | Task ms | Script ms | Style ms | Layout ms | Box tree ms | Text ms | Parse ms | Paint ms | Raster ms | Image decode ms | Wait ms | Rest ms | Assigned | Restyled | Full recalcs |\n")
            .Append("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|\n");
        foreach (var result in results)
        {
            TaskRows(text, result.Site, "ManagedWebEngine", result.Engine);
            if (result.EngineMasked is { } firefox)
            {
                TaskRows(text, result.Site, "Firefox mask", firefox);
            }
        }

        text.Append("\nThe page's five longest tasks of its lifetime (the engine keeps the 20 longest), where their time went (#1648): box tree ")
            .Append("is a part of layout; text (shaping and fonts) and image decode count wherever they ran, in layout and paint too; wait ")
            .Append("(the engine thread waiting for a module script) is a part of script; rest is what no counter holds, and assigned the ")
            .Append("share of the task that is not rest.\n");
    }

    private static void TaskRows(StringBuilder text, Site site, string run, BrowserResult result)
    {
        foreach (var task in result.Evidence?.Layout?.LongestTasks ?? [])
        {
            var full = task.FullStyleRecalcs == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{task.FullStyleRecalcs} ({Cell(task.Reasons)})");
            text.Append(CultureInfo.InvariantCulture,
                $"| {site.Name} | {run} | {task.DurationMs:0} | {task.ScriptMs:0} | {task.StyleMs:0} | {task.LayoutMs:0} | {task.BoxTreeMs:0} | {task.TextMs:0} | {task.ParseMs:0} | {task.PaintMs:0} | {task.RasterMs:0} | {task.ImageDecodeMs:0} | {task.WaitMs:0} | {task.OtherMs:0} | {Assigned(task)} | {task.RestyledElements} | {full} |\n");
        }
    }

    private static string Assigned(LongTaskSplit task) =>
        task.DurationMs <= 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{(task.DurationMs - task.OtherMs) / task.DurationMs:0%}");

    private static void LayoutRow(StringBuilder text, Site site, string run, BrowserResult result)
    {
        text.Append(CultureInfo.InvariantCulture, $"| {site.Name} | {run} | ");
        text.Append(result.Evidence?.Layout is { } layout
            ? string.Create(CultureInfo.InvariantCulture,
                $"{layout.StyleRecalcs} | {layout.StyleMs:0} | {layout.Layouts} | {layout.LayoutMs:0} | {layout.StyleLayoutTasks} | {layout.StyleLayoutTaskMs:0} | {layout.LongestStyleLayoutTaskMs:0} | {layout.RestyledElements} | {(layout.FullStyleRecalcs.Length == 0 ? "-" : Cell(layout.FullStyleRecalcs))} |\n")
            : "- | - | - | - | - | - | - | - | - |\n");
    }

    private static string Ms(double? ms) => ms is { } value ? value.ToString("0", CultureInfo.InvariantCulture) + " ms" : "? ms";

    private static string Code(string text) => Cell(text).Replace('`', '\'');
}
