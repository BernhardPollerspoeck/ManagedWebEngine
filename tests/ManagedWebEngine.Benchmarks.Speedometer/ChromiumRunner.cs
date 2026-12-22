using System.Diagnostics;
using Microsoft.Playwright;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>
/// Runs each workload in Playwright's Chromium (headless), a fresh page per workload; requests to anything but the local
/// server are aborted, so the run needs no network.
/// </summary>
internal sealed class ChromiumRunner : IAsyncDisposable
{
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

    public async Task<WorkloadResult> RunAsync(string baseUrl, string workload, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1024, Height = 768 },
        });
        await context.RouteAsync("**/*", route =>
            route.Request.Url.StartsWith(baseUrl, StringComparison.Ordinal) ? route.ContinueAsync() : route.AbortAsync());
        var page = await context.NewPageAsync();
        string? firstError = null;
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                firstError ??= $"{message.Text} ({message.Location})";
            }
        };
        page.PageError += (_, error) => firstError ??= error;
        try
        {
            await page.GotoAsync(Workloads.PageUrl(baseUrl, workload), new PageGotoOptions { Timeout = (float)timeout.TotalMilliseconds });
            var left = timeout - stopwatch.Elapsed;
            var handle = await page.WaitForFunctionAsync(Workloads.ResultScript(workload), null,
                new PageWaitForFunctionOptions { Timeout = (float)Math.Max(1, left.TotalMilliseconds), PollingInterval = 500 });
            var total = Workloads.ParseTotal(await handle.JsonValueAsync<string>());
            // The time of each step part, for the comparison per step (#1476).
            var steps = Workloads.ParseStepMeasures(await page.EvaluateAsync<string>(Workloads.StepsScript(workload)));
            return total is { } value
                ? new WorkloadResult(workload, WorkloadStatus.Passed, value, stopwatch.Elapsed.TotalSeconds, null) { Steps = steps }
                : new WorkloadResult(workload, WorkloadStatus.Failed, null, stopwatch.Elapsed.TotalSeconds,
                    firstError ?? "Speedometer stopped without a result and without a console error");
        }
        catch (TimeoutException)
        {
            return new WorkloadResult(workload, WorkloadStatus.TimedOut, null, stopwatch.Elapsed.TotalSeconds,
                $"no result within {timeout.TotalSeconds:0} s");
        }
        catch (PlaywrightException exception)
        {
            return new WorkloadResult(workload, WorkloadStatus.Failed, null, stopwatch.Elapsed.TotalSeconds,
                firstError ?? exception.Message.Split('\n')[0].Trim());
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
    }
}
