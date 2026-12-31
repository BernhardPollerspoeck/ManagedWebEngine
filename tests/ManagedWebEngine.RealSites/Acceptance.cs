using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// One state of a site in one browser (#1490): after the load (the first) or after one step. Label: "load" or the step as
/// written in the list. Screenshot: the first screen afterwards, relative to the results folder (null when none was taken).
/// Problem: why the step could not be done (its target missing, invisible or covered); null when it was done. Errors: the
/// console messages at error level and uncaught script errors that came during it; LongTasks and LongTaskMs: its tasks over
/// 50 ms (null where the browser could not tell).
/// </summary>
internal sealed record StepOutcome(string Label, string? Screenshot, string? Problem, IReadOnlyList<string> Errors, int? LongTasks,
    double? LongTaskMs);

/// <summary>
/// A site with its steps in one browser: how the load went (as in the real-site check), the crash (the page or the engine
/// process died) or hang (the engine did not answer in time and was stopped), and the states after the load and each step.
/// </summary>
internal sealed record AcceptanceBrowser(PageStatus Status, string? Reason, string? Crash, string? Hang, IReadOnlyList<StepOutcome> Steps)
{
    public static AcceptanceBrowser NotRun(string reason) => new(PageStatus.NotRun, reason, null, null, []);
}

/// <summary>A site of the acceptance check in both browsers, the similarity of each state's screenshots and the verdict.</summary>
internal sealed record AcceptanceResult(AcceptanceSite Site, AcceptanceBrowser Engine, AcceptanceBrowser Chromium,
    IReadOnlyList<double?> Similarities, IReadOnlyList<string> Reasons)
{
    /// <summary>Why the site could not be measured (<see cref="Acceptance.NotMeasurable"/>), or null when it could.</summary>
    public string? NotMeasurableReason => Acceptance.NotMeasurable(Engine, Chromium);

    /// <summary>The site could not be measured: a network failure in both browsers, no verdict either way.</summary>
    public bool NotMeasurable => NotMeasurableReason is not null;

    public bool Passed => !NotMeasurable && Reasons.Count == 0;

    public bool Failed => !NotMeasurable && Reasons.Count > 0;

    /// <summary>The verdict as the report writes it: "passed", "failed" or "not measurable".</summary>
    public string Verdict => NotMeasurable ? "not measurable" : Passed ? "passed" : "failed";
}

/// <summary>
/// The acceptance check of real sites (#1490, acceptance criterion C of release 1): every site of the acceptance list in
/// ManagedWebEngine and in Chromium, each loaded and then operated step by step (scroll, click, type, key, navigate) through
/// real input events, a screenshot of both after the load and after every step, and a verdict per site by
/// <see cref="Judge"/>. Writes <c>report.md</c> and <c>results.json</c>; the program's exit code is 1 when a site fails.
/// </summary>
internal static class Acceptance
{
    /// <summary>
    /// The script both browsers evaluate to find a step's target: the first element matching the selector that has a box, the
    /// middle of that box in the viewport, and whether that point hits the element (or one inside it), as JSON.
    /// </summary>
    public static string TargetScript(string selector) =>
        "(function (selector) { var all; try { all = document.querySelectorAll(selector); } catch (e) { return JSON.stringify({ found: false, error: String(e) }); } " +
        "for (var i = 0; i < all.length; i++) { var r = all[i].getBoundingClientRect(); if (r.width > 0 && r.height > 0) { " +
        "var x = r.left + r.width / 2, y = r.top + r.height / 2, hit = null; " +
        "if (x >= 0 && y >= 0 && x < window.innerWidth && y < window.innerHeight) { var h = document.elementFromPoint(x, y); hit = !!h && (h === all[i] || all[i].contains(h)); } " +
        "return JSON.stringify({ found: true, visible: true, x: x, y: y, hit: hit }); } } " +
        "return JSON.stringify({ found: all.length > 0, visible: false }); })(" + JsonSerializer.Serialize(selector) + ")";

    /// <summary>The answer of <see cref="TargetScript"/>; not found when it is not that JSON.</summary>
    public static (bool Found, bool Visible, double X, double Y, bool? Hit) ParseTarget(string? json)
    {
        if (json is null)
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                // The engine hands back the string's JSON: the target's JSON is inside it.
                return ParseTarget(root.GetString());
            }

