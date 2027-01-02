using System.Diagnostics;
using System.Text.Json;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>
/// Runs each workload in ManagedWebEngine: a fresh headless engine and page in a child process of this program
/// (<c>--engine-worker</c>), so a workload that hangs the engine thread can be stopped by killing the child at its timeout.
/// With the profiling options (#1476) the child runs with an EventPipe trace, another script time limit or a step log; with
/// <c>--steps</c> (#1583) it reports the step parts the workload finished, which the result keeps (<see cref="WorkloadResult.Steps"/>).
/// </summary>
internal static class EngineRunner
{
    private const int Width = 1024;
    private const int Height = 768;

    /// <summary>
    /// How long the child may take to end after its own deadline (writing its trace) before it is killed: it stops itself
    /// at the timeout, so its EventPipe trace is complete.
    /// </summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(20);

    /// <summary>
    /// EventPipe's providers of <c>--trace</c>: the sample profiler (the stacks of every managed thread, every ms) and the
    /// runtime's GC events (keyword 0x1, informational); the method names come from the rundown at the end of the session.
    /// </summary>
    internal const string TraceProviders = "Microsoft-DotNETCore-SampleProfiler:0:5,Microsoft-Windows-DotNETRuntime:0x1:4";

    /// <summary>
    /// The request ids of the steps' reads with <c>--steps</c>: from here up the reads with each result poll, this one minus one
    /// the last read after the result (the result polls count up from 1, the step log's requests down from -1).
    /// </summary>
    private const long StepsRequests = 1L << 40;

