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
    string? FullPageScreenshot)
{
    public static BrowserResult NotRun(string reason) => new(PageStatus.NotRun, reason, null, null, [], [], [], [], null, null);

    /// <summary>Console errors and uncaught script errors together.</summary>
    public int ErrorCount => ConsoleErrors.Count + ScriptErrors.Count;
}

/// <summary>One site in both browsers, and the rough similarity of their first screens (0 to 1; null without both).</summary>
internal sealed record SiteResult(Site Site, BrowserResult Engine, BrowserResult Chromium, double? Similarity);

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
        string? fullPageScreenshot)
    {
        lock (_lock)
        {
            return new BrowserResult(status, reason, loadSeconds, httpStatus, [.. _consoleErrors], [.. _scriptErrors],
                [.. _failedRequests], [.. _failedFonts], screenshot, fullPageScreenshot);
        }
    }
}
