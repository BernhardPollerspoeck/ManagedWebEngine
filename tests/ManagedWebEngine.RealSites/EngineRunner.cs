using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using SkiaSharp;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// Loads a site in ManagedWebEngine: a fresh headless engine (so no cookies from the site before) in a child process of this
/// program (<c>--engine-worker</c>), so a site that hangs the engine thread is stopped by killing the child. The child reports
/// on stdout, one tab-separated line per finding, and writes the screenshots itself.
/// </summary>
internal static class EngineRunner
{
    /// <summary>The time the child may take on top of the site's timeout and settle time for its screenshots.</summary>
    private static readonly TimeSpan ScreenshotAllowance = TimeSpan.FromSeconds(60);

    public static async Task<BrowserResult> RunAsync(Site site, string resultsFolder, RunOptions options)
    {
        var viewport = Path.Combine(site.Name, "engine.png");
        var fullPage = Path.Combine(site.Name, "engine-full.png");
        Directory.CreateDirectory(Path.Combine(resultsFolder, site.Name));
        var start = WorkerStart();
        start.ArgumentList.Add("--engine-worker");
        start.ArgumentList.Add(site.Url);
        start.ArgumentList.Add(Path.GetFullPath(Path.Combine(resultsFolder, viewport)));
        start.ArgumentList.Add(Path.GetFullPath(Path.Combine(resultsFolder, fullPage)));
        start.ArgumentList.Add(options.SiteTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(options.Settle.TotalSeconds.ToString(CultureInfo.InvariantCulture));

        var capture = new PageCapture();
        double? loadSeconds = null;
        int? httpStatus = null;
        PageStatus? status = null;
        string? reason = null;
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var limit = options.SiteTimeout + options.Settle + ScreenshotAllowance;
        using var cancel = new CancellationTokenSource(limit);
        try
        {
            while (status is null && await process.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
            {
                var fields = line.Split('\t');
                switch (fields)
                {
                    case ["console", var text]:
                        capture.ConsoleError(text);
                        break;
                    case ["script", var text]:
                        capture.ScriptError(text);
                        break;
                    case ["request", var font, var why, var url]:
                        capture.RequestFailed(url, why, font == "font");
                        break;
                    case ["loaded", var seconds]:
                        loadSeconds = double.Parse(seconds, CultureInfo.InvariantCulture);
                        break;
                    case ["http", var code]:
                        httpStatus = int.Parse(code, CultureInfo.InvariantCulture);
                        break;
                    case ["done", var outcome, var why]:
                        status = Enum.Parse<PageStatus>(outcome);
                        reason = why.Length == 0 ? null : why;
                        break;
                }
            }

            status ??= PageStatus.Failed;
            reason ??= status == PageStatus.Failed ? "the engine process ended without a result" : null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            status = loadSeconds is null ? PageStatus.TimedOut : PageStatus.Failed;
            reason = $"the engine did not answer within {limit.TotalSeconds:0} s and was stopped";
        }

        await StopAsync(process);
        return capture.ToResult(status.Value, reason, loadSeconds, httpStatus,
            File.Exists(Path.Combine(resultsFolder, viewport)) ? viewport : null,
            File.Exists(Path.Combine(resultsFolder, fullPage)) ? fullPage : null);
    }

    /// <summary>
    /// Starts this program again: its own executable when there is one next to the assembly (also when the assembly is loaded
    /// by a test host), otherwise the dotnet host with the assembly.
    /// </summary>
    private static ProcessStartInfo WorkerStart()
    {
        var assembly = typeof(EngineRunner).Assembly.Location;
        var executable = Path.Combine(Path.GetDirectoryName(assembly)!,
            Path.GetFileNameWithoutExtension(assembly) + (OperatingSystem.IsWindows() ? ".exe" : ""));
        var start = new ProcessStartInfo(File.Exists(executable) ? executable : "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (!File.Exists(executable))
        {
            start.ArgumentList.Add(assembly);
        }

        return start;
    }

    private static async Task StopAsync(Process process)
    {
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
    }

    /// <summary>
    /// The child side: loads the site, writes what it finds to stdout ("console", "script", "request", "loaded", "http") and
    /// ends with "done\t&lt;status&gt;\t&lt;reason&gt;". The screenshots go to the two paths.
    /// </summary>
    public static async Task<int> RunWorkerAsync(string url, string viewportPath, string fullPagePath, TimeSpan timeout, TimeSpan settle)
    {
        var output = Console.Out;
        Console.SetOut(Console.Error);
        async Task Send(params string[] fields)
        {
            await output.WriteLineAsync(string.Join('\t', fields.Select(field => field.ReplaceLineEndings(" ").Replace('\t', ' '))));
            await output.FlushAsync();
        }

        try
        {
            await new EngineWorker(url, viewportPath, fullPagePath, timeout, settle, Send).RunAsync();
        }
        catch (Exception exception)
        {
            await Send("done", nameof(PageStatus.Failed), $"exception: {exception.GetType().Name}: {exception.Message}");
        }

        return 0;
    }

    /// <summary>
    /// One site in one engine: navigates, waits for the load event (following script navigations), lets the page settle, takes
    /// the first screen, grows the viewport to the document's height (at most <see cref="RunOptions.MaxFullPageHeight"/>) and
    /// takes the full page once no frame came for a moment.
    /// </summary>
    private sealed class EngineWorker(string url, string viewportPath, string fullPagePath, TimeSpan timeout, TimeSpan settle,
        Func<string[], Task> send)
    {
        private enum Phase { Loading, Settling, WaitingForFrame, FullPage }

        /// <summary>After the full-page resize the page counts as settled when no frame came for this long.</summary>
        private static readonly TimeSpan FullPageQuiet = TimeSpan.FromMilliseconds(300);

        /// <summary>The longest wait for a frame: before the first screen, and for the full page.</summary>
        private static readonly TimeSpan FrameLimit = TimeSpan.FromSeconds(5);

        private readonly PageId _page = new(1);
        private NavigationId _navigation = new(1);
        private IEngineConnection _connection = null!;
        private (byte[] Pixels, int Width, int Height, int Stride)? _latest;
        private (byte[] Pixels, int Width, int Height, int Stride)? _full;
        private float _documentHeight;
        private int _fullHeight;
        private Phase _phase;
        private DateTime _deadline;
        private DateTime _fullPageLimit;
        private PageStatus _status = PageStatus.Loaded;
        private string _reason = "";

        public async Task RunAsync()
        {
            await using var connection = HeadlessEngine.Start(useSystemFonts: true);
            _connection = connection;
            var stopwatch = Stopwatch.StartNew();
            await connection.SendAsync(new CreatePage(_page, RunOptions.Width, RunOptions.Height, 1f));
            await connection.SendAsync(new SetNetworkEnabled(_page, true));
            await connection.SendAsync(new Navigate(_page, _navigation, url));
            _phase = Phase.Loading;
            var loadDeadline = DateTime.UtcNow + timeout;
            _deadline = loadDeadline;
            var requests = new Dictionary<long, (string Url, bool Font)>();
            // Not disposed: a read may still be pending at the end; disposing the connection ends it.
            var messages = connection.ReadMessagesAsync().GetAsyncEnumerator();
            Task<bool>? next = null;
            while (true)
            {
                next ??= messages.MoveNextAsync().AsTask();
                var wait = _deadline - DateTime.UtcNow;
                if (wait <= TimeSpan.Zero || await Task.WhenAny(next, Task.Delay(wait)) != next)
                {
                    if (await DeadlineAsync())
                    {
                        return;
                    }

                    continue;
                }

                if (!await next)
                {
                    await send(["done", nameof(PageStatus.Failed), "the engine closed the connection"]);
                    return;
                }

                next = null;
                switch (messages.Current)
                {
                    case NavigationCommitted committed when committed.Navigation == _navigation:
                        await send(["http", committed.HttpStatus.ToString(CultureInfo.InvariantCulture)]);
                        break;
                    case NavigationFailed failed when failed.Navigation == _navigation && _phase == Phase.Loading:
                        var status = failed.Error is NavigationError.NameResolution or NavigationError.ConnectionFailed
                            ? PageStatus.NotReachable
                            : PageStatus.Failed;
                        await send(["done", status.ToString(), $"{failed.Error}: {failed.Message}"]);
                        return;
                    case NavigationRequested requested when _phase is Phase.Loading or Phase.Settling:
                        // A script navigation (a redirect by script, for example): followed, as a browser does.
                        _navigation = new NavigationId(_navigation.Value + 1);
                        // The timeout still counts from the first navigation.
                        _phase = Phase.Loading;
                        _deadline = loadDeadline;
                        await connection.SendAsync(new Navigate(_page, _navigation, requested.Url));
                        break;
                    case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == _navigation && _phase == Phase.Loading:
                        await send(["loaded", stopwatch.Elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)]);
                        _phase = Phase.Settling;
                        _deadline = DateTime.UtcNow + settle;
                        break;
                    case ConsoleMessage { Level: ConsoleLevel.Error } console:
                        await send([console.Text.StartsWith("Uncaught ", StringComparison.Ordinal) ? "script" : "console", console.Text]);
                        break;
                    case NetworkRequestStarted started:
                        requests[started.NetworkRequestId] = (started.Url, started.Type == NetworkResourceType.Font);
                        break;
                    case NetworkResponseReceived { Status: >= 400 } response when requests.TryGetValue(response.NetworkRequestId, out var request):
                        await send(["request", request.Font ? "font" : "other", $"HTTP {response.Status}", request.Url]);
                        break;
                    case NetworkRequestFailed failure when requests.TryGetValue(failure.NetworkRequestId, out var request):
                        await send(["request", request.Font ? "font" : "other", failure.Cancelled ? "cancelled" : failure.Error, request.Url]);
                        break;
                    case DocumentSizeChanged size:
                        _documentHeight = size.Height;
                        break;
                    case FrameReady frame:
                        await FrameAsync(frame);
                        if (_phase == Phase.WaitingForFrame && await FirstScreenAsync())
                        {
                            return;
                        }

                        break;
                    case NewWindowRequested window:
                        await connection.SendAsync(new DeclineNewWindow(_page, window.RequestId));
                        break;
                    case JavaScriptDialogRequested dialog:
                        await connection.SendAsync(new JavaScriptDialogClosed(_page, dialog.RequestId,
                            dialog.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload));
                        break;
                    case DownloadStarted download:
                        await connection.SendAsync(new CancelDownload(_page, download.Download));
                        break;
                    case FilePickerRequested picker:
                        await connection.SendAsync(new FilesChosen(_page, picker.RequestId, []));
                        break;
                    case EngineFault fault:
                        await send(["done", nameof(PageStatus.Failed), $"engine fault: {fault.Message}"]);
                        return;
                    case PageCrashed crashed:
                        await send(["done", nameof(PageStatus.Failed), $"page crashed: {crashed.Message}"]);
                        return;
                }
            }
        }

        private async Task FrameAsync(FrameReady frame)
        {
            var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
            await _connection.SendAsync(new FrameAck(_page, frame.FrameId));
            _latest = (pixels, frame.Width, frame.Height, frame.Buffer.Stride);
            if (_phase == Phase.FullPage && frame.Height == _fullHeight)
            {
                _full = _latest;
                var quiet = DateTime.UtcNow + FullPageQuiet;
                _deadline = quiet < _fullPageLimit ? quiet : _fullPageLimit;
            }
        }

        /// <summary>The deadline of the current phase passed; true when the worker is done.</summary>
        private async Task<bool> DeadlineAsync()
        {
            switch (_phase)
            {
                case Phase.Loading:
                    _status = PageStatus.TimedOut;
                    _reason = $"no load event within {timeout.TotalSeconds:0} s";
                    return await FirstScreenAsync();
                case Phase.Settling:
                    return await FirstScreenAsync();
                case Phase.WaitingForFrame:
                    Note("the engine painted no frame, so there is no screenshot");
                    await send(["done", _status.ToString(), _reason]);
                    return true;
                default:
                    if (_full is { } full)
                    {
                        await WritePngAsync(full, fullPagePath);
                    }
                    else
                    {
                        Note($"no frame at the full height ({_fullHeight} px) within {FrameLimit.TotalSeconds:0} s, so there is no full-page screenshot");
                    }

                    await send(["done", _status.ToString(), _reason]);
                    return true;
            }
        }

        /// <summary>Takes the first screen (or waits for a first frame), then starts the full page; true when done.</summary>
        private async Task<bool> FirstScreenAsync()
        {
            if (_latest is not { } latest)
            {
                if (_phase != Phase.WaitingForFrame)
                {
                    _phase = Phase.WaitingForFrame;
                    _deadline = DateTime.UtcNow + FrameLimit;
                }

                return false;
            }

            await WritePngAsync(latest, viewportPath);
            var target = Math.Min(RunOptions.MaxFullPageHeight, (int)MathF.Ceiling(_documentHeight));
            if (target <= latest.Height)
            {
                await WritePngAsync(latest, fullPagePath);
                await send(["done", _status.ToString(), _reason]);
                return true;
            }

            _phase = Phase.FullPage;
            _fullHeight = target;
            _fullPageLimit = DateTime.UtcNow + FrameLimit;
            _deadline = _fullPageLimit;
            await _connection.SendAsync(new Resize(_page, RunOptions.Width, target, 1f));
            return false;
        }

        private void Note(string text) => _reason = _reason.Length == 0 ? text : $"{_reason}; {text}";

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
