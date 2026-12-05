using System.Diagnostics;
using Microsoft.Playwright;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// Loads each site in Playwright's Chromium (headless): a fresh browser context per site, so no cookies are kept between
/// sites, at the engine's viewport and scale.
/// </summary>
internal sealed class ChromiumRunner : IAsyncDisposable
{
    /// <summary>Chromium's network errors of a site it cannot reach at all (no network, unknown host, nothing listening).</summary>
    private static readonly string[] UnreachableErrors =
    [
        "net::ERR_NAME_NOT_RESOLVED", "net::ERR_NAME_RESOLUTION_FAILED", "net::ERR_INTERNET_DISCONNECTED",
        "net::ERR_CONNECTION_REFUSED", "net::ERR_CONNECTION_FAILED", "net::ERR_ADDRESS_UNREACHABLE",
        "net::ERR_NETWORK_UNREACHABLE", "net::ERR_PROXY_CONNECTION_FAILED",
    ];

    private readonly IPlaywright _playwright;
    private readonly IBrowser _browser;

    private ChromiumRunner(IPlaywright playwright, IBrowser browser)
    {
        _playwright = playwright;
        _browser = browser;
    }

    public string Version => _browser.Version;

    /// <summary>Launches Chromium, or returns why it cannot (not installed, for example).</summary>
    public static async Task<(ChromiumRunner? Runner, string? Error)> TryStartAsync()
    {
        IPlaywright? playwright = null;
        try
        {
            playwright = await Playwright.CreateAsync();
            var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            return (new ChromiumRunner(playwright, browser), null);
        }
        catch (Exception exception) when (exception is PlaywrightException or InvalidOperationException or IOException)
        {
            playwright?.Dispose();
            return (null, exception.Message.Split('\n')[0].Trim());
        }
    }

    /// <summary>True for a navigation error of Chromium that means the site cannot be reached.</summary>
    public static bool IsUnreachable(string error) =>
        UnreachableErrors.Any(code => error.Contains(code, StringComparison.Ordinal));

    public async Task<BrowserResult> RunAsync(Site site, string resultsFolder, RunOptions options)
    {
        var viewport = Path.Combine(site.Name, "chromium.png");
        var fullPage = Path.Combine(site.Name, "chromium-full.png");
        Directory.CreateDirectory(Path.Combine(resultsFolder, site.Name));
        await using var context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = RunOptions.Width, Height = RunOptions.Height },
            DeviceScaleFactor = 1,
        });
        var page = await context.NewPageAsync();
        var capture = new PageCapture();
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                capture.ConsoleError(message.Text);
            }
        };
        page.PageError += (_, error) => capture.ScriptError(error);
        page.RequestFailed += (_, request) => capture.RequestFailed(request.Url, request.Failure ?? "failed", request.ResourceType == "font");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                capture.RequestFailed(response.Url, $"HTTP {response.Status}", response.Request.ResourceType == "font");
            }
        };
        // Popups and dialogs are not followed: the dialogs get their defaults, as in the engine.
        page.Dialog += (_, dialog) => _ = dialog.Type is "alert" or "beforeunload" ? dialog.AcceptAsync() : dialog.DismissAsync();

        var stopwatch = Stopwatch.StartNew();
        var status = PageStatus.Loaded;
        string? reason = null;
        double? loadSeconds = null;
        int? httpStatus = null;
        try
        {
            var response = await page.GotoAsync(site.Url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.Load,
                Timeout = (float)options.SiteTimeout.TotalMilliseconds,
            });
            loadSeconds = stopwatch.Elapsed.TotalSeconds;
            httpStatus = response?.Status;
            await Task.Delay(options.Settle);
        }
        catch (TimeoutException)
        {
            status = PageStatus.TimedOut;
            reason = $"no load event within {options.SiteTimeout.TotalSeconds:0} s";
        }
        catch (PlaywrightException exception)
        {
            var message = exception.Message.Split('\n')[0].Trim();
            return capture.ToResult(IsUnreachable(message) ? PageStatus.NotReachable : PageStatus.Failed, message, null, null, null, null);
        }

        var screenshotTimeout = (float)TimeSpan.FromSeconds(30).TotalMilliseconds;
        string? viewportShot = null, fullPageShot = null;
        try
        {
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(resultsFolder, viewport), Timeout = screenshotTimeout });
            viewportShot = viewport;
            var height = await page.EvaluateAsync<double>(
                "Math.max(document.documentElement ? document.documentElement.scrollHeight : 0, document.body ? document.body.scrollHeight : 0)");
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = Path.Combine(resultsFolder, fullPage),
                FullPage = true,
                Clip = height > RunOptions.MaxFullPageHeight
                    ? new Clip { X = 0, Y = 0, Width = RunOptions.Width, Height = RunOptions.MaxFullPageHeight }
                    : null,
                Timeout = screenshotTimeout,
            });
            fullPageShot = fullPage;
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            reason = (reason is null ? "" : reason + "; ") + "screenshot failed: " + exception.Message.Split('\n')[0].Trim();
        }

        return capture.ToResult(status, reason, loadSeconds, httpStatus, viewportShot, fullPageShot);
    }

    public async ValueTask DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
    }
}
