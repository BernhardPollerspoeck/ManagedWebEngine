using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cache;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// Loads a site in ManagedWebEngine: a fresh headless engine (so no cookies from the site before) in a child process of this
/// program (<c>--engine-worker</c>), so a site that hangs the engine thread is stopped by killing the child. The child reports
/// on stdout, one tab-separated line per finding, and writes the screenshots itself.
/// </summary>
internal static class EngineRunner
{
    /// <summary>A line break inside a field of the worker's stdout records (the record separator, never in a page's text).</summary>
    private const string Separator = "\u001E";

    /// <summary>The time the child may take on top of the site's timeout and settle time for its screenshots.</summary>
    private static readonly TimeSpan ScreenshotAllowance = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Loads the site; <paramref name="masked"/> puts the site's registrable domain on the engine's mask list first, so the page
    /// goes out with the Firefox identity (#1274), and names the screenshots engine-firefox*.png.
    /// </summary>
    public static async Task<BrowserResult> RunAsync(Site site, string resultsFolder, RunOptions options, bool masked = false)
    {
        var identity = masked ? "engine-firefox" : "engine";
        var viewport = Path.Combine(site.Name, identity + ".png");
        var fullPage = Path.Combine(site.Name, identity + "-full.png");
        Directory.CreateDirectory(Path.Combine(resultsFolder, site.Name));
        var start = WorkerStart();
        start.ArgumentList.Add("--engine-worker");
        start.ArgumentList.Add(site.Url);
        start.ArgumentList.Add(Path.GetFullPath(Path.Combine(resultsFolder, viewport)));
        start.ArgumentList.Add(Path.GetFullPath(Path.Combine(resultsFolder, fullPage)));
        start.ArgumentList.Add(options.SiteTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(options.Settle.TotalSeconds.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(masked ? MaskSite(site.Url) : "-");
        start.ArgumentList.Add(options.CacheFolder ?? "-");
        start.ArgumentList.Add(options.OutOfProcess ? "out-of-process" : "in-process");
        start.ArgumentList.Add(options.ScriptEngineArgument);

        var capture = new PageCapture();
        double? loadSeconds = null;
        int? httpStatus = null;
        PageStatus? status = null;
        string? reason = null;
        var documents = 0;
        (int Network, int Cache)? cacheCounts = null;
        (string? Url, string? Title, string? Text, int? Iframes) page = (null, null, null, null);
        (double? ScriptMs, double? TaskMs, int? LongTasks, double? LongTaskMs) metrics = (null, null, null, null);
        LayoutFigures? layout = null;
        var longest = new List<string>();
        var splits = new List<LongTaskSplit>();
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var limit = options.SiteTimeout + options.Settle + ScreenshotAllowance;
        using var cancel = new CancellationTokenSource(limit);
        try
        {
            while (status is null && await process.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
            {
                var fields = line.Split('\t').Select(field => field.Replace(Separator, "\n", StringComparison.Ordinal)).ToArray();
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
                        documents++;
                        break;
                    case ["page", var json]:
                        page = PageEvidence.ParsePage(json);
                        break;
                    case ["metrics", var script, var task, var count, var total]:
                        metrics = (double.Parse(script, CultureInfo.InvariantCulture), double.Parse(task, CultureInfo.InvariantCulture),
                            int.Parse(count, CultureInfo.InvariantCulture), double.Parse(total, CultureInfo.InvariantCulture));
                        break;
                    case ["longtask", var text]:
                        longest.Add(text);
                        break;
                    case ["layout", var recalcs, var styleMs, var layouts, var layoutMs, var tasks, var tasksMs, var longestMs, var restyled, var full]:
                        layout = new LayoutFigures(long.Parse(recalcs, CultureInfo.InvariantCulture), double.Parse(styleMs, CultureInfo.InvariantCulture),
                            long.Parse(layouts, CultureInfo.InvariantCulture), double.Parse(layoutMs, CultureInfo.InvariantCulture),
                            int.Parse(tasks, CultureInfo.InvariantCulture), double.Parse(tasksMs, CultureInfo.InvariantCulture),
                            double.Parse(longestMs, CultureInfo.InvariantCulture), long.Parse(restyled, CultureInfo.InvariantCulture), full)
                        {
                            LongestTasks = [.. splits],
                        };
                        break;
                    case ["split", var duration, var script, var style, var layoutPart, var restyledInTask, var fullInTask, var reasons,
                        var parse, var paint, var raster, var boxTree, var text, var imageDecode, var wait, var other]:
                        splits.Add(new LongTaskSplit(double.Parse(duration, CultureInfo.InvariantCulture), double.Parse(script, CultureInfo.InvariantCulture),
                            double.Parse(style, CultureInfo.InvariantCulture), double.Parse(layoutPart, CultureInfo.InvariantCulture),
                            long.Parse(restyledInTask, CultureInfo.InvariantCulture), int.Parse(fullInTask, CultureInfo.InvariantCulture), reasons)
                        {
                            ParseMs = double.Parse(parse, CultureInfo.InvariantCulture),
                            PaintMs = double.Parse(paint, CultureInfo.InvariantCulture),
                            RasterMs = double.Parse(raster, CultureInfo.InvariantCulture),
                            BoxTreeMs = double.Parse(boxTree, CultureInfo.InvariantCulture),
                            TextMs = double.Parse(text, CultureInfo.InvariantCulture),
                            ImageDecodeMs = double.Parse(imageDecode, CultureInfo.InvariantCulture),
                            WaitMs = double.Parse(wait, CultureInfo.InvariantCulture),
                            OtherMs = double.Parse(other, CultureInfo.InvariantCulture),
                        });
                        break;
                    case ["requests", var network, var cached]:
                        cacheCounts = (int.Parse(network, CultureInfo.InvariantCulture), int.Parse(cached, CultureInfo.InvariantCulture));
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
            File.Exists(Path.Combine(resultsFolder, fullPage)) ? fullPage : null,
            new PageEvidence(page.Url, page.Title, page.Text, page.Iframes, documents, metrics.ScriptMs, metrics.TaskMs, metrics.LongTasks,
                metrics.LongTaskMs, longest) { Layout = layout }) with { NetworkRequests = cacheCounts?.Network, CacheHits = cacheCounts?.Cache };
    }

    /// <summary>The site of the mask list for a URL: its host's registrable domain, the host itself without one.</summary>
    public static string MaskSite(string url)
    {
        var host = new Uri(url).Host;
        return ManagedWebEngine.Net.PublicSuffixes.RegistrableDomain(host) ?? host;
    }

    /// <summary>
    /// Starts this program again: its own executable when there is one next to the assembly (also when the assembly is loaded
    /// by a test host), otherwise the dotnet host with the assembly.
    /// </summary>
    internal static ProcessStartInfo WorkerStart()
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
    /// The child side: loads the site, writes what it finds to stdout ("console", "script", "request", "loaded", "http", and the
    /// evidence before the screenshots: "page", "metrics", "longtask", "layout") and ends with "done\t&lt;status&gt;\t&lt;reason&gt;". The
    /// screenshots go to the two paths. <paramref name="maskSite"/>: the site of the mask list, "-" for the own identity.
    /// <paramref name="cacheFolder"/>: the folder of the HTTP cache on disk (#1431), "-" for one in memory; with it, the cache is
    /// closed (its bodies and index written) and "requests\t&lt;to the network&gt;\t&lt;from the cache&gt;" sent before "done".
    /// <paramref name="outOfProcess"/> (#1463): the engine in its renderer and network processes, the renderer sandboxed; the
    /// network process keeps the cache in <paramref name="cacheFolder"/> then, and no counts are sent.
    /// <paramref name="ownScriptEngine"/> (#1583): the pages run on the own JavaScript engine (Script.IL) instead of Jint.
    /// </summary>
    public static async Task<int> RunWorkerAsync(string url, string viewportPath, string fullPagePath, TimeSpan timeout, TimeSpan settle,
        string maskSite = "-", string cacheFolder = "-", bool outOfProcess = false, bool ownScriptEngine = false)
    {
        var output = Console.Out;
        Console.SetOut(Console.Error);
        var cache = cacheFolder == "-" || outOfProcess ? null : new CountingHttpCache(new FileHttpCache(cacheFolder));
        async Task Write(string[] fields)
        {
            // One record per line: a field's line breaks (the stack of an uncaught error, #1449) travel as Separator.
            await output.WriteLineAsync(string.Join('\t', fields.Select(field => field.ReplaceLineEndings(Separator).Replace('\t', ' '))));
            await output.FlushAsync();
        }

        async Task Send(params string[] fields)
        {
            // The parent stops the child soon after "done": the cache is on disk before it.
            if (fields is ["done", ..] && cache is not null && cache.Close())
            {
                await Write(["requests", cache.Network.ToString(CultureInfo.InvariantCulture), cache.Hits.ToString(CultureInfo.InvariantCulture)]);
            }

            await Write(fields);
        }

        try
        {
            var start = outOfProcess
                ? () => HeadlessEngine.StartOutOfProcess(useSystemFonts: true, cacheFolder: cacheFolder == "-" ? null : cacheFolder,
                    ownScriptEngine: ownScriptEngine)
                : (Func<IEngineConnection>)(() => HeadlessEngine.Start(useSystemFonts: true, httpCache: cache, ownScriptEngine: ownScriptEngine));
            await new EngineWorker(url, viewportPath, fullPagePath, timeout, settle, maskSite == "-" ? null : maskSite, start, Send).RunAsync();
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
    /// takes the full page once no frame came for a moment. Before the first screen it asks the page for its evidence (URL,
    /// title, text, iframes) and its performance figures.
    /// </summary>
    private sealed class EngineWorker(string url, string viewportPath, string fullPagePath, TimeSpan timeout, TimeSpan settle,
        string? maskSite, Func<IEngineConnection> startEngine, Func<string[], Task> send)
    {
        private enum Phase { Loading, Settling, Evidence, WaitingForFrame, FullPage }

        /// <summary>
        /// The longest wait for the page's evidence and figures; a hung engine thread answers neither. The evidence reads
        /// innerText, which lays the page out first (#1403); a page that is still loading answers in about 1.5 s on an idle
        /// machine and took over 5 s while the other test projects ran beside it, so the limit leaves room for that.
        /// </summary>
        private static readonly TimeSpan EvidenceLimit = TimeSpan.FromSeconds(10);

        /// <summary>How many of the longest tasks are reported.</summary>
        private const int LongestTasks = 5;

        private const long EvidenceRequest = 1;
        private const long MetricsRequest = 2;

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
        private int _evidenceAnswers;

        public async Task RunAsync()
        {
            await using var connection = startEngine();
            _connection = connection;
            var stopwatch = Stopwatch.StartNew();
            await connection.SendAsync(new CreatePage(_page, RunOptions.Width, RunOptions.Height, 1f));
            await connection.SendAsync(new SetNetworkEnabled(_page, true));
            if (maskSite is not null)
            {
                await connection.SendAsync(new SetUserAgentMasks(_page, [new UserAgentMaskSite(maskSite)]));
            }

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
                    case ScriptEvaluated evaluated when evaluated.RequestId == EvidenceRequest && _phase == Phase.Evidence:
                        await send(["page", evaluated.Result?.Json ?? ""]);
                        if (await EvidenceAnsweredAsync())
                        {
                            return;
                        }

                        break;
                    case PerformanceMetricsReported metrics when metrics.RequestId == MetricsRequest && _phase == Phase.Evidence:
                        await send(["metrics", F(metrics.Counters.ScriptMs), F(metrics.Counters.TaskMs),
                            metrics.LongTasks.Length.ToString(CultureInfo.InvariantCulture), F(metrics.LongTasks.Sum(task => task.DurationMs))]);
                        foreach (var task in metrics.LongTasks.OrderByDescending(task => task.DurationMs).Take(LongestTasks))
                        {
                            await send(["longtask", $"{F(task.DurationMs)} ms {task.Kind} {task.Source}".Trim()]);
                        }

                        // The split of the page's longest tasks (#1613), sent before the figures that take them along.
                        foreach (var task in metrics.LongestTasks.Take(LongestTasks))
                        {
                            await send(["split", F(task.DurationMs), F(task.ScriptMs), F(task.StyleMs), F(task.LayoutMs),
                                task.RestyledElements.ToString(CultureInfo.InvariantCulture), task.FullStyleRecalcs.ToString(CultureInfo.InvariantCulture),
                                task.FullStyleRecalcReasons == StyleRecalcReasons.None ? "" : task.FullStyleRecalcReasons.ToString(),
                                F(task.ParseMs), F(task.PaintMs), F(task.RasterMs), F(task.BoxTreeMs), F(task.TextMs), F(task.ImageDecodeMs),
                                F(task.WaitMs), F(task.OtherMs)]);
                        }

                        // The style and layout figures (#1477): the page's counters and its long tasks of kind StyleLayout; since
                        // #1613 the restyled elements and the full style recalculations by reason.
                        var styleLayout = metrics.LongTasks.Where(task => task.Kind == LongTaskKind.StyleLayout).ToList();
                        await send(["layout", metrics.Counters.StyleRecalcs.ToString(CultureInfo.InvariantCulture), F(metrics.Counters.StyleMs),
                            metrics.Counters.Layouts.ToString(CultureInfo.InvariantCulture), F(metrics.Counters.LayoutMs),
                            styleLayout.Count.ToString(CultureInfo.InvariantCulture), F(styleLayout.Sum(task => task.DurationMs)),
                            F(styleLayout.Count == 0 ? 0 : styleLayout.Max(task => task.DurationMs)),
                            metrics.RestyledElements.ToString(CultureInfo.InvariantCulture),
                            string.Join(", ", metrics.FullStyleRecalcs.OrderByDescending(r => r.Count).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Reason} {r.Count}")))]);

                        if (await EvidenceAnsweredAsync())
                        {
                            return;
                        }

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
                    await RequestEvidenceAsync();
                    return false;
                case Phase.Settling:
                    await RequestEvidenceAsync();
                    return false;
                case Phase.Evidence:
                    Note($"the page's evidence did not come within {EvidenceLimit.TotalSeconds:0} s");
                    return await FirstScreenAsync();
                case Phase.WaitingForFrame:
                    Note("the engine painted no frame, so there is no screenshot");
                    await send(["done", _status.ToString(), _reason]);
                    return true;
                default:
                    if (_full is { } full)
                    {
                        await FramePng.WriteAsync(full, fullPagePath);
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

            await FramePng.WriteAsync(latest, viewportPath);
            var target = Math.Min(RunOptions.MaxFullPageHeight, (int)MathF.Ceiling(_documentHeight));
            if (target <= latest.Height)
            {
                await FramePng.WriteAsync(latest, fullPagePath);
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

        /// <summary>Asks the page for its evidence and performance figures; the first screen follows their answers.</summary>
        private async Task RequestEvidenceAsync()
        {
            _phase = Phase.Evidence;
            _deadline = DateTime.UtcNow + EvidenceLimit;
            await _connection.SendAsync(new EvaluateScript(_page, EvidenceRequest, PageEvidence.Script, true, false, null));
            await _connection.SendAsync(new GetPerformanceMetrics(_page, MetricsRequest));
        }

        /// <summary>One evidence answer came; with both the first screen follows. True when done.</summary>
        private async Task<bool> EvidenceAnsweredAsync() => ++_evidenceAnswers == 2 && await FirstScreenAsync();

        private static string F(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

        private void Note(string text) => _reason = _reason.Length == 0 ? text : $"{_reason}; {text}";

    }
}

/// <summary>
/// The disk cache of a worker (#1431) that counts what it answered: GET lookups the cache served fresh (no request to the
/// server) and the others (a miss or a revalidation, which go to the network).
/// </summary>
internal sealed class CountingHttpCache(FileHttpCache inner) : IHttpCache
{
    private int _network;
    private int _hits;
    private int _closed;

    public int Network => Volatile.Read(ref _network);

    public int Hits => Volatile.Read(ref _hits);

    public CachedResponse? Lookup(HttpRequest request)
    {
        var cached = inner.Lookup(request);
        Interlocked.Increment(ref cached is { IsFresh: true } ? ref _hits : ref _network);
        return cached;
    }

    public bool Store(HttpRequest request, HttpResponse response, byte[] body) => inner.Store(request, response, body);

    public void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders) => inner.AddConditionalHeaders(stored, requestHeaders);

    public CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified) => inner.Freshen(request, stored, notModified);

    public void Clear(string? site = null) => inner.Clear(site);

    /// <summary>Writes the cache's bodies and index and releases its folder; true the first time.</summary>
    public bool Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return false;
        }

        inner.Dispose();
        return true;
    }
}
