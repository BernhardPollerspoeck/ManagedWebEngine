using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Site isolation (#1218) with the process manager: one local HTTP server answers as two sites, 127.0.0.1 and localhost
/// (different hosts without a registrable domain, so different sites). A cross-site iframe runs in its own renderer
/// process and looks the same as a same-site iframe, which stays in the page's process (also at device scale 2); clicks
/// reach it; killing its process shows a crashed frame inside the page, which keeps running
/// (<c>screenshots/site-isolation/crashed-frame.png</c>).
/// </summary>
public sealed class SiteIsolationTests
{
    internal static readonly PageId CrossSite = new(1);
    internal static readonly PageId SameSite = new(2);
    private static readonly PageId CrossSiteZoomed = new(3);
    private static readonly PageId SameSiteZoomed = new(4);

    internal const string Green = "00FF00FF";
    private const string Red = "0000FFFF";
    internal const string Blue = "FF0000FF";
    private const string CrashedFrame = "F5F4F4FF";

    // The URL check's warning page: its red background (185, 28, 28) as BGRA.
    internal const string WarningRed = "1C1CB9FF";

    [Fact]
    public async Task A_cross_site_iframe_runs_in_its_own_process_renders_like_in_process_gets_clicks_and_crashes_alone()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);

        // The same two pages at scale 1 and at scale 2 (a HiDPI screen, the demo's zoom).
        foreach (var (page, frameSite, width, height, scale) in ((PageId, string, int, int, float)[])
            [(CrossSite, "localhost", 400, 340, 1), (SameSite, "127.0.0.1", 400, 340, 1),
             (CrossSiteZoomed, "localhost", 800, 680, 2), (SameSiteZoomed, "127.0.0.1", 800, 680, 2)])
        {
            await manager.SendAsync(new CreatePage(page, width, height, scale), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", $"/page.html?frame={frameSite}")), timeout.Token);
        }

        PageId[] all = [CrossSite, SameSite, CrossSiteZoomed, SameSiteZoomed];
        await reader.UntilAsync(_ => all.All(page => reader.Completed.Contains(page) && reader.Color(page, 5, 5) == Green
            && reader.Color(page, 2 * 355, 2 * 195) is Green or null));

        // The cross-site iframe has a renderer of its own; the same-site one stays in the page's process.
        var frameProcesses = manager.GetFrameProcessIds(CrossSite);
        var frameProcess = Assert.Single(frameProcesses);
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        Assert.Empty(manager.GetFrameProcessIds(SameSite));

        // Composited from two processes, the page looks the same as with the iframe in its own process, at both scales;
        // at scale 2 the frame fills the whole iframe box (360×200 CSS px, 720×400 device px).
        Assert.Single(manager.GetFrameProcessIds(CrossSiteZoomed));
        Assert.Equal(reader.Pixels(SameSite), reader.Pixels(CrossSite));
        Assert.Equal(reader.Pixels(SameSiteZoomed), reader.Pixels(CrossSiteZoomed));
        Assert.Equal(Green, reader.Color(CrossSiteZoomed, 715, 395));
        Assert.Equal(Blue, reader.Color(CrossSiteZoomed, 715, 405));
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 300));

        // A click inside the iframe reaches its document in the other process (its handler turns it red).
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 5, 5, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 5, 5, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == Red);
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 300));

        // A right click inside it asks the host for its context menu (#1296) as the top-level page, at the point in the page,
        // with the frame's URL and the page's.
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 6, 7, MouseButton.Right, MouseButtons.Right, Modifiers.None, 3), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 6, 7, MouseButton.Right, MouseButtons.None, Modifiers.None, 4), timeout.Token);
        var menu = (ContextMenuRequested)await reader.UntilAsync(m => m is ContextMenuRequested);
        Assert.Equal((CrossSite, 6f, 7f), (menu.Page, menu.X, menu.Y));
        Assert.StartsWith(server.Url("localhost", "/"), menu.FrameUrl, StringComparison.Ordinal);
        Assert.StartsWith(server.Url("127.0.0.1", "/page.html"), menu.PageUrl, StringComparison.Ordinal);
        Assert.Null(menu.NodeId);

        // Killing the iframe's process shows the crashed frame inside the page; the page itself does not crash.
        using (var process = Process.GetProcessById(frameProcess))
        {
            process.Kill();
        }

        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == CrashedFrame);
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 300));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
        Assert.Empty(manager.GetFrameProcessIds(CrossSite));

        // ... and keeps running: it answers and renders.
        await manager.SendAsync(new GetPageText(CrossSite, 7), timeout.Token);
        var text = (PageText)await reader.UntilAsync(m => m is PageText { RequestId: 7 });
        Assert.Contains("Below the frame", text.Text, StringComparison.Ordinal);
        await manager.SendAsync(new Resize(CrossSite, 420, 340, 1), timeout.Token);
        await reader.UntilAsync(m => m is FrameReady { Width: 420 } frame && frame.Page == CrossSite);
        Assert.Equal(CrashedFrame, reader.Color(CrossSite, 5, 5));

        // The crashed frame's URL (with the server's free port) lies below the iframe's box, so the screenshot is the same in
        // every run.
        var folder = Path.Combine(ScreenshotFolder(), "site-isolation");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "crashed-frame.png"), reader.Png(CrossSite), timeout.Token);
    }

    [Fact]
    public async Task A_cross_site_iframe_a_script_inserts_after_the_first_layout_gets_its_own_process_fires_load_and_ends_with_its_removal()
    {
        // #1380: the page inserts the iframe after its load; its load fires at the element; a click removes it, which ends the
        // frame's renderer.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/inserting.html?frame=localhost")), timeout.Token);

        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame load" });
        var frameProcess = Assert.Single(manager.GetFrameProcessIds(CrossSite));
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == Green);

        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 100, 300, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 100, 300, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "removed" });
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSite).Length == 0 && reader.Color(CrossSite, 5, 5) == Blue);
        using var process = TryGetProcess(frameProcess);
        if (process is not null)
        {
            await process.WaitForExitAsync(timeout.Token);
        }

        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
    }

    [Fact]
    public async Task A_cross_site_iframe_in_a_closed_shadow_root_gets_its_own_process_is_painted_at_its_place_and_gets_clicks()
    {
        // #1401, Turnstile's pattern: the iframe is appended into a closed shadow root; it loads in its own renderer, fires load
        // at the element, is composited at its box (green over the blue page) and a click reaches its document.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/shadow.html?frame=localhost")), timeout.Token);

        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame load 0" });
        var frameProcess = Assert.Single(manager.GetFrameProcessIds(CrossSite));
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        // The frame's box starts at (20, 20) and is 300×100: green inside, the page's blue around it.
        await reader.UntilAsync(_ => reader.Color(CrossSite, 25, 25) == Green && reader.Color(CrossSite, 315, 115) == Green
            && reader.Color(CrossSite, 10, 10) == Blue && reader.Color(CrossSite, 325, 125) == Blue);
        var folder = Path.Combine(ScreenshotFolder(), "site-isolation");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "shadow-root-frame.png"), reader.Png(CrossSite), timeout.Token);

        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 30, 30, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 30, 30, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 25, 25) == Red);
        Assert.Equal(Blue, reader.Color(CrossSite, 10, 10));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
    }

    [Fact]
    public async Task A_cross_site_iframes_cached_responses_stay_in_the_partition_of_the_page_that_embeds_it()
    {
        // #1431: the frame on localhost runs in a renderer of its own, which alone would take itself for the top-level page.
        // Its style sheet (fresh for ten minutes) is cached in the network process under the embedding page's site, so the
        // same frame embedded again in a 127.0.0.1 page loads it from the cache, but localhost as a top-level page does not.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);

        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&path=/styled.html")), timeout.Token);
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSite).Length == 1 && reader.Color(CrossSite, 5, 5) == Green);
        Assert.Equal(1, server.Count("localhost", "/style.css"));

        // localhost as the top-level page: its own partition, so the style sheet comes from the server again.
        await manager.SendAsync(new CreatePage(SameSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(SameSite, new NavigationId(1), server.Url("localhost", "/styled.html")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(SameSite) && reader.Color(SameSite, 5, 5) == Green);
        Assert.Equal(2, server.Count("localhost", "/style.css"));

        // The frame embedded once more by a 127.0.0.1 page: the cached style sheet of the first embedding.
        await manager.SendAsync(new CreatePage(CrossSiteZoomed, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSiteZoomed, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&path=/styled.html")), timeout.Token);
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSiteZoomed).Length == 1 && reader.Color(CrossSiteZoomed, 5, 5) == Green);
        Assert.Equal(2, server.Count("localhost", "/style.css"));
        // The frame document itself has no freshness: three loads, three requests.
        Assert.Equal(3, server.Count("localhost", "/styled.html"));
    }

    private static Process? TryGetProcess(int id)
    {
        try
        {
            return Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    internal static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

    /// <summary>One HTTP server on 127.0.0.1 and localhost: the page with an iframe of the site named in its query, and the frame.</summary>
    [Fact]
    public async Task The_performance_figures_of_a_page_include_its_cross_site_frame_as_in_one_process()
    {
        // #1487: the same page with its iframe in its own process (cross-site) and in the page's process (same-site).
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        foreach (var (page, frameSite) in ((PageId, string)[])[(CrossSite, "localhost"), (SameSite, "127.0.0.1")])
        {
            await manager.SendAsync(new CreatePage(page, 400, 340, 1), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", $"/page.html?frame={frameSite}")), timeout.Token);
        }

        await reader.UntilAsync(_ => new[] { CrossSite, SameSite }.All(page => reader.Completed.Contains(page) && reader.Color(page, 5, 5) == Green));
        Assert.Single(manager.GetFrameProcessIds(CrossSite));

        await manager.SendAsync(new GetPerformanceMetrics(CrossSite, 7), timeout.Token);
        var crossSite = (PerformanceMetricsReported)await reader.UntilAsync(m => m is PerformanceMetricsReported { RequestId: 7 });
        await manager.SendAsync(new GetPerformanceMetrics(SameSite, 8), timeout.Token);
        var sameSite = (PerformanceMetricsReported)await reader.UntilAsync(m => m is PerformanceMetricsReported { RequestId: 8 });

        Assert.Equal(CrossSite, crossSite.Page);
        // Both documents and their nodes, as in one process.
        Assert.Equal(sameSite.Content, crossSite.Content);
        Assert.Equal(2, crossSite.Content.Documents);
        Assert.All([crossSite, sameSite], metrics =>
        {
            Assert.True(metrics.Counters.StyleRecalcs >= 2 && metrics.Counters.Layouts >= 2 && metrics.Counters.StyleMs > 0
                && metrics.Counters.LayoutMs > 0 && metrics.Counters.PaintMs > 0 && metrics.Counters.RasterMs > 0, metrics.Counters.ToString());
            Assert.True(metrics.LastFrame.PaintMs > 0 && metrics.LastFrame.RasterMs > 0, metrics.LastFrame.ToString());
            // The first style of both documents (#1613): the frame's renderer counts in too.
            Assert.True(metrics.FullStyleRecalcs.Single(r => r.Reason == StyleRecalcReasons.Initial).Count >= 2, string.Join(", ", metrics.FullStyleRecalcs));
            // At least html, head and body of both documents.
            Assert.True(metrics.RestyledElements >= 6, metrics.RestyledElements.ToString(System.Globalization.CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public async Task A_cross_site_frame_asks_for_a_permission_with_its_own_origin_only_with_the_allow_attribute()
    {
        // #1504: the localhost frame of a 127.0.0.1 page, in its own process, queries the camera permission; with
        // allow="camera" the host is asked as the top-level page's for the frame's origin and its answer reaches the frame,
        // without it the frame's Permissions Policy refuses it ("denied") and the host is never asked.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        var requests = new List<PermissionRequested>();
        var results = new Dictionary<PageId, string>();
        foreach (var (page, query) in ((PageId, string)[])[(CrossSite, "?allow"), (SameSite, "")])
        {
            await manager.SendAsync(new CreatePage(page, 400, 240, 1), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", "/permissions.html" + query)), timeout.Token);
            while (!results.ContainsKey(page))
            {
                switch (await reader.UntilAsync(m => m is PermissionRequested
                    || (m is ConsoleMessage { Text: var text } line && line.Page == page && text.StartsWith("permission ", StringComparison.Ordinal))))
                {
                    case PermissionRequested request:
                        requests.Add(request);
                        await manager.SendAsync(new PermissionAnswered(request.Page, request.RequestId, true, [PermissionState.Granted]), timeout.Token);
                        break;
                    case ConsoleMessage line:
                        results[page] = line.Text;
                        break;
                }
            }
        }

        var asked = Assert.Single(requests);
        Assert.Equal((CrossSite, server.Url("localhost", ""), true, PermissionKind.Camera),
            (asked.Page, asked.Origin, asked.Query, asked.Kinds.Single()));
        Assert.Equal("permission granted", results[CrossSite]);
        Assert.Equal("permission denied", results[SameSite]);
    }

    [Fact]
    public async Task A_cross_site_frame_s_camera_shows_as_the_page_s_and_the_host_s_stop_ends_it()
    {
        // #1506: the localhost frame of a 127.0.0.1 page, in its own process, opens the test camera; the host hears the
        // camera as the top-level page's with the frame's origin, and its StopMediaCapture of the page ends the frame's track.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { FakeCaptureDevices = true });
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 240, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/capture.html")), timeout.Token);

        string? result = null;
        while (result is null)
        {
            switch (await reader.UntilAsync(m => m is PermissionRequested
                || (m is ConsoleMessage { Text: var text } && text.StartsWith("capture ", StringComparison.Ordinal))))
            {
                case PermissionRequested request:
                    Assert.Equal((CrossSite, server.Url("localhost", "")), (request.Page, request.Origin));
                    await manager.SendAsync(new PermissionAnswered(request.Page, request.RequestId, true, [PermissionState.Prompt]), timeout.Token);
                    break;
                case ConsoleMessage line:
                    result = line.Text;
                    break;
            }
        }

        Assert.SkipWhen(result == "capture NotFoundError", "The media process has no test device on this machine (GStreamer is not installed).");
        Assert.Equal("capture live", result);
        var on = (MediaCaptureStateChanged)await reader.UntilAsync(m => m is MediaCaptureStateChanged);
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, server.Url("localhost", ""), true, false), on);

        await manager.SendAsync(new StopMediaCapture(CrossSite), timeout.Token);
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, string.Empty, false, false), await reader.UntilAsync(m => m is MediaCaptureStateChanged));
        Assert.IsType<ConsoleMessage>(await reader.UntilAsync(m => m is ConsoleMessage { Text: "capture ended" }));
    }

    [Fact]
    public async Task Screen_sharing_crosses_the_renderer_and_the_media_process_and_a_cross_site_frame_gets_no_choice()
    {
        // #1515: the 127.0.0.1 page asks the host through the manager (cancelled: NotAllowedError); its localhost frame in its
        // own process gets NotAllowedError without the host hearing of it; then the test screen opens in the media process, the
        // host hears the page share the screen, and its screen-only stop ends the track and lets go of the choice.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { FakeCaptureDevices = true });
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/display.html")), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame ready" });
        var time = 0L;
        async Task Click(float y)
        {
            await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 5, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, ++time), timeout.Token);
            await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 5, y, MouseButton.Left, MouseButtons.None, Modifiers.None, ++time), timeout.Token);
        }

        await Click(300);
        var cancelled = (DisplayCaptureRequested)await reader.UntilAsync(m => m is DisplayCaptureRequested);
        Assert.Equal((CrossSite, server.Url("127.0.0.1", "")), (cancelled.Page, cancelled.Origin));
        await manager.SendAsync(new DisplayCaptureAnswered(CrossSite, cancelled.RequestId, null), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "display NotAllowedError" });

        await Click(5);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame display NotAllowedError" });
        Assert.Single(reader.Seen.OfType<DisplayCaptureRequested>());

        await Click(300);
        var asked = (DisplayCaptureRequested)await reader.UntilAsync(m => m is DisplayCaptureRequested);
        await manager.SendAsync(new DisplayCaptureAnswered(CrossSite, asked.RequestId,
            new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Window, "Editor", Width: 320, Height: 240)), timeout.Token);
        var result = (ConsoleMessage)await reader.UntilAsync(m => m is ConsoleMessage { Text: var text } && text.StartsWith("display ", StringComparison.Ordinal));
        Assert.SkipWhen(result.Text == "display NotReadableError", "The media process has no test source on this machine (GStreamer is not installed).");
        Assert.Equal("display live window", result.Text);
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, server.Url("127.0.0.1", ""), false, false, Screen: true),
            await reader.UntilAsync(m => m is MediaCaptureStateChanged));

        await manager.SendAsync(new StopMediaCapture(CrossSite, ScreenOnly: true), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "display ended" });
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, string.Empty, false, false), await reader.UntilAsync(m => m is MediaCaptureStateChanged));
        Assert.Equal(new DisplayCaptureEnded(CrossSite, asked.RequestId), await reader.UntilAsync(m => m is DisplayCaptureEnded));
    }

    // The page's capture state from its renderer and its cross-site frame's (#1516): the screen's system sound reaches the host
    // ("Bildschirm und Ton werden geteilt") and goes when only the sound stopped.
    [Fact]
    public void The_capture_state_of_a_page_and_its_frames_keeps_the_screen_s_system_sound()
    {
        var page = new PageId(7);
        var camera = new MediaCaptureStateChanged(page, "https://frame.example", Camera: true, Microphone: false);
        var shared = new MediaCaptureStateChanged(page, "https://meet.example", false, false, Screen: true, ScreenAudio: true);

        Assert.Equal(new MediaCaptureStateChanged(page, "https://meet.example", true, false, Screen: true, ScreenAudio: true),
            RendererProcessManager.Merged(page, [camera, null, shared]));
        Assert.Equal(new MediaCaptureStateChanged(page, "https://meet.example", true, false, Screen: true),
            RendererProcessManager.Merged(page, [camera, shared with { ScreenAudio = false }]));
        Assert.Equal(new MediaCaptureStateChanged(page, string.Empty, false, false), RendererProcessManager.Merged(page, [null]));
    }

    [Theory]
    [InlineData("https://login.example.com", "login.example.com", true)]
    [InlineData("https://login.example.com", "example.com", true)]
    [InlineData("http://localhost:5000", "localhost", true)]
    [InlineData("https://login.example.com", "com", false)]
    [InlineData("https://shop.example.co.uk", "co.uk", false)]
    [InlineData("https://anna.github.io", "github.io", false)]
    [InlineData("https://login.example.com", "bank.test", false)]
    [InlineData("https://login.example.com", "ample.com", false)]
    [InlineData("https://login.example.com", "", false)]
    public void A_frame_renderer_s_webauthn_rp_id_must_be_its_origin_s_host_or_a_registrable_suffix(string origin, string rpId, bool accepted) =>
        // #1426: a WebAuthn request of a frame renderer naming a public suffix or another site's RP ID is refused.
        Assert.Equal(accepted, RendererProcessManager.RpIdOf(origin, rpId));

    internal sealed class TwoSiteServer : IAsyncDisposable
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Host, string Path, string UserAgent)> _requests = [];

        /// <summary>The User-Agent headers of the requests for a path at a host, in order.</summary>
        public List<string> UserAgentsOf(string host, string path) =>
            [.. _requests.Where(r => r.Host == host && r.Path == path).Select(r => r.UserAgent)];

        public void Clear() => _requests.Clear();

        /// <summary>The number of requests for a path at a host.</summary>
        public int Count(string host, string path) => _requests.Count(r => r.Host == host && r.Path == path);

        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private readonly int _port;

        public TwoSiteServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url(string host, string path) => $"http://{host}:{_port}{path}";

        public async ValueTask DisposeAsync()
        {
            // Close alone: after Stop, Close removes the prefixes again and so binds the port anew, which fails with "Address
            // already in use" once another test has taken the port.
            _listener.Close();
            await _loop;
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _requests.Enqueue((context.Request.Url!.Host, context.Request.Url.AbsolutePath, context.Request.UserAgent ?? string.Empty));
                var html = context.Request.Url!.AbsolutePath == "/page.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0;background:#ffffff">
                      <iframe src="{Url(context.Request.QueryString["frame"]!, context.Request.QueryString["path"] ?? "/frame.html")}" style="display:block;border:0;width:360px;height:{context.Request.QueryString["height"] ?? "200"}px"></iframe>
                      <div style="height:140px;background:#0000ff;color:#0000ff">Below the frame</div>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/inserting.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;background:#0000ff">
                      <div style="height:340px" onclick="document.querySelector('iframe').remove(); console.log('removed')"></div>
                      <script>
                        onload = () => setTimeout(() => {
                          const frame = document.createElement('iframe');
                          frame.style.cssText = 'display:block;border:0;width:360px;height:200px';
                          frame.onload = () => console.log('frame load');
                          frame.src = '{{Url(context.Request.QueryString["frame"]!, "/frame.html")}}';
                          document.body.prepend(frame);
                        }, 0);
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/shadow.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;background:#0000ff">
                      <div id="widget" style="padding:20px"></div>
                      <script>
                        const root = document.getElementById('widget').attachShadow({ mode: 'closed' });
                        const frame = document.createElement('iframe');
                        frame.style.cssText = 'display:block;border:0;width:300px;height:100px';
                        frame.onload = () => console.log('frame load', frames.length);
                        frame.src = '{{Url(context.Request.QueryString["frame"]!, "/frame.html")}}';
                        root.appendChild(frame);
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/policy.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/policy-frame.html")}" allow="fullscreen" style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/policy-frame.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">{PolicyReport}
                      <iframe src="{Url("127.0.0.1", "/policy-inner.html?allowed")}" allow="fullscreen" style="width:100px;height:50px"></iframe>
                      <iframe src="{Url("127.0.0.1", "/policy-inner.html?plain")}" style="width:100px;height:50px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/webauthn.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/webauthn-frame.html")}" {(context.Request.Url.Query == "?allow" ? "allow=\"publickey-credentials-create; publickey-credentials-get\"" : "")} style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/webauthn-frame.html"
                    ? "<!DOCTYPE html><html><body style=\"margin:0;height:200px\">" + WebAuthnFrame + "</body></html>"
                    : context.Request.Url.AbsolutePath == "/permissions.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/permissions-frame.html")}" {(context.Request.Url.Query == "?allow" ? "allow=\"camera\"" : "")} style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/permissions-frame.html"
                    ? "<!DOCTYPE html><html><body><script>navigator.permissions.query({ name: 'camera' })"
                      + ".then((s) => console.log('permission ' + s.state));</script></body></html>"
                    : context.Request.Url.AbsolutePath == "/capture.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/capture-frame.html")}" allow="camera" style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/capture-frame.html"
                    ? "<!DOCTYPE html><html><body><script>navigator.mediaDevices.getUserMedia({ video: true }).then((s) => {"
                      + " s.getVideoTracks()[0].onended = () => console.log('capture ended'); console.log('capture live'); },"
                      + " (e) => console.log('capture ' + e.name));</script></body></html>"
                    : context.Request.Url.AbsolutePath == "/display.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;height:340px">
                      <iframe src="{{Url("localhost", "/display-frame.html")}}" allow="display-capture" style="display:block;border:0;width:360px;height:200px"></iframe>
                      <script>
                        // The clicks below the iframe share the screen.
                        document.body.addEventListener('click', () => navigator.mediaDevices.getDisplayMedia().then((s) => {
                          const t = s.getVideoTracks()[0];
                          t.onended = () => console.log('display ended');
                          console.log('display live ' + t.getSettings().displaySurface);
                        }, (e) => console.log('display ' + e.name)));
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/display-frame.html"
                    ? """
                      <!DOCTYPE html><html><body style="margin:0;height:200px"><script>
                        document.body.onclick = () => navigator.mediaDevices.getDisplayMedia().then(
                          () => console.log('frame display live'), (e) => console.log('frame display ' + e.name));
                        console.log('frame ready');
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/fullscreen.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;height:340px;background:#0000ff">
                      <iframe id="f" src="{{Url("localhost", "/fullscreen-frame.html")}}" allow="fullscreen" style="display:block;border:0;width:360px;height:200px"></iframe>
                      <script>
                        // The clicks below the iframe: fullscreen, then the iframe goes away, then fullscreen again.
                        let clicks = 0;
                        document.onfullscreenchange = () => console.log('top fullscreen ' + (document.fullscreenElement !== null));
                        document.body.addEventListener('click', () => {
                          if (++clicks === 2) document.getElementById('f').remove();
                          else document.body.requestFullscreen().catch(() => console.log('top fullscreen failed'));
                        });
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/fullscreen-frame.html"
                    ? """
                      <!DOCTYPE html><html><body style="margin:0;height:200px;background:#00ff00"><script>
                        document.onfullscreenchange = () => console.log('frame fullscreen ' + (document.fullscreenElement !== null));
                        document.body.onclick = () => document.body.requestFullscreen().catch((e) => console.log('frame fullscreen failed ' + e.message));
                        console.log('fullscreen frame ready');
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/broadcast.html"
                    ? """
                      <!DOCTYPE html><html><body><script>
                        const channel = new BroadcastChannel('news');
                        channel.onmessage = (e) => console.log('news ' + e.data.text + ' ' + e.data.list + ' at ' + location.host.split(':')[0]);
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/storage.html"
                    ? """
                      <!DOCTYPE html><html><body><script>
                        addEventListener('storage', (e) => console.log('storage ' + e.key + ' ' + e.oldValue + ' ' + e.newValue + ' ' + new URL(e.url).pathname));
                        function db(then) {
                          const open = indexedDB.open('counter', 1);
                          open.onupgradeneeded = () => open.result.createObjectStore('values');
                          open.onsuccess = () => then(open.result);
                        }
                        function put(value) {
                          db((d) => { const t = d.transaction('values', 'readwrite'); t.objectStore('values').put(value, 'n'); t.oncomplete = () => console.log('idb stored'); });
                        }
                        function get() {
                          db((d) => {
                            const t = d.transaction('values');
                            const q = t.objectStore('values').get('n');
                            q.onsuccess = () => console.log('idb ' + q.result);
                            t.onabort = () => console.log('idb failed');
                          });
                        }
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/idb-busy.html"
                    ? """
                      <!DOCTYPE html><html><body><script>
                        const open = indexedDB.open('counter', 1);
                        open.onupgradeneeded = () => open.result.createObjectStore('values');
                        open.onsuccess = () => {
                          const store = open.result.transaction('values', 'readwrite').objectStore('values');
                          let first = true;
                          const spin = () => {
                            const q = store.get('n');
                            q.onsuccess = () => { if (first) { first = false; console.log('idb busy'); } spin(); };
                          };
                          spin();
                        };
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/policy-inner.html"
                    ? "<!DOCTYPE html><html><body>" + PolicyReport + "</body></html>"
                    : context.Request.Url.AbsolutePath == "/styled.html"
                    ? """
                      <!DOCTYPE html><html><head><link rel="stylesheet" href="/style.css"></head><body style="margin:0;height:200px"></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/login.html"
                    ? """
                      <!DOCTYPE html><html><body style="margin:0"><style>input,button{position:absolute;left:0;margin:0;box-sizing:border-box;width:150px;height:20px}</style>
                      <form action="/frame.html" method="post"><input name="user" style="top:0"><input name="pass" type="password" style="top:30px">
                      <button style="top:60px">Sign in</button></form></body></html>
                      """
                    : """
                      <!DOCTYPE html><html><body style="margin:0;height:200px;background:#00ff00" onclick="document.body.style.background = '#ff0000'"></body></html>
                      """;
                var css = context.Request.Url.AbsolutePath == "/style.css";
                if (css)
                {
                    // Fresh for ten minutes: a second load takes it from the HTTP cache of its partition (#1431).
                    html = "body { background: #00ff00 }";
                    context.Response.Headers["Cache-Control"] = "max-age=600";
                }

                var body = Encoding.UTF8.GetBytes(html);
                context.Response.ContentType = css ? "text/css" : "text/html; charset=utf-8";
                context.Response.ContentLength64 = body.Length;
                try
                {
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or IOException or ObjectDisposedException)
                {
                }
            }
        }
    }

    // The Permissions Policy test's frames log where they are and whether fullscreen and publickey-credentials-get are enabled.
    private const string PolicyReport = """
        <script>console.log('policy ' + location.host.split(':')[0] + (location.search || ' frame') + ' '
          + document.featurePolicy.allowsFeature('fullscreen') + ' ' + document.featurePolicy.allowsFeature('publickey-credentials-get'));</script>
        """;

    // The WebAuthn test's frame (#1426): after a click it registers and signs in, and logs both clientDataJSONs, the public key,
    // the authenticator data and the signature (base64), or the error's name.
    private const string WebAuthnFrame = """
        <script>
        const text = (b) => String.fromCharCode(...new Uint8Array(b));
        const base64 = (b) => btoa(text(b));
        (async () => {
          const clicked = new Promise((resolve) => { document.body.onclick = () => resolve(); });
          console.log('webauthn click');
          await clicked;
          const cred = await navigator.credentials.create({ publicKey: { rp: { name: 'Local' }, user: { id: new Uint8Array([1]), name: 'anna', displayName: 'Anna' },
            challenge: new Uint8Array([9, 9, 9]), pubKeyCredParams: [{ type: 'public-key', alg: -7 }] } });
          const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([7]), allowCredentials: [{ type: 'public-key', id: cred.rawId }] } });
          console.log(['webauthn done', text(cred.response.clientDataJSON), text(a.response.clientDataJSON), base64(cred.response.getPublicKey()),
            base64(a.response.authenticatorData), base64(a.response.signature)].join(' '));
        })().catch((e) => console.log('webauthn failed ' + e.name));
        </script>
        """;

    /// <summary>Reads the manager's messages, keeps every page's last frame and acknowledges it.</summary>
    internal sealed class Reader(RendererProcessManager manager, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private readonly IAsyncEnumerator<EngineMessage> _messages = manager.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        private readonly Dictionary<PageId, (byte[] Pixels, FrameReady Frame)> _frames = [];

        public List<EngineMessage> Seen { get; } = [];

        public HashSet<PageId> Completed { get; } = [];

        public byte[]? Pixels(PageId page) => _frames.TryGetValue(page, out var frame) ? frame.Pixels : null;

        public string? Color(PageId page, int x, int y) =>
            _frames.TryGetValue(page, out var frame) && x < frame.Frame.Width && y < frame.Frame.Height
                ? Convert.ToHexString(frame.Pixels, (y * frame.Frame.Buffer.Stride) + (x * 4), 4)
                : null;

        public byte[] Png(PageId page)
        {
            var (pixels, frame) = _frames[page];
            return PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride);
        }

        public async Task<EngineMessage> UntilAsync(Func<EngineMessage, bool> done)
        {
            while (true)
            {
                try
                {
                    if (!await _messages.MoveNextAsync())
                    {
                        throw new InvalidOperationException("The manager's messages ended.");
                    }
                }
                catch (OperationCanceledException exception)
                {
                    throw new TimeoutException($"Timed out after: {string.Join(", ", Seen.TakeLast(15))}", exception);
                }

                var message = _messages.Current;
                Seen.Add(message);
                switch (message)
                {
                    case FrameReady frame:
                        _frames[frame.Page] = (manager.Frames.GetPixels(frame.Buffer).ToArray(), frame);
                        await manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                        break;
                    case LoadStateChanged { State: LoadState.Complete } complete:
                        Completed.Add(complete.Page);
                        break;
                }

                if (done(message))
                {
                    return message;
                }
            }
        }

        public ValueTask DisposeAsync() => _messages.DisposeAsync();
    }
}
