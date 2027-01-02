namespace ManagedWebEngine.RealSites;

/// <summary>How a site went in one browser.</summary>
internal enum PageStatus
{
    /// <summary>The load event came within the timeout.</summary>
    Loaded,

    /// <summary>No load event within the timeout; the screenshots show what was there by then.</summary>
    TimedOut,

    /// <summary>The site's address did not resolve or no connection could be made (no network, for example).</summary>
    NotReachable,

    /// <summary>Something else went wrong (the navigation failed, the engine faulted or ended).</summary>
    Failed,

    /// <summary>The browser did not run (Chromium not installed).</summary>
    NotRun,
}

/// <summary>A request that failed or was blocked, or answered with an HTTP error status, with the reason.</summary>
internal sealed record FailedRequest(string Url, string Reason);

/// <summary>
/// One site in one browser: the status (and why, for anything but loaded), the seconds from the navigation to the load event,
/// the document's HTTP status, the console messages at error level, the uncaught script errors, the failed requests, the web
/// fonts among them and the screenshot files (relative to the results folder; null when none was taken).
/// </summary>
internal sealed record BrowserResult(
    PageStatus Status,
    string? Reason,
    double? LoadSeconds,
    int? HttpStatus,
    IReadOnlyList<string> ConsoleErrors,
    IReadOnlyList<string> ScriptErrors,
    IReadOnlyList<FailedRequest> FailedRequests,
    IReadOnlyList<FailedRequest> FailedFonts,
    string? Screenshot,
    string? FullPageScreenshot,
    PageEvidence? Evidence = null)
{
    public static BrowserResult NotRun(string reason) => new(PageStatus.NotRun, reason, null, null, [], [], [], [], null, null);

    /// <summary>Console errors and uncaught script errors together.</summary>
    public int ErrorCount => ConsoleErrors.Count + ScriptErrors.Count;

    /// <summary>
    /// With the HTTP cache on disk (<see cref="RunOptions.CacheFolder"/>, #1431): the http(s) GET requests that went to the
    /// network (revalidations included) and those the cache answered without asking the server; null without it.
    /// </summary>
    public int? NetworkRequests { get; init; }

    /// <inheritdoc cref="NetworkRequests"/>
    public int? CacheHits { get; init; }
}

/// <summary>
/// What the page was at the end, before the screenshots (the evidence of the bot-check investigation, #1389): the top-level
/// document's URL, title, the first characters of its text and its iframes, the documents committed on the way (a challenge
/// that reloads itself commits many), the script and task time in ms and the long tasks (over 50 ms) with their total, the
/// longest first. Null where the browser could not tell (the engine's thread did not answer, for example).
/// </summary>
internal sealed record PageEvidence(
    string? FinalUrl,
    string? Title,
    string? Text,
    int? Iframes,
    int Documents,
    double? ScriptMs,
    double? TaskMs,
    int? LongTasks,
    double? LongTaskMs,
    IReadOnlyList<string> LongestTasks)
{
    /// <summary>The engine's style and layout figures (#1477); null in Chromium and when the engine did not answer.</summary>
    public LayoutFigures? Layout { get; init; }

    /// <summary>How many characters of the page's text are kept.</summary>
    public const int TextLength = 300;

    /// <summary>
    /// The script both browsers evaluate in the top-level document: its URL, title, text (white space collapsed, cut) and
    /// iframes, as JSON.
    /// </summary>
    public const string Script =
        "JSON.stringify({url: String(location.href), title: String(document.title || ''), " +
        "text: String((document.body && (document.body.innerText || document.body.textContent)) || '').replace(/\\s+/g, ' ').trim().slice(0, 300), " +
        "iframes: document.querySelectorAll('iframe').length})";

    /// <summary>The page fields of <see cref="Script"/>'s JSON; null fields when it is not that JSON.</summary>
    public static (string? Url, string? Title, string? Text, int? Iframes) ParsePage(string? json)
    {
        if (json is null)
        {
            return (null, null, null, null);
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                // The engine hands back the string's JSON: the page's JSON is inside it.
                return ParsePage(root.GetString());
            }

            return (root.GetProperty("url").GetString(), root.GetProperty("title").GetString(), root.GetProperty("text").GetString(),
                root.GetProperty("iframes").GetInt32());
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, null, null, null);
        }
    }
}

