using System.Globalization;
using ManagedWebEngine.Core;

namespace ManagedWebEngine.Host.Headless;

/// <summary>
/// The outcome of a render: <see cref="Error"/> is null on success, else why the page failed to load or render.
/// <see cref="Timings"/> are the phase timings of the navigation up to the frame that was written (null without a frame).
/// </summary>
public sealed record HeadlessRenderResult(string? Error, bool PngWritten)
{
    public bool Succeeded => Error is null;

    public RenderTimings? Timings { get; init; }

    /// <summary>The pages of the PDF written with a PDF path (#1301); 0 without one.</summary>
    public int PdfPages { get; init; }
}

/// <summary>
/// Renders one page to PNG (design section 4.9): creates a page, navigates, waits for load state Complete and the frame
/// after it, and writes that frame; for a full page that grows the viewport, the last frame at the full height once the
/// page settled (no frame for 300 ms, at most 3 s). Talks to the engine through the host messages only.
/// </summary>
public static class HeadlessRenderer
{
    /// <summary>The tallest full-page image in device pixels.</summary>
    public const int MaxFullPageHeight = 16384;

    /// <summary>
    /// How often the full-page step grows the viewport: the layout at the taller viewport can make the document taller still
    /// (a vertical writing mode takes its height from the viewport, #1294), so it grows again until the height holds.
    /// </summary>
    private const int MaxFullPageResizes = 4;

    /// <summary>After the full-page resize, the page is settled when no frame came for this long (ms).</summary>
    private const int FullPageQuietMilliseconds = 300;

    /// <summary>After the full-page resize, the longest the page may settle (ms); then its last frame is written.</summary>
    private const int FullPageSettleLimitMilliseconds = 3000;

    /// <summary>
    /// How many navigations the page itself may start (meta refresh, the Refresh header, location.replace; #1293) before the render
    /// takes the page it has: a page that refreshes to itself forever must not keep the render from ending.
    /// </summary>
    private const int MaxFollowedNavigations = 5;

    private const long ReftestWaitRequest = 1;

    /// <summary>
    /// WPT's reftest-wait protocol (#1607): false at once without the class; otherwise the event TestRendered at the root,
    /// then true two animation frames after the class is gone, so the frame with the page's last change is sent before. A
    /// page that keeps the class for the limit (LIMIT ms; it waits for something the engine lacks, such as testdriver.js) is
    /// taken as it is then, as without the protocol, so it does not run into the runner's time limit.
    /// </summary>
    private const string ReftestWaitScript = """
        new Promise(resolve => {
          const root = document.documentElement;
          if (!root || !root.classList.contains('reftest-wait')) { resolve(false); return; }
          setTimeout(() => resolve(true), LIMIT);
          root.dispatchEvent(new Event('TestRendered', { bubbles: true }));
          const wait = () => root.classList.contains('reftest-wait')
            ? requestAnimationFrame(wait)
            : requestAnimationFrame(() => requestAnimationFrame(() => resolve(true)));
          wait();
        })
        """;