    public static async Task<WorkloadResult> RunAsync(string baseUrl, string workload, TimeSpan timeout, EngineRunOptions options)
    {
        var self = Environment.ProcessPath!;
        var start = new ProcessStartInfo(self)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (Path.GetFileNameWithoutExtension(self) == "dotnet")
        {
            start.ArgumentList.Add(typeof(EngineRunner).Assembly.Location);
        }

        start.ArgumentList.Add("--engine-worker");
        start.ArgumentList.Add(Workloads.PageUrl(baseUrl, workload));
        start.ArgumentList.Add(workload);
        start.ArgumentList.Add(timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (options.ScriptTimeout is { } scriptTimeout)
        {
            start.ArgumentList.Add("--script-timeout");
            start.ArgumentList.Add(scriptTimeout);
        }

        if (options.OwnScriptEngine)
        {
            start.ArgumentList.Add("--engine");
            start.ArgumentList.Add("il");
        }

        if (options.Steps)
        {
            start.ArgumentList.Add("--steps");
        }

        if (options.StepLog is { } stepLog)
        {
            start.ArgumentList.Add("--step-log");
            start.ArgumentList.Add(Path.GetFullPath(stepLog.File));
            start.ArgumentList.Add(stepLog.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (options.TraceFile is { } traceFile)
        {
            // EventPipe from the runtime's own environment variables: no tool and no package; the file is streamed while the
            // child runs and completed with the rundown (method names) when it exits.
            start.Environment["DOTNET_EnableEventPipe"] = "1";
            start.Environment["DOTNET_EventPipeOutputPath"] = Path.GetFullPath(traceFile);
            start.Environment["DOTNET_EventPipeOutputStreaming"] = "1";
            start.Environment["DOTNET_EventPipeConfig"] = TraceProviders;
        }

        var stopwatch = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        using var cancel = new CancellationTokenSource(timeout + ExitGrace);
        string? firstError = null;
        // The step parts the child reported last (--steps): all it finished, also when it times out or ends.
        IReadOnlyList<KeyValuePair<string, double>> steps = [];
        try
        {
            while (await process.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
            {
                var seconds = stopwatch.Elapsed.TotalSeconds;
                if (line.StartsWith("error\t", StringComparison.Ordinal))
                {
                    firstError ??= line[6..];
                    continue;
                }

                if (line.StartsWith("steps\t", StringComparison.Ordinal))
                {
                    steps = Workloads.ParseStepMeasures(line[6..]);
                    continue;
                }

                if (line.StartsWith("ok\t", StringComparison.Ordinal))
                {
                    await StopAsync(process);
                    return new WorkloadResult(workload, WorkloadStatus.Passed, double.Parse(line[3..], System.Globalization.CultureInfo.InvariantCulture), seconds, null) { Steps = steps };
                }

                if (line.StartsWith("fail\t", StringComparison.Ordinal))
                {
                    await StopAsync(process);
                    return new WorkloadResult(workload, WorkloadStatus.Failed, null, seconds, line[5..]) { Steps = steps };
                }

                // The child stopped itself at its deadline; it ends on its own (writing its trace), killed only after the grace.
                if (line.StartsWith("timeout\t", StringComparison.Ordinal))
                {
                    await WaitOrStopAsync(process, ExitGrace);
                    return new WorkloadResult(workload, WorkloadStatus.TimedOut, null, seconds,
                        $"no result within {timeout.TotalSeconds:0} s" + (firstError is null ? "" : $"; first console error: {firstError}")) { Steps = steps };
                }
            }

            return new WorkloadResult(workload, WorkloadStatus.Failed, null, stopwatch.Elapsed.TotalSeconds,
                $"the engine process ended (exit code {(process.WaitForExit(5000) ? process.ExitCode : -1)})") { Steps = steps };
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await StopAsync(process);
            return new WorkloadResult(workload, WorkloadStatus.TimedOut, null, stopwatch.Elapsed.TotalSeconds,
                $"no result within {timeout.TotalSeconds:0} s" + (firstError is null ? "" : $"; first console error: {firstError}")) { Steps = steps };
        }
    }

    private static async Task WaitOrStopAsync(Process process, TimeSpan grace)
    {
        using var wait = new CancellationTokenSource(grace);
        try
        {
            await process.WaitForExitAsync(wait.Token);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process);
        }
    }

    private static async Task StopAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// The child side: loads the workload's page, asks every half second for the result and answers on stdout with
    /// "ok\t&lt;total ms&gt;" or "fail\t&lt;reason&gt;", or "timeout\t" at its deadline (then it ends at once, so an EventPipe
    /// trace is written completely). A failure names the first console error of the page; that error is also written at once
    /// ("error\t&lt;text&gt;"), so a workload that times out can name it too. With <paramref name="steps"/> (#1583) it reads the
    /// workload's steps with every result poll and once more after the result, and writes them whenever it finished one more
    /// ("steps\t&lt;json of <see cref="Workloads.StepsScript"/>&gt;"), so a workload that fails or times out keeps the steps it finished.
    /// </summary>
    public static async Task<int> RunWorkerAsync(string url, string workload, TimeSpan deadline, string? scriptTimeout, StepLogOptions? stepLog,
        bool ownScriptEngine = false, bool steps = false)
    {
        var output = Console.Out;
        Console.SetOut(Console.Error);
        string line;
        var gate = new SemaphoreSlim(1, 1);
        async Task WriteAsync(string text)
        {
            await gate.WaitAsync();
            try
            {
                await output.WriteLineAsync(text.ReplaceLineEndings(" "));
                await output.FlushAsync();
            }
            finally
            {
                gate.Release();
            }
        }

        var page = RunPageAsync(url, workload, Workloads.ScriptLimits(scriptTimeout), stepLog, ownScriptEngine,
            error => WriteAsync("error\t" + error), steps ? stepsJson => WriteAsync("steps\t" + stepsJson) : null);
        var timedOut = false;
        try
        {
            if (await Task.WhenAny(page, Task.Delay(deadline)) == page)
            {
                line = await page;
            }
            else
            {
                line = "timeout\t";
                timedOut = true;
            }
        }
        catch (Exception exception)
        {
            line = $"fail\texception: {exception.GetType().Name}: {exception.Message}";
        }

        await WriteAsync(line);
        if (timedOut)
        {
            // The engine thread may still be in a script: end the process without waiting for it (the runtime's shutdown
            // still completes the EventPipe trace).
            Environment.Exit(0);
        }

        return 0;
    }

    private static async Task<string> RunPageAsync(string url, string workload, Script.ScriptLimits? limits, StepLogOptions? stepLogOptions,
        bool ownScriptEngine, Func<string, Task> reportFirstError, Func<string, Task>? reportSteps)
    {
        await using var connection = HeadlessEngine.Start(scriptLimits: limits, ownScriptEngine: ownScriptEngine);
        await using var stepLog = stepLogOptions is null ? null : new StepLog(stepLogOptions.File, limits);
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        // No network during the run: every request goes to a proxy on a closed port, except the loopback ones (the local
        // server), which always connect directly.
        await connection.SendAsync(new CreatePage(page, Width, Height, 1f, new ProxySettings(ProxyScheme.Http, "127.0.0.1", 9)));
        await connection.SendAsync(new Navigate(page, navigation, url));
        var script = Workloads.ResultScript(workload);
        var stepsScript = Workloads.StepsScript(workload);
        string? firstError = null;
        var loaded = false;
        // With --steps: how many step parts were reported, and the result line that waits for the last read of the steps.
        var reportedSteps = 0;
        string? resultLine = null;
        using var stop = new CancellationTokenSource();
        var polling = Task.Run(async () =>
        {
            for (long request = 1; !stop.IsCancellationRequested; request++)
            {
                await Task.Delay(500, stop.Token);
                await connection.SendAsync(new EvaluateScript(page, request, script, ReturnByValue: true, AwaitPromise: false, null));
                if (reportSteps is not null)
                {
                    await connection.SendAsync(new EvaluateScript(page, StepsRequests + request, stepsScript, ReturnByValue: true, AwaitPromise: false, null));
                }
            }
        });
        // The step log's requests: a snapshot of the page's performance figures and its step marks every N seconds, with
        // request ids of their own (negative), apart from the result's.
        var logging = stepLogOptions is null
            ? Task.CompletedTask
            : Task.Run(async () =>
            {
                for (long request = -1; !stop.IsCancellationRequested; request--)
                {
                    await Task.Delay(TimeSpan.FromSeconds(stepLogOptions.Seconds), stop.Token);
                    await connection.SendAsync(new EvaluateScript(page, request, stepsScript, ReturnByValue: true, AwaitPromise: false, null));
                    await connection.SendAsync(new GetPerformanceMetrics(page, request));
                }
            });
        try
        {
            await foreach (var message in connection.ReadMessagesAsync())
            {
                switch (message)
                {
                    case ConsoleMessage { Level: ConsoleLevel.Error } console:
                        stepLog?.Console(console.Text, console.Source, console.Line);
                        if (firstError is null)
                        {
                            firstError = $"{console.Text.Trim()} ({console.Source}:{console.Line})";
                            await reportFirstError(firstError);
                        }

                        break;
                    case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                        loaded = true;
                        stepLog?.Event("loaded", "");
                        break;
                    case ScriptEvaluated { RequestId: < 0, Result.Json: { } stepsJson } when stepsJson != "null":
                        stepLog?.Steps(JsonSerializer.Deserialize<string>(stepsJson)!);
                        break;
                    case ScriptEvaluated { RequestId: < 0 }:
                        break;
                    // --steps: the steps of a result poll when there is one more, and the last read after the result.
                    case ScriptEvaluated { RequestId: >= StepsRequests - 1 } steps:
                        if (steps is { Result.Json: { } stepsJsonText } && stepsJsonText != "null" && JsonSerializer.Deserialize<string>(stepsJsonText) is { } stepsText
                            && Workloads.ParseStepMeasures(stepsText).Count is var count && (count > reportedSteps || resultLine is not null))
                        {
                            reportedSteps = count;
                            await reportSteps!(stepsText);
                        }

                        if (steps.RequestId == StepsRequests - 1)
                        {
                            return resultLine!;
                        }

                        break;
                    case ScriptEvaluated when resultLine is not null:
                        break;
                    case PerformanceMetricsReported metrics:
                        stepLog?.Metrics(metrics);
                        break;
                    // Before the document has loaded there may be no realm to evaluate in yet.
                    case ScriptEvaluated { Exception: { } exception } when loaded:
                        return $"fail\treading the result failed: {exception.Text}";
                    case ScriptEvaluated { Result.Json: { } json } when json != "null":
                        var total = Workloads.ParseTotal(JsonSerializer.Deserialize<string>(json)!);
                        stepLog?.Event("result", total?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none");
                        var result = total is { } value
                            ? "ok\t" + value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            : "fail\t" + (firstError ?? "Speedometer stopped without a result and without a console error");
                        if (reportSteps is null)
                        {
                            return result;
                        }

                        // The run ended, so its steps are final: read them once more, so the last ones are not missed.
                        resultLine = result;
                        await connection.SendAsync(new EvaluateScript(page, StepsRequests - 1, stepsScript, ReturnByValue: true, AwaitPromise: false, null));
                        break;
                    case NavigationFailed failed when failed.Navigation == navigation:
                        return $"fail\t{failed.Error}: {failed.Message}";
                    case EngineFault fault:
                        return $"fail\tEngine fault: {fault.Message}";
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(page, frame.FrameId));
                        break;
                    // A script dialog blocks the engine thread until the host answers (#1653: Perf-Dashboard's alert stopped
                    // everything, the result polls too); answered with the default as the headless host and Playwright's
                    // Chromium do, and named like a console error, since a workload raises one only when something failed.
                    case JavaScriptDialogRequested dialog:
                        await connection.SendAsync(new JavaScriptDialogClosed(page, dialog.RequestId,
                            dialog.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload));
                        var dialogText = $"{dialog.Kind.ToString().ToLowerInvariant()}: {dialog.Message}";
                        stepLog?.Event("dialog", dialogText);
                        if (firstError is null)
                        {
                            firstError = dialogText;
                            await reportFirstError(firstError);
                        }

                        break;
                }
            }

            return "fail\tthe engine closed the connection before the page reported a result";
        }
        finally
        {
            await stop.CancelAsync();
            foreach (var task in new[] { polling, logging })
            {
                try
                {
                    await task;
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }
}

/// <summary>The options of the profiling run of #1476: another script time limit, an EventPipe trace file, a step log.</summary>
/// <param name="ScriptTimeout">The text of <c>--script-timeout</c> (seconds or "off"), null for the engine's default.</param>
/// <param name="OwnScriptEngine">The workload on the own JavaScript engine Script.IL instead of Jint (<c>--engine il</c>, #1583).</param>
/// <param name="Steps">The workload's finished step parts into its result (<c>--steps</c>, #1583), for the comparison of both engines.</param>
internal sealed record EngineRunOptions(string? ScriptTimeout, string? TraceFile, StepLogOptions? StepLog, bool OwnScriptEngine = false, bool Steps = false)
{
    public static EngineRunOptions None { get; } = new(null, null, null);

    /// <summary>The value of <c>--engine</c>: true for "il" (Script.IL), false for "jint"; null for anything else, a usage error.</summary>
    public static bool? ParseEngine(string name) => name switch
    {
        "jint" => false,
        "il" => true,
        _ => null,
    };
}

/// <summary>The step log of a workload: its file and how often (seconds) the page's figures are read.</summary>
internal sealed record StepLogOptions(string File, double Seconds);
