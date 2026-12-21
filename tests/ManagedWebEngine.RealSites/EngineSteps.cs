using System.Diagnostics;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using SkiaSharp;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// A site of the acceptance check (#1490) in ManagedWebEngine: a fresh headless engine in a child process of this program
/// (<c>--acceptance-worker</c>), so a site that hangs the engine is stopped by killing the child. The child loads the site, does
/// its steps through the engine's input messages, reports on stdout (one tab-separated line per finding) and writes its
/// screenshots itself.
/// </summary>
internal static class EngineSteps
{
    /// <summary>The time the child may stay silent on top of the site's timeout and settle time before it counts as hung.</summary>
    private static readonly TimeSpan Allowance = TimeSpan.FromSeconds(60);

    public static async Task<AcceptanceBrowser> RunAsync(AcceptanceSite site, string resultsFolder, RunOptions options)
    {
        Directory.CreateDirectory(Path.Combine(resultsFolder, site.Name));
        var start = EngineRunner.WorkerStart();
        start.ArgumentList.Add("--acceptance-worker");
        start.ArgumentList.Add(site.Url);
        start.ArgumentList.Add(Path.GetFullPath(Path.Combine(resultsFolder, site.Name)));
        start.ArgumentList.Add(options.SiteTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(options.Settle.TotalSeconds.ToString(CultureInfo.InvariantCulture));
        foreach (var step in site.Steps)
        {
            start.ArgumentList.Add(step.Kind.ToString());
            start.ArgumentList.Add(step.Value);
        }

        var status = PageStatus.Failed;
        string? reason = null, crash = null, hang = null;
        var steps = new List<StepOutcome>();
        var errors = new List<string>();
        var done = false;
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var limit = options.SiteTimeout + options.Settle + Allowance;
        try
        {
            while (!done)
            {
                using var cancel = new CancellationTokenSource(limit);
                if (await process.StandardOutput.ReadLineAsync(cancel.Token) is not { } line)
                {
                    crash ??= "the engine process ended without a result";
                    break;
                }

                switch (line.Split('\t'))
                {
                    case ["error", var text]:
                        errors.Add(text.Trim());
                        break;
                    case ["load", var outcome, var why]:
                        status = Enum.Parse<PageStatus>(outcome);
                        reason = why.Length == 0 ? null : why;
                        break;
                    case ["step", var problem, var screenshot, var count, var ms]:
                        steps.Add(new StepOutcome(Acceptance.Label(site, steps.Count),
                            screenshot.Length == 0 ? null : Path.Combine(site.Name, screenshot), problem.Length == 0 ? null : problem, [.. errors],
                            count.Length == 0 ? null : int.Parse(count, CultureInfo.InvariantCulture),
                            ms.Length == 0 ? null : double.Parse(ms, CultureInfo.InvariantCulture)));
                        errors.Clear();
                        break;
                    case ["crash", var why]:
                        crash = why;
                        done = true;
                        break;
                    case ["hang", var why]:
                        hang = why;
                        done = true;
                        break;
                    case ["done"]:
                        done = true;
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            hang = $"the engine said nothing for {limit.TotalSeconds:0} s and was stopped";
        }

        try
        {
            if (!process.WaitForExit(2000))
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        catch (InvalidOperationException)
        {
        }

        return new AcceptanceBrowser(status, reason, crash, hang, steps);
    }

    /// <summary>
    /// The child side: loads the site and does its steps, writing "error", "load", one "step" per state (after the load and after
    /// every step: problem, screenshot file, long tasks and their ms) and "done", or "crash" or "hang" when it cannot go on.
    /// </summary>
    public static async Task<int> RunWorkerAsync(string url, string folder, TimeSpan timeout, TimeSpan settle, IReadOnlyList<Step> steps)
    {
        var output = Console.Out;
        Console.SetOut(Console.Error);
        var writeLock = new SemaphoreSlim(1, 1);
        async Task Send(params string[] fields)
        {
            await writeLock.WaitAsync();
            try
            {
                await output.WriteLineAsync(string.Join('\t', fields.Select(field => field.ReplaceLineEndings(" ").Replace('\t', ' '))));
                await output.FlushAsync();
            }
            finally
            {
                writeLock.Release();
            }
        }

        try
        {
            await new Worker(url, folder, timeout, settle, steps, Send).RunAsync();
        }
        catch (GoneException exception)
        {
            await Send(exception.Hung ? "hang" : "crash", exception.Message);
        }
        catch (Exception exception)
        {
            await Send("crash", $"exception: {exception.GetType().Name}: {exception.Message}");
        }

        return 0;
    }

    /// <summary>The page or engine is gone (crashed) or does not answer (hung): the worker cannot go on.</summary>
    private sealed class GoneException(string message, bool hung) : Exception(message)
    {
        public bool Hung { get; } = hung;
    }

    private sealed class Worker(string url, string folder, TimeSpan timeout, TimeSpan settle, IReadOnlyList<Step> steps,
        Func<string[], Task> send)
    {
        /// <summary>The longest wait for the answer to a script or the performance figures; a hung engine answers neither.</summary>
        private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(15);

        /// <summary>The longest wait for a first frame before a screenshot.</summary>
        private static readonly TimeSpan FrameLimit = TimeSpan.FromSeconds(5);

        private readonly PageId _page = new(1);
        private readonly Lock _lock = new();
        private readonly Dictionary<long, TaskCompletionSource<EngineMessage>> _answers = [];
        private readonly TaskCompletionSource<string> _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IEngineConnection _connection = null!;
        private NavigationId _navigation = new(0);
        private TaskCompletionSource<(PageStatus Status, string? Reason)> _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _loading;
        private (byte[] Pixels, int Width, int Height, int Stride)? _latest;
        private long _nextRequest;
        private long _lastLongTask = -1;

        public async Task RunAsync()
        {
            await using var connection = HeadlessEngine.Start(useSystemFonts: true);
            _connection = connection;
            await connection.SendAsync(new CreatePage(_page, RunOptions.Width, RunOptions.Height, 1f));
            await connection.SendAsync(new SetNetworkEnabled(_page, true));
            var pump = Task.Run(PumpAsync);
            await NavigateAsync(url);
            var (status, reason) = await WaitForLoadAsync();
            await send(["load", status.ToString(), reason ?? ""]);
            if (status is PageStatus.NotReachable or PageStatus.Failed)
            {
                await send(["done"]);
                return;
            }

            await SettleAsync();
            await StateAsync(0, null);
            for (var i = 0; i < steps.Count; i++)
            {
                var problem = await StepAsync(steps[i]);
                await SettleAsync();
                await StateAsync(i + 1, problem);
            }

            await send(["done"]);
        }

        /// <summary>Does one step through the engine's input messages; the reason it could not, or null.</summary>
        private async Task<string?> StepAsync(Step step)
        {
            switch (step.Kind)
            {
                case StepKind.Scroll:
                    await WheelAsync(RunOptions.Width / 2f, RunOptions.Height / 2f, float.Parse(step.Value, CultureInfo.InvariantCulture));
                    return null;
                case StepKind.Click:
                    var target = Acceptance.ParseTarget(await EvaluateAsync(Acceptance.TargetScript(step.Value)));
                    if (Acceptance.OutsideViewport(target))
                    {
                        await WheelAsync(RunOptions.Width / 2f, RunOptions.Height / 2f, (float)(target.Y - (RunOptions.Height / 2.0)));
                        await DelayAsync(settle);
                        target = Acceptance.ParseTarget(await EvaluateAsync(Acceptance.TargetScript(step.Value)));
                    }

                    if (Acceptance.TargetProblem(step.Value, target) is { } problem)
                    {
                        return problem;
                    }

                    var (x, y) = ((float)target.X, (float)target.Y);
                    await _connection.SendAsync(new PointerInput(_page, PointerAction.Move, x, y, MouseButton.None, MouseButtons.None, Modifiers.None, Environment.TickCount64));
                    await _connection.SendAsync(new PointerInput(_page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, Environment.TickCount64));
                    await _connection.SendAsync(new PointerInput(_page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, Environment.TickCount64));
                    return null;
                case StepKind.Type:
                    foreach (var rune in step.Value.EnumerateRunes())
                    {
                        // As a keyboard does: key down, the committed text, key up.
                        var key = rune.ToString();
                        var code = Rune.IsLetter(rune) && rune.IsAscii ? "Key" + key.ToUpperInvariant()
                            : Rune.IsDigit(rune) && rune.IsAscii ? "Digit" + key
                            : key == " " ? "Space" : "";
                        await _connection.SendAsync(new KeyInput(_page, KeyAction.Down, key, code, Modifiers.None, false, Environment.TickCount64));
                        await _connection.SendAsync(new TextInput(_page, key));
                        await _connection.SendAsync(new KeyInput(_page, KeyAction.Up, key, code, Modifiers.None, false, Environment.TickCount64));
                    }

                    return null;
                case StepKind.Key:
                    await _connection.SendAsync(new KeyInput(_page, KeyAction.Down, step.Value, step.Value, Modifiers.None, false, Environment.TickCount64));
                    await _connection.SendAsync(new KeyInput(_page, KeyAction.Up, step.Value, step.Value, Modifiers.None, false, Environment.TickCount64));
                    return null;
                case StepKind.Navigate:
                    await NavigateAsync(step.Value);
                    return null;
                default:
                    await DelayAsync(TimeSpan.FromSeconds(double.Parse(step.Value, CultureInfo.InvariantCulture)));
                    return null;
            }
        }

        /// <summary>Lets the page settle; when a navigation runs (the step started one), waits for its load and settles again.</summary>
        private async Task SettleAsync()
        {
            await DelayAsync(settle);
            bool loading;
            lock (_lock)
            {
                loading = _loading;
            }

            if (loading)
            {
                await WaitForLoadAsync();
                await DelayAsync(settle);
            }
        }

        /// <summary>Reports one state: the screenshot, the long tasks since the last state and the step's problem.</summary>
        private async Task StateAsync(int index, string? problem)
        {
            var file = Path.GetFileName(Acceptance.ScreenshotPath("", index, "engine"));
            await Task.WhenAny(_firstFrame.Task, Task.Delay(FrameLimit));
            (byte[] Pixels, int Width, int Height, int Stride)? frame;
            lock (_lock)
            {
                frame = _latest;
            }

            if (frame is { } latest)
            {
                await WritePngAsync(latest, Path.Combine(folder, file));
            }

            var metrics = (PerformanceMetricsReported)await AskAsync(id => new GetPerformanceMetrics(_page, id));
            var tasks = metrics.LongTasks.Where(task => task.Id > _lastLongTask).ToList();
            _lastLongTask = metrics.LongTasks.Length == 0 ? _lastLongTask : Math.Max(_lastLongTask, metrics.LongTasks.Max(task => task.Id));
            await send(["step", problem ?? "", frame is null ? "" : file, tasks.Count.ToString(CultureInfo.InvariantCulture),
                tasks.Sum(task => task.DurationMs).ToString("0.0", CultureInfo.InvariantCulture)]);
        }

        private Task WheelAsync(float x, float y, float deltaY) =>
            _connection.SendAsync(new WheelInput(_page, x, y, 0, deltaY, WheelDeltaMode.Pixel, Modifiers.None, Environment.TickCount64)).AsTask();

        private async Task NavigateAsync(string target, string? method = null, byte[]? body = null, string? contentType = null)
        {
            NavigationId navigation;
            lock (_lock)
            {
                _navigation = new NavigationId(_navigation.Value + 1);
                navigation = _navigation;
                _loading = true;
                if (_loaded.Task.IsCompleted)
                {
                    _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            await _connection.SendAsync(new Navigate(_page, navigation, target, method, body, contentType));
        }

        /// <summary>Waits for the running navigation's load event, at most the site's timeout.</summary>
        private async Task<(PageStatus Status, string? Reason)> WaitForLoadAsync()
        {
            Task<(PageStatus, string?)> loaded;
            lock (_lock)
            {
                loaded = _loaded.Task;
            }

            var finished = await Task.WhenAny(loaded, _gone.Task, Task.Delay(timeout));
            if (finished == _gone.Task)
            {
                throw new GoneException(await _gone.Task, hung: false);
            }

            if (finished == loaded)
            {
                return await loaded;
            }

            lock (_lock)
            {
                _loading = false;
            }

            return (PageStatus.TimedOut, $"no load event within {timeout.TotalSeconds:0} s");
        }

        private async Task DelayAsync(TimeSpan time)
        {
            if (await Task.WhenAny(Task.Delay(time), _gone.Task) == _gone.Task)
            {
                throw new GoneException(await _gone.Task, hung: false);
            }
        }

        private async Task<string?> EvaluateAsync(string script)
        {
            var answer = (ScriptEvaluated)await AskAsync(id => new EvaluateScript(_page, id, script, true, false, null));
            return answer.Result?.Json;
        }

        /// <summary>Sends a request and waits for its answer; no answer in time means the engine hangs.</summary>
        private async Task<EngineMessage> AskAsync(Func<long, HostMessage> request)
        {
            var id = Interlocked.Increment(ref _nextRequest);
            var answer = new TaskCompletionSource<EngineMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _answers[id] = answer;
            }

            await _connection.SendAsync(request(id));
            var finished = await Task.WhenAny(answer.Task, _gone.Task, Task.Delay(AnswerLimit));
            if (finished == _gone.Task)
            {
                throw new GoneException(await _gone.Task, hung: false);
            }

            return finished == answer.Task
                ? await answer.Task
                : throw new GoneException($"the engine did not answer within {AnswerLimit.TotalSeconds:0} s", hung: true);
        }

        private async Task PumpAsync()
        {
            try
            {
                await foreach (var message in _connection.ReadMessagesAsync())
                {
                    await HandleAsync(message);
                }

                _gone.TrySetResult("the engine closed the connection");
            }
            catch (Exception exception)
            {
                _gone.TrySetResult($"the connection failed: {exception.GetType().Name}: {exception.Message}");
            }
        }

        private async Task HandleAsync(EngineMessage message)
        {
            switch (message)
            {
                case FrameReady frame:
                    var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await _connection.SendAsync(new FrameAck(_page, frame.FrameId));
                    lock (_lock)
                    {
                        _latest = (pixels, frame.Width, frame.Height, frame.Buffer.Stride);
                    }

                    _firstFrame.TrySetResult();
                    break;
                case ConsoleMessage { Level: ConsoleLevel.Error } console:
                    await send(["error", console.Text]);
                    break;
                case NavigationFailed failed:
                    Loaded(failed.Navigation, failed.Error is NavigationError.NameResolution or NavigationError.ConnectionFailed
                        ? PageStatus.NotReachable
                        : PageStatus.Failed, $"{failed.Error}: {failed.Message}");
                    break;
                case LoadStateChanged { State: LoadState.Complete } state:
                    Loaded(state.Navigation, PageStatus.Loaded, null);
                    break;
                case NavigationRequested requested:
                    // A script navigation: followed, as a browser does.
                    await NavigateAsync(requested.Url);
                    break;
                case LinkClicked link:
                    await NavigateAsync(link.Url);
                    break;
                case FormSubmitted form:
                    await NavigateAsync(form.Url, form.Method, form.Body, form.ContentType);
                    break;
                case NewWindowRequested window:
                    await _connection.SendAsync(new DeclineNewWindow(_page, window.RequestId));
                    break;
                case JavaScriptDialogRequested dialog:
                    await _connection.SendAsync(new JavaScriptDialogClosed(_page, dialog.RequestId,
                        dialog.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload));
                    break;
                case DownloadStarted download:
                    await _connection.SendAsync(new CancelDownload(_page, download.Download));
                    break;
                case FilePickerRequested picker:
                    await _connection.SendAsync(new FilesChosen(_page, picker.RequestId, []));
                    break;
                case ScriptEvaluated evaluated:
                    Answer(evaluated.RequestId, evaluated);
                    break;
                case PerformanceMetricsReported metrics:
                    Answer(metrics.RequestId, metrics);
                    break;
                case EngineFault fault:
                    _gone.TrySetResult($"engine fault: {fault.Message}");
                    break;
                case PageCrashed crashed:
                    _gone.TrySetResult($"page crashed ({crashed.Reason}): {crashed.Message}");
                    break;
            }
        }

        private void Loaded(NavigationId navigation, PageStatus status, string? reason)
        {
            lock (_lock)
            {
                if (navigation == _navigation && _loading)
                {
                    _loading = false;
                    _loaded.TrySetResult((status, reason));
                }
            }
        }

        private void Answer(long id, EngineMessage message)
        {
            TaskCompletionSource<EngineMessage>? answer;
            lock (_lock)
            {
                _answers.Remove(id, out answer);
            }

            answer?.TrySetResult(message);
        }

        private static async Task WritePngAsync((byte[] Pixels, int Width, int Height, int Stride) frame, string path)
        {
            var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            var target = bitmap.GetPixelSpan();
            for (var y = 0; y < frame.Height; y++)
            {
                frame.Pixels.AsSpan(y * frame.Stride, frame.Width * 4).CopyTo(target.Slice(y * bitmap.RowBytes, frame.Width * 4));
            }

            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, data.ToArray());
        }
    }
}
