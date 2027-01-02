using System.Diagnostics;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>A rendered page: the PNG, or why there is none (<see cref="TimedOut"/>: no frame within the per-page time).</summary>
internal sealed record Rendering(byte[]? Png, string? Error, bool TimedOut);

/// <summary>
/// Renders pages in a child process of this program (<c>--worker</c>), one URL per line on stdin, one result line on
/// stdout. A page that hangs the engine cannot be cancelled inside the process (layout runs on the engine thread), so on
/// a timeout the child is killed and the next page starts a new one. With <paramref name="testharness"/> the child
/// (<c>--testharness-worker</c>) runs testharness.js pages instead and answers with their result line.
/// </summary>
internal sealed class RenderWorker(string folder, TimeSpan timeout, bool testharness = false) : IDisposable
{
    /// <summary>The pages run on the own JavaScript engine (Script.IL) instead of Jint: the runner's <c>--engine il</c> (#1473).</summary>
    public static bool OwnScriptEngine { get; set; }

    /// <summary>
    /// How long a page may keep reftest-wait before it is taken as it is (#1607): the pages that never remove it wait for
    /// something the engine lacks (testdriver.js); the ones it can finish do so within a few animation frames.
    /// </summary>
    internal static readonly TimeSpan ReftestWaitLimit = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The start of the child's line for each subtest as the page reports it, before the page's result (#1647): the runner
    /// keeps them when the page does not finish within its time and the child is killed.
    /// </summary>
    internal const string SubtestLine = "subtest\t";

    private Process? _process;

    public async Task<Rendering> RenderAsync(string url)
    {
        var (answer, error, timedOut) = await AskAsync(url, "no frame");
        if (answer is null)
        {
            return new Rendering(null, error, timedOut);
        }

        var png = await File.ReadAllBytesAsync(answer, CancellationToken.None);
        File.Delete(answer);
        return new Rendering(png, null, TimedOut: false);
    }

    /// <summary>Runs a testharness.js page (a worker made with <c>testharness: true</c>) and returns its result.</summary>
    public async Task<TestharnessResult> RunTestharnessAsync(string url)
    {
        var subtests = new List<string>();
        var (answer, error, timedOut) = await AskAsync(url, "no result", subtests);
        return timedOut ? TestharnessResult.PageTimeout(timeout, subtests)
            : answer is null ? TestharnessResult.PageError(error!)
            : TestharnessResult.Parse(answer) ?? TestharnessResult.PageError("no result line");
    }

    /// <summary>Asks the child for a page; the subtests it reports before its answer go to <paramref name="subtests"/>.</summary>
    private async Task<(string? Answer, string? Error, bool TimedOut)> AskAsync(string url, string nothing, List<string>? subtests = null)
    {
        _process ??= Start(folder, testharness);
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await _process.StandardInput.WriteLineAsync(url.AsMemory(), cancel.Token);
            await _process.StandardInput.FlushAsync(cancel.Token);
            while (await _process.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
            {
                if (line.StartsWith("ok\t", StringComparison.Ordinal))
                {
                    return (line[3..], null, false);
                }

                if (line.StartsWith("error\t", StringComparison.Ordinal))
                {
                    return (null, line[6..], false);
                }

                if (line.StartsWith(SubtestLine, StringComparison.Ordinal))
                {
                    subtests?.Add(line[SubtestLine.Length..]);
                }
            }

            Stop();
            return (null, "the render process ended", false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Stop();
            return (null, $"{nothing} within {timeout.TotalSeconds:0} s", true);
        }
        catch (IOException exception)
        {
            Stop();
            return (null, $"the render process failed: {exception.Message}", false);
        }
    }

    public void Dispose() => Stop();

    /// <summary>The child side: renders each URL read from stdin at 800×600, scale 1, and answers on stdout.</summary>
    public static async Task<int> RunAsync(string folder, int width, int height)
    {
        Directory.CreateDirectory(folder);
        var output = Console.Out;
        // Only result lines go to stdout; anything else the engine might print goes to stderr.
        Console.SetOut(Console.Error);
        var count = 0;
        while (await Console.In.ReadLineAsync() is { } url)
        {
            var path = Path.Combine(folder, $"{Environment.ProcessId}-{count++}.png");
            string line;
            try
            {
                // The page's own engine (--engine il) and WPT's reftest-wait protocol with its TestRendered event (#1607).
                var result = await HeadlessRenderer.RenderToPngAsync(url, width, height, 1f, fullPage: false, path,
                    ownScriptEngine: OwnScriptEngine, reftestWait: ReftestWaitLimit);
                line = result.Succeeded ? "ok\t" + path : "error\t" + result.Error;
            }
            catch (Exception exception)
            {
                line = $"error\texception: {exception.GetType().Name}: {exception.Message}";
            }

            await output.WriteLineAsync(line.ReplaceLineEndings(" "));
            await output.FlushAsync();
        }

        return 0;
    }

    /// <summary>
    /// The child side of a testharness worker: loads each URL read from stdin at 800×600 and answers with the page's
    /// result line (see <see cref="TestharnessResult"/>) once the page writes it to the console.
    /// </summary>
    public static async Task<int> RunTestharnessAsync(int width, int height)
    {
        var output = Console.Out;
        Console.SetOut(Console.Error);
        while (await Console.In.ReadLineAsync() is { } url)
        {
            string line;
            try
            {
                line = await RunPageAsync(url, width, height, subtest =>
                {
                    output.WriteLine(SubtestLine + subtest.ReplaceLineEndings(" "));
                    output.Flush();
                });
            }
            catch (Exception exception)
            {
                line = $"error\texception: {exception.GetType().Name}: {exception.Message}";
            }

            await output.WriteLineAsync(line.ReplaceLineEndings(" "));
            await output.FlushAsync();
        }

        return 0;
    }

    /// <summary>
    /// Whether a console error says the engine stopped a script at its time limit: Jint says "... than the time limit ...",
    /// the own engine "... than 5 s ..." (#1636).
    /// </summary>
    internal static bool IsScriptTimeLimitStop(string text) => text.StartsWith("The script ran longer than ", StringComparison.Ordinal);

    internal static async Task<string> RunPageAsync(string url, int width, int height, Action<string>? subtestReported = null)
    {
        // getUserMedia's pages (#1506) on the test camera and microphone, as Chrome runs WPT with its fake devices.
        await using var connection = HeadlessEngine.Start(ownScriptEngine: OwnScriptEngine, fakeCaptureDevices: true);
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, width, height, 1f));
        await connection.SendAsync(new Navigate(page, navigation, url));
        string? harnessCrash = null;
        var complete = false;
        var subtests = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync())
        {
            switch (message)
            {
                case ConsoleMessage console when console.Text.StartsWith(TestharnessResult.Marker, StringComparison.Ordinal):
                    return "ok\t" + console.Text;
                case ConsoleMessage console when console.Text.StartsWith(TestharnessResult.SubtestMarker, StringComparison.Ordinal):
                    subtests.Add(console.Text[TestharnessResult.SubtestMarker.Length..]);
                    subtestReported?.Invoke(subtests[^1]);
                    break;
                // An uncaught error inside testharness.js itself: the harness cannot finish, so waiting for its result
                // would only run into the timeout. It is a harness error, reported once the page has loaded, with the
                // subtests that finished before it.
                case ConsoleMessage { Level: ConsoleLevel.Error } console
                    when console.Source.EndsWith("/resources/testharness.js", StringComparison.Ordinal) && console.Text.StartsWith("Uncaught ", StringComparison.Ordinal):
                    harnessCrash ??= $"testharness.js failed: {console.Text} (line {console.Line})";
                    if (complete)
                    {
                        return "ok\t" + TestharnessResult.HarnessCrashLine(harnessCrash, subtests);
                    }

                    break;
                // A script the engine stopped at its time limit (a harness that runs every case in one script, as the
                // editing/run pages do): the harness cannot finish either, so it is a harness error with the subtests that
                // finished before it.
                case ConsoleMessage { Level: ConsoleLevel.Error } console when IsScriptTimeLimitStop(console.Text):
                    harnessCrash ??= "The page's script ran into the engine's script time limit and was stopped.";
                    if (complete)
                    {
                        return "ok\t" + TestharnessResult.HarnessCrashLine(harnessCrash, subtests);
                    }

                    break;
                case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                    complete = true;
                    if (harnessCrash is not null)
                    {
                        return "ok\t" + TestharnessResult.HarnessCrashLine(harnessCrash, subtests);
                    }

                    break;
                case NavigationFailed failed when failed.Navigation == navigation:
                    return $"error\t{failed.Error}: {failed.Message}";
                case EngineFault fault:
                    return $"error\tEngine fault: {fault.Message}";
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId));
                    break;
                // The prompt answered "only this time", as Chrome's fake UI for media streams does; a query stays prompt.
                case PermissionRequested permission:
                    await connection.SendAsync(new PermissionAnswered(page, permission.RequestId, !permission.Query));
                    break;
            }
        }

        return "error\tThe engine closed the connection before the page reported a result.";
    }

    private static Process Start(string folder, bool testharness)
    {
        var self = Environment.ProcessPath!;
        var start = new ProcessStartInfo(self)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (Path.GetFileNameWithoutExtension(self) == "dotnet")
        {
            start.ArgumentList.Add(typeof(RenderWorker).Assembly.Location);
        }

        // The worker runs its pages on the same engine as the runner, however the runner was started (apphost or dotnet).
        if (OwnScriptEngine)
        {
            start.ArgumentList.Add("--engine");
            start.ArgumentList.Add("il");
        }

        if (testharness)
        {
            start.ArgumentList.Add("--testharness-worker");
        }
        else
        {
            start.ArgumentList.Add("--worker");
            start.ArgumentList.Add(folder);
        }
        var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return process;
    }

    private void Stop()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
        }

        _process.Dispose();
        _process = null;
    }
}