/// <summary>
/// The engine's style and layout figures of a page at the end (#1477, <c>--layout-metrics</c>), from its performance counters:
/// the style recalcs and layouts with their ms over the page's lifetime, and among its long tasks (the latest 50 the engine
/// keeps) those that went mostly to style and layout (kind StyleLayout): their number, total ms and the longest in ms. Since
/// #1613 also the elements the style engine computed again, the full style recalculations by reason ("Insertion 17, Initial 1";
/// empty without one) and the page's longest tasks split into script, style and layout (<see cref="LongestTasks"/>).
/// </summary>
internal sealed record LayoutFigures(long StyleRecalcs, double StyleMs, long Layouts, double LayoutMs, int StyleLayoutTasks,
    double StyleLayoutTaskMs, double LongestStyleLayoutTaskMs, long RestyledElements = 0, string FullStyleRecalcs = "")
{
    /// <summary>The page's longest tasks of its lifetime, longest first (at most five).</summary>
    public IReadOnlyList<LongTaskSplit> LongestTasks { get; init; } = [];
}

/// <summary>
/// Where the time of one long task went (#1613): its duration, script, style and layout in ms, the elements restyled in it, its
/// full style recalculations and their reasons (empty without one); since #1648 parse, paint and raster, the box tree (in
/// layout), text and fonts, image decoding, the engine thread's waits (in script) and the rest no counter holds.
/// </summary>
internal sealed record LongTaskSplit(double DurationMs, double ScriptMs, double StyleMs, double LayoutMs, long RestyledElements,
    int FullStyleRecalcs, string Reasons)
{
    public double ParseMs { get; init; }

    public double PaintMs { get; init; }

    public double RasterMs { get; init; }

    public double BoxTreeMs { get; init; }

    public double TextMs { get; init; }

    public double ImageDecodeMs { get; init; }

    public double WaitMs { get; init; }

    public double OtherMs { get; init; }
}

/// <summary>
/// One site in both browsers, and the rough similarity of their first screens (0 to 1; null without both). EngineMasked: the
/// site once more in the engine with the Firefox mask (#1274) for the site, when the run asks for it.
/// </summary>
internal sealed record SiteResult(Site Site, BrowserResult Engine, BrowserResult Chromium, double? Similarity, BrowserResult? EngineMasked = null);

/// <summary>
/// Collects what one browser reports about one page while it loads; thread-safe, as Playwright raises its events on its own
/// threads.
/// </summary>
internal sealed class PageCapture
{
    private readonly Lock _lock = new();
    private readonly List<string> _consoleErrors = [];
    private readonly List<string> _scriptErrors = [];
    private readonly List<FailedRequest> _failedRequests = [];
    private readonly List<FailedRequest> _failedFonts = [];

    public void ConsoleError(string text)
    {
        lock (_lock)
        {
            _consoleErrors.Add(text.Trim());
        }
    }

    public void ScriptError(string text)
    {
        lock (_lock)
        {
            _scriptErrors.Add(text.Trim());
        }
    }

    public void RequestFailed(string url, string reason, bool font)
    {
        lock (_lock)
        {
            _failedRequests.Add(new FailedRequest(url, reason));
            if (font)
            {
                _failedFonts.Add(new FailedRequest(url, reason));
            }
        }
    }

    public BrowserResult ToResult(PageStatus status, string? reason, double? loadSeconds, int? httpStatus, string? screenshot,
        string? fullPageScreenshot, PageEvidence? evidence = null)
    {
        lock (_lock)
        {
            return new BrowserResult(status, reason, loadSeconds, httpStatus, [.. _consoleErrors], [.. _scriptErrors],
                [.. _failedRequests], [.. _failedFonts], screenshot, fullPageScreenshot, evidence);
        }
    }
}