            var visible = root.TryGetProperty("visible", out var v) && v.GetBoolean();
            return (root.GetProperty("found").GetBoolean(), visible,
                visible ? root.GetProperty("x").GetDouble() : 0, visible ? root.GetProperty("y").GetDouble() : 0,
                visible && root.GetProperty("hit").ValueKind is JsonValueKind.True or JsonValueKind.False ? root.GetProperty("hit").GetBoolean() : null);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return default;
        }
    }

    /// <summary>
    /// Why a click target cannot be clicked, or null when it can: no element matches, none has a box, its middle is outside the
    /// viewport (after one scroll towards it) or another element covers it.
    /// </summary>
    public static string? TargetProblem(string selector, (bool Found, bool Visible, double X, double Y, bool? Hit) target) => target switch
    {
        { Found: false } => $"no element matches \"{selector}\"",
        { Visible: false } => $"no element matching \"{selector}\" is visible",
        { Hit: null } => $"\"{selector}\" is outside the viewport",
        { Hit: false } => $"\"{selector}\" is covered by another element",
        _ => null,
    };

    /// <summary>Whether a target's middle lies outside the viewport, so the browser scrolls towards it first.</summary>
    public static bool OutsideViewport((bool Found, bool Visible, double X, double Y, bool? Hit) target) =>
        target.Visible && (target.Y < 0 || target.Y >= RunOptions.Height || target.X < 0 || target.X >= RunOptions.Width);

    /// <summary>The screenshot of state <paramref name="index"/> of a browser, relative to the results folder.</summary>
    public static string ScreenshotPath(string site, int index, string browser) =>
        Path.Combine(site, string.Create(CultureInfo.InvariantCulture, $"step-{index:00}-{browser}.png"));

    /// <summary>The label of state <paramref name="index"/>: "load", then the steps as written.</summary>
    public static string Label(AcceptanceSite site, int index) => index == 0 ? "load" : site.Steps[index - 1].ToString();

    /// <summary>
    /// Why a site is "not measurable" (#1502), or null: the engine neither crashed nor hung, and neither browser reached the load
    /// event because of the network (no load event within the timeout, or no connection) - the same site in both browsers
    /// failing to load is the network's doing, not the engine's, so it is no failure and no pass. Where only the engine times out
    /// or cannot connect, or the engine crashes or hangs, the verdict stands.
    /// </summary>
    public static string? NotMeasurable(AcceptanceBrowser engine, AcceptanceBrowser chromium) =>
        engine.Crash is null && engine.Hang is null && IsNetworkFailure(engine.Status) && IsNetworkFailure(chromium.Status)
            ? $"the site did not load because of the network, in the engine ({Summary.Status(Outcome(engine))}) and in Chromium ({Summary.Status(Outcome(chromium))})"
            : null;

    private static bool IsNetworkFailure(PageStatus status) => status is PageStatus.TimedOut or PageStatus.NotReachable;

    private static BrowserResult Outcome(AcceptanceBrowser browser) => new(browser.Status, null, null, null, [], [], [], [], null, null);

    /// <summary>
    /// The verdict's rules, in this order; the site passes when none applies (the reasons it fails otherwise); a site whose load
    /// fails in both browsers for the network's sake is not judged at all (<see cref="NotMeasurable"/>):
    /// 1. the engine did not crash (page, renderer or engine process) and did not hang (no answer in time, stopped);
    /// 2. Chromium ran (without it there is nothing to compare with);
    /// 3. the engine reached the load event within the timeout, unless Chromium did not either;
    /// 4. every step was done in the engine: its target present, visible and not covered at its middle (a target Chromium
    ///    cannot click either is named as a step that is out of date, and still fails);
    /// 5. after the load and after every step both screenshots exist and their similarity is at least the site's minimum (after
    ///    a crash or hang: the states the engine reached).
    /// Console errors and long tasks are reported, not judged.
    /// </summary>
    public static IReadOnlyList<string> Judge(AcceptanceSite site, AcceptanceBrowser engine, AcceptanceBrowser chromium,
        IReadOnlyList<double?> similarities)
    {
        var reasons = new List<string>();
        if (engine.Crash is { } crash)
        {
            reasons.Add($"crash: {crash}");
        }

        if (engine.Hang is { } hang)
        {
            reasons.Add($"hang: {hang}");
        }

        if (chromium.Status == PageStatus.NotRun)
        {
            reasons.Add($"no comparison: {chromium.Reason}");
            return reasons;
        }

        if (engine.Status is PageStatus.NotReachable or PageStatus.Failed
            || (engine.Status == PageStatus.TimedOut && chromium.Status == PageStatus.Loaded))
        {
            reasons.Add($"load: {Summary.Status(new BrowserResult(engine.Status, null, null, null, [], [], [], [], null, null))}"
                + (engine.Reason is null ? "" : $" ({engine.Reason})"));
        }

        for (var i = 1; i < engine.Steps.Count; i++)
        {
            if (engine.Steps[i].Problem is { } problem)
            {
                var stale = i < chromium.Steps.Count && chromium.Steps[i].Problem is not null;
                reasons.Add($"step {i} ({engine.Steps[i].Label}): {problem}" + (stale ? " (in Chromium too: the step is out of date)" : ""));
            }
        }

        // After a crash or hang the states that never came are not listed once more as missing screenshots.
        var states = engine.Crash is null && engine.Hang is null ? Math.Max(engine.Steps.Count, chromium.Steps.Count) : engine.Steps.Count;
        for (var i = 0; i < states; i++)
        {
            var label = i == 0 ? "load" : $"step {i}";
            var similarity = i < similarities.Count ? similarities[i] : null;
            if (similarity is null)
            {
                var missing = i >= engine.Steps.Count || engine.Steps[i].Screenshot is null ? "ManagedWebEngine" : "Chromium";
                reasons.Add($"{label}: no screenshot of {missing}");
            }
            else if (similarity < site.MinSimilarity)
            {
                reasons.Add($"{label}: similarity {Summary.Percent(similarity)} below {Summary.Percent(site.MinSimilarity).TrimStart('~')}");
            }
        }

        return reasons;
    }

    public static async Task<IReadOnlyList<AcceptanceResult>> RunAsync(IReadOnlyList<AcceptanceSite> sites, string resultsFolder, RunOptions options)
    {
        Directory.CreateDirectory(resultsFolder);
        var total = Stopwatch.StartNew();
        var (chromium, chromiumError) = await ChromiumRunner.TryStartAsync();
        if (chromium is null)
        {
            Console.WriteLine($"Chromium not available: {chromiumError}");
        }

        var chromiumVersion = chromium?.Version;
        var results = new List<AcceptanceResult>();
        try
        {
            foreach (var site in sites)
            {
                var engine = await EngineSteps.RunAsync(site, resultsFolder, options);
                var other = chromium is null
                    ? AcceptanceBrowser.NotRun($"Chromium not available: {chromiumError}")
                    : await chromium.RunStepsAsync(site, resultsFolder, options);
                var similarities = Enumerable.Range(0, Math.Max(engine.Steps.Count, other.Steps.Count))
                    .Select(i => i < engine.Steps.Count && i < other.Steps.Count
                        && engine.Steps[i].Screenshot is { } ours && other.Steps[i].Screenshot is { } theirs
                            ? Similarity.ComparePngFiles(Path.Combine(resultsFolder, ours), Path.Combine(resultsFolder, theirs))
                            : null)
                    .ToList();
                var result = new AcceptanceResult(site, engine, other, similarities, Judge(site, engine, other, similarities));
                results.Add(result);
                Console.WriteLine($"{site.Name}: {Describe(result)}");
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
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "verdict.txt"), Verdict(results));
        var json = new
        {
            Date = date,
            Width = RunOptions.Width,
            Height = RunOptions.Height,
            SiteTimeoutSeconds = options.SiteTimeout.TotalSeconds,
            SettleSeconds = options.Settle.TotalSeconds,
            ScriptEngine = options.ScriptEngineLabel,
            DurationSeconds = Math.Round(total.Elapsed.TotalSeconds, 1),
            Chromium = new { Version = chromiumVersion, NotAvailable = chromiumError },
            Passed = results.Count(result => result.Passed),
            Failed = results.Count(result => result.Failed),
            NotMeasurable = results.Count(result => result.NotMeasurable),
            Sites = results.Select(result => new
            {
                result.Site.Name,
                result.Site.Url,
                result.Site.MinSimilarity,
                Steps = result.Site.Steps.Select(step => step.ToString()),
                result.Passed,
                result.Verdict,
                result.NotMeasurableReason,
                result.Reasons,
                result.Similarities,
                ManagedWebEngine = result.Engine,
                result.Chromium,
            }),
        };
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        jsonOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "results.json"), JsonSerializer.Serialize(json, jsonOptions));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "report.md"),
            Report(results, chromiumVersion, chromiumError, options, date, total.Elapsed));
        return results;
    }

    private static string Describe(AcceptanceResult result) =>
        result.NotMeasurable ? $"not measurable: {result.NotMeasurableReason}" : result.Passed ? "passed" : "failed: " + string.Join("; ", result.Reasons);

    /// <summary>
    /// The check's verdict for the nightly report (#1502), <c>verdict.txt</c>: the status ("passed", "failed" or "not measurable"),
    /// a tab and the reason in one line. Failed when a site failed; not measurable when every site was (or there is none); else
    /// passed, with the sites that could not be measured named.
    /// </summary>
    public static string Verdict(IReadOnlyList<AcceptanceResult> results)
    {
        var failed = results.Where(result => result.Failed).Select(result => result.Site.Name).ToList();
        var unmeasured = results.Where(result => result.NotMeasurable).Select(result => result.Site.Name).ToList();
        var passed = results.Count(result => result.Passed);
        var unmeasuredText = unmeasured.Count == 0 ? "" : $", {unmeasured.Count} not measurable because of the network ({string.Join(", ", unmeasured)})";
        var (status, reason) =
            failed.Count > 0 ? ("failed", $"{failed.Count} of {results.Count} sites failed ({string.Join(", ", failed)}), {passed} passed{unmeasuredText}")
            : passed == 0 ? ("not measurable", results.Count == 0 ? "no site in the list" : $"no site could be measured because of the network ({string.Join(", ", unmeasured)})")
            : ("passed", $"{passed} of {results.Count} sites passed{unmeasuredText}");
        return $"{status}\t{reason}\n";
    }

    /// <summary>
    /// The report: a table of every site with its verdict and reasons, the rules, then per site a table of its states with
    /// both screenshots, the similarity, the step's problem, the errors and long tasks of both browsers.
    /// </summary>
    public static string Report(IReadOnlyList<AcceptanceResult> results, string? chromiumVersion, string? chromiumError, RunOptions options,
        string date, TimeSpan duration)
    {
        var text = new StringBuilder(options.OwnScriptEngine ? "# Acceptance check of real sites (Script.IL)\n\n" : "# Acceptance check of real sites\n\n");
        var passed = results.Count(result => result.Passed);
        var unmeasured = results.Count(result => result.NotMeasurable);
        text.Append(CultureInfo.InvariantCulture, $"{results.Count} sites: **{passed} passed**, **{results.Count(result => result.Failed)} failed**")
            .Append(unmeasured == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $", **{unmeasured} not measurable**"))
            .Append(". ")
            .Append(chromiumError is null ? $"Chromium {chromiumVersion}. " : $"Chromium: not run ({chromiumError}). ")
            .Append(CultureInfo.InvariantCulture, $"Took {duration.TotalMinutes:0.0} min ({date}).\n\n")
            .Append("| Site | Verdict | Steps | Lowest similarity (min) | Errors (engine / Chromium) | Long tasks (engine / Chromium) | Reasons |\n")
            .Append("|---|---|---:|---:|---:|---:|---|\n");
        foreach (var result in results)
        {
            var lowest = result.Similarities.Count == 0 || result.Similarities.Any(s => s is null) ? null : result.Similarities.Min();
            text.Append(CultureInfo.InvariantCulture, $"| [{result.Site.Name}](#{result.Site.Name}) | {Bold(result)} | {result.Site.Steps.Count} | ")
                .Append(CultureInfo.InvariantCulture, $"{Summary.Percent(lowest)} ({Summary.Percent(result.Site.MinSimilarity).TrimStart('~')}) | ")
                .Append(CultureInfo.InvariantCulture, $"{Errors(result.Engine)} / {Errors(result.Chromium)} | {LongTasks(result.Engine)} / {LongTasks(result.Chromium)} | ")
                .Append(Summary.Cell(result.NotMeasurableReason ?? string.Join("; ", result.Reasons))).Append(" |\n");
        }

        text.Append('\n')
            .Append(CultureInfo.InvariantCulture, $"Each site in a fresh headless ManagedWebEngine and a fresh Chromium page at {RunOptions.Width}×{RunOptions.Height}, scale 1, no cookies kept between sites, no account. ")
            .Append(CultureInfo.InvariantCulture, $"After the load (timeout {options.SiteTimeout.TotalSeconds:0} s) and after every step the page settles {options.Settle.TotalSeconds:0.#} s (and loads, when the step navigated), then both first screens are taken. ")
            .Append("The steps go through real input: in the engine its input messages (mouse, wheel, keys, text), in Chromium Playwright's mouse and keyboard; a click target is found by script (the first visible match of its selector), scrolled to with the wheel when it is outside the viewport, and must not be covered at its middle. ")
            .Append(CultureInfo.InvariantCulture, $"Similarity: the share of {Similarity.BlockSize}×{Similarity.BlockSize} px blocks of both first screens whose mean colours differ by at most {Similarity.Tolerance} of 255.\n\n")
            .Append("A site **passes** when: the engine neither crashed nor hung; Chromium ran; the engine reached the load event (unless Chromium did not either); every step was done in the engine (its target present, visible and not covered); and after the load and after every step both screenshots exist with a similarity of at least the site's minimum. ")
            .Append("A site whose load fails because of the network in both browsers (no load event within the timeout, or no connection, in the engine and in Chromium) is **not measurable**: neither passed nor failed, and named as such. ")
            .Append("Console errors and long tasks are reported, not judged. The run's exit code is 1 when a site fails. All numbers: `results.json`; the verdict of the whole check: `verdict.txt`.\n");

        foreach (var result in results)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {result.Site.Name}\n\n{result.Site.Url} — {Bold(result)}")
                .Append(result.Passed ? "" : ": " + Summary.Cell(result.NotMeasurableReason ?? string.Join("; ", result.Reasons)))
                .Append("\n\n")
                .Append(CultureInfo.InvariantCulture, $"ManagedWebEngine: {Load(result.Engine)}. Chromium: {Load(result.Chromium)}.\n\n")
                .Append("| # | Step | ManagedWebEngine | Chromium | Similarity | Problem (engine / Chromium) | Errors | Long tasks |\n")
                .Append("|---:|---|---|---|---:|---|---:|---:|\n");
            var states = Math.Max(result.Engine.Steps.Count, result.Chromium.Steps.Count);
            for (var i = 0; i < states; i++)
            {
                var ours = i < result.Engine.Steps.Count ? result.Engine.Steps[i] : null;
                var theirs = i < result.Chromium.Steps.Count ? result.Chromium.Steps[i] : null;
                text.Append(CultureInfo.InvariantCulture, $"| {i} | `{Summary.Cell(Label(result.Site, i)).Replace('`', '\'')}` | {Image(result.Site.Name, "ManagedWebEngine", ours)} | {Image(result.Site.Name, "Chromium", theirs)} | ")
                    .Append(CultureInfo.InvariantCulture, $"{Summary.Percent(i < result.Similarities.Count ? result.Similarities[i] : null)} | ")
                    .Append(Summary.Cell($"{ours?.Problem ?? "-"} / {theirs?.Problem ?? "-"}")).Append(" | ")
                    .Append(CultureInfo.InvariantCulture, $"{ours?.Errors.Count.ToString(CultureInfo.InvariantCulture) ?? "-"} / {theirs?.Errors.Count.ToString(CultureInfo.InvariantCulture) ?? "-"} | ")
                    .Append(CultureInfo.InvariantCulture, $"{Count(ours?.LongTasks)} / {Count(theirs?.LongTasks)} |\n");
            }

            foreach (var error in result.Engine.Steps.SelectMany(step => step.Errors).Take(Summary.FirstFew))
            {
                text.Append("\n- engine error: `").Append(Summary.Cell(error).Replace('`', '\'')).Append('`');
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    private static string Bold(AcceptanceResult result) => result.Passed ? "passed" : $"**{result.Verdict}**";

    private static string Load(AcceptanceBrowser browser) =>
        Summary.Status(new BrowserResult(browser.Status, null, null, null, [], [], [], [], null, null))
        + (browser.Reason is null ? "" : $" ({Summary.Cell(browser.Reason)})")
        + (browser.Crash is null ? "" : $", crashed ({Summary.Cell(browser.Crash)})")
        + (browser.Hang is null ? "" : $", hung ({Summary.Cell(browser.Hang)})");

    private static string Errors(AcceptanceBrowser browser) =>
        browser.Status == PageStatus.NotRun ? "-" : browser.Steps.Sum(step => step.Errors.Count).ToString(CultureInfo.InvariantCulture);

    private static string LongTasks(AcceptanceBrowser browser) =>
        browser.Status == PageStatus.NotRun ? "-" : Count(browser.Steps.Sum(step => step.LongTasks));

    private static string Count(int? count) => count is { } value ? value.ToString(CultureInfo.InvariantCulture) : "-";

    private static string Image(string site, string browser, StepOutcome? step) =>
        step?.Screenshot is { } path ? $"![{site} in {browser}]({path.Replace('\\', '/')})" : "no screenshot";
}
