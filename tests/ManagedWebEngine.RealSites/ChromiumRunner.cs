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
        // The long tasks of the top-level document, for the evidence (#1389): Chromium keeps no buffer of them.
        await context.AddInitScriptAsync(
            "try { window.__realSitesLongTasks = []; new PerformanceObserver(list => { for (const entry of list.getEntries()) " +
            "window.__realSitesLongTasks.push(entry.duration); }).observe({ type: 'longtask', buffered: true }); } catch (e) {}");
        var page = await context.NewPageAsync();
        // Chromium counts script and task time only while its Performance domain is on: on before the navigation.
        var performance = await context.NewCDPSessionAsync(page);
        await performance.SendAsync("Performance.enable");
        var documents = 0;
        page.FrameNavigated += (_, frame) =>
        {
            if (frame == page.MainFrame)
            {
                Interlocked.Increment(ref documents);
            }
        };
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

        var evidence = await EvidenceAsync(page, performance, documents);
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

        return capture.ToResult(status, reason, loadSeconds, httpStatus, viewportShot, fullPageShot, evidence);
    }

    /// <summary>
    /// The page's evidence: URL, title, text and iframes by the same script as in the engine, script and task time from the
    /// DevTools protocol's Performance.getMetrics, the long tasks from the observer of the init script.
    /// </summary>
    private static async Task<PageEvidence?> EvidenceAsync(IPage page, ICDPSession performance, int documents)
    {
        try
        {
            var (url, title, text, iframes) = PageEvidence.ParsePage(await page.EvaluateAsync<string>(PageEvidence.Script));
            var answer = await performance.SendAsync("Performance.getMetrics");
            double? Metric(string name) => answer?.GetProperty("metrics").EnumerateArray()
                .Where(metric => metric.GetProperty("name").GetString() == name)
                .Select(metric => (double?)metric.GetProperty("value").GetDouble() * 1000).FirstOrDefault();
            var longTasks = await page.EvaluateAsync<double[]>("window.__realSitesLongTasks || []");
            return new PageEvidence(url, title, text, iframes, documents, Metric("ScriptDuration"), Metric("TaskDuration"), longTasks.Length,
                longTasks.Sum(), [.. longTasks.OrderDescending().Take(5).Select(ms => $"{ms.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} ms")]);
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            return new PageEvidence(null, null, null, null, documents, null, null, null, null, []);
        }
    }

    /// <summary>
    /// A site of the acceptance check (#1490): loads it in a fresh context, as <see cref="RunAsync"/>, then does its steps with
    /// Playwright's mouse and keyboard, the same way as the engine (the same target script, the wheel towards a target outside
    /// the viewport), and takes the first screen after the load and after every step.
    /// </summary>
    public async Task<AcceptanceBrowser> RunStepsAsync(AcceptanceSite site, string resultsFolder, RunOptions options)
    {
        Directory.CreateDirectory(Path.Combine(resultsFolder, site.Name));
        await using var context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = RunOptions.Width, Height = RunOptions.Height },
            DeviceScaleFactor = 1,
        });
        await context.AddInitScriptAsync(
            "try { window.__realSitesLongTasks = []; new PerformanceObserver(list => { for (const entry of list.getEntries()) " +
            "window.__realSitesLongTasks.push(entry.duration); }).observe({ type: 'longtask', buffered: true }); } catch (e) {}");
        var page = await context.NewPageAsync();
        var errorsLock = new Lock();
        var errors = new List<string>();
        void Error(string text)
        {
            lock (errorsLock)
            {
                errors.Add(text.Trim());
            }
        }

        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                Error(message.Text);
            }
        };
        page.PageError += (_, error) => Error(error);
        string? crash = null;
        page.Crash += (_, _) => crash = "the page crashed";
        page.Dialog += (_, dialog) => _ = dialog.Type is "alert" or "beforeunload" ? dialog.AcceptAsync() : dialog.DismissAsync();
        // Popups are not followed, as in the engine.
        page.Popup += (_, popup) => _ = popup.CloseAsync();

        var status = PageStatus.Loaded;
        string? reason = null;
        var timeout = (float)options.SiteTimeout.TotalMilliseconds;
        try
        {
            await page.GotoAsync(site.Url, new PageGotoOptions { WaitUntil = WaitUntilState.Load, Timeout = timeout });
        }
        catch (TimeoutException)
        {
            status = PageStatus.TimedOut;
            reason = $"no load event within {options.SiteTimeout.TotalSeconds:0} s";
        }
        catch (PlaywrightException exception)
        {
            var message = exception.Message.Split('\n')[0].Trim();
            return new AcceptanceBrowser(IsUnreachable(message) ? PageStatus.NotReachable : PageStatus.Failed, message, crash, null, []);
        }

        var steps = new List<StepOutcome>();
        var longTasksSeen = 0;
        async Task SettleAsync()
        {
            await Task.Delay(options.Settle);
            try
            {
                // Returns at once unless the step started a navigation.
                await page.WaitForLoadStateAsync(LoadState.Load, new PageWaitForLoadStateOptions { Timeout = timeout });
            }
            catch (TimeoutException)
            {
            }
        }

        async Task StateAsync(string? problem)
        {
            var path = Acceptance.ScreenshotPath(site.Name, steps.Count, "chromium");
            string? shot = null;
            int? count = null;
            double? ms = null;
            try
            {
                await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(resultsFolder, path), Timeout = 30_000 });
                shot = path;
                var longTasks = await page.EvaluateAsync<double[]>("window.__realSitesLongTasks || []");
                // A navigation starts a new list.
                var fresh = longTasks.Length >= longTasksSeen ? longTasks[longTasksSeen..] : longTasks;
                longTasksSeen = longTasks.Length;
                (count, ms) = (fresh.Length, fresh.Sum());
            }
            catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
            {
                problem ??= "screenshot failed: " + exception.Message.Split('\n')[0].Trim();
            }

            string[] stepErrors;
            lock (errorsLock)
            {
                stepErrors = [.. errors];
                errors.Clear();
            }

            steps.Add(new StepOutcome(Acceptance.Label(site, steps.Count), shot, problem, stepErrors, count, ms));
        }

        await SettleAsync();
        await StateAsync(null);
        foreach (var step in site.Steps)
        {
            string? problem = null;
            try
            {
                problem = await StepAsync(page, step, options);
            }
            catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
            {
                problem = "failed: " + exception.Message.Split('\n')[0].Trim();
            }

            await SettleAsync();
            await StateAsync(problem);
        }

        return new AcceptanceBrowser(status, reason, crash, null, steps);
    }

    /// <summary>Does one step with Playwright's mouse and keyboard; the reason it could not, or null.</summary>
    private static async Task<string?> StepAsync(IPage page, Step step, RunOptions options)
    {
        switch (step.Kind)
        {
            case StepKind.Scroll:
                await page.Mouse.MoveAsync(RunOptions.Width / 2f, RunOptions.Height / 2f);
                await page.Mouse.WheelAsync(0, float.Parse(step.Value, System.Globalization.CultureInfo.InvariantCulture));
                return null;
            case StepKind.Click:
                var target = Acceptance.ParseTarget(await page.EvaluateAsync<string>(Acceptance.TargetScript(step.Value)));
                if (Acceptance.OutsideViewport(target))
                {
                    await page.Mouse.MoveAsync(RunOptions.Width / 2f, RunOptions.Height / 2f);
                    await page.Mouse.WheelAsync(0, (float)(target.Y - (RunOptions.Height / 2.0)));
                    await Task.Delay(options.Settle);
                    target = Acceptance.ParseTarget(await page.EvaluateAsync<string>(Acceptance.TargetScript(step.Value)));
                }

                if (Acceptance.TargetProblem(step.Value, target) is { } problem)
                {
                    return problem;
                }

                await page.Mouse.ClickAsync((float)target.X, (float)target.Y);
                return null;
            case StepKind.Type:
                await page.Keyboard.TypeAsync(step.Value);
                return null;
            case StepKind.Key:
                await page.Keyboard.PressAsync(step.Value);
                return null;
            case StepKind.Navigate:
                await page.GotoAsync(step.Value, new PageGotoOptions { WaitUntil = WaitUntilState.Load, Timeout = (float)options.SiteTimeout.TotalMilliseconds });
                return null;
            default:
                await Task.Delay(TimeSpan.FromSeconds(double.Parse(step.Value, System.Globalization.CultureInfo.InvariantCulture)));
                return null;
        }
    }

    /// <summary>
    /// A mail of the corpus (#1491) in Chromium, in a fresh context with scripts off at the mail viewport, twice: blocked (every
    /// request refused) and released (http requests answered as the mail corpus's server does, <see cref="MailCorpus.RemoteResponse"/>;
    /// https refused, as there). After the load and the settle time the first screen of each.
    /// </summary>
    public async Task<MailChromiumRun> RunMailAsync(string html, string name, string resultsFolder, RunOptions options)
    {
        var blocked = Path.Combine(name, "blocked-chromium.png");
        var released = Path.Combine(name, "released-chromium.png");
        try
        {
            foreach (var (allowed, path) in new[] { (false, blocked), (true, released) })
            {
                await using var context = await _browser.NewContextAsync(new BrowserNewContextOptions
                {
                    ViewportSize = new ViewportSize { Width = MailCorpus.Width, Height = MailCorpus.Height },
                    DeviceScaleFactor = 1,
                    JavaScriptEnabled = false,
                });
                await context.RouteAsync("**/*", async route =>
                {
                    if (!allowed || !route.Request.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    {
                        await route.AbortAsync();
                        return;
                    }

                    var (status, contentType, body) = MailCorpus.RemoteResponse(new Uri(route.Request.Url));
                    await route.FulfillAsync(new RouteFulfillOptions { Status = status, ContentType = contentType, BodyBytes = body });
                });
                var page = await context.NewPageAsync();
                await page.SetContentAsync(html, new PageSetContentOptions
                {
                    WaitUntil = WaitUntilState.Load,
                    Timeout = (float)options.SiteTimeout.TotalMilliseconds,
                });
                await page.WaitForTimeoutAsync((float)options.Settle.TotalMilliseconds);
                await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(resultsFolder, path) });
            }

            return new MailChromiumRun(null, blocked, released);
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            return new MailChromiumRun(exception.Message.Split('\n')[0].Trim(), null, null);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
    }
}