    /// <summary>
    /// Renders <paramref name="url"/> at a viewport of <paramref name="width"/> × <paramref name="height"/> CSS px and
    /// <paramref name="scale"/> device pixels per CSS px. With <paramref name="fullPage"/> the viewport grows to the
    /// document's height first. When the document cannot be loaded, the engine's error page is written and the result
    /// carries the error. Every console line of the page goes to <paramref name="console"/>, if given. With
    /// <paramref name="animationTime"/> every CSS transition and animation is shown that long after it started (#1184). With
    /// <paramref name="outOfProcess"/> the engine runs in its own process (the renderer program), which sends the timings before each frame.
    /// A script dialog (alert, confirm, prompt, beforeunload; #1271) gets the defaults at once (alert OK, confirm false, prompt
    /// null, beforeunload leave) and goes to <paramref name="dialog"/>, if given. With <paramref name="pdfPath"/> the loaded page
    /// is also printed to that PDF (#1301: A4, default margins, no backgrounds) before its PNG is written; an empty
    /// <paramref name="outputPath"/> then writes no PNG. A PDF path with <paramref name="fullPage"/>, or neither a PDF path
    /// nor an output path, throws <see cref="ArgumentException"/>. With <paramref name="reftestWait"/> (the WPT reftest runner,
    /// #1607) a page whose root element has the class reftest-wait gets the event TestRendered after its first frame and is
    /// taken once it has removed the class, or as it is after that time when it keeps the class (WPT's reftest-wait
    /// protocol); it does not combine with a full-page render.
    /// </summary>
    public static async Task<HeadlessRenderResult> RenderToPngAsync(string url, int width, int height, float scale, bool fullPage,
        string outputPath, CancellationToken cancellationToken = default, Action<ConsoleMessage>? console = null,
        TimeSpan? animationTime = null, bool outOfProcess = false, Action<JavaScriptDialogRequested>? dialog = null,
        string? pdfPath = null, bool ownScriptEngine = false, TimeSpan? reftestWait = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(outputPath);
        if (pdfPath is not null && fullPage)
        {
            throw new ArgumentException("A PDF prints the page as laid out for print: it cannot be combined with a full-page PNG.", nameof(fullPage));
        }

        if (pdfPath is null && outputPath.Length == 0)
        {
            throw new ArgumentException("Without a PDF path the PNG needs an output path.", nameof(outputPath));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        RenderTimings? timings = null;
        IEngineConnection connection;
        try
        {
            connection = outOfProcess
                ? HeadlessEngine.StartOutOfProcess(animationTime: animationTime, timings: true, ownScriptEngine: ownScriptEngine)
                : HeadlessEngine.Start(timings: (_, latest) => Volatile.Write(ref timings, latest), animationTime: animationTime,
                    ownScriptEngine: ownScriptEngine);
        }
        catch (IOException exception) when (outOfProcess)
        {
            return new HeadlessRenderResult($"The renderer did not start: {exception.Message}", PngWritten: false);
        }

        await using var ownedConnection = connection;
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        var followed = 0;
        var deviceWidth = (int)MathF.Ceiling(width * scale);
        var deviceHeight = (int)MathF.Ceiling(height * scale);
        await connection.SendAsync(new CreatePage(page, deviceWidth, deviceHeight, scale), cancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellationToken);

        string? error = null;
        var complete = false;
        // The reftest-wait protocol: the frame kept while the page's answer is awaited, and whether it was asked.
        (byte[] Pixels, int Width, int Height, int Stride)? waiting = null;
        var reftestAsked = false;
        var documentHeight = 0f;
        int? resizedTo = null;
        var fullPageResizes = 0;
        // After the full-page resize: the last frame at the full height (its pixels, already acknowledged) while the page
        // settles, and until when it may still settle.
        (byte[] Pixels, int Width, int Height, int Stride)? settled = null;
        var settleUntil = DateTime.MaxValue;
        // Not disposed: the read may still be pending when the page settled; disposing the connection ends it.
        var messages = connection.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            var next = messages.MoveNextAsync().AsTask();
            if (settled is { } candidate)
            {
                // The resize can start more work (an IntersectionObserver that loads the images now in view, #1245): the
                // frames it produces follow; the page is settled when none came for the quiet period, or at the limit.
                var quiet = TimeSpan.FromMilliseconds(Math.Min(FullPageQuietMilliseconds, Math.Max(0, (settleUntil - DateTime.UtcNow).TotalMilliseconds)));
                if (await Task.WhenAny(next, Task.Delay(quiet, cancellationToken)) != next)
                {
                    _ = next.ContinueWith(static read => read.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default);
                    return await WritePngAsync(candidate.Pixels, candidate.Width, candidate.Height, candidate.Stride);
                }
            }

            if (!await next)
            {
                break;
            }

            var message = messages.Current;
            switch (message)
            {
                case NavigationTimingsReported reported:
                    // Out of process (#1487): the renderer's phase timings, right before the frame they belong to.
                    Volatile.Write(ref timings, new RenderTimings(TimeSpan.FromMilliseconds(reported.ParseMs), TimeSpan.FromMilliseconds(reported.StyleMs),
                        TimeSpan.FromMilliseconds(reported.LayoutMs), TimeSpan.FromMilliseconds(reported.PaintMs),
                        TimeSpan.FromMilliseconds(reported.RasterMs), TimeSpan.FromMilliseconds(reported.TotalMs))
                    {
                        CompositedFrames = reported.CompositedFrames,
                    });
                    break;
                case NavigationFailed failed when failed.Navigation == navigation:
                    error = $"{failed.Error}: {failed.Message}";
                    break;

                case EngineFault fault:
                    return new HeadlessRenderResult($"Engine fault: {fault.Message}", PngWritten: false);

                // The page navigates itself (a refresh, location.replace; #1293): the render ends on the page it arrives at.
                case NavigationRequested requested when followed < MaxFollowedNavigations:
                    followed++;
                    navigation = new NavigationId(navigation.Value + 1);
                    error = null;
                    complete = false;
                    documentHeight = 0f;
                    resizedTo = null;
                    fullPageResizes = 0;
                    settled = null;
                    settleUntil = DateTime.MaxValue;
                    waiting = null;
                    reftestAsked = false;
                    await connection.SendAsync(new Navigate(page, navigation, requested.Url), cancellationToken);
                    break;

                // A file to save, not a page (#1272): nothing to render; the download is not saved.
                case DownloadStarted download:
                    await connection.SendAsync(new CancelDownload(page, download.Download), cancellationToken);
                    return new HeadlessRenderResult($"the URL is a download ({download.SuggestedFileName}, {download.MimeType}).",
                        PngWritten: false);
                case FilePickerRequested picker:
                    // A render has no person to choose files: the choice is cancelled (#1273).
                    await connection.SendAsync(new FilesChosen(page, picker.RequestId, []), cancellationToken);
                    break;

                case ConsoleMessage line:
                    console?.Invoke(line);
                    break;

                case JavaScriptDialogRequested request:
                    dialog?.Invoke(request);
                    await connection.SendAsync(new JavaScriptDialogClosed(page, request.RequestId,
                        request.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload), cancellationToken);
                    break;

                case PermissionRequested permission:
                    // A render has no person to ask (#1504): refused, prompt, so a page's query does not wait forever.
                    await connection.SendAsync(new PermissionAnswered(page, permission.RequestId, Allowed: false), cancellationToken);
                    break;

                case DisplayCaptureRequested display:
                    // Nor a screen to choose (#1515): no source, the page gets NotAllowedError.
                    await connection.SendAsync(new DisplayCaptureAnswered(page, display.RequestId, null), cancellationToken);
                    break;

                case AuthenticationRequested login:
                    // A render has no person to log in (#1299): cancelled, the server's 401 page is rendered.
                    await connection.SendAsync(new AuthenticationAnswered(page, login.RequestId, Cancelled: true), cancellationToken);
                    break;

                case WebAuthnRequested webAuthn:
                    // A render has no authenticator (#1386): NotAllowedError.
                    await connection.SendAsync(new WebAuthnAnswered(page, webAuthn.RequestId, "NotAllowedError", "No authenticator is available."),
                        cancellationToken);
                    break;

                case ScriptEvaluated evaluated when reftestAsked && evaluated.RequestId == ReftestWaitRequest && waiting is { } kept:
                    // The page removed reftest-wait (or never had it) and the frames of that change came before this answer.
                    return evaluated.Exception is { } failure
                        ? new HeadlessRenderResult($"The reftest-wait script failed: {failure.Text}", PngWritten: false)
                        : await WritePngAsync(kept.Pixels, kept.Width, kept.Height, kept.Stride);

                case DocumentSizeChanged size:
                    documentHeight = size.Height;
                    break;

                case NewWindowRequested request:
                    // A render shows one page: popups are ignored (declined, so the page's window reports closed).
                    await connection.SendAsync(new DeclineNewWindow(page, request.RequestId), cancellationToken);
                    break;

                case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                    complete = true;
                    break;

                case FrameReady frame:
                    // Full page: the viewport grows to the document's height, and again while the document grows with it.
                    if (complete && fullPage && (resizedTo is null || frame.Height == resizedTo) && fullPageResizes < MaxFullPageResizes)
                    {
                        var target = Math.Min(MaxFullPageHeight, (int)MathF.Ceiling(documentHeight * scale));
                        if (target > frame.Height)
                        {
                            resizedTo = target;
                            fullPageResizes++;
                            settled = null;
                            settleUntil = DateTime.MaxValue;
                            await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                            await connection.SendAsync(new Resize(page, deviceWidth, target, scale), cancellationToken);
                            break;
                        }
                    }

                    if (complete && resizedTo is not null && frame.Height == resizedTo)
                    {
                        settled = (connection.Frames.GetPixels(frame.Buffer).ToArray(), frame.Width, frame.Height, frame.Buffer.Stride);
                        if (settleUntil == DateTime.MaxValue)
                        {
                            settleUntil = DateTime.UtcNow.AddMilliseconds(FullPageSettleLimitMilliseconds);
                        }
                    }
                    else if (complete && resizedTo is null && reftestWait is { } waitLimit && !fullPage)
                    {
                        // Every frame until the page's answer replaces the kept one; the first asks the page.
                        waiting = (connection.Frames.GetPixels(frame.Buffer).ToArray(), frame.Width, frame.Height, frame.Buffer.Stride);
                        await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                        if (!reftestAsked)
                        {
                            reftestAsked = true;
                            await connection.SendAsync(new EvaluateScript(page, ReftestWaitRequest,
                                ReftestWaitScript.Replace("LIMIT", ((long)waitLimit.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)), ReturnByValue: true,
                                AwaitPromise: true, ObjectGroup: null), cancellationToken);
                        }

                        break;
                    }
                    else if (complete && resizedTo is null)
                    {
                        var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                        await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                        var pdfPages = 0;
                        if (pdfPath is not null)
                        {
                            var (pages, printError) = await PrintAsync(pdfPath);
                            if (printError is not null)
                            {
                                return new HeadlessRenderResult($"Printing failed: {printError}", PngWritten: false);
                            }

                            pdfPages = pages;
                            if (outputPath.Length == 0)
                            {
                                return new HeadlessRenderResult(error, PngWritten: false) { PdfPages = pdfPages, Timings = Volatile.Read(ref timings) };
                            }
                        }

                        return await WritePngAsync(pixels, frame.Width, frame.Height, frame.Buffer.Stride) with { PdfPages = pdfPages };
                    }

                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                    break;
            }
        }

        return settled is { } last
            ? await WritePngAsync(last.Pixels, last.Width, last.Height, last.Stride)
            : new HeadlessRenderResult("The engine closed the connection before the page was rendered.", PngWritten: false);

        // Prints the page to the PDF file (#1301): its chunks are written as they come; frames in between are acknowledged.
        async Task<(int Pages, string? Error)> PrintAsync(string path)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }

            await using var file = File.Create(path);
            const float PxPerMm = 96 / 25.4f;
            await connection.SendAsync(new PrintToPdf(page, 1, 210 * PxPerMm, 297 * PxPerMm, false, null, null, null, null, 1, false,
                string.Empty), cancellationToken);
            while (await messages.MoveNextAsync())
            {
                switch (messages.Current)
                {
                    case PrintData data:
                        await file.WriteAsync(data.Chunk, cancellationToken);
                        break;
                    case PrintFinished finished:
                        return (finished.PageCount, finished.Error);
                    case EngineFault fault:
                        return (0, fault.Message);
                    case JavaScriptDialogRequested request:
                        dialog?.Invoke(request);
                        await connection.SendAsync(new JavaScriptDialogClosed(page, request.RequestId,
                            request.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload), cancellationToken);
                        break;
                    case ConsoleMessage line:
                        console?.Invoke(line);
                        break;
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                        break;
                }
            }

            return (0, "The engine closed the connection while printing.");
        }

        async Task<HeadlessRenderResult> WritePngAsync(byte[] pixels, int frameWidth, int frameHeight, int stride)
        {
            var png = PngEncoder.Encode(pixels, frameWidth, frameHeight, stride);
            var folder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }

            await File.WriteAllBytesAsync(outputPath, png, cancellationToken);
            return new HeadlessRenderResult(error, PngWritten: true) { Timings = Volatile.Read(ref timings) };
        }
    }

    /// <summary>
    /// The timings as the one line the console command prints with --timings, in milliseconds:
    /// "timings parse=1.2 style=3.4 layout=5.6 paint=0.7 raster=2.1 total=40.3".
    /// </summary>
    public static string FormatTimings(RenderTimings timings) => string.Create(CultureInfo.InvariantCulture,
        $"timings parse={timings.Parse.TotalMilliseconds:0.0} style={timings.Style.TotalMilliseconds:0.0} layout={timings.Layout.TotalMilliseconds:0.0} paint={timings.Paint.TotalMilliseconds:0.0} raster={timings.Raster.TotalMilliseconds:0.0} total={timings.Total.TotalMilliseconds:0.0}");
}
